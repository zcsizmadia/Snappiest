using System.Buffers;
using System.Buffers.Binary;

namespace Snappiest.Internal;

/// <summary>Decodes framed data from an input buffer that the caller fills.</summary>
/// <remarks>
/// snappy-java: a header (<see cref="JavaHeader"/>), then [compressed length][Snappy block] until the end. Concatenated
/// streams put another header where a length is expected; read as a length, its first 4 bytes are negative.
/// Kafka also carries raw Snappy blocks without any framing (librdkafka writes them), so data that doesn't start with
/// the header's magic is read to its end and decoded as one block, as snappy-java and librdkafka do.
/// Hadoop: [uncompressed length] followed by [compressed length][Snappy block] until that many bytes are produced, and
/// so on. All lengths are 4 byte big-endian signed integers.
/// </remarks>
internal sealed class FramedDecoder(SnappyFraming framing, int maxBlockLength) : IDisposable
{
    public const int JavaHeaderLength = 16;

    private const int MagicLength = 8;
    private const int LengthBytes = sizeof(int);
    private const int InitialInputSize = 80 * 1024;

    // A tag of up to 5 bytes (a literal with a 4 byte length) and one literal byte can produce a single byte
    private const int MaxInputPerOutputByte = 6;

    private byte[]? _input = ArrayPool<byte>.Shared.Rent(InitialInputSize);
    private int _inputStart;
    private int _inputEnd;

    private byte[]? _output;
    private int _outputStart;
    private int _outputEnd;

    // How much of the buffers was used, to clear before they are returned
    private int _inputUsed;
    private int _outputUsed;

    // snappy-java: whether the first header is still to come. Hadoop: what is left of the current block.
    private bool _expectHeader = framing == SnappyFraming.SnappyJava;
    private bool _started;
    private bool _raw;
    private bool _endOfInput;
    private int _blockRemaining;

    /// <summary>Magic, then version 1, readable by version 1.</summary>
    public static ReadOnlySpan<byte> JavaHeader => [0x82, (byte)'S', (byte)'N', (byte)'A', (byte)'P', (byte)'P', (byte)'Y', 0, 0, 0, 0, 1, 0, 0, 0, 1];

    /// <summary>Whether decoded data is waiting. An empty destination makes <see cref="Decode"/> decode the next block here.</summary>
    public bool HasOutput => _outputStart < _outputEnd;

    /// <summary>
    /// Writes decoded data to <paramref name="destination"/>. Returns 0 if it needs more input first, or if the
    /// destination is empty.
    /// </summary>
    /// <exception cref="InvalidDataException">The data is malformed.</exception>
    public int Decode(Span<byte> destination)
    {
        while (true)
        {
            if (_outputStart < _outputEnd)
            {
                int count = Math.Min(destination.Length, _outputEnd - _outputStart);
                _output.AsSpan(_outputStart, count).CopyTo(destination);
                _outputStart += count;
                return count;
            }

            ReadOnlySpan<byte> input = _input.AsSpan(_inputStart, _inputEnd - _inputStart);
            if (_raw)
            {
                return DecodeRaw(input, destination);
            }

            if (_expectHeader)
            {
                ReadOnlySpan<byte> magic = JavaHeader.Slice(0, MagicLength);
                int compare = Math.Min(input.Length, MagicLength);
                if (!input.Slice(0, compare).SequenceEqual(magic.Slice(0, compare)))
                {
                    if (_started)
                    {
                        throw new InvalidDataException("Invalid snappy-java header.");
                    }

                    // A valid block can't be mistaken for the header: the magic would declare 10,626 bytes and then
                    // start with a copy
                    _raw = true;
                    continue;
                }

                if (input.Length < JavaHeaderLength)
                {
                    return 0;
                }

                // Like snappy-java, don't check the version fields: there has only been version 1
                _inputStart += JavaHeaderLength;
                _expectHeader = false;
                _started = true;
                continue;
            }

            if (input.Length < LengthBytes)
            {
                return 0;
            }

            int length = BinaryPrimitives.ReadInt32BigEndian(input);
            if (framing == SnappyFraming.Hadoop && _blockRemaining == 0)
            {
                // Hadoop writes a zero length for an empty file; reading on also handles concatenated files
                if (length < 0)
                {
                    throw new InvalidDataException("Invalid Hadoop block length.");
                }

                _blockRemaining = length;
                _inputStart += LengthBytes;
                continue;
            }

            if (framing == SnappyFraming.SnappyJava && length == BinaryPrimitives.ReadInt32BigEndian(JavaHeader))
            {
                _expectHeader = true;
                continue;
            }

            if (length <= 0 || length > maxBlockLength)
            {
                throw new InvalidDataException("The compressed length of a block is invalid or above the maximum.");
            }

            if (input.Length - LengthBytes < length)
            {
                return 0;
            }

            int written = DecodeBlock(input.Slice(LengthBytes, length), destination);
            _inputStart += LengthBytes + length;
            if (written > 0)
            {
                return written;
            }
        }
    }

    // The end of the input is the only end a raw block has, so this waits for Complete
    private int DecodeRaw(ReadOnlySpan<byte> input, Span<byte> destination)
    {
        if (input.IsEmpty)
        {
            return 0; // decoded
        }

        // Fail early on other data, instead of buffering all of it
        OperationStatus status = VarInt.TryRead(input, out uint length, out int headerLength);
        if (status == OperationStatus.InvalidData
            || (status == OperationStatus.Done
                && (length > (uint)maxBlockLength || input.Length - headerLength > (long)length * MaxInputPerOutputByte))
            || input.Length > maxBlockLength)
        {
            throw new InvalidDataException(
                "The data has no snappy-java header and isn't a raw Snappy block, or is above the maximum length.");
        }

        if (!_endOfInput)
        {
            return 0;
        }

        int written = DecodeBlock(input, destination);
        _inputStart = _inputEnd;
        if (written == 0 && _outputEnd > 0)
        {
            written = Math.Min(destination.Length, _outputEnd);
            _output.AsSpan(0, written).CopyTo(destination);
            _outputStart = written;
        }

        return written;
    }

    // Returns 0 if the block went to the output buffer (or is empty)
    private int DecodeBlock(ReadOnlySpan<byte> block, Span<byte> destination)
    {
        // Also rejects lengths that the compressed data can't expand to, so this can't cause a large allocation
        int length = Snappy.GetUncompressedLength(block);
        if (length > maxBlockLength)
        {
            throw new InvalidDataException("The uncompressed length of a block is above the maximum.");
        }

        if (framing == SnappyFraming.Hadoop)
        {
            if (length > _blockRemaining)
            {
                throw new InvalidDataException("A Hadoop block holds more data than it declares.");
            }

            _blockRemaining -= length;
        }

        if (length <= destination.Length)
        {
            return Snappy.Decompress(block, destination);
        }

        if (_output is null || _output.Length < length)
        {
            Return(ref _output, ref _outputUsed);
            _output = ArrayPool<byte>.Shared.Rent(length);
        }

        _outputStart = 0;
        _outputEnd = 0;
        _outputUsed = Math.Max(_outputUsed, length);
        _outputEnd = Snappy.Decompress(block, _output);
        return 0;
    }

    /// <summary>Free space for more input, after <see cref="Decode"/> returned 0.</summary>
    public Memory<byte> GetInputBuffer()
    {
        byte[] input = _input!;
        int count = _inputEnd - _inputStart;
        if (count == input.Length)
        {
            // Double as the data arrives, whatever length it declares
            byte[] larger = ArrayPool<byte>.Shared.Rent((int)Math.Min(2L * input.Length, Array.MaxLength));
            input.AsSpan(0, count).CopyTo(larger);
            PooledBuffer.Return(input, _inputUsed);
            _input = input = larger;
        }
        else if (_inputStart > 0)
        {
            input.AsSpan(_inputStart, count).CopyTo(input);
        }

        _inputStart = 0;
        _inputEnd = count;
        return input.AsMemory(count);
    }

    public void Commit(int count)
    {
        _inputEnd += count;
        _inputUsed = Math.Max(_inputUsed, _inputEnd);
    }

    /// <summary>Called at the end of the input, which must be at the end of a block.</summary>
    /// <returns><c>true</c> if <see cref="Decode"/> can now decode more data.</returns>
    /// <exception cref="InvalidDataException">The data is truncated.</exception>
    public bool Complete()
    {
        if (_raw)
        {
            bool more = !_endOfInput;
            _endOfInput = true;
            return more;
        }

        if (_inputEnd > _inputStart || _blockRemaining > 0)
        {
            throw new InvalidDataException("The compressed data is truncated.");
        }

        return false;
    }

    public void Dispose()
    {
        Return(ref _input, ref _inputUsed);
        Return(ref _output, ref _outputUsed);
    }

    private static void Return(ref byte[]? buffer, ref int used)
    {
        if (buffer is not null)
        {
            PooledBuffer.Return(buffer, used);
            buffer = null;
            used = 0;
        }
    }
}

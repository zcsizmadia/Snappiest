using System.Buffers;
using System.Buffers.Binary;

namespace Snappiest.Internal;

/// <summary>Decodes framed data from an input buffer that the caller fills.</summary>
/// <remarks>
/// snappy-java: a header (<see cref="JavaHeader"/>), then [compressed length][Snappy block] until the end. Concatenated
/// streams put another header where a length is expected; read as a length, its first 4 bytes are negative.
/// Hadoop: [uncompressed length] followed by [compressed length][Snappy block] until that many bytes are produced, and
/// so on. All lengths are 4 byte big-endian signed integers.
/// </remarks>
internal sealed class FramedDecoder(SnappyFraming framing, int maxBlockLength) : IDisposable
{
    public const int JavaHeaderLength = 16;

    private const int MagicLength = 8;
    private const int LengthBytes = sizeof(int);
    private const int InitialInputSize = 80 * 1024;

    private byte[]? _input = ArrayPool<byte>.Shared.Rent(InitialInputSize);
    private int _inputStart;
    private int _inputEnd;

    private byte[]? _output;
    private int _outputStart;
    private int _outputEnd;

    // snappy-java: whether the first header is still to come. Hadoop: what is left of the current block.
    private bool _expectHeader = framing == SnappyFraming.SnappyJava;
    private int _blockRemaining;

    /// <summary>Magic, then version 1, readable by version 1.</summary>
    public static ReadOnlySpan<byte> JavaHeader => [0x82, (byte)'S', (byte)'N', (byte)'A', (byte)'P', (byte)'P', (byte)'Y', 0, 0, 0, 0, 1, 0, 0, 0, 1];

    /// <summary>Writes decoded data to <paramref name="destination"/>. Returns 0 if it needs more input first.</summary>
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
            if (_expectHeader)
            {
                if (input.Length < JavaHeaderLength)
                {
                    return 0;
                }

                // Like snappy-java, don't check the version fields: there has only been version 1
                if (!input.StartsWith(JavaHeader.Slice(0, MagicLength)))
                {
                    throw new InvalidDataException("The data doesn't start with a snappy-java header.");
                }

                _inputStart += JavaHeaderLength;
                _expectHeader = false;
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
            Return(ref _output);
            _output = ArrayPool<byte>.Shared.Rent(length);
        }

        _outputStart = 0;
        _outputEnd = 0;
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
            ArrayPool<byte>.Shared.Return(input);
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

    public void Commit(int count) => _inputEnd += count;

    /// <summary>Checks that the end of the input is at the end of a block.</summary>
    /// <exception cref="InvalidDataException">The data is truncated.</exception>
    public void Complete()
    {
        if (_inputEnd > _inputStart || _blockRemaining > 0)
        {
            throw new InvalidDataException("The compressed data is truncated.");
        }
    }

    public void Dispose()
    {
        Return(ref _input);
        Return(ref _output);
    }

    private static void Return(ref byte[]? buffer)
    {
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = null;
        }
    }
}

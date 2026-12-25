using System.Buffers;
using System.Buffers.Binary;

namespace Snappiest.Internal;

/// <summary>Collects input into blocks and frames each one. The caller writes the returned output before the next call.</summary>
internal sealed class FramedEncoder(SnappyFraming framing) : IDisposable
{
    // Snappy finds matches within 64KB only, so bigger blocks don't compress better. Within the limits of both Java
    // readers: Hadoop's default buffer is 256KB.
    internal const int BlockSize = 64 * 1024;

    private const int LengthBytes = sizeof(int);

    private byte[]? _input = ArrayPool<byte>.Shared.Rent(BlockSize);
    private byte[]? _output = ArrayPool<byte>.Shared.Rent(
        FramedDecoder.JavaHeaderLength + (2 * LengthBytes) + Snappy.GetMaxCompressedLength(BlockSize));

    private int _buffered;

    // How much of the buffers was used, to clear before they are returned
    private int _inputUsed;
    private int _outputUsed;
    private bool _started;

    /// <summary>Takes some of <paramref name="source"/> and returns how much, with a framed block if one is complete.</summary>
    public int Add(ReadOnlySpan<byte> source, out ReadOnlyMemory<byte> output)
    {
        if (_buffered == 0 && source.Length >= BlockSize)
        {
            output = Encode(source.Slice(0, BlockSize));
            return BlockSize;
        }

        int count = Math.Min(source.Length, BlockSize - _buffered);
        source.Slice(0, count).CopyTo(_input.AsSpan(_buffered));
        _buffered += count;
        _inputUsed = Math.Max(_inputUsed, _buffered);
        output = _buffered == BlockSize ? Flush() : default;
        return count;
    }

    /// <summary>Returns the buffered input as a framed block, or nothing if none is buffered.</summary>
    public ReadOnlyMemory<byte> Flush()
    {
        if (_buffered == 0)
        {
            return default;
        }

        int count = _buffered;
        _buffered = 0;
        return Encode(_input.AsSpan(0, count));
    }

    /// <summary>Like <see cref="Flush"/>, but also marks a stream without any data the way the Java writers do.</summary>
    public ReadOnlyMemory<byte> Finish()
    {
        if (_buffered > 0 || _started)
        {
            return Flush();
        }

        _started = true;
        if (framing == SnappyFraming.SnappyJava)
        {
            FramedDecoder.JavaHeader.CopyTo(_output);
            return _output.AsMemory(0, FramedDecoder.JavaHeaderLength);
        }

        // Hadoop: a block of zero bytes
        _output.AsSpan(0, LengthBytes).Clear();
        return _output.AsMemory(0, LengthBytes);
    }

    private ReadOnlyMemory<byte> Encode(ReadOnlySpan<byte> block)
    {
        Span<byte> output = _output;
        int position = 0;
        if (framing == SnappyFraming.Hadoop)
        {
            BinaryPrimitives.WriteInt32BigEndian(output, block.Length);
            position = LengthBytes;
        }
        else if (!_started)
        {
            FramedDecoder.JavaHeader.CopyTo(output);
            position = FramedDecoder.JavaHeaderLength;
        }

        _started = true;
        int compressed = Snappy.Compress(block, output.Slice(position + LengthBytes));
        _outputUsed = Math.Max(_outputUsed, position + LengthBytes + compressed);
        BinaryPrimitives.WriteInt32BigEndian(output.Slice(position), compressed);
        return _output.AsMemory(0, position + LengthBytes + compressed);
    }

    public void Dispose()
    {
        if (_input is not null)
        {
            PooledBuffer.Return(_input, _inputUsed);
            PooledBuffer.Return(_output!, _outputUsed);
            _input = null;
            _output = null;
        }
    }
}

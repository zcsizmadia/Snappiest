using System.IO.Compression;
using System.Runtime.InteropServices;
using Snappiest.Internal;

namespace Snappiest;

/// <summary>
/// Reads and writes Snappy data in the framings of snappy-java (Kafka) and Hadoop. For the official Snappy framing
/// format use <see cref="SnappyStream"/>.
/// </summary>
/// <remarks>
/// <para>
/// Neither format has checksums, so some corruption can't be detected. Data that is truncated or malformed throws
/// <see cref="InvalidDataException"/>; the Java readers treat some truncated streams as complete.
/// </para>
/// <para>Instances are not thread safe.</para>
/// </remarks>
public sealed class FramedSnappyStream : Stream
{
    /// <summary>The default for the largest accepted block: 512 MB, the same as snappy-java.</summary>
    public const int DefaultMaxBlockLength = 512 * 1024 * 1024;

    private readonly bool _leaveOpen;
    private Stream? _stream;
    private FramedDecoder? _decoder;
    private FramedEncoder? _encoder;

    /// <summary>Creates a stream that compresses to or decompresses from <paramref name="stream"/>.</summary>
    /// <param name="stream">The stream holding the compressed data.</param>
    /// <param name="mode">Whether to compress or decompress.</param>
    /// <param name="framing">The framing of the compressed data. It is not detected automatically.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="stream"/> open when this stream is disposed.</param>
    /// <param name="maxBlockLength">
    /// When decompressing, the largest compressed or uncompressed length of one block to accept. Lower it for data
    /// from an untrusted source. Buffers grow with the data that arrives, not with the length that is declared.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> doesn't support <paramref name="mode"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Another argument is out of range.</exception>
    public FramedSnappyStream(Stream stream, CompressionMode mode, SnappyFraming framing, bool leaveOpen = false,
        int maxBlockLength = DefaultMaxBlockLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBlockLength);
        if (framing is not (SnappyFraming.SnappyJava or SnappyFraming.Hadoop))
        {
            throw new ArgumentOutOfRangeException(nameof(framing));
        }

        switch (mode)
        {
            case CompressionMode.Decompress:
                if (!stream.CanRead)
                {
                    throw new ArgumentException("The stream is not readable.", nameof(stream));
                }

                _decoder = new FramedDecoder(framing, maxBlockLength);
                break;

            case CompressionMode.Compress:
                if (!stream.CanWrite)
                {
                    throw new ArgumentException("The stream is not writable.", nameof(stream));
                }

                _encoder = new FramedEncoder(framing);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        _stream = stream;
        _leaveOpen = leaveOpen;
    }

    /// <inheritdoc />
    public override bool CanRead => _decoder is not null;

    /// <inheritdoc />
    public override bool CanWrite => _encoder is not null;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override long Length => throw new NotSupportedException();

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        FramedDecoder decoder = GetDecoder();
        if (buffer.IsEmpty)
        {
            return 0;
        }

        int read;
        while ((read = decoder.Decode(buffer)) == 0)
        {
            int bytes = _stream!.Read(decoder.GetInputBuffer().Span);
            if (bytes == 0)
            {
                decoder.Complete();
                return 0;
            }

            decoder.Commit(bytes);
        }

        return read;
    }

    /// <inheritdoc />
    public override int ReadByte()
    {
        byte value = 0;
        return Read(MemoryMarshal.CreateSpan(ref value, 1)) == 0 ? -1 : value;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        FramedDecoder decoder = GetDecoder();
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
        {
            return 0;
        }

        int read;
        while ((read = decoder.Decode(buffer.Span)) == 0)
        {
            int bytes = await _stream!.ReadAsync(decoder.GetInputBuffer(), cancellationToken).ConfigureAwait(false);
            if (bytes == 0)
            {
                decoder.Complete();
                return 0;
            }

            decoder.Commit(bytes);
        }

        return read;
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        FramedEncoder encoder = GetEncoder();
        while (!buffer.IsEmpty)
        {
            buffer = buffer.Slice(encoder.Add(buffer, out ReadOnlyMemory<byte> output));
            if (!output.IsEmpty)
            {
                _stream!.Write(output.Span);
            }
        }
    }

    /// <inheritdoc />
    public override void WriteByte(byte value) => Write(new ReadOnlySpan<byte>(in value));

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        FramedEncoder encoder = GetEncoder();
        cancellationToken.ThrowIfCancellationRequested();
        while (!buffer.IsEmpty)
        {
            buffer = buffer.Slice(encoder.Add(buffer.Span, out ReadOnlyMemory<byte> output));
            if (!output.IsEmpty)
            {
                await _stream!.WriteAsync(output, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Writes buffered data as a block, which can be smaller than usual, and flushes the underlying stream.</summary>
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_stream is null, this);
        if (_encoder is not null)
        {
            ReadOnlyMemory<byte> output = _encoder.Flush();
            if (!output.IsEmpty)
            {
                _stream.Write(output.Span);
            }

            _stream.Flush();
        }
    }

    /// <summary>Writes buffered data as a block, which can be smaller than usual, and flushes the underlying stream.</summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes when the data is flushed.</returns>
    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_stream is null, this);
        if (_encoder is not null)
        {
            ReadOnlyMemory<byte> output = _encoder.Flush();
            if (!output.IsEmpty)
            {
                await _stream.WriteAsync(output, cancellationToken).ConfigureAwait(false);
            }

            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && _stream is { } stream)
        {
            _stream = null;
            try
            {
                if (_encoder is not null)
                {
                    stream.Write(_encoder.Finish().Span);
                }
            }
            finally
            {
                ReleaseBuffers();
                if (!_leaveOpen)
                {
                    stream.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (_stream is { } stream)
        {
            _stream = null;
            try
            {
                if (_encoder is not null)
                {
                    await stream.WriteAsync(_encoder.Finish()).ConfigureAwait(false);
                }
            }
            finally
            {
                ReleaseBuffers();
                if (!_leaveOpen)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void ReleaseBuffers()
    {
        _decoder?.Dispose();
        _encoder?.Dispose();
        _decoder = null;
        _encoder = null;
    }

    private FramedDecoder GetDecoder()
    {
        ObjectDisposedException.ThrowIf(_stream is null, this);
        return _decoder ?? throw new NotSupportedException("The stream was opened for compression.");
    }

    private FramedEncoder GetEncoder()
    {
        ObjectDisposedException.ThrowIf(_stream is null, this);
        return _encoder ?? throw new NotSupportedException("The stream was opened for decompression.");
    }
}

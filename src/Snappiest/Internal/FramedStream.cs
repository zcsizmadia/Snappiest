using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Snappiest.Internal;

/// <summary>The shared implementation of <see cref="KafkaSnappyStream"/> and <see cref="HadoopSnappyStream"/>.</summary>
internal sealed class FramedStream : Stream
{
    public const int DefaultMaxBlockLength = 512 * 1024 * 1024;

    private readonly Stream _owner;
    private readonly bool _leaveOpen;
    private Stream? _stream;
    private FramedDecoder? _decoder;
    private FramedEncoder? _encoder;

    // A write to the base stream failed: its data is lost, so nothing more is written (see SnappyStreamCompressor)
    private bool _failed;

    /// <summary>Checks the arguments for the public constructors, which use the same parameter names.</summary>
    /// <remarks><paramref name="owner"/> is the public stream, named in <see cref="ObjectDisposedException"/>.</remarks>
    public FramedStream(Stream owner, SnappyFraming framing, Stream stream, CompressionMode mode, bool leaveOpen, int maxBlockLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBlockLength);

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

        _owner = owner;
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
        int read;
        while ((read = decoder.Decode(buffer)) == 0)
        {
            // A zero-byte read waits until there is data
            if (buffer.IsEmpty && decoder.HasOutput)
            {
                return 0;
            }

            int bytes = _stream!.Read(decoder.GetInputBuffer().Span);
            if (bytes == 0)
            {
                if (decoder.Complete())
                {
                    continue;
                }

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
        int read;
        while ((read = decoder.Decode(buffer.Span)) == 0)
        {
            if (buffer.IsEmpty && decoder.HasOutput)
            {
                return 0;
            }

            int bytes = await _stream!.ReadAsync(decoder.GetInputBuffer(), cancellationToken).ConfigureAwait(false);
            if (bytes == 0)
            {
                if (decoder.Complete())
                {
                    continue;
                }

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
                WriteOutput(_stream!, output);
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
                await WriteOutputAsync(_stream!, output, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Writes buffered data as a block, which can be smaller than usual, and flushes the underlying stream.</summary>
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_stream is null, _owner);
        ThrowIfFailed();
        if (_encoder is not null)
        {
            ReadOnlyMemory<byte> output = _encoder.Flush();
            if (!output.IsEmpty)
            {
                WriteOutput(_stream, output);
            }

            _stream.Flush();
        }
    }

    /// <summary>Writes buffered data as a block, which can be smaller than usual, and flushes the underlying stream.</summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes when the data is flushed.</returns>
    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_stream is null, _owner);
        ThrowIfFailed();
        if (_encoder is not null)
        {
            ReadOnlyMemory<byte> output = _encoder.Flush();
            if (!output.IsEmpty)
            {
                await WriteOutputAsync(_stream, output, cancellationToken).ConfigureAwait(false);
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
                if (_encoder is not null && !_failed)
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
                if (_encoder is not null && !_failed)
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
        ObjectDisposedException.ThrowIf(_stream is null, _owner);
        return _decoder ?? throw new NotSupportedException("The stream was opened for compression.");
    }

    private void WriteOutput(Stream stream, ReadOnlyMemory<byte> output)
    {
        _failed = true;
        stream.Write(output.Span);
        _failed = false;
    }

    private async ValueTask WriteOutputAsync(Stream stream, ReadOnlyMemory<byte> output, CancellationToken cancellationToken)
    {
        _failed = true;
        await stream.WriteAsync(output, cancellationToken).ConfigureAwait(false);
        _failed = false;
    }

    private void ThrowIfFailed()
    {
        if (_failed)
        {
            throw SnappyStreamCompressor.CreateFailedException();
        }
    }

    private FramedEncoder GetEncoder()
    {
        ObjectDisposedException.ThrowIf(_stream is null, _owner);
        ThrowIfFailed();
        return _encoder ?? throw new NotSupportedException("The stream was opened for decompression.");
    }
}

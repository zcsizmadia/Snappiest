using System.IO.Compression;
using Snappiest.Internal;

namespace Snappiest;

/// <summary>
/// Reads and writes Snappy data in the format of Apache Kafka, which is the format of snappy-java's
/// <c>SnappyOutputStream</c> (also known as xerial framing). For the official Snappy framing
/// format use <see cref="SnappyStream"/>.
/// </summary>
/// <remarks>
/// <para>
/// The format is a 16 byte header, then blocks that each follow their compressed length. This class handles only the
/// compressed bytes; it doesn't talk to Kafka or parse its messages.
/// </para>
/// <para>
/// Some Kafka clients, such as librdkafka (used by Confluent's .NET client), write a raw Snappy block without this
/// framing. Decompression recognizes that by the missing header and reads the data to its end, as one block of at most
/// the maximum block length. Compression always writes the framing, which these clients read too.
/// </para>
/// <para>
/// Malformed data, or data that ends inside a block, throws <see cref="InvalidDataException"/>. The format has no
/// checksums and no end marker, so other corruption, and data cut off exactly between two blocks, goes unnoticed.
/// </para>
/// <para>Concatenated streams are read as one. All work is done on the calling thread.</para>
/// <para>
/// When compressing, dispose the stream to write the last block. <see cref="Flush"/> ends the current block early,
/// so frequent calls make the output larger.
/// </para>
/// <para>Instances are not thread safe.</para>
/// </remarks>
/// <example>
/// <code>
/// // Decompress the records of a Kafka batch that was compressed with snappy
/// using var reader = new KafkaSnappyStream(new MemoryStream(compressed), CompressionMode.Decompress);
/// reader.CopyTo(output);
///
/// // Compress
/// using (var writer = new KafkaSnappyStream(destination, CompressionMode.Compress, leaveOpen: true))
/// {
///     writer.Write(data);
/// }
/// </code>
/// </example>
/// <seealso cref="SnappyStream"/>
/// <seealso cref="HadoopSnappyStream"/>
public sealed class KafkaSnappyStream : Stream
{
    /// <summary>The default for the largest accepted block: 512 MB, the same as snappy-java.</summary>
    public const int DefaultMaxBlockLength = FramedStream.DefaultMaxBlockLength;

    private readonly FramedStream _inner;

    /// <summary>Creates a stream that compresses to or decompresses from <paramref name="stream"/>.</summary>
    /// <param name="stream">The stream holding the compressed data.</param>
    /// <param name="mode">Whether to compress or decompress.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="stream"/> open when this stream is disposed.</param>
    /// <param name="maxBlockLength">
    /// When decompressing, the largest compressed or uncompressed length of one block to accept. Lower it for data
    /// from an untrusted source. Buffers grow with the data that arrives, not with the length that is declared.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> doesn't support <paramref name="mode"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Another argument is out of range.</exception>
    public KafkaSnappyStream(Stream stream, CompressionMode mode, bool leaveOpen = false,
        int maxBlockLength = DefaultMaxBlockLength) =>
        _inner = new FramedStream(this, SnappyFraming.SnappyJava, stream, mode, leaveOpen, maxBlockLength);

    /// <inheritdoc />
    public override bool CanRead => _inner.CanRead;

    /// <inheritdoc />
    public override bool CanWrite => _inner.CanWrite;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override long Length => _inner.Length;

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void SetLength(long value) => _inner.SetLength(value);

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

    /// <inheritdoc />
    public override int Read(Span<byte> buffer) => _inner.Read(buffer);

    /// <inheritdoc />
    public override int ReadByte() => _inner.ReadByte();

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _inner.ReadAsync(buffer, offset, count, cancellationToken);

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.ReadAsync(buffer, cancellationToken);

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

    /// <inheritdoc />
    public override void WriteByte(byte value) => _inner.WriteByte(value);

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _inner.WriteAsync(buffer, offset, count, cancellationToken);

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.WriteAsync(buffer, cancellationToken);

    /// <summary>Writes buffered data as a block, which can be smaller than usual, and flushes the underlying stream.</summary>
    public override void Flush() => _inner.Flush();

    /// <summary>Writes buffered data as a block, which can be smaller than usual, and flushes the underlying stream.</summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes when the data is flushed.</returns>
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}

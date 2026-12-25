using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipelines;
using Snappiest.Internal;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>Failed writes, zero-byte reads and inefficient chunks, for all streams.</summary>
public class StreamFailureTests
{
    public enum Kind { Snappy, Parallel, Kafka, Hadoop }

    private static Stream Create(Stream stream, CompressionMode mode, Kind kind) => kind switch
    {
        Kind.Snappy => new SnappyStream(stream, mode, leaveOpen: true),
        Kind.Parallel => new SnappyStream(stream, mode, leaveOpen: true, new SnappyParallelOptions { MaxDegreeOfParallelism = 4 }),
        Kind.Kafka => new KafkaSnappyStream(stream, mode, leaveOpen: true),
        _ => new HadoopSnappyStream(stream, mode, leaveOpen: true),
    };

    private static byte[] Noise(int length)
    {
        byte[] data = new byte[length];
        new Random(length).NextBytes(data);
        return data;
    }

    [Test]
    [MatrixDataSource]
    public async Task FailedWrite_StreamStaysFailed_AndDisposeWritesNothing(
        [Matrix(Kind.Snappy, Kind.Parallel, Kind.Kafka, Kind.Hadoop)] Kind kind, [Matrix(false, true)] bool async, [Matrix(false, true)] bool cancel)
    {
        using var output = new FailingStream();
        Stream compressor = Create(output, CompressionMode.Compress, kind);
        byte[] data = Noise(3_000_000);
        compressor.Write(data, 0, 1000);
        compressor.Flush();
        long good = output.Length;

        output.Failure = cancel ? new OperationCanceledException() : new IOException("disk full");
        Exception? failure = null;
        try
        {
            if (async)
            {
                await compressor.WriteAsync(data);
            }
            else
            {
                compressor.Write(data);
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        await Assert.That(failure).IsSameReferenceAs(output.Failure);

        // The base stream recovers, but data is missing: nothing may be added
        output.Failure = null;
        await Assert.That(() => compressor.Write(data, 0, 10)).Throws<IOException>();
        await Assert.That(() => compressor.WriteByte(1)).Throws<IOException>();
        await Assert.That(async () => await compressor.WriteAsync(data.AsMemory(0, 10))).Throws<IOException>();
        await Assert.That(() => compressor.Flush()).Throws<IOException>();
        await Assert.That(async () => await compressor.FlushAsync()).Throws<IOException>();
        if (async)
        {
            await compressor.DisposeAsync();
        }
        else
        {
            compressor.Dispose();
        }

        await Assert.That(output.Length).IsEqualTo(good);
    }

    [Test]
    [Arguments(Kind.Snappy)]
    [Arguments(Kind.Parallel)]
    [Arguments(Kind.Kafka)]
    [Arguments(Kind.Hadoop)]
    public async Task ZeroByteRead_WaitsForData_AndLosesNothing(Kind kind)
    {
        byte[] data = TestData.Load("html");
        using var compressed = new MemoryStream();
        using (Stream compressor = Create(compressed, CompressionMode.Compress, kind))
        {
            compressor.Write(data);
        }

        byte[] input = compressed.ToArray();
        var pipe = new Pipe();
        await using Stream decompressor = Create(pipe.Reader.AsStream(), CompressionMode.Decompress, kind);

        // Nothing there, then only a part of the first chunk
        Task<int> waiting = decompressor.ReadAsync(Memory<byte>.Empty).AsTask();
        await pipe.Writer.WriteAsync(input.AsMemory(0, 100));
        await Task.Delay(50);
        await Assert.That(waiting.IsCompleted).IsFalse();

        await pipe.Writer.WriteAsync(input.AsMemory(100));
        await pipe.Writer.CompleteAsync();
        await Assert.That(await waiting).IsEqualTo(0);

        var output = new MemoryStream();
        byte[] buffer = new byte[10_000];
        while (true)
        {
            await Assert.That(await decompressor.ReadAsync(Memory<byte>.Empty)).IsEqualTo(0);
            await Assert.That(decompressor.Read([], 0, 0)).IsEqualTo(0);
            int read = await decompressor.ReadAsync(buffer);
            if (read == 0)
            {
                break;
            }

            output.Write(buffer, 0, read);
        }

        await Assert.That(TestData.Same(data, output.ToArray())).IsTrue();
    }

    [Test]
    [Arguments(new byte[] { 0x02, 0, 0, 0 })]                           // unknown chunk
    [Arguments(new byte[] { 0xff, 5, 0, 0, 1, 2, 3, 4, 5 })]            // identifier of a wrong length
    [Arguments(new byte[] { 0xff, 6, 0, 0, 1, 2, 3, 4, 5, 6 })]         // wrong identifier
    [Arguments(new byte[] { 0x00, 1, 0, 0, 0 })]                        // too short for a checksum
    [Arguments(new byte[] { 0x01, 0, 0, 2 })]                           // too long
    public async Task ZeroByteRead_LeavesErrorsToTheNextRead(byte[] input)
    {
        using var decompressor = new SnappyStream(new MemoryStream(input), CompressionMode.Decompress);
        await Assert.That(decompressor.Read([], 0, 0)).IsEqualTo(0);
        await Assert.That(await decompressor.ReadAsync(Memory<byte>.Empty)).IsEqualTo(0);
        await Assert.That(() => decompressor.ReadByte()).Throws<InvalidDataException>();
        await Assert.That(decompressor.Read([], 0, 0)).IsEqualTo(0);
    }

    [Test]
    public async Task ZeroByteRead_SkipsLargeChunksWithoutData_AndEndsAtTheEnd()
    {
        byte[] data = [1, 2, 3];
        byte[] input = [.. StreamFormat.StreamHeader, 0x80, 0, 0, 0x10, .. new byte[1 << 20], .. DataChunk(0x01, data, data)];
        using var decompressor = new SnappyStream(new MemoryStream(input), CompressionMode.Decompress);
        await Assert.That(decompressor.Read([], 0, 0)).IsEqualTo(0);
        await Assert.That(decompressor.Read(new byte[10])).IsEqualTo(3);
        await Assert.That(decompressor.Read([], 0, 0)).IsEqualTo(0);
        await Assert.That(await decompressor.ReadAsync(Memory<byte>.Empty)).IsEqualTo(0);

        // A truncated stream fails in the read that needs the data
        using var truncated = new SnappyStream(new MemoryStream(input[..^1]), CompressionMode.Decompress);
        await Assert.That(truncated.Read([], 0, 0)).IsEqualTo(0);
        await Assert.That(await truncated.ReadAsync(Memory<byte>.Empty)).IsEqualTo(0);
        await Assert.That(() => truncated.ReadByte()).Throws<InvalidDataException>();
    }

    [Test]
    [MatrixDataSource]
    public async Task InefficientChunks_AreRead([Matrix(1, 4)] int threads, [Matrix(1, 5)] int tagLength, [Matrix(7, 5000, 1 << 20)] int readSize)
    {
        // Every byte as a literal of its own: up to 6 times as long as the data
        byte[] data = Noise(65536);
        var block = new List<byte> { 0x80, 0x80, 0x04 };
        foreach (byte b in data)
        {
            block.AddRange(tagLength == 1 ? [0] : [63 << 2, 0, 0, 0, 0]);
            block.Add(b);
        }

        byte[] small = DataChunk(0x01, data[..1000], data[..1000]);
        byte[] large = DataChunk(0x00, [.. block], data);
        byte[] input = [.. StreamFormat.StreamHeader, .. small, .. small, .. large, .. small, .. large, .. large, .. small];
        byte[] expected = [.. data[..1000], .. data[..1000], .. data, .. data[..1000], .. data, .. data, .. data[..1000]];
        SnappyStream Open(byte[] bytes) => threads == 1
            ? new SnappyStream(new MemoryStream(bytes), CompressionMode.Decompress)
            : new SnappyStream(new MemoryStream(bytes), CompressionMode.Decompress, false, new SnappyParallelOptions { MaxDegreeOfParallelism = threads });

        using SnappyStream decompressor = Open(input);
        var output = new MemoryStream();
        byte[] buffer = new byte[readSize];
        int read;
        while ((read = decompressor.Read(buffer)) > 0)
        {
            output.Write(buffer, 0, read);
        }

        await Assert.That(TestData.Same(expected, output.ToArray())).IsTrue();

        using SnappyStream copy = Open(input);
        output = new MemoryStream();
        await copy.CopyToAsync(output);
        await Assert.That(TestData.Same(expected, output.ToArray())).IsTrue();

        using SnappyStream truncated = Open(input[..^(small.Length + 1)]);
        await Assert.That(() => truncated.CopyTo(Stream.Null)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task ChunkLongerThanAnyValidOne_FailsWithoutReadingIt()
    {
        int length = StreamFormat.MaxInefficientChunkLength + 1;
        using var input = new MemoryStream([0x00, (byte)length, (byte)(length >> 8), (byte)(length >> 16), .. new byte[length]]);
        using var decompressor = new SnappyStream(input, CompressionMode.Decompress);
        await Assert.That(() => decompressor.ReadByte()).Throws<InvalidDataException>();
        await Assert.That(input.Position).IsLessThan(length);
    }

    private static byte[] DataChunk(byte type, byte[] body, byte[] data)
    {
        byte[] chunk = [type, 0, 0, 0, 0, 0, 0, 0, .. body];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)((body.Length + 4) << 8) | type);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), Crc32C.ComputeMasked(data));
        return chunk;
    }

    /// <summary>Fails writes while <see cref="Failure"/> is set.</summary>
    private sealed class FailingStream : MemoryStream
    {
        public Exception? Failure { get; set; }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ThrowIfFailing();
            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ThrowIfFailing();
            base.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            ThrowIfFailing();
            await base.WriteAsync(buffer, cancellationToken);
        }

        private void ThrowIfFailing()
        {
            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }
}

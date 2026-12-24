using System.IO.Compression;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>
/// <see cref="SnappyStream"/>.CopyTo and CopyToAsync write decoded chunks directly, and large reads end at a chunk that
/// would have to be copied.
/// </summary>
public class StreamCopyTests
{
    private const int ChunkLength = 65536;

    private static SnappyStream Open(byte[] compressed, int threads) => threads == 1
        ? new SnappyStream(new MemoryStream(compressed), CompressionMode.Decompress)
        : new SnappyStream(new MemoryStream(compressed), CompressionMode.Decompress, leaveOpen: false,
            new SnappyParallelOptions { MaxDegreeOfParallelism = threads });

    private static byte[] Data(int length) => TestData.GenerateText(new Random(length), length);

    /// <summary>Compresses with a flush after every write of the given lengths, repeated.</summary>
    private static byte[] Compress(byte[] input, params int[] writes)
    {
        using var output = new MemoryStream();
        using (var compressor = new SnappyStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            for (int i = 0, n = 0; i < input.Length; n++)
            {
                int count = Math.Min(writes[n % writes.Length], input.Length - i);
                compressor.Write(input, i, count);
                compressor.Flush();
                i += count;
            }
        }

        return output.ToArray();
    }

    private static async Task Copy(SnappyStream source, Stream destination, bool async)
    {
        if (async)
        {
            await source.CopyToAsync(destination);
        }
        else
        {
            source.CopyTo(destination);
        }
    }

    [Test]
    [MatrixDataSource]
    public async Task Copy_AllChunkLayouts_AnyStartPosition(
        [Matrix(1, 2, 4)] int threads, [Matrix(false, true)] bool async, [Matrix(0, 1, 65535, 65536, 65537, 200_000)] int readFirst)
    {
        byte[] input = Data(2_000_000);
        foreach (int[] writes in new[] { new[] { int.MaxValue }, [ChunkLength], [1000], [ChunkLength, 10, ChunkLength, ChunkLength, 70_000] })
        {
            await using SnappyStream source = Open(Compress(input, writes), threads);
            using var output = new MemoryStream();
            byte[] start = new byte[readFirst];
            source.ReadExactly(start);
            output.Write(start);

            await Copy(source, output, async);

            await Assert.That(TestData.Same(input, output.ToArray())).IsTrue();
            await Assert.That(source.Read(new byte[10])).IsEqualTo(0);
        }
    }

    [Test]
    [MatrixDataSource]
    public async Task Copy_CorruptChunk_WritesEverythingBeforeIt([Matrix(1, 4)] int threads, [Matrix(false, true)] bool async, [Matrix(0, 1, 5, 20)] int badChunk)
    {
        byte[] input = Data(2_000_000);
        byte[] compressed = Compress(input, int.MaxValue);
        int position = 10;
        for (int chunk = 0; chunk < badChunk; chunk++)
        {
            position += 4 + (compressed[position + 1] | (compressed[position + 2] << 8) | (compressed[position + 3] << 16));
        }

        compressed[position + 4] ^= 0xFF;

        await using SnappyStream source = Open(compressed, threads);
        using var output = new MemoryStream();
        await Assert.That(async () => await Copy(source, output, async)).Throws<InvalidDataException>();
        await Assert.That(TestData.Same(input.AsSpan(0, badChunk * ChunkLength).ToArray(), output.ToArray())).IsTrue();
        await Assert.That(async () => await Copy(source, output, async)).Throws<InvalidDataException>();
        await Assert.That(output.Length).IsEqualTo(badChunk * ChunkLength);
    }

    [Test]
    [MatrixDataSource]
    public async Task Copy_TruncatedStream_Throws([Matrix(1, 4)] int threads, [Matrix(false, true)] bool async)
    {
        byte[] compressed = Compress(Data(300_000), int.MaxValue);
        await using SnappyStream source = Open(compressed[..^1], threads);
        await Assert.That(async () => await Copy(source, new MemoryStream(), async)).Throws<InvalidDataException>();
    }

    [Test]
    [MatrixDataSource]
    public async Task Copy_DestinationFails_PropagatesAndDisposes([Matrix(1, 4)] int threads, [Matrix(false, true)] bool async)
    {
        SnappyStream source = Open(Compress(Data(3_000_000), int.MaxValue), threads);
        await Assert.That(async () => await Copy(source, new FailingStream(), async)).Throws<IOException>();
        await source.DisposeAsync();
    }

    [Test]
    public async Task Copy_InvalidUse_Throws()
    {
        using var destination = new MemoryStream();
        SnappyStream source = Open(Compress(Data(100), int.MaxValue), 1);
        await Assert.That(() => source.CopyTo(null!)).Throws<ArgumentNullException>();
        await Assert.That(() => source.CopyTo(destination, 0)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(async () => await source.CopyToAsync(null!)).Throws<ArgumentNullException>();
        await Assert.That(async () => await source.CopyToAsync(destination, new CancellationToken(true))).Throws<OperationCanceledException>();

        source.Dispose();
        await Assert.That(() => source.CopyTo(destination)).Throws<ObjectDisposedException>();
        await Assert.That(async () => await source.CopyToAsync(destination)).Throws<ObjectDisposedException>();

        using var compressor = new SnappyStream(new MemoryStream(), CompressionMode.Compress);
        await Assert.That(() => compressor.CopyTo(destination)).Throws<NotSupportedException>();
        await Assert.That(async () => await compressor.CopyToAsync(destination)).Throws<NotSupportedException>();
    }

    [Test]
    public async Task CopyToAsync_BlocksOtherAsyncOperations_UntilDone()
    {
        await using SnappyStream source = Open(Compress(Data(100), int.MaxValue), 1);
        var destination = new FailingStream { Gate = new TaskCompletionSource() };
        Task copy = source.CopyToAsync(destination);

        await Assert.That(async () => await source.ReadAsync(new byte[1])).Throws<InvalidOperationException>();

        destination.Gate.SetResult();
        await copy;
        await Assert.That(await source.ReadAsync(new byte[1])).IsEqualTo(0);
    }

    [Test]
    public async Task Read_StopsBeforeAChunkThatFitsTheNextRead()
    {
        byte[] input = Data(300_000);
        using SnappyStream source = Open(Compress(input, int.MaxValue), 1);

        // 80KB holds one chunk: the second is left for the next read instead of being decoded aside and copied
        byte[] buffer = new byte[81920];
        await Assert.That(source.Read(buffer)).IsEqualTo(ChunkLength);
        await Assert.That(source.Read(buffer)).IsEqualTo(ChunkLength);

        // Too small for a chunk: filled across the chunk boundary, as before
        byte[] small = new byte[40_000];
        await Assert.That(source.Read(small)).IsEqualTo(40_000);
        await Assert.That(source.Read(small)).IsEqualTo(40_000);
        await Assert.That(TestData.Same(input.AsSpan((2 * ChunkLength) + 40_000, 40_000).ToArray(), small)).IsTrue();
    }

    /// <summary>Fails every write, or only waits for the gate if there is one.</summary>
    private sealed class FailingStream : MemoryStream
    {
        public TaskCompletionSource? Gate { get; init; }

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("full");

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            await (Gate?.Task ?? Task.FromException(new IOException("full")));
    }
}

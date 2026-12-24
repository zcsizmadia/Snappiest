using System.IO.Compression;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>Allocations of short-lived streams, and asynchronous writes that are only buffered.</summary>
public class StreamAllocationTests
{
    [Test]
    [Arguments(1, 100)]
    [Arguments(1, 4096)]
    [Arguments(1, 65535)]
    [Arguments(1, 65536)]
    [Arguments(1, 65537)]
    [Arguments(4, 100_000)]
    public async Task WriteAsync_AnySize_IdenticalToWrite(int threads, int writeSize)
    {
        byte[] input = TestData.GenerateText(new Random(8), 1_300_000);

        async Task<byte[]> Compress(bool async)
        {
            using var output = new MemoryStream();
            await using (var compressor = new SnappyStream(output, CompressionMode.Compress, leaveOpen: true,
                             new SnappyParallelOptions { MaxDegreeOfParallelism = threads }))
            {
                for (int i = 0; i < input.Length; i += writeSize)
                {
                    ReadOnlyMemory<byte> data = input.AsMemory(i, Math.Min(writeSize, input.Length - i));
                    if (async)
                    {
                        await compressor.WriteAsync(data);
                    }
                    else
                    {
                        compressor.Write(data.Span);
                    }
                }
            }

            return output.ToArray();
        }

        await Assert.That(TestData.Same(await Compress(async: false), await Compress(async: true))).IsTrue();
    }

    [Test]
    public async Task WriteAsync_OnlyBuffered_CompletesSynchronouslyWithoutAllocating()
    {
        byte[] data = new byte[100];
        using var compressor = new SnappyStream(new MemoryStream(), CompressionMode.Compress);
        await compressor.WriteAsync(data); // writes the stream header

        bool completed = true;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
#pragma warning disable CA2012 // only its completion matters
            ValueTask write = compressor.WriteAsync(data);
#pragma warning restore CA2012
            completed &= write.IsCompletedSuccessfully;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(completed).IsTrue();
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task WriteAsync_BufferedAfterAFailedWrite_IsFlushedOnDispose()
    {
        byte[] data = TestData.GenerateText(new Random(9), 1000);
        using var output = new FailFirstWriteStream();
        await using (var compressor = new SnappyStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            // The first write fails while writing the stream header; its data is already buffered
            await Assert.That(async () => await compressor.WriteAsync(data)).Throws<IOException>();
            await compressor.WriteAsync(data);
        }

        byte[] stream = [0xff, 0x06, 0x00, 0x00, .. "sNaPpY"u8, .. output.ToArray()];
        using var decompressor = new SnappyStream(new MemoryStream(stream), CompressionMode.Decompress);
        using var decompressed = new MemoryStream();
        decompressor.CopyTo(decompressed);
        await Assert.That(TestData.Same([.. data, .. data], decompressed.ToArray())).IsTrue();
    }

    [Test]
    public async Task Decompress_SingleThreaded_AllocatesLittle()
    {
        byte[] input = TestData.Load("html");
        using var compressed = new MemoryStream();
        using (var compressor = new SnappyStream(compressed, CompressionMode.Compress, leaveOpen: true))
        {
            compressor.Write(input);
        }

        byte[] buffer = new byte[65536];
        long Measure()
        {
            compressed.Position = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            using (var decompressor = new SnappyStream(compressed, CompressionMode.Decompress, leaveOpen: true))
            {
                while (decompressor.Read(buffer, 0, buffer.Length) > 0)
                {
                }
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The smallest of several runs: the buffers come from the shared pool, which another test may have emptied
        long allocated = Enumerable.Range(0, 20).Min(_ => Measure());
        Console.WriteLine($"Single-threaded stream decompression allocates {allocated} bytes");
        await Assert.That(allocated).IsLessThanOrEqualTo(320);
    }

    private sealed class FailFirstWriteStream : MemoryStream
    {
        private bool _failed;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_failed)
            {
                _failed = true;
                return ValueTask.FromException(new IOException("full"));
            }

            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}

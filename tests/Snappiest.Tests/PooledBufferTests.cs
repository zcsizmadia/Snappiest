using System.Buffers;
using System.IO.Compression;
using System.Runtime;
using Snappiest.Internal;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>User data must not stay in buffers that went back to the shared pool.</summary>
/// <remarks>
/// The pool makes new arrays from uninitialized memory. After a garbage collection that can be memory where a copy made
/// by the test itself used to be, so there must be none: the tests run alone, in a no-GC region.
/// </remarks>
[NotInParallel]
public class PooledBufferTests
{
    public enum Operation
    {
        CompressToMemory, CompressToMemoryParallel, DecompressToMemory, DecompressToMemoryCorrupt, TryCompressTight, TryCompressTightParallel,
        CompressSequence, CompressWriter, DecompressSequence, DecompressOverlapping, Stream, StreamParallel, StreamCorrupt, Kafka, Hadoop,
    }

    [Test]
    [MatrixDataSource]
    public async Task UsedBuffers_AreCleared(
        [Matrix(
            Operation.CompressToMemory, Operation.CompressToMemoryParallel, Operation.DecompressToMemory, Operation.DecompressToMemoryCorrupt,
            Operation.TryCompressTight, Operation.TryCompressTightParallel, Operation.CompressSequence, Operation.CompressWriter,
            Operation.DecompressSequence, Operation.DecompressOverlapping, Operation.Stream, Operation.StreamParallel, Operation.StreamCorrupt,
            Operation.Kafka, Operation.Hadoop)] Operation operation,
        [Matrix(40, 3000, 65536, 300_000)] int length)
    {
        for (int attempt = 0; ; attempt++)
        {
            List<string> found = [];
            bool noCollection = false;

            // On one thread, start to end: the pool hands a returned array to the same thread first
            var thread = new Thread(() => noCollection = RunWithoutCollection(operation, length, found));
            thread.Start();
            thread.Join();
            if (noCollection || attempt == 10)
            {
                await Assert.That(noCollection).IsTrue();
                await Assert.That(found).IsEmpty();
                return;
            }
        }
    }

    [Test]
    public async Task Return_ClearsTheUsedPart_AndAFewBytesMore()
    {
        byte[] buffer = new byte[1024];
        buffer.AsSpan().Fill(1);
        PooledBuffer.Return(buffer, 100);
        await Assert.That(buffer.AsSpan(0, 116).ContainsAnyExcept((byte)0)).IsFalse();
        PooledBuffer.Return(buffer, int.MaxValue);
        await Assert.That(buffer.AsSpan().ContainsAnyExcept((byte)0)).IsFalse();
    }

    private static bool RunWithoutCollection(Operation operation, int length, List<string> found)
    {
        if (!GC.TryStartNoGCRegion(100_000_000))
        {
            return false;
        }

        int collections = GC.CollectionCount(0);

        // Incompressible, so that the compressed data holds it too. Eight bytes are enough to recognize it.
        byte[] secret = new byte[length];
        Random.Shared.NextBytes(secret);
        Run(operation, secret);
        Search(secret, found);
        if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion || GC.CollectionCount(0) != collections)
        {
            return false;
        }

        GC.EndNoGCRegion();
        return true;
    }

    private static void Search(byte[] secret, List<string> found)
    {
        for (int size = 16; size <= 1 << 22; size *= 2)
        {
            var rented = new List<byte[]>();
            for (int i = 0; i < 4; i++)
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
                rented.Add(buffer);
                for (int offset = 0; offset + 8 <= secret.Length; offset += Math.Max(8, secret.Length / 8))
                {
                    int position = buffer.AsSpan().IndexOf(secret.AsSpan(offset, 8));
                    if (position >= 0)
                    {
                        found.Add($"bytes from {offset} at {position} of a buffer of {size}");
                    }
                }
            }

            rented.ForEach(b => ArrayPool<byte>.Shared.Return(b));
        }
    }

    private static void Run(Operation operation, byte[] secret)
    {
        var parallel = new SnappyParallelOptions { MaxDegreeOfParallelism = 4, MinimumParallelLength = 0 };
        byte[] compressed = Snappy.CompressToArray(secret);
        switch (operation)
        {
            case Operation.CompressToMemory:
                Snappy.CompressToMemory(secret).Dispose();
                break;
            case Operation.CompressToMemoryParallel:
                Snappy.CompressToMemory(secret, parallel).Dispose();
                break;
            case Operation.DecompressToMemory:
                Snappy.DecompressToMemory(compressed).Dispose();
                break;
            case Operation.DecompressToMemoryCorrupt:
                Expect<InvalidDataException>(() => Snappy.DecompressToMemory(compressed.AsSpan(0, compressed.Length - 1)));
                break;
            case Operation.TryCompressTight:
                Snappy.TryCompress(secret, new byte[compressed.Length], out _);
                Snappy.TryCompress(secret, new byte[compressed.Length - 1], out _);
                break;
            case Operation.TryCompressTightParallel:
                Snappy.TryCompress(secret, new byte[compressed.Length], out _, parallel);
                break;
            case Operation.CompressSequence:
                Snappy.Compress(SequenceHelpers.CreateSequence(secret, 1000), new ArrayBufferWriter<byte>());
                break;
            case Operation.CompressWriter:
                Snappy.Compress(new ReadOnlySequence<byte>(secret), new ArrayBufferWriter<byte>());
                break;
            case Operation.DecompressSequence:
                Snappy.Decompress(SequenceHelpers.CreateSequence(compressed, 1000), new ArrayBufferWriter<byte>());
                break;
            case Operation.DecompressOverlapping:
                byte[] shared = new byte[compressed.Length + 10];
                compressed.CopyTo(shared, 10);
                Snappy.Decompress(shared.AsSpan(10), shared);
                break;
            default:
                RunStream(operation, secret, parallel);
                break;
        }
    }

    private static void RunStream(Operation operation, byte[] secret, SnappyParallelOptions parallel)
    {
        Stream Open(Stream stream, CompressionMode mode) => operation switch
        {
            Operation.StreamParallel => new SnappyStream(stream, mode, true, parallel),
            Operation.Kafka => new KafkaSnappyStream(stream, mode, true),
            Operation.Hadoop => new HadoopSnappyStream(stream, mode, true),
            _ => new SnappyStream(stream, mode, true),
        };

        var output = new MemoryStream();
        using (Stream compressor = Open(output, CompressionMode.Compress))
        {
            for (int i = 0; i < secret.Length; i += 7000)
            {
                compressor.Write(secret, i, Math.Min(7000, secret.Length - i));
            }
        }

        byte[] compressed = output.ToArray();
        if (operation == Operation.StreamCorrupt)
        {
            compressed[^1]++;
        }

        void Read()
        {
            using Stream decompressor = Open(new MemoryStream(compressed), CompressionMode.Decompress);
            byte[] buffer = new byte[777];
            while (decompressor.Read(buffer) > 0)
            {
            }
        }

        if (operation == Operation.StreamCorrupt)
        {
            Expect<InvalidDataException>(Read);
        }
        else
        {
            Read();
        }
    }

    private static void Expect<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"No {typeof(TException).Name}.");
    }
}

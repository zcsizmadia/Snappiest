using System.Buffers.Binary;
using System.IO.Compression;
using Snappiest.Internal;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>The static methods of <see cref="SnappyStream"/> agree with the stream itself.</summary>
public class OneShotStreamTests
{
    public static IEnumerable<string> Files() => TestData.CorpusFiles();

    [Test]
    [MatrixDataSource]
    public async Task SameAsStream(
        [MatrixMethod<OneShotStreamTests>(nameof(Files))] string file,
        [Matrix(SnappyCompressionLevel.Fastest, SnappyCompressionLevel.Smaller, SnappyCompressionLevel.Smallest)] SnappyCompressionLevel level)
    {
        byte[] input = TestData.Load(file);
        var options = new SnappyCompressionOptions { Level = level };
        byte[] expected = CompressStream(input, options);

        byte[] compressed = SnappyStream.CompressToArray(input, options);
        await Assert.That(TestData.Same(expected, compressed)).IsTrue();
        await Assert.That(SnappyStream.GetUncompressedLength(compressed)).IsEqualTo(input.Length);
        await Assert.That(TestData.Same(input, SnappyStream.DecompressToArray(compressed))).IsTrue();

        using var snappier = new Snappier.SnappyStream(new MemoryStream(compressed), CompressionMode.Decompress);
        var output = new MemoryStream();
        snappier.CopyTo(output);
        await Assert.That(TestData.Same(input, output.ToArray())).IsTrue();
    }

    [Test]
    public async Task EveryOutputLength()
    {
        string? failure = null;
        var random = new Random(3);
        foreach (int length in new[] { 0, 1, 60, 500, 65535, 65536, 65537, 140_000 })
        {
            foreach (int bits in new[] { 1, 8 })
            {
                failure ??= RoundTripGuarded(TestData.Generate(random, length, bits));
            }
        }

        await Assert.That(failure).IsNull();
    }

    private static string? RoundTripGuarded(byte[] input)
    {
        string name = $"{input.Length} bytes";
        using GuardedBuffer source = GuardedBuffer.From(input);
        using var output = new GuardedBuffer(SnappyStream.GetMaxCompressedLength(input.Length));
        int length = SnappyStream.Compress(source.Span, output.Span);
        byte[] compressed = output.Span.Slice(0, length).ToArray();

        using var exact = new GuardedBuffer(length);
        if (!SnappyStream.TryCompress(input, exact.Span, out int written) || written != length || !exact.Span.SequenceEqual(compressed))
        {
            return "exact output, " + name;
        }

        if (SnappyStream.TryCompress(input, new byte[length - 1], out written) || written != 0)
        {
            return "output too short, " + name;
        }

        using var decompressed = new GuardedBuffer(input.Length);
        if (SnappyStream.Decompress(exact.Span, decompressed.Span) != input.Length || !decompressed.Span.SequenceEqual(input))
        {
            return "round trip, " + name;
        }

        return input.Length > 0 && (SnappyStream.TryDecompress(compressed, new byte[input.Length - 1], out written) || written != 0)
            ? "decompress to a short output, " + name
            : null;
    }

    [Test]
    public async Task SkipsOtherChunks_ReadsConcatenatedStreams()
    {
        byte[] one = SnappyStream.CompressToArray([1, 2, 3]);
        byte[] input = [.. one, 0xfe, 3, 0, 0, 9, 9, 9, 0x80, 0, 0, 0, .. one];
        await Assert.That(TestData.Same([1, 2, 3, 1, 2, 3], SnappyStream.DecompressToArray(input))).IsTrue();
        await Assert.That(SnappyStream.DecompressToArray([]).Length).IsEqualTo(0);
        await Assert.That(TestData.Same(StreamFormat.StreamHeader.ToArray(), SnappyStream.CompressToArray([]))).IsTrue();
    }

    [Test]
    public async Task CorruptInput_FailsLikeTheStream()
    {
        byte[] input = [.. TestData.Load("html").AsSpan(0, 300), .. TestData.Generate(new Random(1), 100)];
        byte[] valid = SnappyStream.CompressToArray(input);
        string? failure = null;
        for (int i = 0; i < valid.Length; i++)
        {
            foreach (int bit in new[] { 0x01, 0x40, 0x80, 0xFF })
            {
                byte[] corrupt = [.. valid];
                corrupt[i] ^= (byte)bit;
                failure ??= Compare(corrupt, $"byte {i} ^ {bit}");
            }

            failure ??= Compare(valid[..i], $"cut at {i}");
        }

        await Assert.That(failure).IsNull();
    }

    private static string? Compare(byte[] input, string name)
    {
        byte[]? expected = Try(() =>
        {
            using var stream = new SnappyStream(new MemoryStream(input), CompressionMode.Decompress);
            var output = new MemoryStream();
            stream.CopyTo(output);
            return output.ToArray();
        });
        byte[]? actual = Try(() => SnappyStream.DecompressToArray(input));
        return expected is null == actual is null && (expected is null || TestData.Same(expected, actual!)) ? null : name;
    }

    private static byte[]? Try(Func<byte[]> decompress)
    {
        try
        {
            return decompress();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    [Test]
    public async Task MaxUncompressedLength_IsCheckedFirst()
    {
        byte[] compressed = SnappyStream.CompressToArray(new byte[200_000]);
        compressed[^1] ^= 1; // corrupt at the end: must not matter
        var limit = new SnappyDecompressionOptions { MaxUncompressedLength = 199_999 };
        long before = GC.GetAllocatedBytesForCurrentThread();
        Exception? exception = null;
        try
        {
            SnappyStream.DecompressToArray(compressed, limit);
        }
        catch (InvalidDataException caught)
        {
            exception = caught;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(exception!.Message).Contains("maximum");
        await Assert.That(allocated).IsLessThan(100_000);

        byte[] exact = SnappyStream.DecompressToArray(SnappyStream.CompressToArray(new byte[199_999]), limit);
        await Assert.That(exact.Length).IsEqualTo(199_999);
    }

    [Test]
    public async Task InvalidArguments_Throw()
    {
        byte[] buffer = new byte[1000];
        byte[] compressed = SnappyStream.CompressToArray(new byte[100]);
        await Assert.That(() => SnappyStream.GetMaxCompressedLength(-1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => SnappyStream.GetMaxCompressedLength(int.MaxValue)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => SnappyStream.Compress(buffer, new byte[5])).Throws<ArgumentException>();
        await Assert.That(() => SnappyStream.Compress(buffer, new byte[20])).Throws<ArgumentException>();
        await Assert.That(() => SnappyStream.Decompress(compressed, new byte[99])).Throws<ArgumentException>();
        await Assert.That(() => SnappyStream.Compress(buffer.AsSpan(0, 100), buffer.AsSpan(50))).Throws<InvalidOperationException>();
        await Assert.That(() => SnappyStream.Decompress(compressed, compressed)).Throws<InvalidOperationException>();
    }

    private static byte[] CompressStream(byte[] input, SnappyCompressionOptions options)
    {
        var output = new MemoryStream();
        using (var stream = new SnappyStream(output, options))
        {
            stream.Write(input);
        }

        return output.ToArray();
    }
}

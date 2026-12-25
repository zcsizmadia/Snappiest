using System.Buffers;
using System.IO.Compression;
using Snappiest.Internal;
using Snappiest.Tests.Fuzz;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>
/// The opt-in compression level: ordinary Snappy output, smaller on compressible data, the same whether it is
/// compressed on one thread or several.
/// </summary>
public class CompressionLevelTests
{
    private static readonly SnappyCompressionOptions Smaller = new() { Level = SnappyCompressionLevel.Smaller };

    private static readonly SnappyCompressionOptions SmallerParallel = new()
    {
        Level = SnappyCompressionLevel.Smaller,
        Parallel = new SnappyParallelOptions { MaxDegreeOfParallelism = 4, MinimumParallelLength = 0 },
    };

    public static IEnumerable<string> Files() => TestData.CorpusFiles();

    [Test]
    [MethodDataSource(nameof(Files))]
    public async Task Smaller_ReadableEverywhere(string file)
    {
        byte[] input = TestData.Load(file);
        byte[] compressed = Snappy.CompressToArray(input, Smaller);

        await Assert.That(TestData.Same(input, Snappy.DecompressToArray(compressed))).IsTrue();
        await Assert.That(TestData.Same(input, Snappier.Snappy.DecompressToArray(compressed))).IsTrue();
        await Assert.That(TestData.Same(compressed, Snappy.CompressToArray(input, SmallerParallel))).IsTrue();
        await Assert.That(compressed.Length).IsLessThanOrEqualTo(Snappy.GetMaxCompressedLength(input.Length));
    }

    [Test]
    public async Task Smaller_CompressesTheCorpusBetter()
    {
        long fastest = 0, smaller = 0;
        foreach (string file in TestData.CorpusFiles())
        {
            byte[] input = TestData.Load(file);
            fastest += Snappy.CompressToArray(input).Length;
            smaller += Snappy.CompressToArray(input, Smaller).Length;
        }

        // Measured 5.9% smaller
        await Assert.That(smaller).IsLessThan(fastest * 96 / 100);
    }

    [Test]
    public async Task Smaller_EveryShortLength_StaysInBounds()
    {
        byte[] text = TestData.Load("html");
        var random = new Random(41);
        string? failure = null;
        for (int length = 0; length <= 600 && failure is null; length++)
        {
            foreach (byte[] input in new[] { text.AsSpan(0, length).ToArray(), TestData.Generate(random, length, 1), TestData.Generate(random, length) })
            {
                failure ??= RoundTripGuarded(input);
            }
        }

        await Assert.That(failure).IsNull();
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(4)]
    [Arguments(8)]
    public async Task Smaller_LargeLengths_StaysInBounds(int alphabetBits)
    {
        var random = new Random(alphabetBits);
        string? failure = null;
        foreach (int length in new[] { 1000, 16383, 16384, 16385, 65535, 65536, 65537, 65550, 131072, 200_001 })
        {
            failure ??= RoundTripGuarded(TestData.Generate(random, length, alphabetBits));
            failure ??= RoundTripGuarded(new byte[length]);
        }

        await Assert.That(failure).IsNull();
    }

    /// <summary>Compresses between guard pages, with the maximum and the exact output size.</summary>
    private static unsafe string? RoundTripGuarded(byte[] input)
    {
        using GuardedBuffer source = GuardedBuffer.From(input);
        var sourceSpan = new ReadOnlySpan<byte>(source.Pointer, source.Length);
        using var output = new GuardedBuffer(Snappy.GetMaxCompressedLength(input.Length));
        int written = Snappy.Compress(sourceSpan, output.Span, Smaller);
        byte[] compressed = output.Span.Slice(0, written).ToArray();

        using var exact = new GuardedBuffer(written);
        if (!Snappy.TryCompress(sourceSpan, exact.Span, out int again, Smaller) || again != written || !exact.Span.SequenceEqual(compressed))
        {
            return $"exact output size, length {input.Length}";
        }

        if (Snappy.TryCompress(input, new byte[written - 1], out _, Smaller))
        {
            return $"one byte too few succeeded, length {input.Length}";
        }

        byte[]? reference = ReferenceDecoder.Decode(compressed, out string why);
        if (reference is null || !TestData.Same(input, reference))
        {
            return $"spec decoder, length {input.Length}: {why}";
        }

        return TestData.Same(input, Snappy.DecompressToArray(compressed)) ? null : $"round trip, length {input.Length}";
    }

    [Test]
    public async Task DefaultOptions_SameAsNoOptions()
    {
        byte[] input = TestData.Load("urls.10K");
        byte[] expected = Snappy.CompressToArray(input);
        var options = new SnappyCompressionOptions();

        await Assert.That(options.Level).IsEqualTo(SnappyCompressionLevel.Fastest);
        await Assert.That(options.Parallel).IsNull();
        await Assert.That(TestData.Same(expected, Snappy.CompressToArray(input, options))).IsTrue();
        await Assert.That(TestData.Same(expected, Snappy.CompressToArray(input, new SnappyCompressionOptions { Parallel = SmallerParallel.Parallel }))).IsTrue();

        var writer = new ArrayBufferWriter<byte>();
        Snappy.Compress(new ReadOnlySequence<byte>(input), writer, options);
        await Assert.That(TestData.Same(expected, writer.WrittenMemory)).IsTrue();
    }

    [Test]
    public async Task Smaller_Sequence_SameAsSpan()
    {
        byte[] input = TestData.Load("alice29.txt");
        var writer = new ArrayBufferWriter<byte>();
        Snappy.Compress(new ReadOnlySequence<byte>(input), writer, Smaller);
        await Assert.That(TestData.Same(Snappy.CompressToArray(input, Smaller), writer.WrittenMemory)).IsTrue();

        using IMemoryOwner<byte> owner = Snappy.CompressToMemory(input, Smaller);
        await Assert.That(TestData.Same(owner.Memory, writer.WrittenMemory)).IsTrue();
    }

    [Test]
    public async Task Stream_Smaller_RoundTrips()
    {
        byte[] input = [.. TestData.Load("urls.10K"), .. TestData.Load("alice29.txt")];
        byte[] single = CompressStream(input, Smaller);

        await Assert.That(TestData.Same(single, CompressStream(input, SmallerParallel))).IsTrue();
        await Assert.That(single.Length).IsLessThan(CompressStream(input, new SnappyCompressionOptions()).Length);

        using var reader = new Snappier.SnappyStream(new MemoryStream(single), CompressionMode.Decompress);
        var output = new MemoryStream();
        TestData.ReadToEnd(reader, output, 10_000);
        await Assert.That(TestData.Same(input, output.ToArray())).IsTrue();
    }

    [Test]
    public async Task Stream_LeaveOpen()
    {
        var kept = new MemoryStream();
        new SnappyStream(kept, Smaller, leaveOpen: true).Dispose();
        await Assert.That(kept.CanWrite).IsTrue();

        var closed = new MemoryStream();
        new SnappyStream(closed, Smaller).Dispose();
        await Assert.That(closed.CanWrite).IsFalse();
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

    [Test]
    public async Task InvalidArguments_Throw()
    {
        byte[] buffer = new byte[100];
        SnappyCompressionOptions none = null!;

        await Assert.That(() => new SnappyCompressionOptions { Level = 0 }).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new SnappyCompressionOptions { Level = (SnappyCompressionLevel)3 }).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => Snappy.CompressToArray(buffer, none)).Throws<ArgumentNullException>();
        await Assert.That(() => Snappy.Compress(buffer, new byte[200], none)).Throws<ArgumentNullException>();
        await Assert.That(() => Snappy.Compress(new ReadOnlySequence<byte>(buffer), new ArrayBufferWriter<byte>(), none)).Throws<ArgumentNullException>();
        await Assert.That(() => Snappy.Compress(new ReadOnlySequence<byte>(buffer), null!, Smaller)).Throws<ArgumentNullException>();
        await Assert.That(() => new SnappyStream(new MemoryStream(), none)).Throws<ArgumentNullException>();
        await Assert.That(() => new SnappyStream(null!, Smaller)).Throws<ArgumentNullException>();
        await Assert.That(() => new SnappyStream(new MemoryStream(buffer, writable: false), Smaller)).Throws<ArgumentException>();
        await Assert.That(() => Snappy.Compress(buffer, new byte[1], Smaller)).Throws<ArgumentException>();
        await Assert.That(Snappy.TryCompress(buffer, [], out _, Smaller)).IsFalse();
        await Assert.That(() => Snappy.TryCompress(buffer.AsSpan(0, 50), buffer.AsSpan(40), out _, Smaller)).Throws<InvalidOperationException>();
        await Assert.That(() => BlockCompressorLevel2.CompressFragment(new byte[100], new byte[100])).Throws<ArgumentException>();
        await Assert.That(() => BlockCompressorLevel2.CompressFragment(new byte[BlockCompressor.BlockSize + 1], new byte[200_000])).Throws<ArgumentException>();
        await Assert.That(BlockCompressorLevel2.CompressFragment([], new byte[32])).IsEqualTo(0);
    }
}

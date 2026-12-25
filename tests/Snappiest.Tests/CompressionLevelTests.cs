using System.Buffers;
using System.IO.Compression;
using Snappiest.Internal;
using Snappiest.Tests.Fuzz;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>
/// The opt-in compression levels: ordinary Snappy output, smaller on compressible data, the same whether it is
/// compressed on one thread or several.
/// </summary>
public class CompressionLevelTests
{
    private static readonly SnappyCompressionOptions Smaller = new() { Level = SnappyCompressionLevel.Smaller };

    private static readonly SnappyParallelOptions Threads = new() { MaxDegreeOfParallelism = 4, MinimumParallelLength = 0 };

    private static SnappyCompressionOptions Options(SnappyCompressionLevel level) => new() { Level = level };

    private static SnappyCompressionOptions ParallelOptions(SnappyCompressionLevel level) => new() { Level = level, Parallel = Threads };

    public static IEnumerable<string> Files() => TestData.CorpusFiles();

    [Test]
    [MatrixDataSource]
    public async Task ReadableEverywhere(
        [MatrixMethod<CompressionLevelTests>(nameof(Files))] string file,
        [Matrix(SnappyCompressionLevel.Smaller, SnappyCompressionLevel.Smallest)] SnappyCompressionLevel level)
    {
        byte[] input = TestData.Load(file);
        byte[] compressed = Snappy.CompressToArray(input, Options(level));

        await Assert.That(TestData.Same(input, Snappy.DecompressToArray(compressed))).IsTrue();
        await Assert.That(TestData.Same(input, Snappier.Snappy.DecompressToArray(compressed))).IsTrue();
        await Assert.That(TestData.Same(compressed, Snappy.CompressToArray(input, ParallelOptions(level)))).IsTrue();
        await Assert.That(compressed.Length).IsLessThanOrEqualTo(Snappy.GetMaxCompressedLength(input.Length));
    }

    [Test]
    public async Task CompressTheCorpusBetter()
    {
        long fastest = 0, smaller = 0, smallest = 0;
        foreach (string file in TestData.CorpusFiles())
        {
            byte[] input = TestData.Load(file);
            fastest += Snappy.CompressToArray(input).Length;
            smaller += Snappy.CompressToArray(input, Smaller).Length;
            smallest += Snappy.CompressToArray(input, Options(SnappyCompressionLevel.Smallest)).Length;
        }

        Console.WriteLine($"Fastest {fastest}, Smaller {smaller}, Smallest {smallest}");
        await Assert.That(smaller).IsLessThan(fastest * 96 / 100);
        await Assert.That(smallest).IsLessThan(smaller * 93 / 100);
    }

    [Test]
    [Arguments(SnappyCompressionLevel.Smaller)]
    [Arguments(SnappyCompressionLevel.Smallest)]
    public async Task EveryShortLength_StaysInBounds(SnappyCompressionLevel level)
    {
        byte[] text = TestData.Load("html");
        var random = new Random(41);
        string? failure = null;
        for (int length = 0; length <= 600 && failure is null; length++)
        {
            foreach (byte[] input in new[] { text.AsSpan(0, length).ToArray(), TestData.Generate(random, length, 1), TestData.Generate(random, length) })
            {
                failure ??= RoundTripGuarded(input, level);
            }
        }

        await Assert.That(failure).IsNull();
    }

    [Test]
    [MatrixDataSource]
    public async Task LargeLengths_StaysInBounds(
        [Matrix(1, 2, 4, 8)] int alphabetBits,
        [Matrix(SnappyCompressionLevel.Smaller, SnappyCompressionLevel.Smallest)] SnappyCompressionLevel level)
    {
        var random = new Random(alphabetBits);
        string? failure = null;
        foreach (int length in new[] { 1000, 16383, 16384, 16385, 65535, 65536, 65537, 65550, 131072, 200_001 })
        {
            failure ??= RoundTripGuarded(TestData.Generate(random, length, alphabetBits), level);
            failure ??= RoundTripGuarded(new byte[length], level);
        }

        await Assert.That(failure).IsNull();
    }

    /// <summary>Compresses between guard pages, with the maximum and the exact output size.</summary>
    private static unsafe string? RoundTripGuarded(byte[] input, SnappyCompressionLevel level)
    {
        SnappyCompressionOptions options = Options(level);
        using GuardedBuffer source = GuardedBuffer.From(input);
        var sourceSpan = new ReadOnlySpan<byte>(source.Pointer, source.Length);
        using var output = new GuardedBuffer(Snappy.GetMaxCompressedLength(input.Length));
        int written = Snappy.Compress(sourceSpan, output.Span, options);
        byte[] compressed = output.Span.Slice(0, written).ToArray();

        using var exact = new GuardedBuffer(written);
        if (!Snappy.TryCompress(sourceSpan, exact.Span, out int again, options) || again != written || !exact.Span.SequenceEqual(compressed))
        {
            return $"exact output size, length {input.Length}";
        }

        if (Snappy.TryCompress(input, new byte[written - 1], out _, options))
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
        await Assert.That(TestData.Same(expected, Snappy.CompressToArray(input, new SnappyCompressionOptions { Parallel = Threads }))).IsTrue();

        var writer = new ArrayBufferWriter<byte>();
        Snappy.Compress(new ReadOnlySequence<byte>(input), writer, options);
        await Assert.That(TestData.Same(expected, writer.WrittenMemory)).IsTrue();
    }

    [Test]
    [Arguments(SnappyCompressionLevel.Smaller)]
    [Arguments(SnappyCompressionLevel.Smallest)]
    public async Task Sequence_SameAsSpan(SnappyCompressionLevel level)
    {
        byte[] input = TestData.Load("alice29.txt");
        var writer = new ArrayBufferWriter<byte>();
        Snappy.Compress(new ReadOnlySequence<byte>(input), writer, Options(level));
        await Assert.That(TestData.Same(Snappy.CompressToArray(input, Options(level)), writer.WrittenMemory)).IsTrue();

        using IMemoryOwner<byte> owner = Snappy.CompressToMemory(input, Options(level));
        await Assert.That(TestData.Same(owner.Memory, writer.WrittenMemory)).IsTrue();
    }

    [Test]
    [Arguments(SnappyCompressionLevel.Smaller)]
    [Arguments(SnappyCompressionLevel.Smallest)]
    public async Task Stream_RoundTrips(SnappyCompressionLevel level)
    {
        byte[] input = [.. TestData.Load("urls.10K"), .. TestData.Load("alice29.txt")];
        byte[] single = CompressStream(input, Options(level));

        await Assert.That(TestData.Same(single, CompressStream(input, ParallelOptions(level)))).IsTrue();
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
        await Assert.That(() => new SnappyCompressionOptions { Level = (SnappyCompressionLevel)4 }).Throws<ArgumentOutOfRangeException>();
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
        await Assert.That(() => BlockCompressorOptimal.CompressFragment(new byte[100], new byte[100])).Throws<ArgumentException>();
        await Assert.That(() => BlockCompressorOptimal.CompressFragment(new byte[BlockCompressor.BlockSize + 1], new byte[200_000])).Throws<ArgumentException>();
        await Assert.That(BlockCompressorOptimal.CompressFragment([], new byte[32])).IsEqualTo(0);
    }
}

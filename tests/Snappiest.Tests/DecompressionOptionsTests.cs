using System.Buffers;
using Snappiest.Internal;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>
/// <see cref="SnappyDecompressionOptions"/> and the declared-length bound, compared with Snappier where it has the
/// same API.
/// </summary>
public class DecompressionOptionsTests
{
    [Test]
    public async Task Options_DefaultAndNull_HaveNoMaximum()
    {
        await Assert.That(default(SnappyDecompressionOptions).MaxUncompressedLength).IsNull();
        await Assert.That(new SnappyDecompressionOptions { MaxUncompressedLength = null }.MaxUncompressedLength).IsNull();
        await Assert.That(new SnappyDecompressionOptions { MaxUncompressedLength = 5 }.MaxUncompressedLength).IsEqualTo(5);
    }

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    [Arguments(int.MinValue)]
    public async Task Options_NotPositive_Throws(int value)
    {
        var ours = await Assert.That(() => new SnappyDecompressionOptions { MaxUncompressedLength = value })
            .Throws<ArgumentOutOfRangeException>();
        var theirs = await Assert.That(() => new Snappier.SnappyDecompressionOptions { MaxUncompressedLength = value })
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(ours!.ParamName).IsEqualTo(theirs!.ParamName);
    }

    [Test]
    [Arguments(null)]
    [Arguments(1)]
    [Arguments(99_999)]
    [Arguments(100_000)]
    [Arguments(100_001)]
    [Arguments(int.MaxValue)]
    public async Task Decompress_WithMaximum_SameAsSnappier(int? maximum)
    {
        byte[] input = TestData.GenerateText(new Random(3), 100_000);
        byte[] compressed = Snappy.CompressToArray(input);
        var ours = new SnappyDecompressionOptions { MaxUncompressedLength = maximum };
        var theirs = new Snappier.SnappyDecompressionOptions { MaxUncompressedLength = maximum };

        // One byte segments put the length header across segments
        foreach (int segment in new[] { 1, 1000, int.MaxValue })
        {
            ReadOnlySequence<byte> sequence = SequenceHelpers.CreateSequence(compressed, segment);
            (Func<byte[]> Ours, Func<byte[]> Theirs)[] calls =
            [
                (() => Snappy.DecompressToArray(compressed, ours),
                    () => Snappier.Snappy.DecompressToArray(compressed, theirs)),
                (() => Copy(Snappy.DecompressToMemory(compressed.AsSpan(), ours)),
                    () => Copy(Snappier.Snappy.DecompressToMemory(compressed.AsSpan(), theirs))),
                (() => Copy(Snappy.DecompressToMemory(sequence, ours)),
                    () => Copy(Snappier.Snappy.DecompressToMemory(sequence, theirs))),
                (() => Write(writer => Snappy.Decompress(sequence, writer, ours)),
                    () => Write(writer => Snappier.Snappy.Decompress(sequence, writer, theirs))),
            ];

            foreach (var (runOurs, runTheirs) in calls)
            {
                byte[]? expected = maximum < input.Length ? null : input;
                await Assert.That(Matches(runOurs, expected)).IsTrue();
                await Assert.That(Matches(runTheirs, expected)).IsTrue();
            }
        }
    }

    [Test]
    public async Task Decompress_OverMaximum_RequestsNoOutput()
    {
        byte[] compressed = Snappy.CompressToArray(new byte[1000]);
        var writer = new CountingWriter();

        await Assert.That(() => Snappy.Decompress(new ReadOnlySequence<byte>(compressed), writer,
            new SnappyDecompressionOptions { MaxUncompressedLength = 999 })).Throws<InvalidDataException>();
        await Assert.That(writer.Requests).IsEqualTo(0);
    }

    [Test]
    public async Task Decompress_WithOptions_InvalidInput_Throws()
    {
        var options = new SnappyDecompressionOptions { MaxUncompressedLength = 10 };

        await Assert.That(() => Snappy.Decompress(default, null!, options)).Throws<ArgumentNullException>();
        await Assert.That(() => Snappy.Decompress(default, new ArrayBufferWriter<byte>(), options)).Throws<InvalidDataException>();
        await Assert.That(() => Snappy.DecompressToMemory(default(ReadOnlySequence<byte>), options)).Throws<InvalidDataException>();
        await Assert.That(() => Snappy.DecompressToArray([], options)).Throws<InvalidDataException>();
        await Assert.That(() => Snappy.DecompressToArray([0x80], options)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task GetUncompressedLength_Bound_SameAsSnappier()
    {
        int different = 0;
        for (int tagBytes = 0; tagBytes <= 200; tagBytes++)
        {
            for (int declared = 0; declared <= (tagBytes * 22) + 2; declared++)
            {
                byte[] block = new byte[VarInt.GetByteCount((uint)declared) + tagBytes];
                VarInt.Write(block, (uint)declared);
                if (Length(() => Snappy.GetUncompressedLength(block)) != Length(() => Snappier.Snappy.GetUncompressedLength(block)))
                {
                    different++;
                }

                // Exceptions are slow: away from the bound, a few lengths are enough
                if (declared < (tagBytes * 21) - 2)
                {
                    declared += tagBytes;
                }
            }
        }

        await Assert.That(different).IsEqualTo(0);
    }

    // Documented in the README's table of behaviour differences
    [Test]
    public async Task Decompress_IncompleteTagAfterAllData_ThrowsUnlikeSnappier()
    {
        // 4 byte literal, then the first byte of a 3 byte copy
        byte[] block = [4, (4 - 1) << 2, 1, 2, 3, 4, 2];

        await Assert.That(() => Snappy.DecompressToArray(block)).Throws<InvalidDataException>();
        await Assert.That(Snappier.Snappy.DecompressToArray(block).Length).IsEqualTo(4);
    }

    private static int? Length(Func<int> read)
    {
        try
        {
            return read();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    // A null expectation means InvalidDataException
    private static bool Matches(Func<byte[]> run, byte[]? expected)
    {
        try
        {
            byte[] actual = run();
            return expected is not null && TestData.Same(expected, actual);
        }
        catch (InvalidDataException)
        {
            return expected is null;
        }
    }

    private static byte[] Copy(IMemoryOwner<byte> owner)
    {
        using (owner)
        {
            return owner.Memory.ToArray();
        }
    }

    private static byte[] Write(Action<IBufferWriter<byte>> decompress)
    {
        var writer = new ArrayBufferWriter<byte>();
        decompress(writer);
        return writer.WrittenSpan.ToArray();
    }

    private sealed class CountingWriter : IBufferWriter<byte>
    {
        public int Requests { get; private set; }

        public void Advance(int count)
        {
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Requests++;
            return new byte[Math.Max(sizeHint, 1)];
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }
}

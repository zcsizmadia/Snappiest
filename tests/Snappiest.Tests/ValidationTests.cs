using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary><see cref="Snappy.IsValid"/> and <see cref="Snappy.TryGetUncompressedLength"/> agree with decompression.</summary>
public class ValidationTests
{
    [Test]
    [MethodDataSource(typeof(TestData), nameof(TestData.CorpusFiles))]
    public async Task ValidBlock(string filename)
    {
        byte[] input = TestData.Load(filename);
        byte[] compressed = Snappy.CompressToArray(input);

        await Assert.That(Snappy.IsValid(compressed)).IsTrue();
        await Assert.That(Snappy.TryGetUncompressedLength(compressed, out int length)).IsTrue();
        await Assert.That(length).IsEqualTo(input.Length);
    }

    [Test]
    [MethodDataSource(typeof(TestData), nameof(TestData.BadDataFiles))]
    public async Task BadData_IsInvalid(string filename) =>
        await Assert.That(Snappy.IsValid(TestData.Load(filename))).IsFalse();

    [Test]
    public async Task EmptyBlockAndPaddedHeader()
    {
        await Assert.That(Snappy.IsValid([0])).IsTrue();
        await Assert.That(Snappy.IsValid([0, 0])).IsFalse();

        // Length 1 encoded in two bytes, then a one byte literal
        byte[] padded = [0x81, 0x00, 0x00, 42];
        await Assert.That(Snappy.IsValid(padded)).IsTrue();
        await Assert.That(Snappy.DecompressToArray(padded)).IsEquivalentTo(new byte[] { 42 });
    }

    [Test]
    public async Task EveryTruncation_AgreesWithDecompress()
    {
        byte[] compressed = Snappy.CompressToArray(TestData.GenerateText(new Random(4), 3000));
        int different = 0;
        for (int length = 0; length <= compressed.Length; length++)
        {
            byte[] block = compressed[..length];
            bool decodes = Succeeds(() => Snappy.DecompressToArray(block));
            bool hasLength = Succeeds(() => Snappy.GetUncompressedLength(block));
            if (Snappy.IsValid(block) != decodes || Snappy.TryGetUncompressedLength(block, out _) != hasLength)
            {
                different++;
            }
        }

        await Assert.That(different).IsEqualTo(0);
    }

    [Test]
    public async Task InvalidLength_ReturnsFalseAndZero()
    {
        byte[][] blocks = [[], [0x80], [0xFF, 0xFF, 0xFF, 0xFF, 0x0F], [0xFF, 0xFF, 0xFF, 0xFF, 0x10], [0xFF, 0xFF, 0xFF, 0xFF, 0x07]];
        foreach (byte[] block in blocks)
        {
            await Assert.That(Snappy.TryGetUncompressedLength(block, out int length)).IsFalse();
            await Assert.That(length).IsEqualTo(0);
            await Assert.That(Snappy.IsValid(block)).IsFalse();
        }
    }

    [Test]
    public async Task AllocatesNothing()
    {
        byte[] compressed = Snappy.CompressToArray(TestData.Load("alice29.txt"));
        Snappy.IsValid(compressed);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool valid = Snappy.IsValid(compressed) && !Snappy.IsValid(compressed.AsSpan(0, compressed.Length - 1));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(valid).IsTrue();
        await Assert.That(allocated).IsEqualTo(0);
    }

    private static bool Succeeds(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}

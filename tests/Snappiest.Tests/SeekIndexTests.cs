using System.Buffers.Binary;
using System.IO.Compression;
using Snappiest.Internal;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary><see cref="SeekIndex"/>, with streams and indexes written by s2 (tests/Snappiest.Interop/s2index).</summary>
public class SeekIndexTests
{
    private const int Length = 40 << 16;

    private static byte[] Appended => Fixture("s2-index.bin");

    private static byte[] Flushed => Fixture("s2-flushed.bin");

    private static byte[] FlushedIndex => Fixture("s2-flushed.index");

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "framing", name));

    /// <summary>The same data as <c>content</c> in s2index/main.go.</summary>
    private static byte[] Content()
    {
        byte[] html = TestData.Load("html");
        byte[] data = new byte[Length];
        for (int i = 0; i < Length >> 16; i++)
        {
            html.AsSpan(0, i * 331 % 2048).CopyTo(data.AsSpan(i << 16));
        }

        return data;
    }

    private static byte[] VarInt(long value)
    {
        var bytes = new List<byte>();
        ulong rest = (ulong)(value << 1) ^ (ulong)(value >> 63);
        for (; rest >= 0x80; rest >>= 7)
        {
            bytes.Add((byte)(rest | 0x80));
        }

        bytes.Add((byte)rest);
        return [.. bytes];
    }

    private static byte[] Frame(byte[] body)
    {
        int length = body.Length + 20;
        byte[] chunk = [0x99, 0, 0, 0, .. "s2idx\0"u8, .. body, 0, 0, 0, 0, .. "\0xdi2s"u8];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, 0x99u | ((uint)(length - 4) << 8));
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(length - 10), (uint)length);
        return chunk;
    }

    /// <summary>An index with the given values, encoded without checking them.</summary>
    private static byte[] Index(long uncompressed, long compressed, long block, long count, byte flag, params long[] offsets) =>
        Frame([.. VarInt(uncompressed), .. VarInt(compressed), .. VarInt(block), .. VarInt(count), flag, .. offsets.SelectMany(VarInt)]);

    private static async Task ThrowsInvalid(Action action) => await Assert.That(action).ThrowsExactly<InvalidDataException>();

    [Test]
    public async Task Appended_ReadAndVerified()
    {
        byte[] data = Appended;
        SeekIndex index = SeekIndex.ReadFromEnd(new MemoryStream(data))!;

        await Assert.That(index.UncompressedLength).IsEqualTo(Length);
        await Assert.That(index.Entries.Length).IsEqualTo(3);
        await Assert.That(index.Entries[0]).IsEqualTo(new SeekIndex.Entry(10, 0));
        index.Verify(new MemoryStream(data));
    }

    [Test]
    public async Task Separate_ReadAndVerified()
    {
        SeekIndex index = SeekIndex.Parse(FlushedIndex);

        await Assert.That(index.UncompressedLength).IsEqualTo(Length);
        await Assert.That(index.CompressedLength).IsEqualTo(Flushed.Length);
        await Assert.That(index.Entries[1].UncompressedOffset).IsEqualTo(21 * 50001);
        index.Verify(new MemoryStream(Flushed));
        index.Verify(new MemoryStream([.. Flushed, .. FlushedIndex]));
    }

    [Test]
    public async Task IndexedStream_ReadByOrdinaryReader()
    {
        using var stream = new SnappyStream(new MemoryStream(Appended), CompressionMode.Decompress);
        var output = new MemoryStream();
        stream.CopyTo(output);
        await Assert.That(TestData.Same(Content(), output.ToArray())).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Find_DecompressesFromEntry(bool appended)
    {
        byte[] data = appended ? Appended : Flushed;
        byte[] content = Content();
        SeekIndex index = appended ? SeekIndex.ReadFromEnd(new MemoryStream(data))! : SeekIndex.Parse(FlushedIndex);

        List<long> offsets = [0, 1, 70_000, Length / 2, Length - 1, Length];
        foreach (SeekIndex.Entry entry in index.Entries.ToArray())
        {
            offsets.AddRange([Math.Max(entry.UncompressedOffset - 1, 0), entry.UncompressedOffset, entry.UncompressedOffset + 1]);
        }

        foreach (long offset in offsets)
        {
            SeekIndex.Entry entry = index.Find(offset);
            await Assert.That(entry.UncompressedOffset).IsLessThanOrEqualTo(offset);

            using var stream = new SnappyStream(new MemoryStream(data) { Position = entry.CompressedOffset }, CompressionMode.Decompress);
            var output = new MemoryStream();
            stream.CopyTo(output);
            int skip = (int)(offset - entry.UncompressedOffset);
            await Assert.That(TestData.Same(content.AsMemory((int)offset), output.ToArray().AsMemory(skip))).IsTrue();
        }
    }

    [Test]
    public async Task Find_BeforeFirstEntry_StartOfStream()
    {
        SeekIndex index = SeekIndex.Parse(Index(100, 100, 10, 1, 1, 50, 60));
        await Assert.That(index.Find(49)).IsEqualTo(default(SeekIndex.Entry));
        await Assert.That(index.Find(50)).IsEqualTo(new SeekIndex.Entry(60, 50));
        await Assert.That(() => index.Find(-1)).ThrowsExactly<ArgumentOutOfRangeException>();
        await Assert.That(() => index.Find(101)).ThrowsExactly<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task ReadFromEnd_NoIndex_Null()
    {
        await Assert.That(SeekIndex.ReadFromEnd(new MemoryStream(Flushed))).IsNull();
        await Assert.That(SeekIndex.ReadFromEnd(new MemoryStream())).IsNull();
    }

    [Test]
    public async Task ReadFromEnd_Concatenated_Throws()
    {
        await ThrowsInvalid(() => SeekIndex.ReadFromEnd(new MemoryStream([.. Appended, .. Appended])));
        await ThrowsInvalid(() => SeekIndex.ReadFromEnd(new MemoryStream([.. Flushed, .. Appended])));
    }

    [Test]
    public async Task ReadFromEnd_BadLength_Throws()
    {
        foreach (uint length in new uint[] { 0, 9, 1000, 5_000_000, uint.MaxValue })
        {
            byte[] data = FlushedIndex;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(data.Length - 10), length);
            await ThrowsInvalid(() => SeekIndex.ReadFromEnd(new MemoryStream(data)));
        }
    }

    [Test]
    public async Task Parse_InvalidValues_Throws()
    {
        byte[][] invalid =
        [
            Index(-1, 100, 10, 0, 0),                                   // unknown or negative lengths
            Index(100, -2, 10, 0, 0),
            Index(100, 100, -1, 0, 0),
            Index(100, 100, 10, -1, 0),                                 // number of entries
            Index(100, 100, 10, SeekIndex.MaxEntries + 1, 0),
            Index(100, 100, 10, 1000, 0, 1),
            Index(100, 100, 10, 1, 2, 0, 0),                            // flag
            Index(100, 100, 10, 1, 1, -1, 0),                           // offsets out of range
            Index(100, 100, 10, 1, 1, 101, 0),
            Index(100, 100, 10, 1, 0, -1),
            Index(100, 100, 10, 1, 0, 101),
            Index(100, 100, 10, 2, 1, 0, -10, 0, 0),                    // not increasing
            Index(100, 100, 10, 2, 0, 0, -5),
            Index(long.MaxValue, -1, long.MaxValue, 2, 1, 1, 0, 0, 0),  // overflow
            Index(long.MaxValue, -1, 10, 2, 0, long.MaxValue, 1),
            Index(100, 100, 10, 0, 0, 0),                               // extra data
            Frame([]),
            Frame([.. VarInt(100), .. VarInt(100), .. VarInt(10), .. VarInt(0)]),
            Frame([.. Enumerable.Repeat((byte)0xFF, 10)]),
        ];

        foreach (byte[] chunk in invalid)
        {
            await ThrowsInvalid(() => SeekIndex.Parse(chunk));
        }

        // The same encoder makes a valid one
        await Assert.That(SeekIndex.Parse(Index(100, -1, 10, 2, 0, 0, 0)).Entries[1]).IsEqualTo(new SeekIndex.Entry(5, 10));
    }

    [Test]
    public async Task Parse_TruncatedOrDamaged_ThrowsOnlyInvalidData()
    {
        byte[] chunk = FlushedIndex;
        for (int length = 0; length < chunk.Length; length++)
        {
            byte[] truncated = chunk[..length];
            await ThrowsInvalid(() => SeekIndex.Parse(truncated));
        }

        int accepted = 0;
        for (int i = 0; i < chunk.Length; i++)
        {
            for (int value = 0; value < 256; value++)
            {
                byte[] damaged = [.. chunk];
                damaged[i] = (byte)value;
                try
                {
                    SeekIndex index = SeekIndex.Parse(damaged);
                    if (value != chunk[i])
                    {
                        accepted++;

                        // Whatever parses but is different must not match the stream. The block length alone may differ.
                        if (!index.Entries.SequenceEqual(SeekIndex.Parse(chunk).Entries))
                        {
                            await ThrowsInvalid(() => index.Verify(new MemoryStream(Flushed)));
                        }
                    }
                }
                catch (InvalidDataException)
                {
                }
            }
        }

        await Assert.That(accepted).IsGreaterThan(0);
    }

    [Test]
    public async Task Verify_OtherStream_Throws()
    {
        SeekIndex index = SeekIndex.Parse(FlushedIndex);
        byte[] stream = Flushed;

        await ThrowsInvalid(() => index.Verify(new MemoryStream(Appended)));
        await ThrowsInvalid(() => index.Verify(new MemoryStream()));
        await ThrowsInvalid(() => index.Verify(new MemoryStream([.. stream, .. stream])));
        await ThrowsInvalid(() => index.Verify(new MemoryStream([.. stream, .. FlushedIndex, .. stream])));
        await ThrowsInvalid(() => index.Verify(new MemoryStream(stream[..^1])));
        await ThrowsInvalid(() => index.Verify(new MemoryStream(stream[..12])));
        await ThrowsInvalid(() => index.Verify(new MemoryStream(stream[10..])));
    }

    [Test]
    public async Task Verify_InvalidChunks_Throws()
    {
        SeekIndex index = SeekIndex.Parse(Index(0, -1, 0, 0, 0));
        byte[] header = [0xff, 6, 0, 0, .. "sNaPpY"u8];
        index.Verify(new MemoryStream(header));
        index.Verify(new MemoryStream([.. header, 0xfe, 2, 0, 0, 0, 0]));

        byte[][] invalid =
        [
            [0xff, 6, 0, 0, .. "S2sTwO"u8],                // s2's own format
            [0xff, 5, 0, 0, .. "sNaPp"u8],
            [.. header, 0x02, 0, 0, 0],                    // reserved, not skippable
            [.. header, 0x00, 3, 0, 0, 0, 0, 0],           // no room for the checksum
            [.. header, 0x00, 4, 0, 0, 0, 0, 0, 0],        // no length
            [.. header, 0x00, 7, 0, 0, 0, 0, 0, 0, 0x81, 0x80, 0x04], // 65537 bytes
            [.. header, 0xfe, 2, 0, 0, 0],
        ];
        foreach (byte[] stream in invalid)
        {
            await ThrowsInvalid(() => index.Verify(new MemoryStream(stream)));
        }
    }
}

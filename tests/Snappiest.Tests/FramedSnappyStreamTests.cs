using System.Buffers.Binary;
using System.IO.Compression;
using Snappiest.Framing;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary>snappy-java and Hadoop framing; testdata/framing holds files written by both.</summary>
public class FramedSnappyStreamTests
{
    private static readonly byte[] s_header = [0x82, .. "SNAPPY\0"u8, 0, 0, 0, 1, 0, 0, 0, 1];

    private static byte[] Html => TestData.Load("html");

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "framing", name));

    private static byte[] BigEndian(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Chunk(byte[] data)
    {
        byte[] compressed = Snappy.CompressToArray(data);
        return [.. BigEndian(compressed.Length), .. compressed];
    }

    private static byte[] Compress(byte[] data, SnappyFraming framing, int writeSize = int.MaxValue)
    {
        var output = new MemoryStream();
        using (var stream = new FramedSnappyStream(output, CompressionMode.Compress, framing, leaveOpen: true))
        {
            for (int i = 0; i < data.Length;)
            {
                int count = Math.Min(writeSize, data.Length - i);
                stream.Write(data, i, count);
                i += count;
            }
        }

        return output.ToArray();
    }

    private static byte[] Decompress(byte[] data, SnappyFraming framing, int readSize = 81920, int inputSize = int.MaxValue,
        int maxBlockLength = FramedSnappyStream.DefaultMaxBlockLength)
    {
        using var stream = new FramedSnappyStream(new TricklingStream(data, inputSize), CompressionMode.Decompress, framing,
            maxBlockLength: maxBlockLength);
        var output = new MemoryStream();
        byte[] buffer = new byte[readSize];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static async Task<byte[]> DecompressAsync(byte[] data, SnappyFraming framing, int inputSize = int.MaxValue)
    {
        var output = new MemoryStream();
        await using var stream = new FramedSnappyStream(new TricklingStream(data, inputSize), CompressionMode.Decompress, framing);
        await stream.CopyToAsync(output);
        return output.ToArray();
    }

    [Test]
    [Arguments("java-html.bin", SnappyFraming.SnappyJava)]
    [Arguments("java-concatenated.bin", SnappyFraming.SnappyJava)]
    [Arguments("java-empty.bin", SnappyFraming.SnappyJava)]
    [Arguments("hadoop-html.bin", SnappyFraming.Hadoop)]
    [Arguments("hadoop-multi-chunk.bin", SnappyFraming.Hadoop)]
    [Arguments("hadoop-empty.bin", SnappyFraming.Hadoop)]
    public async Task ReadsFilesWrittenByJava(string file, SnappyFraming framing)
    {
        byte[] html = Html;
        byte[] expected = file switch
        {
            "java-html.bin" or "hadoop-html.bin" => html,
            "java-concatenated.bin" => [.. html, .. html.AsSpan(0, 5000)],
            "hadoop-multi-chunk.bin" => [.. Enumerable.Range(0, 300_000).Select(i => html[i % html.Length])],
            _ => [],
        };

        foreach (int size in (int[])[7, 4096, 1 << 20])
        {
            await Assert.That(Decompress(Fixture(file), framing, readSize: size).AsSpan().SequenceEqual(expected)).IsTrue();
            await Assert.That(Decompress(Fixture(file), framing, inputSize: size).AsSpan().SequenceEqual(expected)).IsTrue();
        }

        await Assert.That((await DecompressAsync(Fixture(file), framing, inputSize: 1000)).AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task EmptyStream_IsWrittenLikeJava()
    {
        await Assert.That(Compress([], SnappyFraming.SnappyJava)).IsEquivalentTo(Fixture("java-empty.bin"));
        await Assert.That(Compress([], SnappyFraming.Hadoop)).IsEquivalentTo(Fixture("hadoop-empty.bin"));
        await Assert.That(Decompress([], SnappyFraming.SnappyJava)).IsEmpty();
        await Assert.That(Decompress([], SnappyFraming.Hadoop)).IsEmpty();
    }

    [Test]
    [MatrixDataSource]
    public async Task RoundTrip(
        [Matrix(SnappyFraming.SnappyJava, SnappyFraming.Hadoop)] SnappyFraming framing,
        [Matrix(1, 65535, 65536, 65537, 200_000)] int length,
        [Matrix(1000, 65536, 1 << 20)] int writeSize)
    {
        byte[] html = Html;
        byte[] data = [.. Enumerable.Range(0, length).Select(i => html[i % html.Length])];
        byte[] compressed = Compress(data, framing, writeSize);

        var asyncOutput = new MemoryStream();
        await using (var stream = new FramedSnappyStream(asyncOutput, CompressionMode.Compress, framing, leaveOpen: true))
        {
            for (int i = 0; i < length; i += writeSize)
            {
                await stream.WriteAsync(data, i, Math.Min(writeSize, length - i));
            }
        }

        await Assert.That(asyncOutput.ToArray().AsSpan().SequenceEqual(compressed)).IsTrue();
        await Assert.That(Decompress(compressed, framing).AsSpan().SequenceEqual(data)).IsTrue();
        await Assert.That((await DecompressAsync(compressed, framing, inputSize: 777)).AsSpan().SequenceEqual(data)).IsTrue();
    }

    [Test]
    [Arguments(SnappyFraming.SnappyJava)]
    [Arguments(SnappyFraming.Hadoop)]
    public async Task Flush_MakesDataReadable_AndBytesWork(SnappyFraming framing)
    {
        var output = new MemoryStream();
        await using var stream = new FramedSnappyStream(output, CompressionMode.Compress, framing, leaveOpen: true);
        stream.WriteByte(1);
        await Assert.That(output.Length).IsEqualTo(0);
        stream.Flush();
        await Assert.That(Decompress(output.ToArray(), framing)).IsEquivalentTo(new byte[] { 1 });
        stream.WriteByte(2);
        await stream.FlushAsync();
        long length = output.Length;
        await stream.FlushAsync();
        stream.Flush();
        await Assert.That(output.Length).IsEqualTo(length);

        await using var reader = new FramedSnappyStream(new MemoryStream(output.ToArray()), CompressionMode.Decompress, framing);
        reader.Flush();
        await reader.FlushAsync();
        await Assert.That(reader.Read([], 0, 0)).IsEqualTo(0);
        await Assert.That(await reader.ReadAsync(Memory<byte>.Empty)).IsEqualTo(0);
        await Assert.That(reader.ReadByte()).IsEqualTo(1);
        await Assert.That(reader.ReadByte()).IsEqualTo(2);
        await Assert.That(reader.ReadByte()).IsEqualTo(-1);
    }

    [Test]
    [Arguments(SnappyFraming.SnappyJava)]
    [Arguments(SnappyFraming.Hadoop)]
    public async Task Truncated_ThrowsOrEndsAtABlock(SnappyFraming framing)
    {
        byte[] compressed = Compress(Html, framing);
        int firstBlock = Decompress(compressed, framing, readSize: 65536).Length - 65536;
        int ends = 0;
        for (int length = 1; length < compressed.Length; length = length < 64 ? length + 1 : length + 97)
        {
            try
            {
                Decompress(compressed[..length], framing);
                ends++;
            }
            catch (InvalidDataException)
            {
            }
        }

        // Only a cut between blocks can look complete, for snappy-java also right after the header
        await Assert.That(firstBlock).IsGreaterThan(0);
        await Assert.That(ends).IsLessThanOrEqualTo(framing == SnappyFraming.SnappyJava ? 2 : 1);
    }

    [Test]
    public async Task Malformed_Throws()
    {
        byte[] data = Html[..1000];
        byte[] chunk = Chunk(data);
        (SnappyFraming Framing, byte[] Data)[] cases =
        [
            (SnappyFraming.SnappyJava, chunk),                                                     // no header
            (SnappyFraming.SnappyJava, [.. s_header, 0, 0, 0, 0]),                                 // empty block
            (SnappyFraming.SnappyJava, [.. s_header, 0xFF, 0, 0, 0]),                              // negative length
            (SnappyFraming.SnappyJava, [.. s_header, .. chunk, .. s_header.AsSpan(0, 4), .. new byte[12]]), // bad second header
            (SnappyFraming.SnappyJava, [.. s_header, 0, 0, 0, 5, 0xFF, 0xFF, 0xFF, 0xFF, 0x07]),   // claims 2 GB
            (SnappyFraming.Hadoop, [0xFF, 0xFF, 0xFF, 0xFF]),                                      // negative block length
            (SnappyFraming.Hadoop, [.. BigEndian(999), .. chunk]),                                 // more data than declared
            (SnappyFraming.Hadoop, [.. BigEndian(1001), .. chunk]),                                // less data than declared
            (SnappyFraming.Hadoop, [.. BigEndian(1000), 0x7F, 0xFF, 0xFF, 0xFF]),                  // chunk above the maximum
        ];

        for (int i = 0; i < cases.Length; i++)
        {
            await Assert.That(() => Decompress(cases[i].Data, cases[i].Framing)).Throws<InvalidDataException>().Because($"case {i}");
        }

        await Assert.That(Decompress([.. s_header, .. chunk, .. s_header, .. chunk], SnappyFraming.SnappyJava).Length).IsEqualTo(2000);
        await Assert.That(Decompress([0, 0, 0, 0, .. BigEndian(1000), .. chunk], SnappyFraming.Hadoop)).IsEquivalentTo(data);
    }

    [Test]
    public async Task BlocksWithoutData_AreSkipped()
    {
        byte[] empty = [0, 0, 0, 1, 0];
        await Assert.That(Decompress([.. s_header, .. empty, .. Chunk([5])], SnappyFraming.SnappyJava)).IsEquivalentTo(new byte[] { 5 });
    }

    [Test]
    public async Task MaxBlockLength_IsEnforced()
    {
        byte[] data = new byte[50_000];
        byte[] compressed = Compress(data, SnappyFraming.SnappyJava);
        await Assert.That(Decompress(compressed, SnappyFraming.SnappyJava, maxBlockLength: 50_000).Length).IsEqualTo(50_000);
        await Assert.That(() => Decompress(compressed, SnappyFraming.SnappyJava, maxBlockLength: 49_999)).Throws<InvalidDataException>();
        await Assert.That(() => Decompress(compressed, SnappyFraming.SnappyJava, maxBlockLength: 100)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task DeclaredLength_DoesNotAllocate()
    {
        // 512 MB declared, nothing behind it
        byte[] data = [.. s_header, 0x20, 0, 0, 0, 1, 2, 3];
        long before = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            Decompress(data, SnappyFraming.SnappyJava);
        }
        catch (InvalidDataException)
        {
        }

        await Assert.That(GC.GetAllocatedBytesForCurrentThread() - before).IsLessThan(1_000_000);
    }

    [Test]
    public async Task LargeBlock_GrowsTheInputBuffer()
    {
        byte[] data = new byte[1_000_000];
        new Random(1).NextBytes(data);
        await Assert.That(Decompress([.. s_header, .. Chunk(data)], SnappyFraming.SnappyJava).AsSpan().SequenceEqual(data)).IsTrue();
    }

    [Test]
    public async Task InvalidArguments_Throw()
    {
        var closed = new MemoryStream();
        closed.Dispose();
        await Assert.That(() => new FramedSnappyStream(null!, CompressionMode.Compress, SnappyFraming.Hadoop)).Throws<ArgumentNullException>();
        await Assert.That(() => new FramedSnappyStream(closed, CompressionMode.Compress, SnappyFraming.Hadoop)).ThrowsExactly<ArgumentException>();
        await Assert.That(() => new FramedSnappyStream(closed, CompressionMode.Decompress, SnappyFraming.Hadoop)).ThrowsExactly<ArgumentException>();
        await Assert.That(() => new FramedSnappyStream(new MemoryStream(), (CompressionMode)5, SnappyFraming.Hadoop)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new FramedSnappyStream(new MemoryStream(), CompressionMode.Compress, (SnappyFraming)5)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new FramedSnappyStream(new MemoryStream(), CompressionMode.Decompress, SnappyFraming.Hadoop, maxBlockLength: 0))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task UnsupportedAndDisposed_Throw()
    {
        var inner = new MemoryStream();
        var writer = new FramedSnappyStream(inner, CompressionMode.Compress, SnappyFraming.Hadoop);
        await Assert.That(writer.CanRead || writer.CanSeek || !writer.CanWrite).IsFalse();
        await Assert.That(() => writer.ReadByte()).Throws<NotSupportedException>();
        await Assert.That(() => writer.Length).Throws<NotSupportedException>();
        await Assert.That(() => writer.Position).Throws<NotSupportedException>();
        await Assert.That(() => writer.Position = 1).Throws<NotSupportedException>();
        await Assert.That(() => writer.SetLength(1)).Throws<NotSupportedException>();
        await Assert.That(() => writer.Seek(0, SeekOrigin.Begin)).Throws<NotSupportedException>();
        writer.Dispose();
        writer.Dispose();
        await writer.DisposeAsync();
        await Assert.That(inner.CanWrite || writer.CanWrite).IsFalse();
        await Assert.That(() => writer.WriteByte(1)).Throws<ObjectDisposedException>();
        await Assert.That(() => writer.Flush()).Throws<ObjectDisposedException>();

        var reader = new FramedSnappyStream(new MemoryStream(), CompressionMode.Decompress, SnappyFraming.Hadoop);
        await Assert.That(() => reader.WriteByte(1)).Throws<NotSupportedException>();
        await reader.DisposeAsync();
        await Assert.That(() => reader.ReadByte()).Throws<ObjectDisposedException>();
    }

    [Test]
    [Arguments(SnappyFraming.SnappyJava)]
    [Arguments(SnappyFraming.Hadoop)]
    public async Task CorruptData_OnlyThrowsInvalidData(SnappyFraming framing)
    {
        byte[] compressed = Compress(Html[..20_000], framing);
        var random = new Random(3);
        int rejected = 0;
        for (int i = 0; i < 3000; i++)
        {
            byte[] corrupt = [.. compressed];
            for (int j = random.Next(1, 4); j > 0; j--)
            {
                corrupt[random.Next(random.Next(2) == 0 ? 40 : corrupt.Length)] = (byte)random.Next(256);
            }

            try
            {
                Decompress(corrupt, framing, readSize: random.Next(1, 30_000));
            }
            catch (InvalidDataException)
            {
                rejected++;
            }
        }

        await Assert.That(rejected).IsGreaterThan(0);
    }

    /// <summary>Returns at most a given number of bytes per read.</summary>
    private sealed class TricklingStream(byte[] data, int size) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, size)]);

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, size));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, size)], cancellationToken);
    }
}

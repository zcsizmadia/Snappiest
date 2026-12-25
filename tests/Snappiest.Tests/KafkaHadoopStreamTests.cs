using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Snappiest.Tests.Infrastructure;

namespace Snappiest.Tests;

/// <summary><see cref="KafkaSnappyStream"/> and <see cref="HadoopSnappyStream"/>; testdata/framing holds files written by both.</summary>
public class KafkaHadoopStreamTests
{
    public enum Format { Kafka, Hadoop }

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

    private static Stream Create(Stream stream, CompressionMode mode, Format format, bool leaveOpen = false,
        int maxBlockLength = KafkaSnappyStream.DefaultMaxBlockLength) => format == Format.Kafka
            ? new KafkaSnappyStream(stream, mode, leaveOpen, maxBlockLength)
            : new HadoopSnappyStream(stream, mode, leaveOpen, maxBlockLength);

    private static byte[] Compress(byte[] data, Format format, int writeSize = int.MaxValue)
    {
        var output = new MemoryStream();
        using (var stream = Create(output, CompressionMode.Compress, format, leaveOpen: true))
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

    private static byte[] Decompress(byte[] data, Format format, int readSize = 81920, int inputSize = int.MaxValue,
        int maxBlockLength = KafkaSnappyStream.DefaultMaxBlockLength)
    {
        using var stream = Create(new TricklingStream(data, inputSize), CompressionMode.Decompress, format,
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

    private static async Task<byte[]> DecompressAsync(byte[] data, Format format, int inputSize = int.MaxValue)
    {
        var output = new MemoryStream();
        await using var stream = Create(new TricklingStream(data, inputSize), CompressionMode.Decompress, format);
        await stream.CopyToAsync(output);
        return output.ToArray();
    }

    [Test]
    [Arguments("java-html.bin", Format.Kafka)]
    [Arguments("java-concatenated.bin", Format.Kafka)]
    [Arguments("java-empty.bin", Format.Kafka)]
    [Arguments("hadoop-html.bin", Format.Hadoop)]
    [Arguments("hadoop-multi-chunk.bin", Format.Hadoop)]
    [Arguments("hadoop-empty.bin", Format.Hadoop)]
    public async Task ReadsFilesWrittenByJava(string file, Format format)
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
            await Assert.That(Decompress(Fixture(file), format, readSize: size).AsSpan().SequenceEqual(expected)).IsTrue();
            await Assert.That(Decompress(Fixture(file), format, inputSize: size).AsSpan().SequenceEqual(expected)).IsTrue();
        }

        await Assert.That((await DecompressAsync(Fixture(file), format, inputSize: 1000)).AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task EmptyStream_IsWrittenLikeJava()
    {
        await Assert.That(Compress([], Format.Kafka)).IsEquivalentTo(Fixture("java-empty.bin"));
        await Assert.That(Compress([], Format.Hadoop)).IsEquivalentTo(Fixture("hadoop-empty.bin"));
        await Assert.That(Decompress([], Format.Kafka)).IsEmpty();
        await Assert.That(Decompress([], Format.Hadoop)).IsEmpty();
    }

    [Test]
    [MatrixDataSource]
    public async Task RoundTrip(
        [Matrix(Format.Kafka, Format.Hadoop)] Format format,
        [Matrix(1, 65535, 65536, 65537, 200_000)] int length,
        [Matrix(1000, 65536, 1 << 20)] int writeSize)
    {
        byte[] html = Html;
        byte[] data = [.. Enumerable.Range(0, length).Select(i => html[i % html.Length])];
        byte[] compressed = Compress(data, format, writeSize);

        var asyncOutput = new MemoryStream();
        await using (var stream = Create(asyncOutput, CompressionMode.Compress, format, leaveOpen: true))
        {
            for (int i = 0; i < length; i += writeSize)
            {
                await stream.WriteAsync(data, i, Math.Min(writeSize, length - i));
            }
        }

        await Assert.That(asyncOutput.ToArray().AsSpan().SequenceEqual(compressed)).IsTrue();
        await Assert.That(Decompress(compressed, format).AsSpan().SequenceEqual(data)).IsTrue();
        await Assert.That((await DecompressAsync(compressed, format, inputSize: 777)).AsSpan().SequenceEqual(data)).IsTrue();
    }

    [Test]
    [Arguments(Format.Kafka)]
    [Arguments(Format.Hadoop)]
    public async Task Flush_MakesDataReadable_AndBytesWork(Format format)
    {
        var output = new MemoryStream();
        await using var stream = Create(output, CompressionMode.Compress, format, leaveOpen: true);
        stream.WriteByte(1);
        await Assert.That(output.Length).IsEqualTo(0);
        stream.Flush();
        await Assert.That(Decompress(output.ToArray(), format)).IsEquivalentTo(new byte[] { 1 });
        stream.WriteByte(2);
        await stream.FlushAsync();
        long length = output.Length;
        await stream.FlushAsync();
        stream.Flush();
        await Assert.That(output.Length).IsEqualTo(length);

        await using var reader = Create(new MemoryStream(output.ToArray()), CompressionMode.Decompress, format);
        reader.Flush();
        await reader.FlushAsync();
        await Assert.That(reader.Read([], 0, 0)).IsEqualTo(0);
        await Assert.That(await reader.ReadAsync(Memory<byte>.Empty)).IsEqualTo(0);
        await Assert.That(reader.ReadByte()).IsEqualTo(1);
        await Assert.That(reader.ReadByte()).IsEqualTo(2);
        await Assert.That(reader.ReadByte()).IsEqualTo(-1);
    }

    [Test]
    [Arguments(Format.Kafka)]
    [Arguments(Format.Hadoop)]
    public async Task Truncated_ThrowsOrEndsAtABlock(Format format)
    {
        byte[] compressed = Compress(Html, format);
        int firstBlock = Decompress(compressed, format, readSize: 65536).Length - 65536;
        int ends = 0;
        for (int length = 1; length < compressed.Length; length = length < 64 ? length + 1 : length + 97)
        {
            try
            {
                Decompress(compressed[..length], format);
                ends++;
            }
            catch (InvalidDataException)
            {
            }
        }

        // Only a cut between blocks can look complete, for snappy-java also right after the header
        await Assert.That(firstBlock).IsGreaterThan(0);
        await Assert.That(ends).IsLessThanOrEqualTo(format == Format.Kafka ? 2 : 1);
    }

    [Test]
    public async Task Malformed_Throws()
    {
        byte[] data = Html[..1000];
        byte[] chunk = Chunk(data);
        (Format Format, byte[] Data)[] cases =
        [
            (Format.Kafka, chunk),                                                     // no header, and not a raw block
            (Format.Kafka, [.. s_header.AsSpan(0, 7)]),                                // ends inside the magic
            (Format.Kafka, [.. s_header.AsSpan(0, 12)]),                               // ends inside the header
            (Format.Kafka, [.. s_header, .. chunk, .. s_header.AsSpan(0, 4), 1, 2, 3, 4]), // bad second header, cut off
            (Format.Kafka, Snappy.CompressToArray(data)[..^1]),                        // truncated raw block
            (Format.Kafka, [.. Snappy.CompressToArray(data), 0]),                      // data after a raw block
            (Format.Kafka, [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]),                      // invalid length
            (Format.Kafka, [.. s_header, 0, 0, 0, 0]),                                 // empty block
            (Format.Kafka, [.. s_header, 0xFF, 0, 0, 0]),                              // negative length
            (Format.Kafka, [.. s_header, .. chunk, .. s_header.AsSpan(0, 4), .. new byte[12]]), // bad second header
            (Format.Kafka, [.. s_header, 0, 0, 0, 5, 0xFF, 0xFF, 0xFF, 0xFF, 0x07]),   // claims 2 GB
            (Format.Hadoop, [0xFF, 0xFF, 0xFF, 0xFF]),                                      // negative block length
            (Format.Hadoop, [.. BigEndian(999), .. chunk]),                                 // more data than declared
            (Format.Hadoop, [.. BigEndian(1001), .. chunk]),                                // less data than declared
            (Format.Hadoop, [.. BigEndian(1000), 0x7F, 0xFF, 0xFF, 0xFF]),                  // chunk above the maximum
        ];

        for (int i = 0; i < cases.Length; i++)
        {
            await Assert.That(() => Decompress(cases[i].Data, cases[i].Format)).Throws<InvalidDataException>().Because($"case {i}");
        }

        await Assert.That(Decompress([.. s_header, .. chunk, .. s_header, .. chunk], Format.Kafka).Length).IsEqualTo(2000);
        await Assert.That(Decompress([0, 0, 0, 0, .. BigEndian(1000), .. chunk], Format.Hadoop)).IsEquivalentTo(data);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(10)]
    [Arguments(10_626)] // the length that the header's magic would declare
    [Arguments(65_536)]
    [Arguments(1_000_000)]
    public async Task Kafka_ReadsRawBlocks(int length)
    {
        // librdkafka compresses a batch as one raw block
        byte[] html = Html;
        byte[] data = [.. Enumerable.Range(0, length).Select(i => html[i % html.Length])];
        foreach (byte[] block in (byte[][])[Snappy.CompressToArray(data), Snappier.Snappy.CompressToArray(data)])
        {
            foreach (int size in (int[])[7, 4096, 1 << 21])
            {
                await Assert.That(Decompress(block, Format.Kafka, readSize: size).AsSpan().SequenceEqual(data)).IsTrue();
            }

            await Assert.That(Decompress(block, Format.Kafka, inputSize: length > 100_000 ? 999 : 1).AsSpan().SequenceEqual(data)).IsTrue();
            await Assert.That((await DecompressAsync(block, Format.Kafka, inputSize: 1000)).AsSpan().SequenceEqual(data)).IsTrue();
        }
    }

    [Test]
    public async Task Kafka_RawBlock_MaxBlockLength_IsEnforced()
    {
        byte[] noise = new byte[50_000];
        new Random(1).NextBytes(noise);
        byte[] zeros = Snappy.CompressToArray(new byte[50_000]);
        byte[] block = Snappy.CompressToArray(noise);
        await Assert.That(Decompress(zeros, Format.Kafka, maxBlockLength: 50_000).Length).IsEqualTo(50_000);
        await Assert.That(() => Decompress(zeros, Format.Kafka, maxBlockLength: 49_999)).Throws<InvalidDataException>();
        await Assert.That(() => Decompress(block, Format.Kafka, maxBlockLength: 50_000)).Throws<InvalidDataException>(); // compressed length
    }

    [Test]
    public async Task Kafka_OtherData_FailsWithoutReadingAll()
    {
        // Declares 5 bytes, so 10 MB can't be a block
        byte[] data = new byte[10_000_000];
        data[0] = 5;
        using var inner = new MemoryStream(data);
        using var stream = new KafkaSnappyStream(inner, CompressionMode.Decompress);
        await Assert.That(() => stream.ReadByte()).Throws<InvalidDataException>();
        await Assert.That(() => stream.ReadByte()).Throws<InvalidDataException>();
        await Assert.That(inner.Position).IsLessThan(1_000_000);
    }

    [Test]
    [Arguments("java", true, 0)]
    [Arguments("sarama", true, 0)]
    [Arguments("python", true, 0)]
    [Arguments("librdkafka", false, 6)] // sent the first 6 messages in a batch of their own
    [Arguments("franz", false, 0)]
    public async Task ReadsBatchesOfRealKafkaClients(string client, bool framed, int firstMessage)
    {
        byte[] batch = Fixture($"kafka-{client}.bin");
        await Assert.That(batch.AsSpan().StartsWith(s_header.AsSpan(0, 8))).IsEqualTo(framed);

        byte[] records = Decompress(batch, Format.Kafka, readSize: 1000);
        byte[] recordsAsync = await DecompressAsync(batch, Format.Kafka, inputSize: 700);
        await Assert.That(records.AsSpan().SequenceEqual(recordsAsync)).IsTrue();

        string[] messages = [.. KafkaRecordBatch.ReadValues(records).Select(Encoding.UTF8.GetString)];
        string[] expected = [.. Encoding.UTF8.GetString(TestData.Load("events.ndjson")).Split('\n').Take(200).Skip(firstMessage)];
        await Assert.That(messages.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task KafkaRecordBatch_RoundTrip()
    {
        // The interop tests send batches made by this code to a broker
        byte[][] values = [[], [1], [.. Html.AsSpan(0, 5000)]];
        byte[] compressed = Compress(KafkaRecordBatch.WriteRecords(values), Format.Kafka);
        byte[] segment = [.. KafkaRecordBatch.WriteBatch(compressed, 3), .. KafkaRecordBatch.WriteBatch(compressed, 3), .. new byte[100]];
        List<byte[]> batches = KafkaRecordBatch.ReadSnappyBatches(segment);
        await Assert.That(batches.Count).IsEqualTo(2);
        List<byte[]> read = KafkaRecordBatch.ReadValues(Decompress(batches[1], Format.Kafka));
        await Assert.That(read.Count).IsEqualTo(3);
        for (int i = 0; i < 3; i++)
        {
            await Assert.That(read[i].AsSpan().SequenceEqual(values[i])).IsTrue();
        }
    }

    [Test]
    public async Task BlocksWithoutData_AreSkipped()
    {
        byte[] empty = [0, 0, 0, 1, 0];
        await Assert.That(Decompress([.. s_header, .. empty, .. Chunk([5])], Format.Kafka)).IsEquivalentTo(new byte[] { 5 });
    }

    [Test]
    public async Task MaxBlockLength_IsEnforced()
    {
        byte[] data = new byte[50_000];
        byte[] compressed = Compress(data, Format.Kafka);
        await Assert.That(Decompress(compressed, Format.Kafka, maxBlockLength: 50_000).Length).IsEqualTo(50_000);
        await Assert.That(() => Decompress(compressed, Format.Kafka, maxBlockLength: 49_999)).Throws<InvalidDataException>();
        await Assert.That(() => Decompress(compressed, Format.Kafka, maxBlockLength: 100)).Throws<InvalidDataException>();
    }

    [Test]
    public async Task DeclaredLength_DoesNotAllocate()
    {
        // 512 MB declared, nothing behind it
        byte[] data = [.. s_header, 0x20, 0, 0, 0, 1, 2, 3];
        long before = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            Decompress(data, Format.Kafka);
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
        await Assert.That(Decompress([.. s_header, .. Chunk(data)], Format.Kafka).AsSpan().SequenceEqual(data)).IsTrue();
    }

    [Test]
    [Arguments(Format.Kafka)]
    [Arguments(Format.Hadoop)]
    public async Task InvalidArguments_Throw(Format format)
    {
        var closed = new MemoryStream();
        closed.Dispose();
        await Assert.That(() => Create(null!, CompressionMode.Compress, format)).Throws<ArgumentNullException>();
        await Assert.That(() => Create(closed, CompressionMode.Compress, format)).ThrowsExactly<ArgumentException>();
        await Assert.That(() => Create(closed, CompressionMode.Decompress, format)).ThrowsExactly<ArgumentException>();
        await Assert.That(() => Create(new MemoryStream(), (CompressionMode)5, format)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => Create(new MemoryStream(), CompressionMode.Decompress, format, maxBlockLength: 0))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Arguments(Format.Kafka)]
    [Arguments(Format.Hadoop)]
    public async Task UnsupportedAndDisposed_Throw(Format format)
    {
        var inner = new MemoryStream();
        var writer = Create(inner, CompressionMode.Compress, format);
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
        await Assert.That(() => writer.Flush()).Throws<ObjectDisposedException>().WithMessageContaining($"Snappiest.{format}SnappyStream");

        var reader = Create(new MemoryStream(), CompressionMode.Decompress, format);
        await Assert.That(() => reader.WriteByte(1)).Throws<NotSupportedException>();
        await reader.DisposeAsync();
        await Assert.That(() => reader.ReadByte()).Throws<ObjectDisposedException>();
    }

    [Test]
    [Arguments(Format.Kafka)]
    [Arguments(Format.Hadoop)]
    public async Task CorruptData_OnlyThrowsInvalidData(Format format)
    {
        byte[] compressed = Compress(Html[..20_000], format);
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
                Decompress(corrupt, format, readSize: random.Next(1, 30_000));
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

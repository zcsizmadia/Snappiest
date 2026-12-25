using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using Confluent.Kafka;
using Snappiest;
using Snappiest.Tests.Infrastructure;

// The .NET side of scripts/interop.sh. Messages are the lines of a text file.
const string Broker = "localhost:9092";
switch (args)
{
    case ["produce", string topic, string file]: // with Confluent.Kafka, i.e. librdkafka
    {
        var config = new ProducerConfig { BootstrapServers = Broker, CompressionType = CompressionType.Snappy, LingerMs = 500, BatchSize = 200_000 };
        using IProducer<Null, string> producer = new ProducerBuilder<Null, string>(config).Build();
        int failed = 0;
        foreach (string line in File.ReadLines(file))
        {
            producer.Produce(topic, new Message<Null, string> { Value = line }, report => failed += report.Error.IsError ? 1 : 0);
        }

        producer.Flush();
        Console.WriteLine($"librdkafka {Library.VersionString}");
        return failed == 0 ? 0 : Fail($"{failed} messages were not delivered");
    }

    case ["consume", string topic, string file]:
    {
        string[] expected = File.ReadAllLines(file);
        var config = new ConsumerConfig { BootstrapServers = Broker, GroupId = "interop-" + Guid.NewGuid(), AutoOffsetReset = AutoOffsetReset.Earliest };
        using IConsumer<Ignore, string> consumer = new ConsumerBuilder<Ignore, string>(config).Build();
        consumer.Assign(new TopicPartitionOffset(topic, 0, Offset.Beginning));
        for (int i = 0; i < expected.Length; i++)
        {
            string? value = consumer.Consume(TimeSpan.FromSeconds(30))?.Message.Value;
            if (value != expected[i])
            {
                return Fail($"message {i} differs");
            }
        }

        return Ok($"librdkafka read {expected.Length} messages");
    }

    case ["read-kafka", string segment, string file, .. string[] save]: // what a client wrote to the broker's log
    {
        List<byte[]> batches = KafkaRecordBatch.ReadSnappyBatches(File.ReadAllBytes(segment));
        var values = new List<byte[]>();
        foreach (byte[] batch in batches)
        {
            using var stream = new KafkaSnappyStream(new MemoryStream(batch), CompressionMode.Decompress);
            values.AddRange(KafkaRecordBatch.ReadValues(ReadAll(stream)));
        }

        if (!values.Select(Encoding.UTF8.GetString).SequenceEqual(File.ReadLines(file)))
        {
            return Fail($"the messages differ ({values.Count} read)");
        }

        if (save is [string target])
        {
            File.WriteAllBytes(target, batches.MaxBy(b => b.Length)!);
        }

        bool framed = batches[0][0] == 0x82;
        return Ok($"Snappiest read {values.Count} messages in {batches.Count} batches, {(framed ? "snappy-java framing" : "raw blocks")}");
    }

    case ["send", string topic, string file]: // a batch compressed by Snappiest, with a hand-made produce request
    {
        byte[][] values = [.. File.ReadLines(file).Select(Encoding.UTF8.GetBytes)];
        var compressed = new MemoryStream();
        using (var stream = new KafkaSnappyStream(compressed, CompressionMode.Compress, leaveOpen: true))
        {
            stream.Write(KafkaRecordBatch.WriteRecords(values));
        }

        short error = Produce(topic, KafkaRecordBatch.WriteBatch(compressed.ToArray(), values.Length));
        return error == 0 ? Ok($"Snappiest wrote {values.Length} messages, {compressed.Length} bytes") : Fail($"the broker returned error {error}");
    }

    case ["read-hadoop", string compressed, string file]:
    {
        using var stream = new HadoopSnappyStream(File.OpenRead(compressed), CompressionMode.Decompress);
        byte[] data = ReadAll(stream);
        return data.AsSpan().SequenceEqual(File.ReadAllBytes(file)) ? Ok($"Snappiest read {data.Length} bytes") : Fail("the data differs");
    }

    case ["write-hadoop", string file, string compressed]:
    {
        using var stream = new HadoopSnappyStream(File.Create(compressed), CompressionMode.Compress);
        stream.Write(File.ReadAllBytes(file));
        return Ok("Snappiest wrote " + compressed);
    }

    default:
        return Fail("unknown arguments: " + string.Join(' ', args));
}

static int Ok(string message)
{
    Console.WriteLine(message);
    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine("FAILED: " + message);
    return 1;
}

static byte[] ReadAll(Stream stream)
{
    var output = new MemoryStream();
    stream.CopyTo(output);
    return output.ToArray();
}

static short Produce(string topic, byte[] batch)
{
    var body = new MemoryStream();
    void Int16(short value) => Write(2, s => BinaryPrimitives.WriteInt16BigEndian(s, value));
    void Int32(int value) => Write(4, s => BinaryPrimitives.WriteInt32BigEndian(s, value));
    void Write(int length, SpanAction write)
    {
        Span<byte> bytes = stackalloc byte[length];
        write(bytes);
        body.Write(bytes);
    }

    void String(string value)
    {
        Int16((short)value.Length);
        body.Write(Encoding.UTF8.GetBytes(value));
    }

    Int16(0); // Produce
    Int16(7); // version
    Int32(1); // correlation id
    String("snappiest-interop");
    Int16(-1); // no transaction
    Int16(-1); // acks from all
    Int32(30_000); // timeout
    Int32(1); // topics
    String(topic);
    Int32(1); // partitions
    Int32(0);
    Int32(batch.Length);
    body.Write(batch);

    using var client = new TcpClient("localhost", 9092) { ReceiveTimeout = 30_000 };
    NetworkStream network = client.GetStream();
    byte[] size = new byte[4];
    BinaryPrimitives.WriteInt32BigEndian(size, (int)body.Length);
    network.Write(size);
    network.Write(body.ToArray());

    network.ReadExactly(size);
    byte[] response = new byte[BinaryPrimitives.ReadInt32BigEndian(size)];
    network.ReadExactly(response);

    // Correlation id, topic count, topic, partition count, partition, error
    return BinaryPrimitives.ReadInt16BigEndian(response.AsSpan(4 + 4 + 2 + topic.Length + 4 + 4));
}

internal delegate void SpanAction(Span<byte> span);

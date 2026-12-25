using System.Buffers.Binary;
using System.Numerics;

namespace Snappiest.Tests.Infrastructure;

/// <summary>Just enough of Kafka's record batch format (version 2) to test with real batches.</summary>
internal static class KafkaRecordBatch
{
    public const int HeaderLength = 61;

    private const int Snappy = 2;

    /// <summary>The compressed records of every batch in a log segment, which holds the batches as the client sent them.</summary>
    public static List<byte[]> ReadSnappyBatches(ReadOnlySpan<byte> segment)
    {
        var batches = new List<byte[]>();
        while (segment.Length > HeaderLength)
        {
            int length = 12 + BinaryPrimitives.ReadInt32BigEndian(segment.Slice(8));
            if (length <= HeaderLength || length > segment.Length)
            {
                break; // the rest of the file is preallocated
            }

            int codec = segment[22] & 7;
            if (segment[16] != 2 || codec != Snappy)
            {
                throw new InvalidDataException($"Batch with version {segment[16]} and compression {codec}, expected 2 and {Snappy}.");
            }

            batches.Add(segment.Slice(HeaderLength, length - HeaderLength).ToArray());
            segment = segment.Slice(length);
        }

        return batches;
    }

    /// <summary>The values of decompressed records.</summary>
    public static List<byte[]> ReadValues(ReadOnlySpan<byte> records)
    {
        var values = new List<byte[]>();
        while (!records.IsEmpty)
        {
            int length = (int)ReadVarInt(ref records);
            ReadOnlySpan<byte> record = records.Slice(1, length - 1); // skips the attributes
            records = records.Slice(length);
            ReadVarInt(ref record); // timestamp
            ReadVarInt(ref record); // offset
            int key = (int)ReadVarInt(ref record);
            record = record.Slice(Math.Max(key, 0));
            int value = (int)ReadVarInt(ref record);
            values.Add(record.Slice(0, value).ToArray());
        }

        return values;
    }

    public static byte[] WriteRecords(IReadOnlyList<byte[]> values)
    {
        var records = new List<byte>();
        for (int i = 0; i < values.Count; i++)
        {
            var record = new List<byte> { 0 }; // attributes
            WriteVarInt(record, 0); // timestamp
            WriteVarInt(record, i); // offset
            WriteVarInt(record, -1); // no key
            WriteVarInt(record, values[i].Length);
            record.AddRange(values[i]);
            WriteVarInt(record, 0); // headers
            WriteVarInt(records, record.Count);
            records.AddRange(record);
        }

        return [.. records];
    }

    public static byte[] WriteBatch(ReadOnlySpan<byte> compressedRecords, int count)
    {
        byte[] batch = new byte[HeaderLength + compressedRecords.Length];
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        BinaryPrimitives.WriteInt32BigEndian(batch.AsSpan(8), batch.Length - 12);
        BinaryPrimitives.WriteInt32BigEndian(batch.AsSpan(12), -1); // leader epoch
        batch[16] = 2;
        BinaryPrimitives.WriteInt16BigEndian(batch.AsSpan(21), Snappy);
        BinaryPrimitives.WriteInt32BigEndian(batch.AsSpan(23), count - 1);
        BinaryPrimitives.WriteInt64BigEndian(batch.AsSpan(27), now);
        BinaryPrimitives.WriteInt64BigEndian(batch.AsSpan(35), now);
        batch.AsSpan(43, 14).Fill(0xFF); // no producer id, epoch or sequence
        BinaryPrimitives.WriteInt32BigEndian(batch.AsSpan(57), count);
        compressedRecords.CopyTo(batch.AsSpan(HeaderLength));

        uint crc = ~0u;
        foreach (byte b in batch.AsSpan(21))
        {
            crc = BitOperations.Crc32C(crc, b);
        }

        BinaryPrimitives.WriteUInt32BigEndian(batch.AsSpan(17), ~crc);
        return batch;
    }

    private static long ReadVarInt(ref ReadOnlySpan<byte> data)
    {
        ulong value = 0;
        int i = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte b = data[i++];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80)
            {
                break;
            }
        }

        data = data.Slice(i);
        return (long)(value >> 1) ^ -(long)(value & 1);
    }

    private static void WriteVarInt(List<byte> output, int value)
    {
        uint v = (uint)((value << 1) ^ (value >> 31));
        for (; v >= 0x80; v >>= 7)
        {
            output.Add((byte)(v | 0x80));
        }

        output.Add((byte)v);
    }
}

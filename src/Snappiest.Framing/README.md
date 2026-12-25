# Snappiest.Framing

Reads and writes Snappy data in two framings that differ from the official Snappy framing format:

| `SnappyFraming` | Used by |
| --- | --- |
| `SnappyJava` | snappy-java's `SnappyOutputStream` ("xerial" framing), Apache Kafka |
| `Hadoop` | Hadoop's `SnappyCodec` (`.snappy` files in HDFS) |

```csharp
using System.IO.Compression;
using Snappiest.Framing;

// Read a .snappy file written by Hadoop
await using var file = File.OpenRead("part-00000.snappy");
await using var snappy = new FramedSnappyStream(file, CompressionMode.Decompress, SnappyFraming.Hadoop);
await snappy.CopyToAsync(output);
```

- The framing is not detected automatically. For the official framing format use `SnappyStream` from
  [Snappiest](https://www.nuget.org/packages/Snappiest); for raw blocks use `Snappy`.
- Truncated data throws `InvalidDataException`. The formats have no checksums, so other corruption can go unnoticed.
- For data from an untrusted source, lower `maxBlockLength` (the default is 512 MB, as in snappy-java).
- Concatenated streams are read as one.

The format details come from the snappy-java and Hadoop sources; the tests read files written by both.

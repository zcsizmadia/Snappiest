using System.Buffers;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Snappiest;

// Round-trips every file of the corpus through every kind of API, compiled with Native AOT.
if (RuntimeFeature.IsDynamicCodeSupported)
{
    return Fail("not running as Native AOT");
}

var parallel = new SnappyParallelOptions { MaxDegreeOfParallelism = 4, MinimumParallelLength = 0 };
var smaller = new SnappyCompressionOptions { Level = SnappyCompressionLevel.Smaller };
string[] files = Directory.GetFiles(args[0]);
foreach (string file in files)
{
    byte[] data = File.ReadAllBytes(file);
    foreach (int length in new[] { 0, 1, 60, 1000, data.Length })
    {
        byte[] input = data[..Math.Min(length, data.Length)];
        byte[] block = Snappy.CompressToArray(input);
        var writer = new ArrayBufferWriter<byte>();
        Snappy.Decompress(new ReadOnlySequence<byte>(block), writer);
        using IMemoryOwner<byte> memory = Snappy.DecompressToMemory(Snappy.CompressToArray(input, smaller));

        bool same = Snappy.IsValid(block)
            && Same(input, writer.WrittenSpan)
            && Same(input, memory.Memory.Span)
            && Same(input, Snappy.DecompressToArray(Snappy.CompressToArray(input, parallel)))
            && Same(input, RoundTrip(input, (s, m) => new SnappyStream(s, m, true)))
            && Same(input, RoundTrip(input, (s, m) => new SnappyStream(s, m, true, parallel)))
            && Same(input, RoundTrip(input, (s, m) => new KafkaSnappyStream(s, m, true)))
            && Same(input, RoundTrip(input, (s, m) => new HadoopSnappyStream(s, m, true)));
        if (!same)
        {
            return Fail($"{file}, {input.Length} bytes");
        }
    }
}

// Compressed by google/snappy, in the framing format
using var reference = new SnappyStream(File.OpenRead(Path.Combine(args[0], "alice29.snappy")), CompressionMode.Decompress);
var alice = new MemoryStream();
reference.CopyTo(alice);
if (!Same(File.ReadAllBytes(Path.Combine(args[0], "alice29.txt")), alice.ToArray()))
{
    return Fail("alice29.snappy");
}

Console.WriteLine($"{files.Length} files round-tripped with Native AOT.");
return files.Length > 10 ? 0 : Fail("no test data");

static bool Same(byte[] expected, ReadOnlySpan<byte> actual) => actual.SequenceEqual(expected);

static int Fail(string message)
{
    Console.Error.WriteLine("FAILED: " + message);
    return 1;
}

static byte[] RoundTrip(byte[] input, Func<Stream, CompressionMode, Stream> create)
{
    var compressed = new MemoryStream();
    using (Stream compressor = create(compressed, CompressionMode.Compress))
    {
        compressor.Write(input);
    }

    compressed.Position = 0;
    var output = new MemoryStream();
    using Stream decompressor = create(compressed, CompressionMode.Decompress);
    decompressor.CopyTo(output);
    return output.ToArray();
}

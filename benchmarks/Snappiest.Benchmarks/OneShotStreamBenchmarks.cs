using System.IO.Compression;
using BenchmarkDotNet.Attributes;

namespace Snappiest.Benchmarks;

/// <summary>Data in memory to and from the framing format: the static methods against a stream over a MemoryStream.</summary>
[MemoryDiagnoser]
public class OneShotStreamBenchmarks
{
    private byte[] _input = [];
    private byte[] _compressed = [];

    [Params(100, 1024, 65536, 1048576)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        byte[] json = Corpus.Load("json_api.json");
        _input = new byte[Size];
        for (int i = 0; i < Size; i += json.Length)
        {
            json.AsSpan(0, Math.Min(json.Length, Size - i)).CopyTo(_input.AsSpan(i));
        }

        _compressed = SnappyStream.CompressToArray(_input);
    }

    [Benchmark]
    public byte[] CompressStream()
    {
        var output = new MemoryStream();
        using (var stream = new SnappyStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            stream.Write(_input);
        }

        return output.ToArray();
    }

    [Benchmark]
    public byte[] CompressOneShot() => SnappyStream.CompressToArray(_input);

    [Benchmark]
    public byte[] DecompressStream()
    {
        using var stream = new SnappyStream(new MemoryStream(_compressed), CompressionMode.Decompress);
        var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    [Benchmark]
    public byte[] DecompressOneShot() => SnappyStream.DecompressToArray(_compressed);
}

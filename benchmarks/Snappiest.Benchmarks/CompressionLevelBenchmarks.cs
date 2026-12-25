using BenchmarkDotNet.Attributes;

namespace Snappiest.Benchmarks;

/// <summary>The smaller levels (2 is like google/snappy's, 3 is ours) against the default compressor and Snappier, whole files.</summary>
public class CompressionLevelBenchmarks
{
    private static readonly SnappyCompressionOptions Smaller = new() { Level = SnappyCompressionLevel.Smaller };

    private static readonly SnappyCompressionOptions Smallest = new() { Level = SnappyCompressionLevel.Smallest };

    private byte[] _input = [];
    private byte[] _output = [];
    private byte[] _level1 = [];
    private byte[] _level2 = [];
    private byte[] _level3 = [];
    private byte[] _decoded = [];

    public static IEnumerable<string> Sources => Corpus.Files("alice29.txt", "html", "json_api.json", "kppkn.gtb", "urls.10K", "fireworks.jpeg");

    [ParamsSource(nameof(Sources))]
    public string File { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _input = Corpus.Load(File);
        _output = new byte[Snappy.GetMaxCompressedLength(_input.Length)];
        _decoded = new byte[_input.Length];
        _level1 = Snappy.CompressToArray(_input);
        _level2 = Snappy.CompressToArray(_input, Smaller);
        _level3 = Snappy.CompressToArray(_input, Smallest);
    }

    [Benchmark(Baseline = true)]
    public int Snappier1() => Snappier.Snappy.Compress(_input, _output);

    [Benchmark]
    public int Level1() => Snappy.Compress(_input, _output);

    [Benchmark]
    public int Level2() => Snappy.Compress(_input, _output, Smaller);

    [Benchmark]
    public int Level3() => Snappy.Compress(_input, _output, Smallest);

    [Benchmark]
    public int DecompressLevel1() => Snappy.Decompress(_level1, _decoded);

    [Benchmark]
    public int DecompressLevel2() => Snappy.Decompress(_level2, _decoded);

    [Benchmark]
    public int DecompressLevel3() => Snappy.Decompress(_level3, _decoded);
}

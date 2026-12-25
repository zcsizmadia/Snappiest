using BenchmarkDotNet.Attributes;

namespace Snappiest.Benchmarks;

/// <summary>The smaller level (google/snappy level 2) against the default compressor and Snappier, whole files.</summary>
public class CompressionLevelBenchmarks
{
    private static readonly SnappyCompressionOptions Smaller = new() { Level = SnappyCompressionLevel.Smaller };

    private byte[] _input = [];
    private byte[] _output = [];
    private byte[] _level1 = [];
    private byte[] _level2 = [];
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
    }

    [Benchmark(Baseline = true)]
    public int Snappier1() => Snappier.Snappy.Compress(_input, _output);

    [Benchmark]
    public int Level1() => Snappy.Compress(_input, _output);

    [Benchmark]
    public int Level2() => Snappy.Compress(_input, _output, Smaller);

    [Benchmark]
    public int DecompressLevel1() => Snappy.Decompress(_level1, _decoded);

    [Benchmark]
    public int DecompressLevel2() => Snappy.Decompress(_level2, _decoded);
}

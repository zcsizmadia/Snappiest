using BenchmarkDotNet.Attributes;
using Snappiest.Internal;

namespace Snappiest.Benchmarks;

/// <summary>Level 2 against the default compressor and Snappier, whole files in 64KB fragments.</summary>
public class CompressionLevelBenchmarks
{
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
        _level2 = _output.AsSpan(0, Level2()).ToArray();
    }

    [Benchmark(Baseline = true)]
    public int Snappier1() => Snappier.Snappy.Compress(_input, _output);

    [Benchmark]
    public int Level1() => Snappy.Compress(_input, _output);

    [Benchmark]
    public unsafe int Level2()
    {
        int written = VarInt.Write(_output, (uint)_input.Length);
        fixed (byte* input = _input)
        fixed (byte* output = _output)
        {
            byte* op = output + written;
            for (int i = 0; i < _input.Length; i += BlockCompressor.BlockSize)
            {
                op = BlockCompressorLevel2.CompressFragment(input + i, Math.Min(BlockCompressor.BlockSize, _input.Length - i), op);
            }

            return (int)(op - output);
        }
    }

    [Benchmark]
    public int DecompressLevel1() => Snappy.Decompress(_level1, _decoded);

    [Benchmark]
    public int DecompressLevel2() => Snappy.Decompress(_level2, _decoded);
}

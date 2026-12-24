using System.IO.Compression;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

namespace Snappiest.Benchmarks;

/// <summary>
/// Stream decompression as applications do it: CopyTo, and reads of 80KB (its default), which do not end at chunk
/// boundaries. <see cref="StreamBenchmarks"/> reads exactly one chunk at a time.
/// </summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class StreamCopyBenchmarks
{
    private readonly byte[] _buffer = new byte[81920];
    private MemoryStream _compressed = new();

    public static IEnumerable<string> Files => Corpus.Files("fireworks.jpeg", "html_x_4", "json_api.json", "events.ndjson");

    [ParamsSource(nameof(Files))]
    public string File { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _compressed = new MemoryStream();
        using var compressor = new Snappier.SnappyStream(_compressed, CompressionMode.Compress, true);
        compressor.Write(Corpus.Load(File));
    }

    [BenchmarkCategory("CopyTo"), Benchmark(Baseline = true)]
    public void CopyTo_Snappier()
    {
        _compressed.Position = 0;
        using var stream = new Snappier.SnappyStream(_compressed, CompressionMode.Decompress, true);
        stream.CopyTo(Stream.Null);
    }

    [BenchmarkCategory("CopyTo"), Benchmark]
    public void CopyTo_Snappiest()
    {
        _compressed.Position = 0;
        using var stream = new SnappyStream(_compressed, CompressionMode.Decompress, true);
        stream.CopyTo(Stream.Null);
    }

    [BenchmarkCategory("Read80K"), Benchmark(Baseline = true)]
    public void Read80K_Snappier()
    {
        _compressed.Position = 0;
        using var stream = new Snappier.SnappyStream(_compressed, CompressionMode.Decompress, true);
        while (stream.Read(_buffer) > 0)
        {
        }
    }

    [BenchmarkCategory("Read80K"), Benchmark]
    public void Read80K_Snappiest()
    {
        _compressed.Position = 0;
        using var stream = new SnappyStream(_compressed, CompressionMode.Decompress, true);
        while (stream.Read(_buffer) > 0)
        {
        }
    }
}

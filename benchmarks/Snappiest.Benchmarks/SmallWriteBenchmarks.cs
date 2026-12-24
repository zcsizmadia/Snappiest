using System.IO.Compression;
using BenchmarkDotNet.Attributes;

namespace Snappiest.Benchmarks;

/// <summary>Many small asynchronous writes, most of which only fill the buffer.</summary>
[MemoryDiagnoser]
public class SmallWriteBenchmarks
{
    private const int Length = 1 << 20;

    private byte[] _input = [];

    [Params(16, 128, 1024)]
    public int WriteSize { get; set; }

    [GlobalSetup]
    public void Setup() => _input = Corpus.Load("json_api.json").AsSpan(0, Length).ToArray();

    [Benchmark(Baseline = true)]
    public async Task WriteAsync_Snappier()
    {
        await using var stream = new Snappier.SnappyStream(Stream.Null, CompressionMode.Compress, true);
        for (int i = 0; i < Length; i += WriteSize)
        {
            await stream.WriteAsync(_input.AsMemory(i, WriteSize));
        }
    }

    [Benchmark]
    public async Task WriteAsync_Snappiest()
    {
        await using var stream = new SnappyStream(Stream.Null, CompressionMode.Compress, true);
        for (int i = 0; i < Length; i += WriteSize)
        {
            await stream.WriteAsync(_input.AsMemory(i, WriteSize));
        }
    }
}

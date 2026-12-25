# Snappiest

[![CI](https://github.com/zcsizmadia/Snappiest/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/zcsizmadia/Snappiest/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/Snappiest?logo=nuget&label=nuget)](https://www.nuget.org/packages/Snappiest)
[![.NET 10.0](.github/badges/dotnet.svg)](https://dotnet.microsoft.com/download)
[![License: BSD-3-Clause](.github/badges/license.svg)](LICENSE)

High-performance [Snappy](https://github.com/google/snappy) compression for .NET 10 and later, built on SIMD and
hardware intrinsics for x64 and arm64.

- **Faster than [Snappier](https://github.com/brantburnett/Snappier)** for both compression and decompression on the
  standard Snappy corpus (see [Benchmarks](#benchmarks)).
- **Drop-in replacement for Snappier**: same type names, members and exceptions. Change the namespace and you're done.
- Raw block format (`Snappy`) and framing/stream format (`SnappyStream`), interoperable with Snappier, google/snappy
  and every other conforming implementation. `KafkaSnappyStream` and
  `HadoopSnappyStream` read and write the formats of [Kafka (snappy-java) and Hadoop](#kafka-and-hadoop).
- Pure managed code, no native dependencies, trimming and Native AOT compatible. Little-endian CPUs only: on others
  (such as s390x) it throws `PlatformNotSupportedException`.

## Why a new library?

Snappier is a solid, widely used port of google/snappy, and Snappiest keeps its API on purpose. A separate library
exists because the speed comes from changes that don't fit Snappier's constraints:

- **.NET 10 and later only.** Snappier also targets .NET 8, .NET Framework 4.7.2 and .NET Standard 2.0. Snappiest uses
  `Vector256`, `Pclmulqdq.V256`, static abstract interface members and other modern .NET features in its hot paths,
  without a second implementation for older runtimes. .NET 8 and 9 projects can use Snappiest 0.9.x.
- **The hot paths are rewritten, not tuned.** The decoder is a port of google/snappy's current branchless loop
  (`DecompressBranchless`) that also covers the last bytes of each block, so small messages don't fall back to a slow
  path; the compressor shortens its match-to-match dependency chain; the CRC-32C for streams combines carry-less
  multiply folding with the CRC32 instruction. Bringing this to Snappier would mean replacing most of its core in a
  series of large pull requests, while keeping a second code path for older runtimes.
- **Measured against the JIT, not assumed.** Every change is benchmarked against Snappier and checked in the
  generated machine code, and the dead ends are recorded so they aren't retried. The result: decompression 1.04-2.8x
  and compression 1.03-1.5x faster than Snappier on whole files, and 1.3-1.4x / 1.16-1.2x on 256 different 1-64 KB
  messages (see [Benchmarks](#benchmarks)).
- **Opt-in parallelism.** `SnappyParallelOptions` compresses and decompresses large inputs on several threads with
  output identical to single-threaded.

What stays the same: the public API (change the namespace and you're done), the data format, and today even the
compressed bytes (see below). If you need .NET Framework or .NET Standard support, Snappier remains the right
choice.

## Migrating from Snappier

```diff
- <PackageReference Include="Snappier" Version="1.3.3" />
+ <PackageReference Include="Snappiest" Version="1.0.1" />
```

```diff
- using Snappier;
+ using Snappiest;
```

That's all: `Snappy` and `SnappyStream` have the same members, parameter names and exception types as in Snappier.
Data compressed by either library decompresses with the other. Today the compressed bytes are also identical to
Snappier 1.3.3's, for blocks and streams (including the opt-in parallel modes, whose output equals single-threaded): both
use google/snappy's `CompressFragment`. This is checked by the test suite on x64 and arm64 CI runners and was verified on
.NET 10 with and without AVX2 and hardware intrinsics. The one exception is a `ReadOnlySequence<byte>` of several
segments whose first one has 32-64 KB: Snappier compresses that segment on its own, Snappiest fills up to 64 KB. Identical
bytes are not a guarantee: the promise is valid Snappy
that is never larger than Snappier's, and a future version may compress differently (for example smaller). Output can
also differ between machines for both libraries: CPUs with a CRC32 instruction use it as the hash function, others use a
multiplicative hash. Every output is valid Snappy and decodes everywhere.

Small behaviour differences, all on invalid input or edge cases:

| Situation | Snappier | Snappiest |
| --- | --- | --- |
| Stream ends in the middle of a chunk | returns the partial data | throws `InvalidDataException` |
| Stream identifier chunk with wrong contents | ignored | throws `InvalidDataException` |
| `SnappyStream.Flush()` | writes buffered data | writes buffered data and flushes the base stream |
| Block ends in the middle of a tag, after all its data | returns the data | throws `InvalidDataException`, like google/snappy |
| `SnappyStream.Read` | fills the whole buffer when possible | may return fewer bytes, like `DeflateStream` |
| Uncompressed stream chunk of more than 65,536 bytes, which the format forbids | returns the data | throws `InvalidDataException` |
| Data after an empty block | ignored | throws `InvalidDataException` |
| Output buffer after decompressing a corrupt block fails | untouched | may hold partial data |
| `IMemoryOwner.Memory` after `Dispose` | empty | throws `ObjectDisposedException` |
| `GetMaxCompressedLength` with a negative length | returns a number | throws `ArgumentOutOfRangeException` |

One thing may not compile: Snappiest has extra overloads, so a method group without a target type, such as
`var f = Snappy.CompressToArray;`, needs an explicit delegate type or a lambda.

## Usage

### Blocks

```csharp
using Snappiest;

byte[] compressed = Snappy.CompressToArray(data);
byte[] restored = Snappy.DecompressToArray(compressed);

// Span based: no allocations (after the first call on a thread, which creates a reusable table)
Span<byte> buffer = new byte[Snappy.GetMaxCompressedLength(data.Length)];
int length = Snappy.Compress(data, buffer);

Span<byte> output = new byte[Snappy.GetUncompressedLength(buffer[..length])];
Snappy.Decompress(buffer[..length], output);

// Pooled buffers
using IMemoryOwner<byte> owner = Snappy.CompressToMemory(data);

// Untrusted data: reject blocks that declare more than 16 MB, before any buffer is allocated
var limit = new SnappyDecompressionOptions { MaxUncompressedLength = 16 * 1024 * 1024 };
byte[] checkedData = Snappy.DecompressToArray(compressed, limit);

// Is this a valid Snappy block? Checks all of it without decompressing, exceptions or allocations
bool valid = Snappy.IsValid(compressed);
```

### Streams

```csharp
using System.IO.Compression;
using Snappiest;

using (var compressor = new SnappyStream(fileStream, CompressionMode.Compress))
{
    source.CopyTo(compressor);
}

using var decompressor = new SnappyStream(compressedStream, CompressionMode.Decompress);
decompressor.CopyTo(destination);
```

For data that is already in memory, static methods read and write the same format without the cost of the streams:

```csharp
byte[] compressed = SnappyStream.CompressToArray(data);
byte[] restored = SnappyStream.DecompressToArray(compressed);

// Span based
Span<byte> buffer = new byte[SnappyStream.GetMaxCompressedLength(data.Length)];
int length = SnappyStream.Compress(data, buffer);

// Untrusted data: reject more than 16 MB before anything is allocated or decompressed
var limit = new SnappyDecompressionOptions { MaxUncompressedLength = 16 * 1024 * 1024 };
byte[] checkedData = SnappyStream.DecompressToArray(compressed, limit);
```

### Smaller output (opt-in)

Two levels trade compression speed for smaller output, which also decompresses faster. The output is ordinary Snappy
data that any reader accepts.

- `SnappyCompressionLevel.Smaller` searches for longer matches, like level 2 of google/snappy, but skips incompressible
  data faster.
- `SnappyCompressionLevel.Smallest` works out the cheapest encoding of each 64 KB. It is slow (10-23 MB/s per thread on
  compressible data), so use it for data that is written once and read often.

```csharp
var options = new SnappyCompressionOptions { Level = SnappyCompressionLevel.Smaller };

byte[] compressed = Snappy.CompressToArray(data, options);
using var writer = new SnappyStream(file, options);

// Together with several threads (see below)
var both = new SnappyCompressionOptions { Level = SnappyCompressionLevel.Smaller, Parallel = SnappyParallelOptions.Default };
```

Compared with the default level (.NET 10, EPYC 7543):

| File | Size, `Smaller` | `Smallest` | Compression time, `Smaller` | `Smallest` | Decompression time, `Smaller` | `Smallest` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `kppkn.gtb` | -17.2% | -30.4% | 1.56x | 81x | 0.75x | 0.66x |
| `alice29.txt` | -9.6% | -21.9% | 1.69x | 33x | 0.89x | 0.75x |
| `html` | -7.0% | -17.6% | 1.62x | 124x | 0.91x | 0.77x |
| `json_api.json` | -3.6% | -15.1% | 1.63x | 116x | 0.96x | 0.73x |
| `urls.10K` | -5.1% | -11.3% | 1.45x | 33x | 0.95x | 0.84x |
| `fireworks.jpeg` | 0% | 0% | 1.64x | 354x | 1.00x | 1.01x |

Neither gains anything on data that is already compressed. The default level and all Snappier-compatible members are
unchanged.

### Parallel compression and decompression (opt-in)

Snappy compresses 64KB fragments (blocks) and chunks (streams) independently, so large inputs can use several
threads. Pass `SnappyParallelOptions` to the extra overloads; the Snappier-compatible members never use more than the
calling thread. The output is **byte-for-byte identical** to the single-threaded output, so anything that reads
Snappy (Snappier, google/snappy, snappy-java, ...) reads it.

```csharp
var options = new SnappyParallelOptions { MaxDegreeOfParallelism = 8 }; // default: all processors

byte[] compressed = Snappy.CompressToArray(largeData, options);       // blocks: compression
int length = Snappy.Compress(largeData, outputBuffer, options);

using var writer = new SnappyStream(file, CompressionMode.Compress, leaveOpen: false, options);  // streams:
using var reader = new SnappyStream(file, CompressionMode.Decompress, leaveOpen: false, options); // both ways
```

Blocks below `MinimumParallelLength` (default 256KB) are compressed on the calling thread; streams ignore this setting,
because their length isn't known. Raw block decompression is always single-threaded: other encoders may emit copies that
cross fragment boundaries. Neither Snappier nor google/snappy has a parallel mode.

The work runs on the .NET thread pool. Streams write (or serve) one batch of chunks while the next is compressed
(or decoded) in the background; a parallel stream buffers about 900KB per thread when compressing and 600KB when
decompressing. With as many threads as cores, the thread pool's hill climbing sometimes holds workers back; an
application that needs the last 20-30% at 16+ threads can turn it off with the
`System.Threading.ThreadPool.HillClimbing.Disable` runtime setting.

### Kafka and Hadoop

`SnappyStream` uses the official Snappy framing format. Kafka and Hadoop each have their own, with their own class:

| Class | Format |
| --- | --- |
| `KafkaSnappyStream` | Apache Kafka, which uses snappy-java's `SnappyOutputStream` ("xerial" framing) |
| `HadoopSnappyStream` | Hadoop's `SnappyCodec` (`.snappy` files in HDFS) |

```csharp
using System.IO.Compression;
using Snappiest;

// Read a .snappy file written by Hadoop
using var hadoop = new HadoopSnappyStream(File.OpenRead("part-00000.snappy"), CompressionMode.Decompress);
hadoop.CopyTo(output);

// Compress data the way Kafka's Java client does
using (var kafka = new KafkaSnappyStream(destination, CompressionMode.Compress, leaveOpen: true))
{
    kafka.Write(data);
}
```

- The three formats are not interchangeable, and none is detected automatically. The one exception:
  `KafkaSnappyStream` also decompresses a raw Snappy block, because librdkafka (used by Confluent's .NET client) and
  franz-go write Kafka data that way. It always compresses with the framing, which all of them read. This is tested
  against the Java client, librdkafka, sarama, franz-go, kafka-python, Hadoop and python-snappy.
- Malformed data, or data that ends inside a block, throws `InvalidDataException`. The Kafka and Hadoop formats have no
  checksums and no end marker, so other corruption, and data cut off exactly between two blocks, goes unnoticed.
- `KafkaSnappyStream` handles only the compressed bytes. It doesn't talk to Kafka or parse its messages.
- Both classes work on the calling thread; `SnappyParallelOptions` applies only to `Snappy` and `SnappyStream`.
- For data from an untrusted source, lower `maxBlockLength` (the default is 512 MB, as in snappy-java).
- Concatenated streams are read as one.

### Native AOT

The library works with Native AOT; CI round-trips the test data with it on x64 and arm64. By default the AOT compiler
targets old x64 CPUs, and code is up to 40% slower than with the JIT, but still at least as fast as Snappier compiled
the same way. If all your machines have AVX2, say so and most of the difference goes away:

```xml
<IlcInstructionSet>x86-64-v3</IlcInstructionSet>
```

## How it is fast

- **Decompression** is a port of the branchless decoder from google/snappy 1.3: tags decode through a lookup table
  without data dependent branches, and each copy is deferred by one tag so its loads overlap with decoding the next.
  Output is written straight into the caller's buffer in a single pass (Snappier decodes into an internal buffer and
  copies). Overlapping copies expand their pattern with a byte shuffle (`PSHUFB` on x64, `TBL` on arm64). On arm64
  literals get their own branch, which measured faster there on every CPU tested.
- **Compression** follows google/snappy's `CompressFragment`, with branch-free tag emission, CRC32C hashing, and
  32-byte vector comparison for long matches.
- **Streams** decode each chunk directly into the caller's buffer when it fits, and verify checksums with hardware
  CRC-32C: 512-bit carry-less multiply folding on AVX-512 CPUs with `VPCLMULQDQ`; 256-bit folding (x64 with
  `VPCLMULQDQ`) or 128-bit folding (arm64) together with the CRC32 instruction in the same loop, since they use
  different execution units; otherwise the CRC32 instruction running three independent streams in parallel (about 3x the
  throughput of a single chain).

All SIMD paths have scalar fallbacks; the test suite runs with AVX2 disabled and with all hardware intrinsics
disabled to cover them.

**.NET 11** uses the .NET 10 build. CI runs the whole test suite on the .NET 11 runtime, and its JIT generates practically
the same machine code for the decoder, so a separate `net11.0` build would add nothing.

## Benchmarks

AMD EPYC 7543 (Zen 3, AVX2), Ubuntu 22.04, BenchmarkDotNet 0.16 (medium job, in-process, one benchmark process per
physical core). Snappier 1.3.3 is the baseline; speedup is Snappier time / Snappiest time.
Every result is the best of two runs for each library.

On the AMD EPYC host, Snappiest is at least as fast as Snappier in 126 of the 128 comparisons below (189 of 192 in the
[full results](docs/benchmarks/README.md)). The exceptions are all one html block decompressed over and over on .NET 11:
4 KB (0.99x), 16 KB (0.97x) and 64 KB (0.98x); see the next paragraph.

**Repeated block vs. different messages.** Most benchmarks here, like Snappier's and google/snappy's, decode one block
millions of times. The CPU's branch predictor then learns that block's whole tag sequence, which makes a branchy
decoder like Snappier's nearly mispredict-free (measured with `perf`: ~2 mispredictions per 1500 tags) and hides the
advantage of Snappiest's branchless decoder. With 256 different messages per size, as in real traffic, Snappiest
decompresses 1.27-1.44x and compresses 1.16-1.21x faster than Snappier at every size from 1 KB to 64 KB, on both
runtimes, and the gain is larger for smaller messages. All sizes run in one process, the smallest first, so the JIT
has not optimized for one size only.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/benchmarks/speedup-dark.svg">
  <img alt="Bar charts: Snappiest speedup over Snappier per file for block and stream compression and decompression on .NET 10" src="docs/benchmarks/speedup-light.svg">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/benchmarks/messages-dark.svg">
  <img alt="Line chart: Snappiest speedup over Snappier for 256 different messages per size, 64 B to 64 KB, on .NET 10" src="docs/benchmarks/messages-light.svg">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/benchmarks/small-dark.svg">
  <img alt="Line charts: Snappiest speedup over Snappier by message size, 64 B to 64 KB, for one repeated html or fireworks.jpeg block on .NET 10" src="docs/benchmarks/small-light.svg">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/benchmarks/parallel-dark.svg">
  <img alt="Line chart: opt-in parallel speedup over Snappier by thread count for a 16 MB JSON input on .NET 10" src="docs/benchmarks/parallel-light.svg">
</picture>

Charts are .NET 10; the tables also have .NET 11 results, where both libraries run on the .NET 11 runtime.

#### Raw blocks (`Snappy.Compress` / `Snappy.Decompress`, whole file)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 333 µs | 265 µs | **1.25x** | 333 µs | 262 µs | **1.27x** |
| asyoulik.txt | 289 µs | 229 µs | **1.26x** | 294 µs | 215 µs | **1.37x** |
| events.ndjson | 790 µs | 678 µs | **1.17x** | 775 µs | 679 µs | **1.14x** |
| fireworks.jpeg | 5.0 µs | 4.0 µs | **1.24x** | 4.6 µs | 4.0 µs | **1.14x** |
| geo.protodata | 41.8 µs | 36.8 µs | **1.14x** | 41.3 µs | 37.1 µs | **1.11x** |
| html | 43.6 µs | 41.9 µs | **1.04x** | 43.6 µs | 42.3 µs | **1.03x** |
| html_x_4 | 279 µs | 180 µs | **1.55x** | 277 µs | 190 µs | **1.46x** |
| json_api.json | 786 µs | 683 µs | **1.15x** | 779 µs | 680 µs | **1.14x** |
| json_indented.json | 444 µs | 379 µs | **1.17x** | 440 µs | 374 µs | **1.18x** |
| kppkn.gtb | 263 µs | 217 µs | **1.21x** | 262 µs | 219 µs | **1.20x** |
| lcet10.txt | 953 µs | 801 µs | **1.19x** | 950 µs | 815 µs | **1.17x** |
| paper-100k.pdf | 7.5 µs | 6.9 µs | **1.09x** | 7.3 µs | 6.8 µs | **1.07x** |
| plrabn12.txt | 1.27 ms | 1.12 ms | **1.13x** | 1.28 ms | 1.14 ms | **1.13x** |
| urls.10K | 1.09 ms | 926 µs | **1.17x** | 1.09 ms | 941 µs | **1.16x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 117 µs | 89.9 µs | **1.31x** | 119 µs | 86.2 µs | **1.38x** |
| asyoulik.txt | 111 µs | 78.8 µs | **1.41x** | 108 µs | 77.4 µs | **1.39x** |
| events.ndjson | 363 µs | 218 µs | **1.66x** | 435 µs | 218 µs | **1.99x** |
| fireworks.jpeg | 6.9 µs | 2.5 µs | **2.82x** | 6.9 µs | 2.6 µs | **2.62x** |
| geo.protodata | 20.9 µs | 19.0 µs | **1.10x** | 20.2 µs | 18.0 µs | **1.12x** |
| html | 23.2 µs | 20.8 µs | **1.11x** | 21.8 µs | 20.9 µs | **1.04x** |
| html_x_4 | 133 µs | 84.4 µs | **1.57x** | 123 µs | 86.0 µs | **1.43x** |
| json_api.json | 615 µs | 219 µs | **2.80x** | 410 µs | 220 µs | **1.86x** |
| json_indented.json | 227 µs | 128 µs | **1.78x** | 217 µs | 128 µs | **1.69x** |
| kppkn.gtb | 112 µs | 92.8 µs | **1.20x** | 104 µs | 92.5 µs | **1.13x** |
| lcet10.txt | 327 µs | 231 µs | **1.42x** | 327 µs | 231 µs | **1.41x** |
| paper-100k.pdf | 7.4 µs | 4.0 µs | **1.87x** | 7.0 µs | 3.7 µs | **1.88x** |
| plrabn12.txt | 469 µs | 327 µs | **1.43x** | 447 µs | 328 µs | **1.36x** |
| urls.10K | 399 µs | 229 µs | **1.75x** | 389 µs | 227 µs | **1.72x** |

#### Whole corpus in one operation (all files)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| all files | 7.24 ms | 6.40 ms | **1.13x** | 7.27 ms | 6.40 ms | **1.14x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| all files | 2.76 ms | 1.77 ms | **1.56x** | 2.75 ms | 1.75 ms | **1.57x** |

#### 256 different messages of each size, round-robin (time per message)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 64 B | 95 ns | 62 ns | **1.52x** | 98 ns | 59 ns | **1.65x** |
| 256 B | 276 ns | 212 ns | **1.30x** | 284 ns | 210 ns | **1.35x** |
| 1024 B | 1.4 µs | 1.2 µs | **1.19x** | 1.4 µs | 1.2 µs | **1.21x** |
| 4096 B | 6.3 µs | 5.5 µs | **1.16x** | 6.4 µs | 5.4 µs | **1.17x** |
| 16384 B | 27.7 µs | 23.4 µs | **1.18x** | 27.7 µs | 23.4 µs | **1.19x** |
| 65536 B | 108 µs | 93.4 µs | **1.16x** | 108 µs | 93.5 µs | **1.16x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 64 B | 60 ns | 18 ns | **3.28x** | 59 ns | 18 ns | **3.27x** |
| 256 B | 115 ns | 78 ns | **1.48x** | 110 ns | 78 ns | **1.41x** |
| 1024 B | 496 ns | 363 ns | **1.37x** | 477 ns | 367 ns | **1.30x** |
| 4096 B | 2.3 µs | 1.6 µs | **1.44x** | 2.2 µs | 1.7 µs | **1.33x** |
| 16384 B | 9.9 µs | 6.9 µs | **1.44x** | 9.1 µs | 6.9 µs | **1.32x** |
| 65536 B | 38.2 µs | 27.4 µs | **1.39x** | 35.3 µs | 27.9 µs | **1.27x** |

#### Small messages (`Snappy`, first N bytes of the file)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| html 64 B | 92 ns | 57 ns | **1.62x** | 85 ns | 56 ns | **1.52x** |
| html 1024 B | 863 ns | 723 ns | **1.19x** | 850 ns | 715 ns | **1.19x** |
| html 4096 B | 3.2 µs | 3.0 µs | **1.07x** | 3.2 µs | 2.9 µs | **1.09x** |
| html 65536 B | 32.0 µs | 31.7 µs | **1.01x** | 32.0 µs | 31.1 µs | **1.03x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| html 64 B | 81 ns | 37 ns | **2.19x** | 62 ns | 37 ns | **1.67x** |
| html 1024 B | 310 ns | 264 ns | **1.17x** | 292 ns | 261 ns | **1.12x** |
| html 4096 B | 1.4 µs | 1.4 µs | **1.01x** | 1.3 µs | 1.3 µs | **0.99x** |
| html 65536 B | 15.6 µs | 15.5 µs | **1.01x** | 15.1 µs | 15.4 µs | **0.98x** |

**RoundTripArray**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| html 64 B | 234 ns | 141 ns | **1.66x** | 192 ns | 133 ns | **1.45x** |
| html 1024 B | 1.4 µs | 1.2 µs | **1.18x** | 1.3 µs | 1.1 µs | **1.15x** |
| html 4096 B | 5.2 µs | 4.9 µs | **1.05x** | 5.1 µs | 4.8 µs | **1.06x** |
| html 65536 B | 53.7 µs | 49.8 µs | **1.08x** | 52.9 µs | 49.1 µs | **1.08x** |

#### Streams (`SnappyStream`, whole file)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 351 µs | 274 µs | **1.28x** | 355 µs | 269 µs | **1.32x** |
| fireworks.jpeg | 23.7 µs | 12.6 µs | **1.88x** | 24.7 µs | 12.6 µs | **1.96x** |
| html_x_4 | 340 µs | 196 µs | **1.73x** | 336 µs | 203 µs | **1.65x** |
| json_api.json | 909 µs | 716 µs | **1.27x** | 917 µs | 714 µs | **1.28x** |
| urls.10K | 1.18 ms | 961 µs | **1.23x** | 1.18 ms | 966 µs | **1.22x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 134 µs | 93.5 µs | **1.43x** | 132 µs | 92.9 µs | **1.42x** |
| fireworks.jpeg | 19.2 µs | 8.5 µs | **2.27x** | 19.2 µs | 8.2 µs | **2.34x** |
| html_x_4 | 174 µs | 97.4 µs | **1.79x** | 171 µs | 97.1 µs | **1.76x** |
| json_api.json | 433 µs | 250 µs | **1.73x** | 428 µs | 253 µs | **1.69x** |
| urls.10K | 455 µs | 251 µs | **1.81x** | 441 µs | 251 µs | **1.76x** |

**Second CPU.** The same comparison on an Intel Core i7-12800H (Windows 11, one process per file pinned to a P-core,
`scripts/bench-local.ps1`) gives the same picture: Snappiest is faster on every file, compression by 1.0-1.7x and
decompression by 1.1-2.7x (median of three or four runs on .NET 8 and .NET 10). Per-file results:
[docs/benchmarks/i7-12800H.md](docs/benchmarks/i7-12800H.md).

**arm64.** On GitHub-hosted Neoverse N2 and V3 runners (.NET 10, Snappier 1.3.3, shared machines, single runs), Snappiest
is faster in all 176 single-threaded comparisons: whole files compress 1.04-1.51x and decompress 1.18-2.40x faster. All
tables, including opt-in parallelism: [docs/benchmarks/arm64.md](docs/benchmarks/arm64.md).

Reproduce with `scripts/bench-remote.sh` on a Linux host or `scripts/bench-local.ps1` on Windows (or run
`benchmarks/Snappiest.Benchmarks` directly with BenchmarkDotNet).

## Building and testing

```shell
dotnet build -c Release
dotnet test --project tests/Snappiest.Tests -c Release
scripts/coverage.sh        # coverage across CPU feature configurations
```

Tests use [TUnit](https://github.com/thomhurst/TUnit) and include interop tests against Snappier, corruption fuzzing,
and guard-page tests that crash on any out-of-bounds access.

The fuzz tests (`tests/Snappiest.Tests/Fuzz`) generate realistic and corrupt inputs and compare Snappiest with
Snappier and a plain spec decoder. They run for about a second each in normal test runs; set `SNAPPY_FUZZ_SECONDS`
for longer runs (the nightly workflow does) and `SNAPPY_FUZZ_SEED` to replay a reported failure:

```shell
SNAPPY_FUZZ_SECONDS=300 dotnet test --project tests/Snappiest.Tests -c Release -- --treenode-filter "/*/*/*FuzzTests/*"
```

Coverage-guided fuzzing (`tests/Snappiest.Fuzz`, Linux x64) instruments Snappiest with
[SharpFuzz](https://github.com/Metalnem/sharpfuzz) and drives it with libFuzzer. Three targets: `block` (block
decompression of arbitrary bytes through every entry point, checked against the spec decoder, with input and output
next to guard pages), `stream` (framing-format decompression, single-threaded and parallel, checked against a spec
framing decoder) and `compress` (block and stream round trips; parallel output must equal single-threaded).
`scripts/fuzz.sh` installs the tools into `.fuzz/` (no root needed), builds, writes the seed corpus from `testdata/`
and runs a target; the weekly `Coverage-guided fuzz` workflow does the same and keeps the corpus in the Actions cache:

```shell
scripts/fuzz.sh setup && scripts/fuzz.sh build && scripts/fuzz.sh seed
FUZZ_JOBS=4 scripts/fuzz.sh run block 600        # new inputs in .fuzz/corpus, crashes in .fuzz/crashes
scripts/fuzz.sh replay block .fuzz/crashes/block/crash-<sha1>   # reproduce one, prints the exception
```

## License

BSD-3-Clause. The compression and decompression loops are ported from
[google/snappy](https://github.com/google/snappy) (BSD-3-Clause, copyright Google Inc.).

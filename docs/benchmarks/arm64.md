# Benchmarks on arm64 (Neoverse N2 and V3)

GitHub-hosted `ubuntu-24.04-arm` runners (4 cores), which are either Arm Neoverse N2 or Neoverse V3 machines. .NET 10,
BenchmarkDotNet 0.16 (medium job, in-process, one process per file, pinned to one core), Snappiest at commit `37a91db`
(after 0.9.0) with Snappier 1.3.3 as the baseline. Speedup is Snappier time / Snappiest time.

These are shared virtual machines and every value is from a single run, so treat differences of a few percent as noise.
Both libraries were measured in the same job on the same machine; don't compare times between the two CPUs too closely.
The stream benchmarks only ran on Neoverse N2, except for the 16 MB inputs in the last section.

Snappiest is faster in all 176 single-threaded comparisons below, by 1.03x to 3.99x. As on x64, most benchmarks process
one block over and over, which favours Snappier's branchy decoder; the table with 256 different messages is closer to
real traffic. Results on x64: [README.md](README.md).

## Raw blocks (`Snappy.Compress` / `Snappy.Decompress`, whole file)

**Compress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 318 µs | 264 µs | **1.21x** | 272 µs | 186 µs | **1.46x** |
| asyoulik.txt | 280 µs | 235 µs | **1.19x** | 243 µs | 161 µs | **1.51x** |
| events.ndjson | 754 µs | 671 µs | **1.12x** | 609 µs | 559 µs | **1.09x** |
| fireworks.jpeg | 5.1 µs | 4.8 µs | **1.07x** | 3.2 µs | 2.9 µs | **1.08x** |
| geo.protodata | 52.0 µs | 39.8 µs | **1.31x** | 38.5 µs | 35.3 µs | **1.09x** |
| html | 67.3 µs | 45.9 µs | **1.47x** | 42.8 µs | 41.1 µs | **1.04x** |
| html_x_4 | 309 µs | 252 µs | **1.22x** | 182 µs | 168 µs | **1.09x** |
| json_api.json | 752 µs | 671 µs | **1.12x** | 609 µs | 532 µs | **1.15x** |
| json_indented.json | 422 µs | 376 µs | **1.12x** | 318 µs | 301 µs | **1.06x** |
| kppkn.gtb | 270 µs | 228 µs | **1.18x** | 237 µs | 216 µs | **1.10x** |
| lcet10.txt | 880 µs | 756 µs | **1.16x** | 837 µs | 676 µs | **1.24x** |
| paper-100k.pdf | 8.0 µs | 7.5 µs | **1.07x** | 6.3 µs | 6.0 µs | **1.05x** |
| plrabn12.txt | 1.16 ms | 1.04 ms | **1.12x** | 1.15 ms | 949 µs | **1.21x** |
| urls.10K | 1.02 ms | 884 µs | **1.15x** | 935 µs | 794 µs | **1.18x** |

**Decompress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 108 µs | 85.5 µs | **1.26x** | 74.7 µs | 60.2 µs | **1.24x** |
| asyoulik.txt | 95.4 µs | 76.4 µs | **1.25x** | 67.3 µs | 54.6 µs | **1.23x** |
| events.ndjson | 309 µs | 217 µs | **1.42x** | 223 µs | 145 µs | **1.54x** |
| fireworks.jpeg | 6.5 µs | 3.5 µs | **1.87x** | 4.3 µs | 1.8 µs | **2.40x** |
| geo.protodata | 20.6 µs | 14.0 µs | **1.47x** | 17.3 µs | 12.3 µs | **1.40x** |
| html | 22.5 µs | 15.8 µs | **1.43x** | 19.0 µs | 14.0 µs | **1.36x** |
| html_x_4 | 117 µs | 83.0 µs | **1.41x** | 75.9 µs | 56.6 µs | **1.34x** |
| json_api.json | 309 µs | 217 µs | **1.42x** | 220 µs | 158 µs | **1.39x** |
| json_indented.json | 183 µs | 121 µs | **1.51x** | 113 µs | 81.4 µs | **1.39x** |
| kppkn.gtb | 104 µs | 69.9 µs | **1.48x** | 76.6 µs | 57.9 µs | **1.32x** |
| lcet10.txt | 314 µs | 253 µs | **1.24x** | 255 µs | 188 µs | **1.36x** |
| paper-100k.pdf | 7.1 µs | 4.0 µs | **1.77x** | 5.1 µs | 2.6 µs | **2.00x** |
| plrabn12.txt | 429 µs | 364 µs | **1.18x** | 374 µs | 285 µs | **1.31x** |
| urls.10K | 367 µs | 266 µs | **1.38x** | 289 µs | 202 µs | **1.43x** |

## 256 different messages of each size, round-robin (time per message)

**Compress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 64 B | 107 ns | 65 ns | **1.65x** | 81 ns | 53 ns | **1.53x** |
| 256 B | 276 ns | 203 ns | **1.36x** | 213 ns | 169 ns | **1.26x** |
| 1024 B | 1.4 µs | 1.2 µs | **1.18x** | 821 ns | 725 ns | **1.13x** |
| 4096 B | 5.9 µs | 5.2 µs | **1.14x** | 5.4 µs | 4.8 µs | **1.12x** |
| 16384 B | 24.7 µs | 21.6 µs | **1.15x** | 24.0 µs | 21.1 µs | **1.14x** |
| 65536 B | 95.8 µs | 85.8 µs | **1.12x** | 94.6 µs | 84.8 µs | **1.12x** |

**Decompress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 64 B | 71 ns | 19 ns | **3.83x** | 51 ns | 13 ns | **3.94x** |
| 256 B | 136 ns | 61 ns | **2.23x** | 94 ns | 51 ns | **1.84x** |
| 1024 B | 514 ns | 311 ns | **1.65x** | 331 ns | 223 ns | **1.49x** |
| 4096 B | 2.2 µs | 1.7 µs | **1.35x** | 1.8 µs | 1.2 µs | **1.45x** |
| 16384 B | 9.2 µs | 7.2 µs | **1.28x** | 8.1 µs | 6.4 µs | **1.26x** |
| 65536 B | 36.1 µs | 28.2 µs | **1.28x** | 32.0 µs | 25.6 µs | **1.25x** |

## Small messages (`Snappy`, first N bytes of the file)

**Compress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| fireworks.jpeg 64 B | 123 ns | 78 ns | **1.58x** | 100 ns | 66 ns | **1.52x** |
| fireworks.jpeg 200 B | 243 ns | 181 ns | **1.34x** | 198 ns | 157 ns | **1.26x** |
| fireworks.jpeg 256 B | 309 ns | 237 ns | **1.30x** | 255 ns | 203 ns | **1.26x** |
| fireworks.jpeg 1024 B | 597 ns | 446 ns | **1.34x** | 473 ns | 367 ns | **1.29x** |
| fireworks.jpeg 4096 B | 768 ns | 598 ns | **1.28x** | 597 ns | 477 ns | **1.25x** |
| fireworks.jpeg 16384 B | 1.2 µs | 1.0 µs | **1.19x** | 1.0 µs | 793 ns | **1.31x** |
| fireworks.jpeg 65536 B | 2.8 µs | 2.6 µs | **1.09x** | 1.8 µs | 1.6 µs | **1.13x** |
| html 64 B | 103 ns | 63 ns | **1.62x** | 81 ns | 52 ns | **1.56x** |
| html 200 B | 193 ns | 126 ns | **1.53x** | 152 ns | 103 ns | **1.47x** |
| html 256 B | 210 ns | 138 ns | **1.52x** | 165 ns | 113 ns | **1.47x** |
| html 1024 B | 931 ns | 766 ns | **1.22x** | 769 ns | 638 ns | **1.21x** |
| html 4096 B | 3.4 µs | 3.1 µs | **1.09x** | 3.1 µs | 2.8 µs | **1.09x** |
| html 16384 B | 10.5 µs | 10.0 µs | **1.05x** | 9.6 µs | 9.2 µs | **1.05x** |
| html 65536 B | 43.5 µs | 33.8 µs | **1.29x** | 31.0 µs | 30.1 µs | **1.03x** |

**Decompress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| fireworks.jpeg 64 B | 95 ns | 34 ns | **2.81x** | 77 ns | 34 ns | **2.30x** |
| fireworks.jpeg 200 B | 150 ns | 69 ns | **2.18x** | 122 ns | 66 ns | **1.84x** |
| fireworks.jpeg 256 B | 173 ns | 85 ns | **2.04x** | 147 ns | 83 ns | **1.77x** |
| fireworks.jpeg 1024 B | 230 ns | 98 ns | **2.34x** | 198 ns | 88 ns | **2.25x** |
| fireworks.jpeg 4096 B | 358 ns | 164 ns | **2.18x** | 281 ns | 119 ns | **2.36x** |
| fireworks.jpeg 16384 B | 858 ns | 421 ns | **2.04x** | 618 ns | 261 ns | **2.36x** |
| fireworks.jpeg 65536 B | 3.7 µs | 1.4 µs | **2.67x** | 2.4 µs | 883 ns | **2.74x** |
| html 64 B | 96 ns | 42 ns | **2.29x** | 76 ns | 45 ns | **1.69x** |
| html 200 B | 103 ns | 26 ns | **3.90x** | 82 ns | 21 ns | **3.85x** |
| html 256 B | 109 ns | 27 ns | **3.99x** | 83 ns | 22 ns | **3.84x** |
| html 1024 B | 354 ns | 200 ns | **1.77x** | 295 ns | 181 ns | **1.63x** |
| html 4096 B | 1.4 µs | 958 ns | **1.48x** | 1.2 µs | 868 ns | **1.40x** |
| html 16384 B | 4.8 µs | 3.4 µs | **1.41x** | 4.1 µs | 3.0 µs | **1.39x** |
| html 65536 B | 16.2 µs | 13.3 µs | **1.22x** | 13.5 µs | 9.8 µs | **1.37x** |

**RoundTripArray**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup | Snappier (Neoverse V3) | Snappiest (Neoverse V3) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| fireworks.jpeg 64 B | 300 ns | 182 ns | **1.65x** | 227 ns | 147 ns | **1.54x** |
| fireworks.jpeg 200 B | 502 ns | 338 ns | **1.49x** | 384 ns | 273 ns | **1.41x** |
| fireworks.jpeg 256 B | 600 ns | 412 ns | **1.46x** | 470 ns | 342 ns | **1.37x** |
| fireworks.jpeg 1024 B | 1.1 µs | 751 ns | **1.42x** | 833 ns | 586 ns | **1.42x** |
| fireworks.jpeg 4096 B | 1.8 µs | 1.5 µs | **1.27x** | 1.4 µs | 1.0 µs | **1.38x** |
| fireworks.jpeg 16384 B | 4.5 µs | 3.4 µs | **1.33x** | 3.4 µs | 2.2 µs | **1.52x** |
| fireworks.jpeg 65536 B | 12.5 µs | 8.8 µs | **1.42x** | 8.6 µs | 5.6 µs | **1.54x** |
| html 64 B | 279 ns | 169 ns | **1.65x** | 209 ns | 141 ns | **1.48x** |
| html 200 B | 398 ns | 237 ns | **1.68x** | 299 ns | 182 ns | **1.65x** |
| html 256 B | 432 ns | 254 ns | **1.70x** | 323 ns | 197 ns | **1.64x** |
| html 1024 B | 1.5 µs | 1.2 µs | **1.30x** | 1.2 µs | 938 ns | **1.29x** |
| html 4096 B | 5.4 µs | 4.7 µs | **1.17x** | 4.7 µs | 4.1 µs | **1.15x** |
| html 16384 B | 17.0 µs | 14.9 µs | **1.14x** | 14.9 µs | 13.2 µs | **1.13x** |
| html 65536 B | 76.5 µs | 56.4 µs | **1.35x** | 47.3 µs | 43.4 µs | **1.09x** |

## Streams (`SnappyStream`, whole file)

**Compress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup |
| --- | ---: | ---: | ---: |
| alice29.txt | 330 µs | 288 µs | **1.15x** |
| events.ndjson | 837 µs | 725 µs | **1.15x** |
| fireworks.jpeg | 15.9 µs | 11.9 µs | **1.34x** |
| html_x_4 | 336 µs | 270 µs | **1.24x** |
| json_api.json | 823 µs | 720 µs | **1.14x** |
| urls.10K | 1.08 ms | 920 µs | **1.17x** |

**Decompress**

| Input | Snappier (Neoverse N2) | Snappiest (Neoverse N2) | Speedup |
| --- | ---: | ---: | ---: |
| alice29.txt | 118 µs | 93.0 µs | **1.27x** |
| events.ndjson | 356 µs | 250 µs | **1.42x** |
| fireworks.jpeg | 12.8 µs | 8.3 µs | **1.55x** |
| html_x_4 | 145 µs | 92.1 µs | **1.57x** |
| json_api.json | 357 µs | 253 µs | **1.41x** |
| urls.10K | 404 µs | 293 µs | **1.38x** |

## Parallel compression and decompression (opt-in, 16 MB inputs)

4 cores, not pinned, same library code as above. The corpus files are repeated up to 16 MB. With 4 threads every core of
the runner is busy, so other activity on the machine shows up in that column.

**Block compression** (ms)

| CPU | Input | Snappier | Snappiest, 1 thread | 2 threads | 4 threads | 4 threads vs Snappier |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Neoverse N2 | html_x_4 | 13.23 | 11.11 | 5.65 | 2.90 | **4.56x** |
| Neoverse N2 | json_api.json | 12.28 | 10.89 | 5.66 | 2.93 | **4.19x** |
| Neoverse N2 | urls.10K | 24.14 | 21.49 | 11.03 | 5.77 | **4.18x** |
| Neoverse V3 | html_x_4 | 10.21 | 8.54 | 4.28 | 2.19 | **4.67x** |
| Neoverse V3 | json_api.json | 10.66 | 9.73 | 4.92 | 2.75 | **3.88x** |
| Neoverse V3 | urls.10K | 23.36 | 21.19 | 10.61 | 5.70 | **4.10x** |

**Stream compression** (ms)

| CPU | Input | Snappier | Snappiest, 1 thread | 2 threads | 4 threads | 4 threads vs Snappier |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Neoverse N2 | html_x_4 | 14.40 | 12.02 | 6.46 | 4.13 | **3.48x** |
| Neoverse N2 | json_api.json | 13.51 | 12.19 | 6.43 | 3.52 | **3.83x** |
| Neoverse N2 | urls.10K | 25.19 | 22.62 | 11.88 | 6.94 | **3.63x** |
| Neoverse V3 | html_x_4 | 11.04 | 9.36 | 4.92 | 2.96 | **3.73x** |
| Neoverse V3 | json_api.json | 11.52 | 10.50 | 5.44 | 2.94 | **3.92x** |
| Neoverse V3 | urls.10K | 24.46 | 21.89 | 11.24 | 6.70 | **3.65x** |

**Stream decompression** (ms)

| CPU | Input | Snappier | Snappiest, 1 thread | 2 threads | 4 threads | 4 threads vs Snappier |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Neoverse N2 | html_x_4 | 6.42 | 4.28 | 3.46 | 2.27 | **2.83x** |
| Neoverse N2 | json_api.json | 6.13 | 4.24 | 2.76 | 1.69 | **3.64x** |
| Neoverse N2 | urls.10K | 10.41 | 7.35 | 4.69 | 3.45 | **3.02x** |
| Neoverse V3 | html_x_4 | 4.56 | 3.10 | 2.18 | 1.42 | **3.22x** |
| Neoverse V3 | json_api.json | 4.79 | 3.46 | 2.19 | 1.56 | **3.07x** |
| Neoverse V3 | urls.10K | 8.99 | 6.22 | 3.78 | 2.60 | **3.46x** |

**Stream decompression, small reads** (ms)

| CPU | Input | Snappier | Snappiest, 1 thread | 2 threads | 4 threads | 4 threads vs Snappier |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Neoverse N2 | html_x_4 | 6.13 | 4.11 | 3.56 | 2.20 | **2.78x** |
| Neoverse N2 | json_api.json | 5.93 | 4.12 | 3.01 | 1.93 | **3.08x** |
| Neoverse N2 | urls.10K | 10.35 | 7.24 | 5.19 | 3.55 | **2.92x** |
| Neoverse V3 | html_x_4 | 4.56 | 3.06 | 2.37 | 1.53 | **2.98x** |
| Neoverse V3 | json_api.json | 4.80 | 3.45 | 2.40 | 1.56 | **3.08x** |
| Neoverse V3 | urls.10K | 9.00 | 6.47 | 3.99 | 2.87 | **3.13x** |

## Checksum (CRC-32C)

The current code runs folding (`PMULL`) and the CRC32 instruction in one loop. Compared with the previous loop, which used only
the CRC32 instruction:

| CPU | Size | CRC32 instruction | Both in one loop | Speedup |
| --- | ---: | ---: | ---: | ---: |
| Neoverse N2 | 4 KB | 175 ns | 105 ns | **1.67x** |
| Neoverse N2 | 64 KB | 2.59 µs | 1.58 µs | **1.64x** |
| Neoverse V3 | 4 KB | 139 ns | 83 ns | **1.68x** |
| Neoverse V3 | 64 KB | 2.18 µs | 1.30 µs | **1.68x** |

## Reproduce

Run the manual workflow `.github/workflows/benchmark.yml` (`scripts/bench-ci.sh`), for example
`gh workflow run benchmark.yml -f classes='["Block","Messages"]'`. The job's output names the CPU it got.

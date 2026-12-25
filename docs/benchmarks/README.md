# Full benchmark results

AMD EPYC 7543 (Zen 3, AVX2), Ubuntu 22.04, BenchmarkDotNet 0.16 (medium job, in-process, one benchmark process per
physical core). Snappier 1.3.3 is the baseline; speedup is Snappier time / Snappiest time.
Every result is the best of two runs for each library, except the parallel ones, which are from a single run.

Generated with `scripts/bench-table.mjs` (tables) and `scripts/bench-charts.mjs` (the SVG charts in this folder) from
`scripts/bench-remote.sh` output.

## Raw blocks (`Snappy.Compress` / `Snappy.Decompress`, whole file)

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

## Whole corpus in one operation (all files)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| all files | 7.24 ms | 6.40 ms | **1.13x** | 7.27 ms | 6.40 ms | **1.14x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| all files | 2.76 ms | 1.77 ms | **1.56x** | 2.75 ms | 1.75 ms | **1.57x** |

## 256 different messages of each size, round-robin (time per message)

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

## Small messages (`Snappy`, first N bytes of the file)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| fireworks.jpeg 64 B | 109 ns | 71 ns | **1.54x** | 106 ns | 70 ns | **1.53x** |
| fireworks.jpeg 200 B | 226 ns | 170 ns | **1.33x** | 227 ns | 166 ns | **1.36x** |
| fireworks.jpeg 256 B | 289 ns | 223 ns | **1.29x** | 292 ns | 221 ns | **1.32x** |
| fireworks.jpeg 1024 B | 564 ns | 428 ns | **1.32x** | 539 ns | 417 ns | **1.29x** |
| fireworks.jpeg 4096 B | 773 ns | 608 ns | **1.27x** | 752 ns | 608 ns | **1.24x** |
| fireworks.jpeg 16384 B | 1.3 µs | 1.2 µs | **1.13x** | 1.3 µs | 1.2 µs | **1.15x** |
| fireworks.jpeg 65536 B | 2.4 µs | 2.2 µs | **1.09x** | 2.3 µs | 2.2 µs | **1.08x** |
| html 64 B | 92 ns | 57 ns | **1.62x** | 85 ns | 56 ns | **1.52x** |
| html 200 B | 170 ns | 118 ns | **1.44x** | 164 ns | 120 ns | **1.37x** |
| html 256 B | 188 ns | 129 ns | **1.46x** | 180 ns | 131 ns | **1.38x** |
| html 1024 B | 863 ns | 723 ns | **1.19x** | 850 ns | 715 ns | **1.19x** |
| html 4096 B | 3.2 µs | 3.0 µs | **1.07x** | 3.2 µs | 2.9 µs | **1.09x** |
| html 16384 B | 10.1 µs | 9.7 µs | **1.04x** | 10.1 µs | 9.6 µs | **1.05x** |
| html 65536 B | 32.0 µs | 31.7 µs | **1.01x** | 32.0 µs | 31.1 µs | **1.03x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| fireworks.jpeg 64 B | 94 ns | 32 ns | **2.91x** | 72 ns | 33 ns | **2.20x** |
| fireworks.jpeg 200 B | 138 ns | 90 ns | **1.53x** | 121 ns | 91 ns | **1.33x** |
| fireworks.jpeg 256 B | 155 ns | 107 ns | **1.45x** | 139 ns | 107 ns | **1.30x** |
| fireworks.jpeg 1024 B | 194 ns | 110 ns | **1.76x** | 179 ns | 110 ns | **1.62x** |
| fireworks.jpeg 4096 B | 358 ns | 163 ns | **2.19x** | 343 ns | 162 ns | **2.12x** |
| fireworks.jpeg 16384 B | 901 ns | 334 ns | **2.70x** | 879 ns | 330 ns | **2.67x** |
| fireworks.jpeg 65536 B | 3.4 µs | 1.4 µs | **2.50x** | 3.4 µs | 1.4 µs | **2.51x** |
| html 64 B | 81 ns | 37 ns | **2.19x** | 62 ns | 37 ns | **1.67x** |
| html 200 B | 84 ns | 28 ns | **2.94x** | 68 ns | 28 ns | **2.38x** |
| html 256 B | 88 ns | 29 ns | **3.04x** | 70 ns | 29 ns | **2.43x** |
| html 1024 B | 310 ns | 264 ns | **1.17x** | 292 ns | 261 ns | **1.12x** |
| html 4096 B | 1.4 µs | 1.4 µs | **1.01x** | 1.3 µs | 1.3 µs | **0.99x** |
| html 16384 B | 4.6 µs | 4.6 µs | **1.00x** | 4.5 µs | 4.6 µs | **0.97x** |
| html 65536 B | 15.6 µs | 15.5 µs | **1.01x** | 15.1 µs | 15.4 µs | **0.98x** |

**RoundTripArray**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| fireworks.jpeg 64 B | 263 ns | 150 ns | **1.75x** | 221 ns | 143 ns | **1.55x** |
| fireworks.jpeg 200 B | 454 ns | 331 ns | **1.37x** | 407 ns | 325 ns | **1.25x** |
| fireworks.jpeg 256 B | 550 ns | 406 ns | **1.35x** | 500 ns | 395 ns | **1.27x** |
| fireworks.jpeg 1024 B | 932 ns | 687 ns | **1.36x** | 887 ns | 677 ns | **1.31x** |
| fireworks.jpeg 4096 B | 1.7 µs | 1.3 µs | **1.25x** | 1.7 µs | 1.3 µs | **1.30x** |
| fireworks.jpeg 16384 B | 4.0 µs | 3.1 µs | **1.32x** | 4.1 µs | 3.0 µs | **1.40x** |
| fireworks.jpeg 65536 B | 13.2 µs | 8.3 µs | **1.59x** | 11.1 µs | 7.8 µs | **1.43x** |
| html 64 B | 234 ns | 141 ns | **1.66x** | 192 ns | 133 ns | **1.45x** |
| html 200 B | 330 ns | 209 ns | **1.58x** | 293 ns | 204 ns | **1.44x** |
| html 256 B | 366 ns | 230 ns | **1.59x** | 324 ns | 221 ns | **1.47x** |
| html 1024 B | 1.4 µs | 1.2 µs | **1.18x** | 1.3 µs | 1.1 µs | **1.15x** |
| html 4096 B | 5.2 µs | 4.9 µs | **1.05x** | 5.1 µs | 4.8 µs | **1.06x** |
| html 16384 B | 16.5 µs | 15.5 µs | **1.07x** | 16.1 µs | 15.2 µs | **1.06x** |
| html 65536 B | 53.7 µs | 49.8 µs | **1.08x** | 52.9 µs | 49.1 µs | **1.08x** |

## Streams (`SnappyStream`, whole file)

**Compress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 351 µs | 274 µs | **1.28x** | 355 µs | 269 µs | **1.32x** |
| events.ndjson | 902 µs | 719 µs | **1.26x** | 906 µs | 713 µs | **1.27x** |
| fireworks.jpeg | 23.7 µs | 12.6 µs | **1.88x** | 24.7 µs | 12.6 µs | **1.96x** |
| html_x_4 | 340 µs | 196 µs | **1.73x** | 336 µs | 203 µs | **1.65x** |
| json_api.json | 909 µs | 716 µs | **1.27x** | 917 µs | 714 µs | **1.28x** |
| urls.10K | 1.18 ms | 961 µs | **1.23x** | 1.18 ms | 966 µs | **1.22x** |

**Decompress**

| Input | Snappier (net10.0) | Snappiest (net10.0) | Speedup | Snappier (net11.0) | Snappiest (net11.0) | Speedup |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alice29.txt | 134 µs | 93.5 µs | **1.43x** | 132 µs | 92.9 µs | **1.42x** |
| events.ndjson | 446 µs | 251 µs | **1.78x** | 426 µs | 253 µs | **1.68x** |
| fireworks.jpeg | 19.2 µs | 8.5 µs | **2.27x** | 19.2 µs | 8.2 µs | **2.34x** |
| html_x_4 | 174 µs | 97.4 µs | **1.79x** | 171 µs | 97.1 µs | **1.76x** |
| json_api.json | 433 µs | 250 µs | **1.73x** | 428 µs | 253 µs | **1.69x** |
| urls.10K | 455 µs | 251 µs | **1.81x** | 441 µs | 251 µs | **1.76x** |

## Parallel compression and decompression (opt-in, 16 MB inputs)

The corpus files are repeated up to 16 MB; each input runs on its own 16 cores. "1" is single-threaded Snappiest.
With 8 and 16 threads the thread pool sometimes settles into a state that is up to 2x slower for a whole process, so
those columns vary more between runs. Streams are decompressed with 1 MB reads, or with 80 KB reads (what
`Stream.CopyTo` uses) in the "small reads" tables. With small reads, 2 threads are no faster than one.

**Block compression, .NET 10** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 12.13 | 9.03 | 4.73 | 2.48 | 1.29 | 0.71 | **17.0x** |
| json_api.json | 12.85 | 11.15 | 5.83 | 3.08 | 1.61 | 1.10 | **11.7x** |
| urls.10K | 26.27 | 22.91 | 11.98 | 6.11 | 3.15 | 1.62 | **16.2x** |

**Stream compression, .NET 10** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 14.40 | 9.64 | 5.70 | 3.07 | 1.54 | 1.34 | **10.8x** |
| json_api.json | 14.88 | 11.76 | 6.66 | 3.37 | 1.99 | 1.56 | **9.5x** |
| urls.10K | 28.40 | 23.71 | 13.35 | 6.83 | 3.79 | 2.35 | **12.1x** |

**Stream decompression, .NET 10** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 7.52 | 4.13 | 2.80 | 1.57 | 0.97 | 1.01 | **7.8x** |
| json_api.json | 7.80 | 4.09 | 2.92 | 1.69 | 1.75 | 1.37 | **5.7x** |
| urls.10K | 11.20 | 6.21 | 4.39 | 3.39 | 1.45 | 2.03 | **7.7x** |

**Stream decompression, small reads, .NET 10** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 7.52 | 4.07 | 4.43 | 3.65 | 2.00 | 1.70 | **4.4x** |
| json_api.json | 7.13 | 4.03 | 4.16 | 2.74 | 2.34 | 1.72 | **4.2x** |
| urls.10K | 11.15 | 6.10 | 6.29 | 5.22 | 2.75 | 1.84 | **6.1x** |

**Block compression, .NET 11** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 11.91 | 9.12 | 4.77 | 2.47 | 1.31 | 0.99 | **12.0x** |
| json_api.json | 12.81 | 11.14 | 5.85 | 3.06 | 1.60 | 1.49 | **8.6x** |
| urls.10K | 25.95 | 22.38 | 11.70 | 5.97 | 3.07 | 1.59 | **16.3x** |

**Stream compression, .NET 11** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 14.19 | 9.72 | 5.71 | 3.05 | 1.63 | 1.97 | **8.7x** |
| json_api.json | 14.80 | 11.66 | 6.49 | 3.85 | 2.06 | 2.31 | **7.2x** |
| urls.10K | 28.11 | 23.15 | 13.35 | 6.73 | 3.70 | 3.10 | **9.1x** |

**Stream decompression, .NET 11** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 7.46 | 4.11 | 3.15 | 2.00 | 1.51 | 1.59 | **4.9x** |
| json_api.json | 7.54 | 4.13 | 2.90 | 1.74 | 1.81 | 1.29 | **5.8x** |
| urls.10K | 11.00 | 6.24 | 4.54 | 2.80 | 1.47 | 1.61 | **7.5x** |

**Stream decompression, small reads, .NET 11** (ms)

| Input | Snappier | 1 | 2 | 4 | 8 | 16 | Best vs Snappier |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| html_x_4 | 7.46 | 4.06 | 5.31 | 3.29 | 1.90 | 3.10 | **3.9x** |
| json_api.json | 6.93 | 4.11 | 4.11 | 2.31 | 1.62 | 2.59 | **4.3x** |
| urls.10K | 11.01 | 6.13 | 6.97 | 5.16 | 2.48 | 2.71 | **4.4x** |

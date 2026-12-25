#!/usr/bin/env bash
# Runs one benchmark class on the current Linux or macOS machine, for GitHub-hosted runners (.github/workflows/benchmark.yml).
# Like bench-remote.sh: one in-process BenchmarkDotNet run per file, pinned to one core (Linux only), but one after another.
# Prints a table that bench-table.mjs can read; logs go to bench-results/.
#
# Usage: scripts/bench-ci.sh <Block|Stream|SmallBlock|Messages|Crc|Parallel> [BenchmarkDotNet job, default medium]
set -euo pipefail
cd "$(dirname "$0")/.."

FILES=(_)
case "${1:-}" in
  Block)      cls=BlockBenchmarks
              FILES=(alice29.txt asyoulik.txt fireworks.jpeg geo.protodata html html_x_4 kppkn.gtb lcet10.txt
                     paper-100k.pdf plrabn12.txt urls.10K json_api.json json_indented.json events.ndjson) ;;
  Stream)     cls=StreamBenchmarks; FILES=(alice29.txt fireworks.jpeg html_x_4 urls.10K json_api.json events.ndjson) ;;
  SmallBlock) cls=SmallBlockBenchmarks; FILES=(html fireworks.jpeg) ;;
  Messages)   cls=MessageMixBenchmarks ;;
  Crc)        cls=Crc32CBenchmarks ;;
  Parallel)   cls=ParallelBenchmarks; FILES=(json_api.json html_x_4 urls.10K) ;;
  *)          echo "Unknown benchmark class: '${1:-}'" >&2; exit 1 ;;
esac
JOB="${2:-medium}"
OUT="bench-results/$cls"
mkdir -p "$OUT"

dotnet build benchmarks/Snappiest.Benchmarks -c Release -v q -nologo >&2
PIN=()
# taskset does not exist on macOS, and parallel benchmarks need all cores
if command -v taskset > /dev/null && [[ "$cls" != ParallelBenchmarks ]]; then
  PIN=(taskset -c $(( $(nproc) - 1 ))) # the last core: interrupts mostly go to the first
fi

failed=0
for f in "${FILES[@]}"; do
  file="${f#_}"
  echo "$(date +%T) $cls $file" >&2
  BENCH_FILES="$file" BENCH_WARMUP="$file" ${PIN[@]+"${PIN[@]}"} \
    dotnet benchmarks/Snappiest.Benchmarks/bin/Release/net10.0/Snappiest.Benchmarks.dll \
    --filter "Snappiest.Benchmarks.$cls.*" --inProcess --job "$JOB" --artifacts "$OUT/$f" --exporters github \
    > "$OUT/$f.log" 2>&1 || true
  # BenchmarkDotNet can exit with 0 without results
  if ! ls "$OUT/$f"/results/*-report-github.md > /dev/null 2>&1; then
    echo "FAILED: $cls $file" >&2; tail -40 "$OUT/$f.log" >&2; failed=1
  fi
done

echo "### $cls (net10.0)"
echo
first=1
for md in "$OUT"/*/results/*-report-github.md; do
  [[ -e "$md" ]] || continue
  if (( first )); then sed -n '/^| Method/,$p' "$md" | sed -n '1,2p'; first=0; fi
  # These are x64 only and return immediately elsewhere
  sed -n '/^| Method/,$p' "$md" | tail -n +3 | grep -v '^$' \
    | { if [[ "$(uname -m)" == x86_64 ]]; then cat; else grep -vE 'Hybrid256|Folding256|Folding512' || true; fi; }
done
echo
echo '```'
{ lscpu 2>/dev/null || sysctl machdep.cpu.brand_string hw.ncpu; } | grep -E "^(Architecture|Vendor ID|Model name|CPU\(s\)|machdep|hw)" || true
[[ ! -e /proc/cpuinfo ]] || grep -m1 -E "^(flags|Features)" /proc/cpuinfo | grep -oE "\b(vpclmulqdq|avx512f|pmull|crc32|sve2|sve)\b" | sort -u | xargs echo "Features:" || true
echo '```'
exit $failed

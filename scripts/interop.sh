#!/usr/bin/env bash
# Exchanges data with real Kafka clients (through a real broker) and with Hadoop's codec, in both directions.
# Needs Docker, the .NET 10 SDK, Go, Python, and Java 17+ with Maven; GitHub's ubuntu runners have all of them.
#
# Usage: scripts/interop.sh [directory to save one compressed batch per client in]
# Env: KAFKA_IMAGE (default apache/kafka:latest), HADOOP_VERSION (default: the latest release)
set -euo pipefail

cd "$(dirname "$0")/.."
SAVE="${1:-}"
[[ -z "$SAVE" ]] || { mkdir -p "$SAVE"; SAVE="$(realpath "$SAVE")"; }
SOURCE="$PWD/tests/Snappiest.Interop"
WORK="$(mktemp -d)"
FAILED=()
trap 'docker rm -f snappiest-interop-kafka > /dev/null 2>&1 || true; rm -rf "$WORK"' EXIT

# Runs a step; a failure is reported at the end, so that one client doesn't hide the others
step() {
  local name="$1"; shift
  echo "--- $name"
  "$@" || { echo "FAILED: $name"; FAILED+=("$name"); }
}

# A small file for one batch, a large one for many batches and blocks
head -n 200 testdata/events.ndjson > "$WORK/small.txt"
cp testdata/events.ndjson "$WORK/large.txt"

echo "Preparing the clients..."
dotnet build "$SOURCE" -c Release -v q -nologo -o "$WORK/dotnet"
cp -r "$SOURCE/go" "$WORK/go"
(cd "$WORK/go" && go get github.com/IBM/sarama@latest github.com/twmb/franz-go@latest && go mod tidy && go build -o interop .)
python3 -m venv "$WORK/venv"
"$WORK/venv/bin/pip" install -q kafka-python python-snappy
HADOOP_VERSION="${HADOOP_VERSION:-$(curl -fsS https://repo1.maven.org/maven2/org/apache/hadoop/hadoop-common/maven-metadata.xml | sed -n 's|.*<release>\(.*\)</release>.*|\1|p')}"
mvn -q -B -f "$SOURCE/hadoop/pom.xml" -Dhadoop.version="$HADOOP_VERSION" dependency:copy-dependencies -DoutputDirectory="$WORK/jars"

NET=(dotnet "$WORK/dotnet/Snappiest.Interop.dll")
GO=("$WORK/go/interop")
PYTHON=("$WORK/venv/bin/python" "$SOURCE/python/interop.py")
HADOOP=(java -cp "$WORK/jars/*" "$SOURCE/hadoop/HadoopInterop.java")
KAFKA=(docker exec -i snappiest-interop-kafka)

docker run -d --name snappiest-interop-kafka -p 9092:9092 "${KAFKA_IMAGE:-apache/kafka:latest}" > /dev/null
for _ in $(seq 60); do
  "${KAFKA[@]}" /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:9092 --list > /dev/null 2>&1 && break
  sleep 1
done
"${KAFKA[@]}" /opt/kafka/bin/kafka-topics.sh --version

java_produce() {
  "${KAFKA[@]}" /opt/kafka/bin/kafka-console-producer.sh --bootstrap-server localhost:9092 --topic "$1" \
    --compression-codec snappy --batch-size 200000 --timeout 500 < "$2"
}

java_consume() {
  "${KAFKA[@]}" /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server localhost:9092 --topic "$1" \
    --from-beginning --max-messages "$(wc -l < "$2")" --timeout-ms 30000 > "$WORK/consumed.txt"
  cmp "$WORK/consumed.txt" "$2"
}

# The broker stores the batches as the client compressed them
log_segment() {
  local path
  path="$("${KAFKA[@]}" sh -c "ls /tmp/*/$1-0/00000000000000000000.log" | tr -d '\r')"
  docker cp -q "snappiest-interop-kafka:$path" "$WORK/$1.log"
}

for size in small large; do
  file="$WORK/$size.txt"
  for client in java librdkafka sarama franz python; do
    topic="$size-$client"
    "${KAFKA[@]}" /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:9092 --create --topic "$topic" --partitions 1 > /dev/null
    case "$client" in
      java)         step "$topic: produce" java_produce "$topic" "$file" ;;
      librdkafka)   step "$topic: produce" "${NET[@]}" produce "$topic" "$file" ;;
      sarama|franz) step "$topic: produce" "${GO[@]}" produce "$client" "$topic" "$file" ;;
      python)       step "$topic: produce" "${PYTHON[@]}" produce "$topic" "$file" ;;
    esac
    step "$topic: copy the log" log_segment "$topic"
    if [[ -n "$SAVE" && "$size" == small ]]; then
      step "$topic: read with Snappiest" "${NET[@]}" read-kafka "$WORK/$topic.log" "$file" "$SAVE/kafka-$client.bin"
    else
      step "$topic: read with Snappiest" "${NET[@]}" read-kafka "$WORK/$topic.log" "$file"
    fi
  done
done

# One batch may not be larger than the broker's limit of about 1 MB
"${KAFKA[@]}" /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:9092 --create --topic snappiest --partitions 1 > /dev/null
step "write a batch with Snappiest" "${NET[@]}" send snappiest "$WORK/large.txt"
step "read it with Java" java_consume snappiest "$WORK/large.txt"
step "read it with librdkafka" "${NET[@]}" consume snappiest "$WORK/large.txt"
step "read it with sarama" "${GO[@]}" consume sarama snappiest "$WORK/large.txt"
step "read it with franz-go" "${GO[@]}" consume franz snappiest "$WORK/large.txt"
step "read it with kafka-python" "${PYTHON[@]}" consume snappiest "$WORK/large.txt"

: > "$WORK/empty.txt"
for size in empty small large; do
  file="$WORK/$size.txt"
  step "Hadoop, $size: write with Hadoop" "${HADOOP[@]}" write-hadoop "$file" "$WORK/hadoop.snappy"
  step "Hadoop, $size: read with Snappiest" "${NET[@]}" read-hadoop "$WORK/hadoop.snappy" "$file"
  step "Hadoop, $size: write with Snappiest" "${NET[@]}" write-hadoop "$file" "$WORK/snappiest.snappy"
  step "Hadoop, $size: read with Hadoop" "${HADOOP[@]}" read-hadoop "$WORK/snappiest.snappy" "$file"
  [[ "$size" != empty ]] || continue
  step "Hadoop, $size: write with python-snappy" "${PYTHON[@]}" write-hadoop "$file" "$WORK/python.snappy"
  step "Hadoop, $size: read python-snappy's file" "${NET[@]}" read-hadoop "$WORK/python.snappy" "$file"
  step "Hadoop, $size: read with python-snappy" "${PYTHON[@]}" read-hadoop "$WORK/snappiest.snappy" "$file"
done

echo
if (( ${#FAILED[@]} )); then
  printf 'FAILED: %s\n' "${FAILED[@]}"
  exit 1
fi
echo "All clients agree."

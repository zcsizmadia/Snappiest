# Test data

The corpus files (`alice29.txt`, `asyoulik.txt`, `fireworks.jpeg`, `geo.protodata`, `html`, `html_x_4`,
`kppkn.gtb`, `lcet10.txt`, `paper-100k.pdf`, `plrabn12.txt`, `urls.10K`) are the standard Snappy benchmark set
from [google/snappy](https://github.com/google/snappy/tree/main/testdata). The `.snappy` files,
`baddata*.snappy` and `streamerrorsequence.txt` come from the
[Snappier](https://github.com/brantburnett/Snappier) test suite (BSD-3-Clause).

`json_api.json` (minified array of event records), `json_indented.json` (the first half of the same records,
indented) and `events.ndjson` (the same records, one per line) are synthetic, deterministic JSON generated for this
project to represent typical API, cache and message-queue payloads.

`framing/` holds data written by other programs:

- `java-*` and `hadoop-*`: `html` (and parts or repeats of it, see `KafkaHadoopStreamTests`) as written by
  snappy-java 1.1.10.7 (`SnappyOutputStream`) and Hadoop 3.4.1 (`SnappyCodec`, default configuration).
- `kafka-*.bin`: the compressed records of one Kafka batch each, as the client sent it to a broker. The messages are the
  first 200 lines of `events.ndjson` (librdkafka sent the first 6 in a batch of their own, which is not included).
  librdkafka and franz-go write a raw Snappy block; the Java client, sarama and kafka-python the snappy-java framing.
  `scripts/interop.sh <directory>` makes new ones.
- `s2-*`: 2.5 MB of generated data (see `SeekIndexTests`) as written by klauspost/compress s2 1.21.0 in its
  Snappy-compatible mode: `s2-index.bin` with its seek index at the end, `s2-flushed.bin` with blocks of 50001 bytes and
  its index in `s2-flushed.index`. `tests/Snappiest.Interop/s2index` makes new ones.

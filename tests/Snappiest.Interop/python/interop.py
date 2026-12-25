"""kafka-python, and python-snappy's Hadoop format: interop.py <action> <arguments>"""
import sys

action, args = sys.argv[1], sys.argv[2:]


def read(path):
    with open(path, "rb") as f:
        return f.read()


if action == "produce":
    from kafka import KafkaProducer

    producer = KafkaProducer(bootstrap_servers="localhost:9092", compression_type="snappy", linger_ms=500, batch_size=200_000)
    results = [producer.send(args[0], line) for line in read(args[1]).splitlines()]
    producer.flush()
    for result in results:
        result.get(timeout=30)
elif action == "consume":
    from kafka import KafkaConsumer

    expected = read(args[1]).splitlines()
    consumer = KafkaConsumer(args[0], bootstrap_servers="localhost:9092", auto_offset_reset="earliest", consumer_timeout_ms=30_000)
    for i, line in enumerate(expected):
        if next(consumer).value != line:
            sys.exit(f"FAILED: message {i} differs")
elif action == "write-hadoop":
    from snappy.hadoop_snappy import StreamCompressor

    with open(args[1], "wb") as f:
        f.write(StreamCompressor().compress(read(args[0])))
elif action == "read-hadoop":
    from snappy.hadoop_snappy import StreamDecompressor

    if StreamDecompressor().decompress(read(args[0])) != read(args[1]):
        sys.exit("FAILED: the data differs")
else:
    sys.exit("FAILED: unknown action " + action)
print("python", action, "ok")

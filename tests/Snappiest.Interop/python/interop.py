"""kafka-python, and python-snappy's Hadoop format: interop.py <action> <arguments>"""
import io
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
    from snappy.snappy import hadoop_stream_compress

    with open(args[0], "rb") as source, open(args[1], "wb") as target:
        hadoop_stream_compress(source, target)
elif action == "read-hadoop":
    from snappy.snappy import hadoop_stream_decompress

    output = io.BytesIO()
    with open(args[0], "rb") as source:
        hadoop_stream_decompress(source, output)
    if output.getvalue() != read(args[1]):
        sys.exit("FAILED: the data differs")
else:
    sys.exit("FAILED: unknown action " + action)
print("python", action, "ok")

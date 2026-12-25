// Produces and consumes with the two common Go clients: go run . produce|consume sarama|franz <topic> <file>
package main

import (
	"context"
	"fmt"
	"os"
	"strings"
	"time"

	"github.com/IBM/sarama"
	"github.com/twmb/franz-go/pkg/kgo"
)

var broker = []string{"localhost:9092"}

func check(err error) {
	if err != nil {
		fmt.Fprintln(os.Stderr, "FAILED:", err)
		os.Exit(1)
	}
}

func main() {
	action, client, topic := os.Args[1], os.Args[2], os.Args[3]
	data, err := os.ReadFile(os.Args[4])
	check(err)
	lines := strings.Split(strings.TrimSuffix(string(data), "\n"), "\n")

	switch action + " " + client {
	case "produce sarama":
		config := sarama.NewConfig()
		config.Producer.Compression = sarama.CompressionSnappy
		config.Producer.Return.Successes = true
		config.Producer.Flush.Frequency = 500 * time.Millisecond
		producer, err := sarama.NewSyncProducer(broker, config)
		check(err)
		var messages []*sarama.ProducerMessage
		for _, line := range lines {
			messages = append(messages, &sarama.ProducerMessage{Topic: topic, Value: sarama.StringEncoder(line)})
		}
		check(producer.SendMessages(messages))
		check(producer.Close())

	case "produce franz":
		producer, err := kgo.NewClient(kgo.SeedBrokers(broker...), kgo.DefaultProduceTopic(topic),
			kgo.ProducerBatchCompression(kgo.SnappyCompression()), kgo.ProducerLinger(500*time.Millisecond))
		check(err)
		var records []*kgo.Record
		for _, line := range lines {
			records = append(records, kgo.StringRecord(line))
		}
		check(producer.ProduceSync(context.Background(), records...).FirstErr())
		producer.Close()

	case "consume sarama":
		consumer, err := sarama.NewConsumer(broker, nil)
		check(err)
		partition, err := consumer.ConsumePartition(topic, 0, sarama.OffsetOldest)
		check(err)
		for i, line := range lines {
			select {
			case message := <-partition.Messages():
				compare(i, line, string(message.Value))
			case err := <-partition.Errors():
				check(err)
			case <-time.After(30 * time.Second):
				check(fmt.Errorf("no message %d", i))
			}
		}

	case "consume franz":
		consumer, err := kgo.NewClient(kgo.SeedBrokers(broker...), kgo.ConsumeTopics(topic),
			kgo.ConsumeResetOffset(kgo.NewOffset().AtStart()))
		check(err)
		ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
		defer cancel()
		for i := 0; i < len(lines); {
			fetches := consumer.PollFetches(ctx)
			check(fetches.Err())
			for _, record := range fetches.Records() {
				compare(i, lines[i], string(record.Value))
				i++
			}
		}

	default:
		check(fmt.Errorf("unknown arguments"))
	}
	fmt.Println(client, action+"d", len(lines), "messages")
}

func compare(i int, expected, actual string) {
	if expected != actual {
		check(fmt.Errorf("message %d differs", i))
	}
}

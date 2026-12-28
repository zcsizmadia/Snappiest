// Writes the s2 seek index samples in testdata/framing with github.com/klauspost/compress/s2.
//
// Usage, on a copy of this directory: go get github.com/klauspost/compress@latest && go run . <testdata directory>
package main

import (
	"bytes"
	"fmt"
	"os"
	"path/filepath"

	"github.com/klauspost/compress/s2"
)

const block = 64 << 10

// Highly compressible blocks of different compressed sizes: the start of "html", then zeros.
// SeekIndexTests.Content generates the same data.
func content(html []byte, blocks int) []byte {
	data := make([]byte, blocks*block)
	for i := 0; i < blocks; i++ {
		copy(data[i*block:], html[:i*331%2048])
	}
	return data
}

func check(err error) {
	if err != nil {
		panic(err)
	}
}

func main() {
	dir := os.Args[1]
	html, err := os.ReadFile(filepath.Join(dir, "html"))
	check(err)
	data := content(html, 40)

	save := func(name string, b []byte) {
		check(os.WriteFile(filepath.Join(dir, "framing", name), b, 0o644))
		fmt.Println(name, len(b))
	}
	describe := func(b []byte) {
		var index s2.Index
		check(index.LoadStream(bytes.NewReader(b)))
		fmt.Println(string(index.JSON()))
	}

	// The index is appended when the writer is closed
	var out bytes.Buffer
	w := s2.NewWriter(&out, s2.WriterSnappyCompat(), s2.WriterConcurrency(1), s2.WriterAddIndex())
	_, err = w.Write(data)
	check(err)
	check(w.Close())
	save("s2-index.bin", out.Bytes())
	describe(out.Bytes())

	// Flushes make blocks of different lengths, so the index has to store uncompressed offsets.
	// The index of the finished stream is kept in a separate file.
	out.Reset()
	w = s2.NewWriter(&out, s2.WriterSnappyCompat(), s2.WriterConcurrency(1))
	for i, n := 0, 50001; i < len(data); i += n {
		_, err = w.Write(data[i:min(i+n, len(data))])
		check(err)
		check(w.Flush())
	}
	check(w.Close())
	save("s2-flushed.bin", out.Bytes())
	index, err := s2.IndexStream(bytes.NewReader(out.Bytes()))
	check(err)
	save("s2-flushed.index", index)
	describe(append(out.Bytes(), index...))
}

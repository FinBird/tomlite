package main

import (
	"encoding/json"
	"fmt"
	"math"
	"os"
	"runtime"
	"time"

	"github.com/pelletier/go-toml/v2"
)

const goTomlVersion = "go-toml/v2 v2.4.3"

var benchSink uint64

func fastDigest(doc map[string]any) uint64 {
	acc := uint64(len(doc))
	for _, v := range doc {
		switch child := v.(type) {
		case map[string]any:
			acc += uint64(len(child))
		case []any:
			acc += uint64(len(child))
		default:
			acc++
		}
	}
	return acc
}

func applyEdit(doc map[string]any) error {
	app, ok := doc["app"].(map[string]any)
	if !ok {
		return fmt.Errorf("missing [app] table")
	}
	app["version"] = "2.1.0-patched"

	server, ok := doc["server"].(map[string]any)
	if !ok {
		return fmt.Errorf("missing [server] table")
	}
	server["port"] = int64(9443)

	cache, ok := server["cache"].(map[string]any)
	if !ok {
		return fmt.Errorf("missing [server.cache] table")
	}
	cache["cluster_mode"] = true
	return nil
}

func verifyEdit(raw []byte) error {
	var doc map[string]any
	if err := toml.Unmarshal(raw, &doc); err != nil {
		return err
	}
	if err := applyEdit(doc); err != nil {
		return err
	}
	out, err := toml.Marshal(doc)
	if err != nil {
		return err
	}
	var check map[string]any
	if err := toml.Unmarshal(out, &check); err != nil {
		return err
	}
	if check["app"].(map[string]any)["version"] != "2.1.0-patched" ||
		check["server"].(map[string]any)["port"] != int64(9443) ||
		check["server"].(map[string]any)["cache"].(map[string]any)["cluster_mode"] != true {
		return fmt.Errorf("edit-write round-trip mismatch")
	}
	return nil
}

func measure(op func() (uint64, error)) (int, []float64, uint64, error) {
	warmStart := time.Now()
	warmIters := 0
	var sink uint64
	for {
		n, err := op()
		if err != nil {
			return 0, nil, 0, err
		}
		sink += n
		warmIters++
		if warmIters >= 3 && time.Since(warmStart) >= time.Second {
			break
		}
	}

	estUs := float64(time.Since(warmStart).Microseconds()) / float64(warmIters)
	if estUs < 1 {
		estUs = 1
	}
	batch := int(math.Ceil(55000.0 / estUs))
	if batch < 1 {
		batch = 1
	}

	samples := make([]float64, 10)
	totalIters := 0
	for s := range samples {
		start := time.Now()
		iters := 0
		for {
			for i := 0; i < batch; i++ {
				n, err := op()
				if err != nil {
					return 0, nil, 0, err
				}
				sink += n
			}
			iters += batch
			if time.Since(start) >= 55*time.Millisecond {
				break
			}
		}
		elapsedNs := time.Since(start).Nanoseconds()
		samples[s] = (float64(elapsedNs) / 1000.0) / float64(iters)
		totalIters += iters
	}
	benchSink = sink
	return totalIters, samples, sink, nil
}

func main() {
	if len(os.Args) != 3 {
		fmt.Fprintln(os.Stderr, "Usage: go_bench <parse|edit-write> <file>")
		os.Exit(2)
	}
	track := os.Args[1]
	raw, err := os.ReadFile(os.Args[2])
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}

	var totalIters int
	var samples []float64
	var sink uint64

	switch track {
	case "parse":
		totalIters, samples, sink, err = measure(func() (uint64, error) {
			var doc map[string]any
			if err := toml.Unmarshal(raw, &doc); err != nil {
				return 0, err
			}
			return fastDigest(doc), nil
		})
	case "edit-write":
		if err = verifyEdit(raw); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		totalIters, samples, sink, err = measure(func() (uint64, error) {
			var doc map[string]any
			if err := toml.Unmarshal(raw, &doc); err != nil {
				return 0, err
			}
			if err := applyEdit(doc); err != nil {
				return 0, err
			}
			out, err := toml.Marshal(doc)
			if err != nil {
				return 0, err
			}
			return uint64(len(out)), nil
		})
	default:
		fmt.Fprintf(os.Stderr, "Unknown track: %s\n", track)
		os.Exit(2)
	}

	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}

	var sum float64
	for _, s := range samples {
		sum += s
	}
	meanUs := sum / float64(len(samples))
	var sq float64
	for _, s := range samples {
		d := s - meanUs
		sq += d * d
	}
	stdevUs := math.Sqrt(sq / float64(len(samples)-1))

	payload := map[string]any{
		"language":          fmt.Sprintf("Go (%s)", runtime.Version()),
		"library":           goTomlVersion,
		"track":             track,
		"bytes":             len(raw),
		"samples":           len(samples),
		"total_iters":       totalIters,
		"mean_us":           meanUs,
		"stdev_us":          stdevUs,
		"throughput_mb_s":   float64(len(raw)) / meanUs,
		"sink":              sink,
		"samples_us":        samples,
		"os":                runtime.GOOS,
		"architecture":      runtime.GOARCH,
	}
	enc := json.NewEncoder(os.Stdout)
	if err := enc.Encode(payload); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

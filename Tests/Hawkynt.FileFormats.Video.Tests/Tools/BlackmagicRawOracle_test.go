// Copy this independent fixture exporter into internal/core of braw-pack at
// 5a03fb465f4317b3876986992e218e47ff8d1595.
// BRAW_ORACLE_CLIP=/path/to/clip.braw BRAW_ORACLE_DIR=/path/to/output \
//   go test ./internal/core -run '^TestExportPngCrushOracle$' -count=1
// Set BRAW_ORACLE_LIMIT to a positive frame count for a smaller corpus.
// The default exports every frame. Output must not be redistributed without
// the source footage's permission. This file is not part of the managed library.
package core

import (
	"encoding/binary"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func TestExportPngCrushOracle(t *testing.T) {
	source := os.Getenv("BRAW_ORACLE_CLIP")
	output := os.Getenv("BRAW_ORACLE_DIR")
	if source == "" || output == "" {
		t.Skip("set BRAW_ORACLE_CLIP and BRAW_ORACLE_DIR")
	}
	if err := os.MkdirAll(output, 0755); err != nil {
		t.Fatal(err)
	}
	clip, err := OpenClip(source)
	if err != nil {
		t.Fatal(err)
	}
	defer clip.Close()
	count := clip.Frames()
	if value := os.Getenv("BRAW_ORACLE_LIMIT"); value != "" {
		limit, err := strconv.Atoi(value)
		if err != nil || limit <= 0 {
			t.Fatal("BRAW_ORACLE_LIMIT must be a positive integer")
		}
		if limit < count {
			count = limit
		}
	}
	if count == 0 {
		t.Fatal("clip contains no frames")
	}
	name := strings.TrimSuffix(filepath.Base(source), filepath.Ext(source))
	for index := 0; index < count; index++ {
		packet, err := clip.frame(index)
		if err != nil {
			t.Fatal(err)
		}
		_, brightness, blue, red, side, _, err := decodePlanes(packet, 1, planesAll)
		if err != nil {
			t.Fatalf("frame %d: %v", index, err)
		}
		raw := make([]byte, 2*(len(brightness)+len(blue)+len(red)))
		offset := 0
		for _, plane := range [][]uint16{brightness, blue, red} {
			for _, sample := range plane {
				binary.LittleEndian.PutUint16(raw[offset:], sample)
				offset += 2
			}
		}
		base := filepath.Join(output, fmt.Sprintf("%s-%06d", name, index))
		for extension, data := range map[string][]byte{".packet": packet, ".planes": raw, ".side": side} {
			if err := os.WriteFile(base+extension, data, 0644); err != nil {
				t.Fatal(err)
			}
		}
	}
	t.Logf("exported %d frames of %s", count, source)
}

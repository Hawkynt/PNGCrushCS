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
		base := filepath.Join(output, fmt.Sprintf("camera-%s-%06d", name, index))
		exportPngCrushPacket(t, base, packet)
	}
	t.Logf("exported %d frames of %s", count, source)
}


// TestExportPngCrushSyntheticOracle exercises the independent decoder on constructed
// packets even when a camera sample cannot be obtained. Expected output is calculated
// by braw-pack, not by the managed implementation or by its unit-test expectations.
func TestExportPngCrushSyntheticOracle(t *testing.T) {
	output := os.Getenv("BRAW_ORACLE_DIR")
	if output == "" {
		t.Skip("set BRAW_ORACLE_DIR")
	}
	if err := os.MkdirAll(output, 0755); err != nil {
		t.Fatal(err)
	}
	for _, v := range []struct {
		name string
		version, scale, height, tileHeight int
		widths []int
		vary bool
	}{
		{"v1-flat", 1, 0, 8, 8, []int{16}, false},
		{"v2-colour", 2, 5, 24, 16, []int{16, 32}, true},
		{"v1-scale", 1, 23, 16, 8, []int{32, 16}, true},
		{"v2-high-scale", 2, 255, 8, 8, []int{16}, true},
		{"v2-hd", 2, 0, 1080, 360, []int{640, 640, 640}, false},
	} {
		packet := pngCrushSyntheticPacket(v.version, v.scale, v.height, v.tileHeight, v.widths, v.vary)
		exportPngCrushPacket(t, filepath.Join(output, "synthetic-"+v.name), packet)
	}
}

func exportPngCrushPacket(t *testing.T, base string, packet []byte) {
	t.Helper()
	_, brightness, blue, red, side, _, err := decodePlanes(packet, 1, planesAll)
	if err != nil {
		t.Fatalf("%s: %v", base, err)
	}
	raw := make([]byte, 2*(len(brightness)+len(blue)+len(red)))
	offset := 0
	for _, plane := range [][]uint16{brightness, blue, red} {
		for _, sample := range plane {
			binary.LittleEndian.PutUint16(raw[offset:], sample)
			offset += 2
		}
	}
	for extension, data := range map[string][]byte{".packet": packet, ".planes": raw, ".side": side} {
		if err := os.WriteFile(base+extension, data, 0644); err != nil {
			t.Fatal(err)
		}
	}
	t.Logf("exported %s: %d bytes, %d samples", base, len(packet), offset/2)
}

// Construct packet framing and entropy from the published bitstream tables.
// The reference decoder, not a reconstruction formula here, determines the samples.
func pngCrushSyntheticPacket(version, scale, height, tileHeight int, widths []int, vary bool) []byte {
	const header = 0x100
	packet := make([]byte, 0x1300)
	binary.BigEndian.PutUint32(packet, header)
	copy(packet[4:], "bmdf")
	copy(packet[header:], "braw")
	packet[header+8], packet[header+9] = byte(version), byte(scale)
	rows := (height+tileHeight-1)/tileHeight
	packet[header+10], packet[header+11] = byte(len(widths)), byte(rows)
	width := 0
	for i, w := range widths {
		width += w
		binary.BigEndian.PutUint16(packet[header+0x40+2*i:], uint16(w))
	}
	binary.BigEndian.PutUint16(packet[header+12:], uint16(width))
	binary.BigEndian.PutUint16(packet[header+14:], uint16(height))
	binary.BigEndian.PutUint16(packet[header+16:], uint16(tileHeight))
	for i := 0; i < 96; i++ {
		binary.BigEndian.PutUint16(packet[0x1180+2*i:], uint16(8+i%17))
	}
	for x, w := range widths {
		for y := 0; y < rows; y++ {
			index := x*rows+y
			binary.BigEndian.PutUint32(packet[0x180+4*index:], uint32(len(packet)-header))
			var stream bitWriter
			count := (w/16)*(min(tileHeight,height-y*tileHeight)/8)
			for mb := 0; mb < count; mb++ {
				for block := 0; block < 4; block++ {
					if !vary {
						stream.put(0, 2) // DC zero
						stream.put(10, 4) // EOB
						continue
					}
					// Alternate signed DC deltas. AC at several scan positions,
					// including a long zero run and negative JPEG amplitude.
					delta := []int{0, 1, -2, 7, -8, 3}[(index+mb+block)%6]
					pngCrushWriteDc(&stream, delta)
					pngCrushWriteAc(&stream, (mb+block)%4, 1+block)
					if (index+mb+block)%2 == 0 {
						pngCrushWriteAc(&stream, 15, 0)
						pngCrushWriteAc(&stream, 0, -3)
					}
					stream.put(10, 4)
				}
				stream.put(uint32((index*37+mb*13)&255), 8)
			}
			stream.flush()
			packet = append(packet, stream.buf...)
		}
	}
	binary.BigEndian.PutUint32(packet[header+4:], uint32(len(packet)-header))
	return packet
}

func pngCrushWriteDc(stream *bitWriter, value int) {
	if value == 0 {
		stream.put(0, 2)
		return
	}
	magnitude := value
	if magnitude < 0 {
		magnitude = -magnitude
	}
	length := bitLen(int64(magnitude))
	stream.put(dcCodes[length], dcBits[length])
	if value > 0 {
		stream.put(1, 1)
		stream.put(uint32(value-(1<<(length-1))), uint8(length-1))
	} else {
		stream.put(0, 1)
		stream.put(uint32(value+(1<<length)-1), uint8(length-1))
	}
}

func pngCrushWriteAc(stream *bitWriter, run, value int) {
	if value == 0 {
		stream.put(zrlCode, zrlBits)
		return
	}
	magnitude := value
	if magnitude < 0 {
		magnitude = -magnitude
	}
	length := bitLen(int64(magnitude))
	stream.put(acEncCode[run][length], acEncBits[run][length])
	if value < 0 {
		value += (1<<length)-1
	}
	stream.put(uint32(value), uint8(length))
}

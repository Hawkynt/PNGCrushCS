# Mobotix MxPEG clip (.mxg)

Sources: [vendor frame layout](https://developer.mobotix.com/docs/mxpeg_frame.html), [MXF](https://developer.mobotix.com/docs/mxf.html), [audio](https://developer.mobotix.com/docs/audio.html), [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mxg.c) (LGPL-2.1-or-later, rung 1), [FATE sample](https://fate-suite.ffmpeg.org/mxpeg/m1.mxg).

* Clip consists of JPEG marker streams without HTTP framing. SOI (FFD8) through EOI (FFD9) inclusive is a video packet; length-bearing markers use a big-endian length including the length itself, not the marker. FF00 stuffing and restart markers do not delimit frames.
* COM (FFFE) payload beginning MXF contains a little-endian 64-bit timestamp at payload offset 8, microseconds since epoch. PTS and DTS are identical. Missing timestamps remain unknown; never inherit a timestamp from a damaged previous frame.
* COM MXM indicates a tile mask; absent mask and present DQT, DHT and SOF mark a standalone full frame. Conservatively mark masked or table-dependent frames non-key. The decoder owns the actual tile reconstruction and tables. SOF states picture dimensions; absent values remain unknown.
* APP13 (FFED) outside or inside frames carries 4-byte little-endian duration, 8-byte timestamp, then G.711 A-law mono 8000 Hz sample bytes. The managed reader emits audio in marker encounter order and preserves the surrounding video window exactly. FFmpeg can discard leading video bytes before an in-frame audio marker. Both streams use 1/1000000 time base; audio stream is declared even if empty, as FFmpeg does. No global frame rate, index, or duration is declared.
* Identify only a structurally reached MXF comment within a JPEG frame; plain JPEG is not a clip. Registry probing is limited to its standard header window; full opening can look further. Do not treat signatures inside length-delimited payloads as markers.
* Recover from invalid marker lengths by scanning again, discard unfinished frame on next SOI, and discard incomplete tails. Recovery of entropy corruption without structural markers belongs to the codec. Unknown comments and JPEG segments remain in packet bytes.
* Issue #1465 tracks the current container reader. The video packets can be supplied by the [MxPEG codec](../../Codecs/Mxpeg.md). HTTP live transport is a separate profile.

## Observable behaviour

Given a full frame followed by APP13 and a sparse frame, when demuxed, then exact byte windows, stream IDs, timestamps, duration and conservative keyframe flags are returned in order. Given a false marker inside a segment or stuffed entropy, then it cannot split the frame. Given an incomplete or damaged frame followed by a valid SOI, then the next complete frame is returned. Given generic JPEG bytes, then signature probing and opening reject them. Given a clip, then the registered container is read-only.


## Authoring clips and frame metadata

Write the complete first JPEG with quantization and Huffman tables,
geometry and an interleaved baseline scan. Place the `MXF` COM before
its scan and before any data that could displace format detection
outside the registry's peek window. Later packets can be full frames
or carry `MXM` masks and inherit the JPEG tables. Update the tables
and geometry together when replacing the reference frame.
Write SOI and EOI for every authored picture. Clip files concatenate
JPEG windows and optional audio markers without HTTP headers or an
index. [Mobotix frame and stream format](https://developer.mobotix.com/docs/mxpeg_frame.html).

The classic MXF comment payload is 64 bytes according to the public
SDK. Its fixed fields are as follows. Integer values are little-endian.

| Offset | Size | Classic MXF field |
| ---: | ---: | --- |
| 0 | 4 | ASCII `MXF` and a zero byte. |
| 4 | 4 | Packed version, image codec and 24-bit camera serial. In the classic declaration, the low byte allocates three bits to major, three to minor and two to codec. The SDK names codec 0 JPEG and codec 1 MxPEG. |
| 8 | 8 | Capture timestamp in microseconds since the Unix epoch. |
| 16, 20 | 4 each | DMA frame number and JPEG generation number. |
| 24 | 4 | Recording sequence number. The SDK declares 0–999999. |
| 28 | 4 | Last event time in epoch seconds in the classic record. |
| 32, 40 | 8 each | Left and right sensor zoom records. The SDK describes presence, monochrome state, offsets, crop sizes and zoom factors. Preserve the supplied packed values. |
| 48, 52, 56 | 4 each | Alarm subevent counter, JPEG coding time in microseconds and camera loop time in microseconds. |
| 60 | 4 | Rendering dimensions in the classic plot information. The declaration reserves eight bits followed by 12-bit width and height. |

The SDK's worked sample has a `00 43` COM length, leaving 65 bytes
for this payload. Preserve its extra byte. The first FATE recording
has a 229-byte MXF payload with a different version byte and the same
timestamp offset verified by the demuxers. Keep the rest of that
payload intact on timestamp edits. The classic field assignments need
separate evidence before applying them to this extended profile. The
recording also has a 1,946-byte camera text comment beginning
`#:M1IMG` and CRLF, and a 1,813-byte `MXM` comment. The latter starts
with the 12-byte tile header and 600 bytes of primary mask (80 × 60
bits). The first primary mask has all bits set. Preserve the surplus
1,201 bytes on a native repack. The wide comment data does not alter
the JPEG marker-length rules. [Classic MXF declaration](https://developer.mobotix.com/docs/mxf.html)
[Original FATE sample](https://fate-suite.ffmpeg.org/mxpeg/m1.mxg).

For new A-law packets write APP13 after EOI and before the next SOI.
Set the big-endian marker length to 14 plus the number of encoded
samples. The body begins with u32 duration in microseconds and u64
first-sample time in epoch microseconds, then the A-law samples.
Compute a regular 8 kHz block's duration from its sample count.
Retain supplied durations and start times when rewrapping camera
packets, whose clocks can drift. The maximum coded data in one
APP13 is 65,521 bytes. [Mobotix audio framing](https://developer.mobotix.com/docs/audio.html).

## Verification

- Nine vectors combine 64, 65 and 229-byte `MXF` payloads with
  audio absent, between JPEGs, or immediately after the sparse
  frame's SOI. The extended-length vector supplies opaque suffix
  bytes. Each file has a 32 × 16 JPEG, a sparse update of only the
  right 16 × 16 tile, and a repeat frame with an empty tile selection.
  The sparse vector uses an `MXM` header for two columns and one
  row and mask byte `40`. It writes one MCU using the inherited
  JPEG tables. The repeat uses mask zero and an empty scan.
- Both demuxers report the expected times for the packets they return. With
  out-of-frame audio, both preserve the exact video windows and
  the 160-byte and 320-byte A-law blocks. For the two smaller MXF
  profiles with in-frame audio, FFmpeg returns the bytes after
  APP13 as the video packet, excluding the leading SOI. It drops
  the whole sparse packet in the checked 229-byte in-frame vector.
  The managed reader preserves all 39 packet windows across the
  nine files, including those three in-frame variants.
- FFmpeg reconstructs every YUV sample of all three frames in
  the other eight vectors. The changed tile matches the new
  JPEG samples, the unselected tile retains its reference, and
  the repeat preserves the composite exactly. The FFmpeg n9.1
  demuxer can drop complete markers near a short EOF. Adding
  4,096 zero bytes after the last marker gives the checked vectors
  sufficient lookahead. This padding is used for FFmpeg checks.
  Native camera clips use the marker stream described above.

Native editor acceptance, editable extended MXF fields, and the
other extended mask bytes remain open.

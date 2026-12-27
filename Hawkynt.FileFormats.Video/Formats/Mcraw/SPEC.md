# MotionCam RAW (.mcraw) — version 3

## Evidence and scope

The format is defined here from the [MotionCam decoder](https://github.com/mirsadm/motioncam-decoder/blob/main/lib/include/motioncam/Container.hpp) and [reader](https://github.com/mirsadm/motioncam-decoder/blob/main/lib/Decoder.cpp), Apache-2.0 (rung 1). The [librempeg demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/mcrawdec.c) is GPL-3.0-or-later and an independent comparison target, not a source of implementation code. A [vendor sample](https://storage.googleapis.com/motioncamapp.com/samples/007-VIDEO_24mm-240328_141729.0.mcraw) is linked by the decoder README. It has not yet been downloaded or measured; its availability and coverage must be verified before claiming conformance.

## Container grammar

All integers are little-endian. The first eight bytes are ASCII `MOTION ` followed by byte 3. Items have a uint32 type and uint32 payload size, not including the eight-byte item header. The first item is type 3, UTF-8 JSON camera metadata. Preserve its original bytes (including unknown properties); camera calibration, CFA, black/white levels and matrices are not interchangeable with display RGB.

| Type | Payload |
| --- | --- |
| 0 | Terminal video index descriptor: uint32 magic 0x8A905612, uint32 entry count, int64 absolute offset to index entries; payload size 16 |
| 1 | Reserved video index data item; raw entries without an item header are used by the upstream regression fixture |
| 2 | Compressed Bayer frame; immediately followed by type 3 frame JSON |
| 3 | UTF-8 JSON object; frame metadata supplies width, height, compressionType, timestamp (decimal string or number) |
| 4 | Audio index: int64 count, int64 start timestamp in ms, followed by count offset/timestamp pairs |
| 5 | Interleaved signed 16-bit little-endian PCM |
| 6 | Optional audio metadata: int64 timestamp in ns |
| 7 | Float32 audio: interleaved little-endian IEEE float samples, followed like item 5 by an optional item-6 timestamp and listed in the item-4 index (hypothesis, see below) |
| `MTRM` (0x4D52544D) | Segment table of a trimmed or joined recording: JSON text, right after the camera JSON; written by trimming tools, not by MotionCam |
| 8/9 | Gyroscope index/data: uint32 version 1, uint32 count; index entries as above, data samples 24 bytes each |
| 10/11 | Optical image stabilization index/data: upstream DecoderAccelerometerTest.cpp records version 1, count, then 16-byte samples (int64 ns timestamp, float32 x/y pixel shifts) |
| 12/13 | Accelerometer index/data: same framing as gyro, version 1 |

The final 24 bytes are type 0 with size 16. The absolute index-data offset addresses the first entry, not its item header. Entries immediately precede the terminal descriptor; accept both bare entries (upstream DecoderTest.cpp) and a type-1 item wrapper, if present. Frame JSON timestamp is optional; the terminal index is authoritative and a supplied timestamp must agree. Audio index start timestamp is in ms. Audio index entries can contain zero even when type 6 has a nonzero timestamp (upstream DecoderAccelerometerTest.cpp); do not conflate them. Preserve the independent index timestamp in packet-private bytes when it differs from the adjacent timestamp. A missing adjacent timestamp remains absent. Validate index count against available bytes before allocating, and validate every referenced item and timestamp. Timestamp units are nanoseconds, without arbitrary epoch subtraction. Audio sample rate and channels are in camera JSON's extraData object. A frame's compressionType is 6 (legacy) or 7 (current); the bit-packing is specified below.

## Observable behaviour

- Given a valid indexed clip, when opening it, report its video geometry, frame count, nanosecond time base, audio geometry where present and camera JSON.
- Given a frame entry, when reading its packet, return the original compressed bytes and original frame JSON as packet-local metadata, with the indexed timestamp and independent-frame flag. Index-based lookup must not decode other frames.
- Given PCM chunks, return the exact bytes and timestamp when present. Missing timestamp is not zero.
- Given supported packets and original metadata, when muxing, emit matching items and reconstruct absolute indexes; a subsequent demux must return the same payloads, timestamps and metadata.
- Given unsupported versions, unknown item types, corrupt sizes, missing or inconsistent indexes, or unsupported stream mappings, refuse by name or documented InvalidDataException; never silently drop data or allocate based on unchecked counts.
- Given compression 6 or 7, decode to the original 16-bit Bayer samples; compare each mode with an independent decoder. Writing new sensor frames requires a verified lossless encoder, not RGB fabricated as sensor data.

## Validation gate

Synthetic fixtures are useful for framing and malformed inputs, but cannot demonstrate interoperability. Check the linked sample against MotionCam and librempeg, capture frame/audio hashes and packet/index observations, and have an external tool read writer output. Verify viewer playback, packet-copy save and supported conversion. Record tested versions and any named refusals in the package support notes. Until then this specification is a work in progress, not a conformance claim.

## Bayer payload (Apache-2.0 MotionCam RawData.cpp and RawData_Legacy.cpp)

Values are right-justified unsigned 16-bit sensor values, not display-scaled. Camera JSON uses the historically misspelled `sensorArrangment` (rggb, grbg, gbrg, bggr) and whiteLevel. A missing or unrecognised CFA phase is refused at picture decoding; packet copy does not need it. Preserve raw calibration separately. Significant precision is at least the bit length of the white level and actual samples.

Type 6: each row is padded to 32 sites. Each group consists of 16 even-column samples followed by 16 odd-column samples, independently packed. The two-byte header is big-endian: top nibble is the packing code, low 12 bits the additive reference. Codes 0–10 pack 16 unsigned deltas MSB-first at the stated width (code zero has no delta bytes). Codes 11–15 use sixteen big-endian ushort deltas. Interleave the two planes, crop the row to declared width, and add reference modulo 65536. Optional trailing decode-offset markers are not needed for a sequential decode. Reject truncated payloads.

Type 7: sixteen-byte header (uint32 encodedWidth, encodedHeight, bitsOffset, refsOffset, all little-endian). Encoded width is a multiple of 64, height a multiple of 4. Each 64x4 tile has four 64-value planes in CFA order: first 32 sites are the top row of that plane, next 32 are two rows below. The planes' packing codes and additive references live in two metadata streams at the header offsets. Each stream has a uint32 count (multiple of 64, covering all tile planes), then groups of 64 values with a big-endian nibble/reference header like type 6, but the delta layout below. Pixel plane data starts at byte 16. Crop to frame JSON dimensions; validate all lengths before reading or allocating.

For type 7, a group has eight lanes. For packing codes 1–6, values with indices lane + 8*g (g=0..7) are encoded in byte columns (each column contains eight lanes). Listed below are bit fields in a lane's byte columns, from least significant to most significant; notation g:a-b denotes bits a through b of value g:
- 1: column 0 = g0:0, g1:0, ... g7:0.
- 2: columns 0 and 1 contain four consecutive two-bit values each.
- 3: columns 0 and 1 contain g0:0-2,g1:0-2,g2:0-1 and g3:0-2,g4:0-2,g5:0-1; column 2 contains g6:0-2,g7:0-2,g2:2,g5:2.
- 4: four columns each contain two consecutive four-bit values.
- 5: columns 0..4 contain g0..4 low five bits, followed by g5:0-2, g6:0-2, g7:0-2, g5:3-4 + g7:3, g6:3-4 + g7:4, respectively.
- 6: columns 0..5 contain g0..5 low six bits; their remaining two bits hold g6:0-1,2-3,4-5 and g7:0-1,2-3,4-5, respectively.
- 7/8: 64 consecutive bytes, one per value. 9/10: two sets of four low-byte columns followed by one column holding the corresponding high two bits in consecutive two-bit fields. 11–16: 64 consecutive little-endian ushorts. Code 0 is all-zero delta.

MotionCam's mode-1 lane ordering is used (librempeg's scalar mode-1 reads a different order); no oracle agreement is claimed for that difference. Writing type 7 may choose any of the defined lossless representations, including wider codes when needed. References must fit the metadata header's 12-bit range or be encoded as metadata deltas. Do not invent camera calibration or convert display RGB to sensor data.

## Motion streams and packet representation

Gyro and accelerometer version-1 sample records are 24 bytes: int64 ns timestamp, float32 x/y/z, uint32 reserved. Gyro is rad/s; acceleration is m/s² including gravity. OIS version-1 sample records are 16 bytes: int64 ns timestamp, float32 x/y pixel shifts. Each data item starts with uint32 version and uint32 sample count, then exactly count records. Index items contain version/count and offset/timestamp pairs, where timestamp is the first sample in the chunk. The upstream gyro/accelerometer tests also permit sensor-only containers (zero video index entries). Expose each sensor as a distinct opaque data stream and preserve all raw chunk bytes, including reserved values, with the first sample timestamp. Validate indexes against chunk offsets and timestamps; regenerate on remux.

Packet-private data for PCM: when the adjacent timestamp exists, retain its 8 bytes; append another 8 bytes only if the independent audio index timestamp differs. When the adjacent timestamp is absent, retain the independent index timestamp as 8 bytes if it is not the default -1. The presence of packet PTS distinguishes the two 8-byte representations. Index timestamps are not substituted for missing packet timestamps. If geometry is absent in camera JSON, report unknown instead of guessing. Float audio item 7 is named in the upstream header (`AUDIO_DATA_F32`), and the reference decoder indexes it but plays only item 5. [telemetry-parser](https://github.com/AdrianEddy/telemetry-parser/blob/master/src/motioncam/mod.rs) (MIT OR Apache-2.0, rung 1) reads it as four bytes per sample and channel with the same trailing item-6 timestamp as int16 audio. Given item-7 chunks, expose a `fl32` stream (`pcm_f32le`, 32 bits) with the same timestamps and index handling as item 5, and remux them as item 7; a chunk that is not a whole number of interleaved float samples is invalid, and a recording that mixes items 5 and 7 is refused. This layout rests on that one reader: no recording with float audio was available, so it is a hypothesis to recheck against a real one.

Given an `MTRM` item right after the camera JSON, keep its JSON as the metadata entry `MotionCam segment table (MTRM)` and write it back at the same place on remux ([segment_table.rs](https://github.com/AdrianEddy/telemetry-parser/blob/master/src/segment_table.rs), MIT OR Apache-2.0); the table's own frame mapping is not checked.

The upstream frame list is sorted by timestamp, even when frames are written out of order. The single-video-stream packet walk follows that order for decoding and seeking; the all-stream walk retains physical file order for packet-copy remuxing.

## Encoding and viewing

Encode type 7 when the declared height is divisible by four; otherwise use type 6 with 32-site row padding and a zero terminator, since the upstream type-7 decoder writes complete four-row tiles. For playback derive the nominal frame rate from the span between minimum and maximum indexed timestamps. The viewer develops frames with the existing camera RAW renderer (black level, white level, Bayer phase, available as-shot neutral and first colour matrix); this is a display conversion, not the original sensor mosaic or a calibrated MotionCam colour-pipeline match. RGB output uses nominal constant frame timing, while packet-copy saving retains original timestamps. RGB input cannot be converted into authentic sensor data.

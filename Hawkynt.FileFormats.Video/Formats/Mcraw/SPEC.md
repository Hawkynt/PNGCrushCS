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
| 7 | Float32 audio (defined by the current header; timestamp/index behaviour needs verification) |
| 8/9 | Gyroscope index/data: uint32 version 1, uint32 count; index entries as above, data samples 24 bytes each |
| 10/11 | Optical image stabilization index/data; layout beyond item framing needs verification |
| 12/13 | Accelerometer index/data: same framing as gyro, version 1 |

The final 24 bytes are type 0 with size 16. The absolute index-data offset addresses the first entry, not its item header. Entries immediately precede the terminal descriptor; accept both bare entries (upstream DecoderTest.cpp) and a type-1 item wrapper, if present. Frame JSON timestamp is optional; the terminal index is authoritative and a supplied timestamp must agree. Audio index timestamps are in ns; the audio index start timestamp is in ms. Validate index count against available bytes before allocating, and validate every referenced item and timestamp. Timestamp units are nanoseconds, without arbitrary epoch subtraction. Audio sample rate and channels are in camera JSON's extraData object. A frame's compressionType is 6 (legacy) or 7 (current); the bit-packing for each must be specified separately from the corresponding RawData source before a codec is shipped.

## Observable behaviour

- Given a valid indexed clip, when opening it, report its video geometry, frame count, nanosecond time base, audio geometry where present and camera JSON.
- Given a frame entry, when reading its packet, return the original compressed bytes and original frame JSON as packet-local metadata, with the indexed timestamp and independent-frame flag. Index-based lookup must not decode other frames.
- Given PCM chunks, return the exact bytes and timestamp when present. Missing timestamp is not zero.
- Given supported packets and original metadata, when muxing, emit matching items and reconstruct absolute indexes; a subsequent demux must return the same payloads, timestamps and metadata.
- Given unsupported versions, unknown item types, corrupt sizes, missing or inconsistent indexes, or unsupported stream mappings, refuse by name or documented InvalidDataException; never silently drop data or allocate based on unchecked counts.
- Given compression 6 or 7, decode to the original 16-bit Bayer samples; compare each mode with an independent decoder. Writing new sensor frames requires a verified lossless encoder, not RGB fabricated as sensor data.

## Validation gate

Synthetic fixtures are useful for framing and malformed inputs, but cannot demonstrate interoperability. Check the linked sample against MotionCam and librempeg, capture frame/audio hashes and packet/index observations, and have an external tool read writer output. Verify viewer playback, packet-copy save and supported conversion. Record tested versions and any named refusals in the package support notes. Until then this specification is a work in progress, not a conformance claim.

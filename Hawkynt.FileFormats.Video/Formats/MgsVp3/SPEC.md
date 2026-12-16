# Metal Gear Solid: The Twin Snakes VP3 (MGSTS)

Scope: extracted GameCube movie files, not the surrounding game resource archive. The issue's writing policy is read-only: no new movie muxer or archive writer is promised.

## Layout

All integers are unsigned big-endian unless noted. FFmpeg's LGPL-2.1-or-later `libavformat/mgsts.c` is the primary reference; [MultimediaWiki](https://wiki.multimedia.cx/index.php/Metal_Gear_Solid_VP3) describes the extracted files but reverses the count/rate order relative to FFmpeg.

The first chunk occupies 80 bytes. Its 16-byte prefix has type 14 at offset 0, total chunk length 80 at offset 4, reserved data at offset 8 and payload length 52 at offset 12. The payload contains an approximate file length (not authoritative), eight unknown bytes, then frame count at absolute offset 28, IEEE-754 binary32 frames per second at 32, width at 36, height at 40, twelve unknown bytes, reversed FourCC at 56 (`13PV` for `VP31`). Remaining header bytes are opaque or alignment padding. Dimensions must be positive and fit Int32; the positive finite rate must be representable as an integer ratio. The FourCC is reversed into the normal registry tag; unrecognised codecs remain opaque.

Every following frame chunk has the same 16-byte prefix: type 14, total chunk length including prefix and padding, reserved word, payload length. The total is aligned to 16 bytes, and must cover the prefix and payload. The payload is exactly one coded frame; padding is not passed to the decoder. A zero-byte payload is retained as a non-key packet (VP3 can express an unchanged picture this way). No independent on-disk seek table is known: frame positions follow from walking chunk sizes. A declared count is metadata, but premature end before the declared count reports truncation; extra complete chunks can be scanned. For VP3 the high bit of the first frame byte distinguishes inter (1) from intra (0). Unknown codecs have no inferred key-frame flag. Frame ordinal is the PTS and DTS in inverse-frame-rate units, duration one. The declared stream duration is the frame count times the time base, exposed as metadata when it fits a TimeSpan.

## Observable behaviour

- Given a valid header and padded VP31 chunks, when the registry detects and reads them, then one video stream exposes dimensions, rate, count, and ordered packet slices with inferred timing and key flags.
- Given a zeroed signature, when probing, then the MGSTS reader does not claim it.
- Given a valid header and complete frames followed by a truncated or malformed chunk, when enumerating, then complete preceding packets remain available and an InvalidDataException reports the damage without allocation based on declared sizes.
- Given an unknown reversed codec tag, when demuxing, then its bytes and tag remain available, without an invented decoder.
- Given this read-only format, when querying the registry for muxing, then no writer is registered.

References: [FFmpeg mgsts.c](https://www.ffmpeg.org/doxygen/trunk/mgsts_8c_source.html), [sample corpus](https://samples.ffmpeg.org/game-formats/mgs1-vp3/). Real-file packet, frame and oracle comparisons are pending. Set `MGSTS_SAMPLES` to the directory containing the extracted `.vp3` samples; the oracle test requires FFmpeg and ffprobe on the same machine.

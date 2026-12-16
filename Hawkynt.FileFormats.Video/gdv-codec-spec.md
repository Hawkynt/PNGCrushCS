# Gremlin Digital Video (GDV)

## Contract

The codec accepts video streams tagged `0x29111994` (the native GDV container contract), `GDV ` (case insensitive), or with codec ID `gdv`. The stream supplies positive dimensions (at most 16,777,216 pixels as a defensive allocation limit), PAL8 depth, and optionally the initial 768-byte palette (RGB VGA components, as interpreted by FFmpeg). A packet begins with the four-byte little-endian flags word, without the container's 0x1305 marker or 16-bit payload size. A decoder owns one palette and a persistent indexed canvas per stream; output is RGB24 in display order. Six-bit palette components are shifted left by two, not bit-replicated.

The 4096-byte history preamble initially contains two copies of the 256 values each repeated eight times. Method 2 resets it to sixteen repetitions of each value. The low nibble selects the method:

| Method | Effect |
| --- | --- |
| 0 | Replace palette, retain indices |
| 1 | Replace palette and clear indices to zero (FFmpeg behavior) |
| 2 | Four MSB-first two-bit tags per byte: literal, long back-copy, skip (byte + 2), end |
| 3 | Retain indices and palette |
| 5 | Like method 2, except skip 0 ends, 255 reads a LE16 count, other skips advance count + 1; tag 3 is a short back-copy |
| 6 | Interleaved LSB-first 32-bit queue replenished with LE16 words; literal runs, unchanged runs, short/long LZ copies, pair repetitions and end marker |
| 8 | Method 6 with alternate long copies, including forward references into the previous canvas |

Methods 4, 7 and values above 8 are not defined by the reference decoder and are refused. Flags 0x10 and 0x20 halve coded width and height respectively. A scale change expands the previous canvas then subsamples its top-left pixels. Display dimensions never change. The upper 24 bits of flags give the initial output offset for methods 5, 6 and 8. Back-copies overlap sequentially; forward copies use the retained canvas. Reference decoder bounds are the complete canvas plus the preamble, not merely the scaled region. Input underflow and output/source overflow are rejected; explicit end markers may retain unchanged pixels. Empty packets repeat the previous image. Non-PAL8 formats are not documented sufficiently to decode.

## Container boundary

GDV starts with LE32 0x29111994, followed by 16-bit size ID, frame count, fps, sound flags, sample rate, image type, maximum packet size, two reserved/lossiness bytes, width, height. An initial palette follows. Each chunk has optional fixed-size audio followed by LE16 0x1305, LE16 payload length (excluding flags), flags and payload. PCM uses 8-bit unsigned or 16-bit little-endian samples; packed audio is Gremlin DPCM, not PCM. Fixed dimensions are available from the size ID if explicit dimensions are zero. The companion native container is tracked in #1273 (PR #1825); its video tag is 0x29111994 and its codec private data is the raw initial palette. No other container mapping is claimed without evidence.

## Encoder contract

The encoder emits self-contained key pictures (flag 0x40) using the stream's initial palette, method 2 (literal and distance-one overlapping runs), or method 6 (literal runs and distance-one overlapping runs of up to 276 pixels with interleaved control words). It chooses the shorter legal packet, refusing a picture whose compressed payload exceeds the native unsigned 16-bit packet limit. There is no scaling or frame prediction in the encoder. A supplied 768-byte palette is preserved exactly; source RGB colors outside that palette are refused rather than silently substituted. With no supplied palette, the encoder uses a deterministic RGB332 palette with VGA components: red and green levels 0,9,...,63 and blue levels 0,21,42,63. Nearest per-channel quantization bounds RGB24 differences to 18 in red/green and 42 in blue. Alpha is not stored. The palette is known before any picture is encoded, so DescribeStream can provide it to a muxer. Non-PAL8 requested output depth and invalid geometry are refused.

## Given / when / then

- Given a palette and index canvas, when a method 0 palette arrives, then the indices remain and the displayed colors change.
- Given a method 1 packet, when decoded, then all indices become zero and the palette changes.
- Given a method 2 packet with literal and overlapping copy, when decoded, then the copied indices repeat in display order.
- Given method 5 or 6/8 commands, when a skip or end marker arrives, then unpainted indices retain their previous values.
- Given half-width or half-height flags, when decoded, then pixels or rows duplicate to the original dimensions.
- Given a repeat packet, when decoded, then it returns the prior image, independent of later writes.
- Given truncated fields, an invalid method, or an out-of-range copy, when decoded, then a named data/unsupported exception is raised.
- Given RGB colors represented by the requested palette, when encoded and decoded from a fresh decoder, then every RGB sample is exact and the packet is a key picture.
- Given RGB colors not represented by the supplied palette, when encoding, then a named refusal occurs.
- Given no requested palette, when encoding RGB24, then the documented RGB332 error bound holds.
- Given a noisy 320x200 frame, when encoded, then a legal method 6 packet fits the native payload size. A compressible 1920x1080 picture also fits; uncompressible oversized pictures are refused.
- Given a native GDV file, when demuxed, then stream geometry, palette, timing and video/audio packet boundaries agree with the header.

## Provenance and verification

Reference: https://wiki.multimedia.cx/index.php/Gremlin_Digital_Video

Rung 1: https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/gdv.c (Konstantin Shishkov and Paul B Mahol, 2017) and https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/gdv.c (Paul B Mahol, 2017), LGPL-2.1-or-later. FFmpeg interprets palette order as RGB and method 1 as zero fill, unlike some wording on the wiki; use FFmpeg for the expected output.

Public corpus: https://fate-suite.ffmpeg.org/gdv/ (ace.gdv, chptr1.gdv) and https://samples.ffmpeg.org/game-formats/gdv/ (iplogo.gdv). Compare full RGB24 frames against FFmpeg, with zero tolerance. Constructed vectors cover command branches independently of corpus coverage. The writer is optional in issue #1272. The packet encoder described below does not depend on a native muxer; no independent verification is claimed until the oracle has run.

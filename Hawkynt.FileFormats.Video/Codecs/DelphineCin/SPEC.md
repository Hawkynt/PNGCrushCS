# Delphine Software CIN video (dsicinvideo)

## Packet contract

The native container has no FourCC. Use the internal tag `DSIV` or the explicit codec id `dsicinvideo`; never claim id Cinematic (`IDCV`). Native file probing and multiplexing belong to #1236. The four-byte packet prefix is palette layout (0 = consecutive entries starting at zero, 1 = indexed entries), unsigned little-endian palette count, then bitmap mode. Palette entries are BGR triples, preceded by an index for layout 1. Unmentioned entries retain their previous RGB values; initially black. Consecutive palettes cannot exceed 256 entries. The bitmap is stored bottom row first.

| Mode | Coding | Prediction |
| --- | --- | --- |
| 9 | RLE | independent |
| 34 | RLE | additive delta |
| 35 | nibble table then RLE | independent |
| 36 | nibble table then RLE | additive delta |
| 37 | nibble table | independent |
| 38 | LZSS | independent |
| 39 | LZSS | additive delta |

No separate raw mode is defined by the reference decoder or wiki; unknown modes are rejected. RLE: high-bit control repeats the next byte (control - 127) times; otherwise copy (control + 1) bytes (FFmpeg resolves the wiki's off-by-one). LZSS flags are read least-significant bit first; one means literal, zero means a little-endian word with distance (word >> 4) + 1 and length (word & 15) + 2. Overlap is intentional. The nibble table starts with 15 byte values; nibbles 0–14 select entries and 15 escapes the following two nibbles as a literal. For combined modes the intermediate output is capped at the picture size as in FFmpeg. Delta addition is modulo 256 against the previous picture, before palette expansion. Two alternating picture buffers preserve the unwritten tail for short RLE/LZ streams accepted by FFmpeg (at least floor(size/10) pixels); truncated operands and invalid offsets are rejected. The last run may be clipped to the picture boundary. Direct nibble frames must fill the picture. Empty packets repeat the previous displayed picture, or refuse before the first picture. A key frame with a complete palette and complete independent bitmap can be decoded in a fresh decoder.

The codec accepts positive dimensions up to the native unsigned 16-bit fields, with a managed safety limit of 16,777,216 pixels. Output is Indexed8, top-down, with a detached 256-entry RGB palette. Encoder writes mode 9, a complete palette for every frame, and marks every packet independent; accepts Indexed8 or opaque RGB24/BGR24 with at most 256 distinct colours, refusing other formats or colours rather than silently quantising.

## Behaviour scenarios

- Given a packet for any of the seven modes, when decoded, then indices match the expected bottom-up bitmap reversed into display order.
- Given a palette update and delta, when decoded, then unchanged palette entries persist, indices wrap modulo 256 and prior returned images do not change.
- Given a malformed prefix, palette, token or offset, when decoded, then a named exception is raised without committing the bad frame.
- Given an indexed or exactly representable RGB picture, when encoded then decoded, then RGB pixels agree exactly; a fresh decoder can start at any encoded packet.
- Given an encoded packet wrapped in a native CIN test fixture, when FFmpeg decodes it, then RGB24 agrees exactly.

## References

- https://wiki.multimedia.cx/index.php/Delphine_CIN
- https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/dsicinvideo.c (Gregory Montoir, LGPL-2.1-or-later, rung 1)
- https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/dsicin.c (same author/licence; packet layout)
- https://fate-suite.ffmpeg.org/delphine-cin/LOGO-partial.CIN
- https://samples.ffmpeg.org/game-formats/delphine_cin/

Corpus comparisons and production container/viewer integration remain unverified until the native container is available and the external checks run.

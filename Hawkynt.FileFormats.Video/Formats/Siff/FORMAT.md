# Beam Software SIFF (issue #1198)

## Contract

The reader recognizes SIFF followed at offset 8 by VBV1/VBHD, SOUN/SHDR or FCPK/FCHD. Chunk lengths are big-endian and all header fields and frame lengths are little-endian. The outer SIFF length is advisory (FFmpeg ignores it); the BODY length bounds the packet walk. No index is defined. Truncated frames are refused during enumeration, after intact frames have been returned.

VBHD is 32 bytes: version 1 (indexed) or 2 (RGB555), width, height, X/Y offsets, frame count (all 16-bit), audio bits and flags (one byte each), rate (16-bit), reserved bytes. The video clock is 12 fps as used by FFmpeg. Each BODY block starts with a 32-bit inclusive length and 16-bit flags. Bit 0 carries four motion bytes; bit 2 carries a 32-bit inclusive audio length followed by PCM; bits 3/4/5 denote picture, palette and duration. Emit audio first, then a Beam video packet containing flags, motion bytes and the remaining payload (FFmpeg packet layout). Audio timestamps count samples, picture timestamps count blocks. Only the first video packet is marked key; audio is independently decodable. Preserve header bytes as container-private data.

SHDR is eight bytes: 32-bit duration, 16-bit rate, 8-bit depth and flags (bit 0 stereo). BODY contains PCM. Emit at most one second per packet, preserving packed 12-bit samples as opaque coded audio; reject partial sample groups. For 8-bit mono the boundaries match FFmpeg.

FCHD is 16 bytes: flags, width, height, count (16-bit). Each BODY frame has a 16-bit size, audio size, duration, palette count; optional palette start and RGB triples, then audio, optional global motion (flag 0x2000) and picture. FCP is distinct from VBV1; preserve its native packet data rather than pretending it is the FFmpeg VB codec. FCP audio parameters and duration units are not established by the published header description; report unknown timing rather than inventing it.

## VB picture decoding

Version 1 has a persistent 256-entry RGB palette and 4x4 blocks. The two high bits of each control byte select the first block; the remaining pairs select the next three. Block types are skip, motion (zero vector means 16 literal indices), flat index and pattern. Pattern codes use the published 64 masks with low bit first; type 0 paints two colors, types 1/2 select previous-frame pixels or a new color, type 3 is invalid. The motion vector consists of signed four-bit X/Y components; the frame-wide signed 16-bit motion vector is added to it. Copy rows only when all four source pixels fit within the previous frame. The VBV1 packet is flags, optional motion, inclusive video chunk, inclusive palette chunk and any duration field. A palette count of zero means 256. Apply changes to the current frame before exposing it, retaining a snapshot for each returned picture. Refuse non-multiple-of-four dimensions and truncated opcodes. RGB555 and FCP picture decoding are not yet implemented.

## Observable behavior

- Given a valid VBV1 version 1 or 2 header and interleaved frames, when enumerated, then the stream descriptions and each audio/video payload, flags and timestamps are exposed.
- Given a SON file, when enumerated, then PCM groups and channel/depth metadata are preserved.
- Given FCPK, when enumerated, then frame boundaries and palette/motion payloads remain available.
- Given a damaged signature or truncated frame, when probed or enumerated, then it is rejected without reading outside the buffer; intact preceding frames remain available.

- Given a filled or literal indexed picture and a palette, when decoding, then every RGB pixel is expanded from that palette; subsequent skip blocks and palette-only updates preserve the intended indices.

## Limits and sources

Issue #1198 explicitly allows read-only for this legacy playback format. No writer or encoder is advertised; no external writer oracle claim is made. PXAN/PIM images are not video. RGB555 and FCP decoding are not implemented and must be refused by name, not silently substituted. FCP timing and packed 12-bit audio playback require independent verification.

- Rung 1: [FFmpeg siff.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/siff.c), copyright 2007 Konstantin Shishkov, LGPL-2.1-or-later; VBV1 version 1 packet layout and timing.
- [SIFF](https://wiki.multimedia.cx/index.php/SIFF) and [Beam Video](https://wiki.multimedia.cx/index.php/Beam_Video): additional variants.
- [FFmpeg sample corpus](https://samples.ffmpeg.org/game-formats/SIFF/) and [NihAV Game Tool](https://nihav.org/game_tool.html) are intended independent validation sources; not yet executed.

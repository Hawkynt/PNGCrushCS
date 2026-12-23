# Beam Software SIFF (issue #1198)

## Contract

The reader recognizes SIFF followed at offset 8 by VBV1/VBHD, SOUN/SHDR or FCPK/FCHD. Chunk lengths are big-endian and all header fields and frame lengths are little-endian. The outer SIFF length is advisory (FFmpeg ignores it); the BODY length bounds the packet walk. No index is defined. Truncated frames are refused during enumeration, after intact frames have been returned.

VBHD is 32 bytes: version 1 (indexed) or 2 (RGB555), width, height, X/Y offsets, frame count (all 16-bit), audio bits and flags (one byte each), rate (16-bit), reserved bytes. Version 1 uses the 12 fps clock of FFmpeg; version 2 uses millisecond ticks, with the explicit duration when present and a default of 80 ms (NihAV convention). Each BODY block starts with a 32-bit inclusive length and 16-bit flags. Bit 0 carries four motion bytes; bit 2 carries a 32-bit inclusive audio length followed by PCM; bits 3/4/5 denote picture, palette and duration. Emit audio first, then a Beam video packet containing flags, motion bytes and the remaining payload (FFmpeg packet layout). Audio timestamps count samples; version 1 picture timestamps count blocks, while version 2 timestamps accumulate frame durations. Only the first video packet is marked key; audio is independently decodable. Preserve header bytes as container-private data.

SHDR is eight bytes: 32-bit duration, 16-bit rate, 8-bit depth and flags (bit 0 stereo). BODY contains PCM. Emit at most one second per packet, preserving packed 12-bit samples as opaque coded audio; reject partial sample groups. Each three-byte group contains two 12-bit samples (AB CD EF corresponds to signed 16-bit words DAB0 EFC0 after expansion). A group is two mono samples or one stereo sample frame; packet boundaries must align to that group, including an odd number of stereo frames. For 8-bit mono the boundaries match FFmpeg.

FCHD is 16 bytes: flags, width, height, count (16-bit). Each BODY frame has a 16-bit size, audio size, duration, palette count; optional palette start and RGB triples, then audio, optional global motion (flag 0x2000) and picture. FCP uses inclusive frame size (including the two-byte prefix), milliseconds for picture timing with a default of 100 ms when duration is zero, and 22050 Hz unsigned mono PCM (NihAV conventions). Emit native video packets followed by the extracted audio packet when present, preserving the original native packet layout. Pass the FCHD flags to the decoder as two codec-private bytes.

## VB picture decoding

Version 1 has a persistent 256-entry RGB palette and 4x4 blocks. The two high bits of each control byte select the first block; the remaining pairs select the next three. Block types are skip, motion (zero vector means 16 literal indices), flat index and pattern. Pattern codes use the published 64 masks with low bit first; type 0 paints two colors, types 1/2 select previous-frame pixels or a new color, type 3 is invalid. The motion vector consists of signed four-bit X/Y components; the frame-wide signed 16-bit motion vector is added to it. Copy rows only when all four source pixels fit within the previous frame. The VBV1 packet is flags, optional motion, inclusive video chunk, inclusive palette chunk and any duration field. A palette count of zero means 256. Apply changes to the current frame before exposing it, retaining a snapshot for each returned picture. Refuse non-multiple-of-four dimensions and truncated opcodes. FCP uses the same indexed block coding, but its palette count and start are 16-bit and precede the audio and motion fields. RGB555 uses the same block controls and motion, with 16-bit little-endian colors (red bits 10–14, green 5–9, blue 0–4). If the palette flag is present, the palette chunk after the picture contains up to 256 little-endian RGB555 words starting at index zero, and picture colors are instead one-byte indices into that palette. Parse it before decoding the blocks. Prior-frame pixels are stored as RGB555 values, not indices.

## Writing

The muxer writes one VBV1 version 1 or 2 picture stream, one FCPK picture stream, or one SOUN
PCM stream. VB and FCP can carry PCM with the picture. It uses the original header bytes when
available, preserving offsets, reserved fields and header extensions. It writes the actual body
length, inclusive frame lengths and picture count. The SIFF size is the number of bytes after
the first eight. Fresh headers use the standard 32-, 16- or 8-byte layout. A fresh SOUN header states the PCM
sample-frame count. Remuxing SOUN keeps the original duration word.

VB PCM packets precede the picture packet they belong to. Insert their inclusive length and bytes
after the optional motion vector. Derive the audio flag from the inserted payload. Keep the
picture, palette, timing and other flag bits. For FCP, a PCM packet follows its picture packet.
If the native picture already includes that same PCM, preserve its bytes once. Insert PCM into a
fresh picture after the palette and before optional motion. Each FCP frame, including its length
word and inserted audio, must fit in an unsigned 16-bit field. FCP PCM is unsigned eight-bit mono
at 22050 Hz. VB and SOUN accept 8-, 12- or 16-bit PCM in mono or stereo.

## Observable behavior

- Given a valid VBV1 version 1 or 2 header and interleaved frames, when enumerated, then the stream descriptions and each audio/video payload, flags and timestamps are exposed.
- Given a SON file, when enumerated, then PCM groups and channel/depth metadata are preserved.
- Given FCPK, when enumerated, then frame boundaries and palette/motion payloads remain available.
- Given a damaged signature or truncated frame, when probed or enumerated, then it is rejected without reading outside the buffer; intact preceding frames remain available.
- Given native VB, FCP or SOUN packets in demux order, when muxed again, then the picture and PCM
  packets return unchanged. A duplicate FCP audio packet is stored once.
- Given a freshly encoded Beam picture and PCM for the same frame, when muxed, then the native
  picture and the original PCM can each be read through the SIFF demuxer.

- Given a filled or literal indexed picture and a palette, when decoding, then every RGB pixel is expanded from that palette; subsequent skip blocks and palette-only updates preserve the intended indices.

## Limits and sources

The [Beam picture encoder](../../Codecs/BeamVb.md) covers both VBV1 versions and FCPK. Packed 12-bit audio is kept as coded samples. Packed-audio playback and independent FCP timing verification remain open.

The public originals `FANT.VB`, `INTRO_B.VB` and `01THEME.SON` remux byte for byte. FFmpeg and the
managed decoder agree on all 356 pictures of the two VB clips. NihAV Game Tool reads all 15 pictures
in the five freshly muxed VB and FCP fixtures. The round-trip fixtures check PCM insertion and
extraction, and cover all six SON depth and channel combinations.

- Rung 1: [FFmpeg siff.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/siff.c), copyright 2007 Konstantin Shishkov, LGPL-2.1-or-later; VBV1 version 1 packet layout and timing.
- [SIFF](https://wiki.multimedia.cx/index.php/SIFF) and [Beam Video](https://wiki.multimedia.cx/index.php/Beam_Video): additional variants.
- [FFmpeg sample corpus](https://samples.ffmpeg.org/game-formats/SIFF/) and [NihAV Game Tool](https://nihav.org/game_tool.html) supply independent validation.
- Rung 2: [NihAV SIFF demuxer](https://github.com/Pheo/nihav/blob/main/nihav-game/src/demuxers/siff.rs) and [Beam decoder](https://github.com/Pheo/nihav/blob/main/nihav-game/src/codecs/beam.rs), AGPL (see project README). Used only to establish format facts, not copied or translated; extend the existing LGPL-derived block decoder independently.

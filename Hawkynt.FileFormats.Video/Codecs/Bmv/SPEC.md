# Discworld II BMV video

## Contract

The codec is PAL8, exactly 640 × 429, and takes the type byte followed by the record payload (no 24-bit record length). It accepts the BMVV tag or bmv_video codec id. The low two type bits identify inter (2) or intra (3). Skip counted audio (flag 0x20, count byte and 65 bytes per block) and commands (0x10, eight bytes with 0x80, otherwise ten). Flag 0x08 replaces the 256 RGB triplets; otherwise retain the palette. Flag 0x04 supplies a signed little-endian screen offset; otherwise intra uses -640 and inter uses zero. Offsets -639 through -1 walk backward, other offsets forward.

Read length codes from the low then high nibble of each code byte, retaining the unused high nibble across literal runs. A nibble below four contributes two low-order bits; the terminating nibble contributes four. Code low bit advances the cyclic operation by one plus that bit, from initial mode zero through copy (1), literal (2), and fill (3). Run length is (code >> 1) - 1. Copy reads the same persistent canvas at the signed offset (including a zero-initialized 640-byte guard row); literal consumes whole bytes; fill repeats the neighboring value. Preserve FFmpeg's reverse cursor convention (starts at the last pixel, writes before the cursor, fill reads cursor + 1, a literal is copied from the run-length bytes before the code cursor and the cursor then stands on the lowest of them). Return independent snapshots of indices and palette. Empty packets repeat the last frame only if one exists. Truncation, invalid dimensions, invalid runs and out-of-bounds accesses fail; failed packets do not alter reference state.

The writer emits independent forward intra frames with full RGB palette and a single literal run. Accept exact Indexed8 input with an opaque palette of 1–256 entries, padded to 256; refuse other pixel formats, transparency, invalid indices or dimensions. No quantization or invented AVI/MOV tags. Discworld III, legacy fixed-size audio blocks, and game-resource subtitle rendering are outside this codec.

## Behavior

- Given an indexed picture, when encoded and decoded on a fresh instance, then all indices and RGB colors match.
- Given a prior frame and palette, when decoding copy/fill/literal runs or a replacement palette, then indices and colors reflect those operations without mutating earlier snapshots.
- Given a negative offset above -640, when decoding, then the code and literal bytes are consumed backward, matching the reference decoder's cursor convention.
- Given invalid dimensions or truncated packet fields or runs, when decoded, then reject without changing the prior picture.
- Given a BMV stream carrying the emitted packets, when decoded by FFmpeg, then RGB24 matches the source exactly.

## Evidence

- https://wiki.multimedia.cx/index.php/BMV
- https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bmvvideo.c (rung 1, LGPL-2.1-or-later, Konstantin Shishkov, 2011)
- https://fate-suite.ffmpeg.org/bmv/SURFING-partial.BMV
- https://samples.ffmpeg.org/game-formats/bmv/

The writer is original. Real sample and oracle results must be recorded only after execution; the container and viewer integration depend on #1242 and #512.

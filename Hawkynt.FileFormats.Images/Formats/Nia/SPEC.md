# Naive Image Animation (NIA, `.nia`)

## Sources

- **Rung 3**: Wuffs' `doc/spec/nie-spec.md` (Nigel Tao), version 1, "NIA" section and its
  example file. No licence-compatible implementation of version 1 exists to take: Deark's
  (MIT) reads the earlier draft, whose frame header differs.
- Oracles: Wuffs' `test/data/animated-red-blue.nia` with its four per-frame `.nie` files, the
  dexvert samples `7r3_vpo_0.nia` (800×600, 16 frames) and `abydos.nia` (draft `'r'` order), and
  Deark 1.7.3 for frame extraction.

## Layout

All integers little-endian.

- 16-byte header: magic `6E C3 AF 41` ("nïA"), then the same 12 bytes as an NIE header
  (version `FF`, `'b'`, `'n'|'p'`, `'4'|'8'`, width, height); see `Formats/Nie/SPEC.md`.
- Zero or more frames, each:
  - `u64` cumulative display duration in flicks (705 600 000 per second), high bit clear,
    never decreasing;
  - a complete NIE image whose 12 configuration bytes equal the animation's;
  - zero padding to a multiple of 8 bytes (only 8-bit pictures with odd width and odd height
    need 4 bytes).
- 8-byte footer, `u32` loop count (0 forever) and `u32 0x80000000`. A `u64` with its high bit
  set is the footer and must be the last 8 bytes.

## Refusals

A missing or malformed footer, data after it, a frame whose NIE header differs from the
animation's, non-zero padding, a decreasing duration, a truncated frame. The frame count is
the file length divided by the frame size, so it is known before anything is allocated.

## Mapping

`ImageCount` is the number of frames; each converts to `Rgba32` or `Rgba64` like NIE. A file
with no frames is valid; asking it for its picture throws `InvalidOperationException`. A single
`RawImage` is written as one frame, duration 0, loop 0.

## Verified

The specification's example (French then Italian flag, 3×2, ten loops) decodes as it states and
rewrites byte for byte; Wuffs' `animated-red-blue.nia` frames equal its `.nie` files (test with
`NIA_CORPUS`); Deark extracts the frames this writer writes with the expected pixels (test with
`deark` on PATH).

## Not verified

The dexvert `abydos.nia` stores draft-format frame headers; its outer header reads, but the
frames are refused because they do not follow version 1.

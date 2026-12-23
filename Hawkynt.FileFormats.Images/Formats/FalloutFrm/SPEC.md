# Fallout FRM sprite

Issue #756. Fallout and Fallout 2 sprites: `.frm`, and `.fr0`–`.fr5` for sprites split into one file
for each rotation. Read and write. Frames are exposed as separate images.

## Provenance

Rung 1 for the layout: the fodev.net FRM description and the reading code of
[frm2png](https://github.com/rotators/frm2png) (MIT, bundled libfalltergeist-mini). The C# was
written from the layout. No code was converted, so there is no third-party notice. frm2png 0.1.5r,
built locally, is the oracle.

## Layout (big-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0x00 | u32 | version, 4 in released art |
| 0x04 | u16 | frames a second (the engine plays 10 where this is 0) |
| 0x06 | u16 | action frame |
| 0x08 | u16 | frames for each rotation |
| 0x0A | 6 × s16 | base x offset for each rotation |
| 0x16 | 6 × s16 | base y offset for each rotation |
| 0x22 | 6 × u32 | offset of each rotation's first frame in the frame area |
| 0x3A | u32 | frame area size |
| 0x3E | | frame area |

Each frame is u16 width, u16 height, u32 size (= width × height), s16 x and s16 y (the step from the
previous frame), then one palette index for each pixel, rows from the top. Rotations with equal
offsets share frames. Offsets must be non-decreasing.

The frame area is measured from the file's length. The declared size is ignored unless it is
negative: split rotation files repeat the six-file total, and some modding tools write 0.

## Palette

The palette is not in the file. The reader looks for a `.pal` with the sprite's own name, then
`color.pal` (any case of the three usual spellings) in the sprite's folder and up to four folders
above it, because art sits in `art/<type>/` below the data root. A palette is 256 × 3 bytes of 6-bit
components, expanded as `v << 2 | v >> 4`. Entries with a component above 63 are unmapped and read
as black. Without a palette, a grey ramp is used. Index 0 is transparent.

The writer quantizes to 255 colours plus transparent index 0 and writes a same-name `.pal`: the 6-bit
colours, then a 32768-entry RGB555 nearest-colour table that never maps to index 0, as `color.pal`
carries.

## Refused

- Versions other than 4.
- Zero frames, a negative frame area size and decreasing rotation offsets.
- A frame whose size is not width × height, or one that runs past the file. This check happens
  before any pixel buffer is allocated.

## Verification

- A synthetic two-rotation, two-frame sprite was rendered with frm2png. The indices it produced at
  fixed pixels are in the tests.
- A real 85 × 76 `RESERVED.FRM` with `color.pal` (from a public FRM viewer's sample set, not committed)
  decodes to the same transparency mask and the same 6-bit colours as frm2png renders.

## Unverified

- The engine's palette animation for indices 229–254 (frm2png draws fixed colours there). The reader
  shows the stored palette.
- The meaning of the per-rotation base offsets for placing frames (they are exposed but not applied).

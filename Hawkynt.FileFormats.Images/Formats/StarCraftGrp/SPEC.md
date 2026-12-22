# StarCraft / Warcraft II GRP sprite sheet

Issue #778. `.grp` sprite sheets from StarCraft (run-length frames) and Warcraft II (where frames
may be stored uncompressed). Read and write. Frames are exposed as separate images on the full
canvas.

## Provenance

Rung 1: [PyMS](https://github.com/poiuyqwert/PyMS) `FileFormats/GRP.py` (MIT), converted. The row
encoder vectors come from PyMS's own tests. PyMS, run locally, is the writer oracle. See
THIRD-PARTY-NOTICE.StarCraftGrp.txt.

## Layout (little-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | u16 | frame count |
| 2 | u16 | canvas width |
| 4 | u16 | canvas height |
| 6 | 8 × frames | x, y, width, height (u8 each), u32 frame offset |

In a run-length frame the offset points at `height` u16 row offsets, relative to the frame. Each
row is a sequence of codes:

- `0x80 | n`: n transparent pixels;
- `0x40 | n`: the next byte repeated n times;
- otherwise `n`: n literal bytes.

In an uncompressed frame the offset points at `height` rows of `width` bytes.

The reader tries the run-length reading first and uses the uncompressed reading only if a frame
fails to decode. For the uncompressed reading, the furthest frame must end exactly at the end of
the file. A box that reaches past the canvas is clipped to it, as the game and PyMS do.

The writer matches PyMS's `GRP.save` byte for byte. It computes each frame's bounds, reuses
identical frames and identical rows, and fails if a row offset exceeds 65535.

## Palette

There is no palette in the file. The reader takes a same-name `.pal` (768 bytes RGB) or `.wpe`
(1024 bytes RGBX) when one exists, and otherwise uses a grey ramp. Index 0 is transparent. The
writer quantizes to 255 colours plus transparency and writes a 768-byte `.pal` beside the sheet.

## Detection

The header has no signature, so `MatchesSignature` returns no answer. The format is chosen only for
`.grp` files that fully decode. MSX `.grp` (BSAVE, 0xFE) files are not decoded as GRP.

## Refused

- Zero frames, more than 2400 frames, a canvas side of 0 or above 256.
- A frame table, row table or frame data that runs past the file.
- Files that decode in neither layout. Validation runs without allocating frame buffers.

## Verification

- The PyMS `compress_line` test vectors.
- A synthetic 140 × 6 three-frame sheet, written with PyMS in compressed and uncompressed form. Our
  writer's output has the same SHA-256, and our reader recovers the frames.

## Unverified

- No real StarCraft or Warcraft II files were available.
- Warcraft II's uncompressed variant is supported only as PyMS describes it.

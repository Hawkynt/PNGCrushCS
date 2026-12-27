# Lytro light field package (`.lfp`, `.lfr`)

Issue #613. **Read-only.** The issue puts the writer out of scope, and a fabricated light-field
capture made from an ordinary picture would not be a Lytro file in any useful sense.

## Provenance

- **Rung 1, converted:** lfptools `lfpsplitter.c` (Nirav Patel, ISC licence in the file header) and
  the Light Field Toolbox `LFReadLFP.m` + `SupportFunctions/LFUnpackRawBuffer.m` (D. Dansereau,
  BSD-2-Clause). See `THIRD-PARTY-NOTICE.Lytro.txt`.
- **Rung 4:** J. Kučera, [The file format](http://optics.miloush.net/lytro/TheFileFormat.aspx), for
  the component magic, the version field and the 16-byte padding.
- **Oracle (rung 2 provenance, not copied):** imageio's `plugins/lytro.py` (BSD-2-Clause, but its
  header says it is partly based on GPL-3 python-lfp-reader, so it was only run, never read for
  code), and `exiftool` for the JSON metadata.

## Layout

```
package   89 'L' 'F' 'P' 0D 0A 1A 0A | u32 BE version (1) | u32 BE length (0)
section   89 'L' 'F' {M|C} 0D 0A 1A 0A | u32 BE version (0) | u32 BE length
          | name[80] "sha1-<40 hex>" zero-padded | data[length] | zero padding to 16 bytes
```

- `LFM` is the JSON table of contents. There is exactly one. It comes first in F01 files and last
  in Illum `.lfr` files, so sections are found by name and never by position. `LFC` is content.
- A section's name is the SHA-1 of its payload. `LytroSection.HashMatches` checks this. A mismatch
  is reported but does not cause a refusal: the references still resolve.
- The table of contents refers to sections through `…Ref` keys. The reader walks the whole JSON and
  sorts each reference by key and path:
  - `imageRef` under a `frame` whose data is not a JPEG/PNG: the raw sensor frame.
  - `metadataRef` / `privateMetadataRef`: the frame metadata and the serial numbers (kept verbatim).
    Inline `frame.metadata` objects are also accepted.
  - `modulationDataRef`: the Illum white image, unpacked like the raw frame.
  - any other `imageRef` whose data is JPEG or PNG: a preview page. These are Illum `thumbnails`
    and Desktop `accelerationArray…imageArray` focal-stack images.
  - `blockOfImages` (Desktop 2): `blockOfImagesRef` names an H.264 Annex B stream holding one
    picture per `metadataArray` entry (`width`, `height`, and `lambda` for a refocus stack or
    `coord.x`/`coord.y` for a parallax view); the enclosing acceleration entry's `type` says which
    (`com.lytro.acceleration.refocusStack`, `com.lytro.acceleration.edofParallax`). Access units are
    cut at an access unit delimiter, a parameter set or SEI after a slice, or a slice with
    `first_mb_in_slice` 0, and decoded with the repository's H.264 decoder in output order. The stack
    pictures are the last pages (8-bit 4:2:0), decoded on first access; a decode that does not yield
    exactly one picture per metadata entry is refused. Other representations and blocks without
    metadata are refused by name.
  - `imageRef` with `representation` `raw` under `depthLut`, `depthMap` or `confidenceMap`: a depth
    or confidence table of 20×20 or 330×330 little-endian floats, in table-of-contents order, with
    that key as its `Role`.
  - Only when the table of contents names no table: unreferenced content of exactly 20×20×4 or 330×330×4 bytes is a depth or confidence table of
    little-endian floats (lfpsplitter's rule for Desktop v1 and v2).
- Calibration payloads (`reconstructionFilterRef` PNG, hot pixel, geometry and aberration tables)
  are kept as sections and are not turned into pages.

## Raw frame

The frame metadata gives `image.width`/`height`. It also gives `pixelPacking`, `pixelFormat`
(black/white per CFA colour) and `mosaic.upperLeftPixel`, either directly under `image` (Illum) or
under `image.rawDetails` (F01). Unpacking follows `LFUnpackRawBuffer.m`, row-major:

| Packing | Layout |
|---|---|
| 12-bit big | 2 samples in 3 bytes: `a0 = b0<<4 \| b1>>4`, `a1 = (b1&15)<<8 \| b2` (F01) |
| 10-bit little | 4 high bytes, then 1 byte of 2-bit remainders, first sample in the lowest bits (Illum) |
| 16-bit little/big, 8-bit | plain |

Anything else (for example 14-bit) is refused by name. The tile is always `r,gr:gb,b`. The upper-left
pixel selects the phase: `b` gives bggr (F01), `gr` gives grbg (Illum), the same as LFReadLFP's
`DemosaicOrder`. The black levels are set per CFA position. `white.gr` gives the white level and
`whiteBalanceGain` r/gr/b gives the white balance. The Lytro camera-to-sRGB matrix is not passed on:
`CameraRawSensor.ColorMatrix` expects XYZ to camera. Page 0 is the sensor developed through the
shared `SensorRenderer` (RGB24). The exact samples remain on `LytroFile.Sensor`.

The light field itself is out of scope: no lenslet grid, white-image normalisation or refocus.

## Refused, by name

- Packages with no raw frame, picture, depth table or block of images.
- Unsupported packings. A raw frame without frame metadata. More than one LFM. Bad magic, unknown
  `LF?` types, truncated sections.
- Before allocating: a section must fit in the file, a frame side may not exceed 16384, and the
  raw section must hold `width × height × bits / 8` bytes.

## Verification

- Guitar.lfp (F01) and Ankylosaurus_&_Stegosaurus.LFR (Illum) from the imageio test corpus were
  compared locally. Their licence is unclear, so they are not committed. Every section's SHA-1
  name matches. The raw frames (3280×3280 12-bit, 7728×5368 10-bit) equal imageio 2.x's decode
  sample for sample: the SHA-256 of the uint16 samples is committed in `LytroTests`, which runs
  when `LYTRO_SAMPLES` names a folder holding the files. imageio's own spot values (for example
  Illum [14,32] = 0.100684 × 1023 = 103) agree. The Illum thumbnail page is 704×480 JPEG, the size
  the table of contents states.
- The synthetic packages in the tests cover 12-bit BE, 10-bit LE and 16-bit vectors, both
  table-of-contents generations, preview pages, a 20×20 depth table and every refusal.

- Lytro Desktop exports from python-lfp-reader's samples folder (GPL-3.0 repository, used locally
  only, not committed): `IMG_0001-stk.lfp` (Desktop 1: twelve 1080×1080 JPEG refocus pictures,
  20×20 depth table), `IMG_0002-dm.lfp` (Desktop 2: 330×330 depth and confidence maps) and
  `IMG_0002-stk.lfp` (Desktop 2: a 37-picture parallax block and an 11-picture refocus block in
  H.264 High profile with B-frames, plus the 330×330 depth table). Every SHA-1 name matches. Both
  H.264 blocks decode frame for frame to FFmpeg 9.1's yuv420p output (SHA-256 of all frames
  committed in `LytroTests`), and the frame counts equal the metadata entries. The depth values fall
  inside the stated `minLambda`/`maxLambda` (−20…11) as little-endian floats, which confirms the
  byte order.

**Unverified:** no `.calib`/`data.C.#` camera calibration package was available; their handling
follows the Kučera notes only, and the CRLF→LF fix-up he describes for them is not implemented.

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
  - `blockOfImagesRef`, or a `representation` of `h264`: an H.264 focal stack. It is counted but
    not decoded.
  - Unreferenced content of exactly 20×20×4 or 330×330×4 bytes is a depth or confidence table of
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

- Packages with only H.264 stacks (`-stk.lfp` from Desktop 2 and later): no H.264 decoder.
- Packages with no raw frame, picture or depth table.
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

**Unverified:** no Desktop focal-stack (`-stk.lfp`), depth (`-dm.lfp`) or `.calib`/`data.C.#` file
was available. Their handling follows lfptools and the Kučera notes only. The float byte order of
depth tables is assumed to be little-endian, because lfpsplitter reads them in host order on x86.
The CRLF→LF fix-up that Kučera describes for `.calib`/`data.C.#` packages is not implemented.

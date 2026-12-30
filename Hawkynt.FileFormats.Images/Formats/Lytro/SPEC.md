# Lytro light field package (`.lfp`, `.lfr`)

Issue #613. The managed registration reads captures and rendered packages.
Authoring takes the sensor planes, calibrated capture data, or rendered assets
that belong to the requested package profile.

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

- `LFM` is the JSON table of contents. There is exactly one. It comes first in F01 files
  and in the native `tnt --raw2lfp` Illum output. It comes last in the checked camera
  Illum `.lfr`, so resolve sections by name. `LFC` is content.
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


## Package authoring

All checked native profiles use container version 1 and section version 0.
The Lytro Desktop generation and JSON schema version are independent of the
wire header. Write the 16-byte package preamble and 96-byte section headers
shown above. The section length counts the payload only. Write the complete
payload and enough zero bytes to align the next section on 16 bytes, including
the last section. Hash the exact payload bytes with SHA-1, including a final
NUL if part of the JSON payload, and excluding alignment padding. Write the
ASCII name in lowercase hexadecimal, zero-filled to 80 bytes. A new picture
table uses one `LFM`; its name is calculated after all contained references
are finalized. Preserve original ordering and unknown bytes for an exact copy.
Use the matching native order when creating a named export profile.

Keep section identities and references together. A local payload edit
changes its section name and each corresponding local reference, including
references inside other metadata sections. Recalculate enclosing JSON names
after such edits. Preserve external references to a separate camera original,
derivation, pairing package, or companion stack. In older `-stk.lfp` and
`-dm.lfp` packages the frame references may exist only in the companion raw
capture. Likewise, a modern view-only export can refer to an original raw
plane and thumbnail that are outside that container. Requiring every such
reference to resolve within the current file would reject valid output.
Keep unknown JSON properties and auxiliary binary sections. Preserve padding,
names and any tolerated irregularities on an unchanged, byte-exact copy.

### F01 and Illum raw profiles

F01 uses table `version.major=1`, `version.minor=0` and
`picture.frameArray[].frame`. The usual order is table, sensor, public
metadata and private metadata. Preserve the native `provisionalDate` and
`thumbnailArray`, along with views and derivations. The 3280 × 3280 BGGR
sensor uses the two-sample BE 12-bit packing above, exactly 16,137,600 bytes.
The three local fields are `imageRef`, `metadataRef` and
`privateMetadataRef`.

Illum uses `frames[].frame` with `schema` in the
`http://schema.lytro.com/lfp/picture/<version>/picture_schema.json` family.
The checked camera profile uses picture schema 2.1.4 and puts the table
last. TNT's raw-to-package profile uses 2.1.6 and writes the table, public
metadata, private metadata and sensor in that order. Both use a
7728 × 5368 GRBG plane, exactly 51,854,880 bytes, using the four-sample LE
10-bit packing above. Write public `image.width`, `image.height`,
`image.pixelPacking`, `image.pixelFormat` and `image.mosaic` consistently
with the selected plane. F01 puts its corresponding packing, pixel format
and mosaic subobjects under `image.rawDetails`. Proprietary optics,
exposure, camera and private identity values come from the supplied source.
TNT's extracted public and private metadata from the fresh F01 and Illum
fixtures was unchanged except for the expected new `imageRef` in the table.

The checked Illum XRAW `.lfx` contains both the scene plane (`imageRef`)
and the camera's white/modulation plane (`modulationDataRef`) at the same
geometry and packing. `modulationDataMetadataRef` identifies the separate
calibration metadata. Keep it along with the camera's actual modulation
data, reconstruction filter, aberration and other corrections. The XRAW
has a 2.1.x table first and may also contain rendered views and caches.
Do not infer missing camera-pairing data from a different capture or from
the scene plane. Standalone `.calib` and `data.C.#` dialects remain open.

In the public
[`img00312.lfx` XRAW example](https://lightfield-forum.com/2015/06/lytro-illum-testbericht-nach-drei-wochen-nutzung-review/),
the table is 2.1.6 and contains 24 content sections. The two planes each
occupy 51,854,880 bytes. The entire native file reassembles exactly to
SHA-256 `61d34e7272bcc67ba90a092f75b29c83049821c1b8b7c03297715df837807264`.
The original modulation plane SHA-256 is
`ae6b4b6da5e7d0fd5f0eb0c35d7113bb293368941be5aa580c09a18bd5c2366f`.
XORing the byte at scene-plane offset 25,927,440 with 1 and updating its
name and reference produces package SHA-256
`cfb30e5652a7f1b23c3b3afc0e934068ea523b1fbd57f37c7773797912ade9ab`.
TNT extracted all scene bytes, whose SHA-256 is
`6d7e77ad9a529d01648c10ec371d922bbe56da6a99cc13e042b94a44d2dbe1ad`.
The rest of the calibration and view payloads in the package match the original.

### Desktop 1 and 2 processed profiles

For Desktop 1, use `picture.accelerationArray` with
`type=com.lytro.acceleration.refocusStack`. Store individual JPEGs, their
`imageRef`, `representation=jpeg`, dimensions and focal `lambda` in
the acceleration's `vendorContent.imageArray`. Keep that focal order
independent of physical LFC order. Encode the 20 × 20 little-endian binary32
depth table as `vendorContent.depthLut`, with `representation=raw`.
Keep `defaultLambda` and the displayed dimensions with the acceleration.

For Desktop 2, the `-dm.lfp` acceleration has
`type=com.lytro.acceleration.depthMap`, dimensions, `minLambda`,
`maxLambda` and separate `depthMap` and `confidenceMap` references under
`vendorContent`. Encode each 330 × 330 table as a packed sequence of
little-endian binary32 numbers. Do not normalize its values for export.
The `-stk.lfp` can contain one refocus block and one parallax block.
Each acceleration's `vendorContent.blockOfImages` contains the Annex B
`blockOfImagesRef`, `representation=h264` and an ordered `metadataArray`.
Use one entry for each actual picture in display order, with actual width
and height, refocus `lambda` or parallax `coord.x` and `coord.y`.
An H.264 block may contain reordered pictures. Keep the metadata paired to
presentation order, including for B-frames. The original profiles use
8-bit YUV420 High profile, and the independently authored blocks contained
parameter sets and access-unit delimiters.

### Modern Desktop view package

For an embedded 2.1.6 view acceleration, place the
`kind=edofWarp` object under `views[].accelerations[]`.
Keep `generator`, rendered pixel `width` and `height`,
`suggestedOverscan`, `pitchRatio`, `colorSpace`, and the sampled
`animationMoment` with that view. Preserve `recipe4`, annotations,
derivations, optional map transforms, and any supplied external references.
The native engine can also emit external asset paths. The verified embedded
profile uses hash references to LFCs.

| Images | Representation | Layout |
| --- | --- | --- |
| JPEG | `jpeg` | `perImage` holds one `imageRef` and `perspective.u/v` for every view. The checked frames are RGB output from JPEG. |
| PNG | `png` | Same index structure. The checked files store 8-bit RGBA PNGs. |
| TIFF | `tiff` | Same index structure. The checked files store four unsigned 16-bit samples per pixel, RGB photometric and uncompressed strips. |
| AVC | `H.264` | One `blockOfImagesRef` names the Annex B stream. The ordered `perImage` elements carry only `perspective.u/v`, one per output picture. |

The depth raster has its own width and height in `depthMap`, with
`minLambda`, `maxLambda`, `representation` and a local `imageRef`.
It can have dimensions different from the image array. The vendor schema
defines the optional `mapToImage` with an origin and two pixel-step
vectors for mapping depth coordinates into normalized image coordinates.

| Depth representation | Wire encoding |
| --- | --- |
| `packedFloat` | Row-major little-endian binary32 lambda values. |
| `pngEncodedByte` | An 8-bit grayscale PNG of codes 0 through 255. |
| `bmpEncodedByte` | A 24-bit BMP with the same code in R, G and B. Use normal BMP row alignment and orientation. |
| `packedEncodedByte` | Schema-defined raw bytes, using the same numeric range. Native creation was not exercised. |

For a finite nonconstant depth plane, map 0 to `minLambda` and 255 to
`maxLambda`. A forward quantizer matching the checked PNG and BMP files
is `scale = f32(255 / f32(maxLambda - minLambda))`, followed by
`clamp(floor(f32(f32(value - minLambda) * scale) + 0.5), 0, 255)`.
Here `f32` rounds to IEEE binary32. The receiver maps the stored byte
linearly back over the same lambda interval. Confidence byte representations
map 0–255 to 0–1 by the vendor schema. Constant depth ranges and modified
confidence records still need native writer vectors.

Using the calibrated XRAW above, TNT created all nine JPEG/PNG/TIFF
combinations with float/PNG/BMP depth. The command used
`--lfp-in img00312.lfx --lfp-out output.lfp --imagerep <image> --depthrep <depth>
--width 128 --height 96 --focus -0.5 --focus 0.5`.
Each file reassembled byte-for-byte, with seven 128 × 96 views.
All used one 541 × 376 depth plane, with lambda bounds
`-14.519548416137695` and `9.880919456481934`.
The packed float SHA-256 is
`9aa31c21075007a6c1ee13bcb6142d5b08b7d08d1f0c946da326b2d3faa07b0b`.
All 203,416 decoded PNG and BMP depth bytes matched the quantizer.
Their SHA-256 in top-down pixel order is
`bcd658e0a579556cb255061d18c89cf3ab317847899b1050b6d8f2628486f791`.

TNT advertises H.264 but reports that its H.264 library is disabled.
Independent H.264 outputs combined with all three depth representations
satisfy the shipped 2.1.6 schema's `edofWarp` definition. FFmpeg decoded
each packet stream to seven pictures in the indicated order, with
SHA-256 of the decoded YUV420 bytes in Y, U, V order
`8c6123420d5b5af8831eb0ac595fec713252b34637c291247b9ced13d0f4edc4`.
This establishes the framing and payload interpretation. Vendor Desktop
playback of independently authored modern H.264 packages remains open.

### Acceptance vectors

The [Lytro Power Tools 1.0.0b0 distribution](https://optics.miloush.net/lytro/theresources.aspx)
contains TNT 2.0, LFE 21.000000 and the corresponding public, private and
picture JSON schemas. The SHA-256 of `tnt.exe` is
`6279cd2d5252217af6153b609444bf5865cb10b2b094768a29787d8a9d9399cd`.
In the vendor tool, `--lfp2raw --lfp-in input --raw-out pixels.raw`
extracts the packed plane and its accompanying TXT metadata.
`--raw2lfp --raw-in pixels.raw --lfp-out capture.lfr` consumes that pair.
These operations were checked in an isolated Wine prefix. The vendor parser
extracted every byte from the three freshly assembled raw packages below.

For the synthetic plane use `(19*x + 103*r + ((x*r) mod 91)) mod 2^bits`
with `r = y mod 16`, and the respective native geometry. Use the full
original camera or TNT template. Change only the raw plane and the affected
table reference and section names.

| Package | File SHA-256 | Vendor-extracted sensor SHA-256 |
| --- | --- | --- |
| F01 12-bit BE | `5b05860245780c60d07a463621b445d996651093b2fe252ec2d6fcbb7e5078dc` | `b1069e4f1d0a0420884b150e97db10a6c03ab76c0ccfec49bb436e1f57c72861` |
| Illum camera 10-bit LE | `f2ca6e332db0ac97013248a3e9c4332d0b9c909c27917e252e5b614f1fcdc278` | `81c3eb2b40fabf287e1ada6285de7bcf8e91b6c0a9c0b90b1ecdbde0d57b19de` |
| Illum TNT 10-bit LE | `5050715ae54e5f7829cd8d8f86c66dde573ae2861e54f67d6b224e2f6925191b` | `81c3eb2b40fabf287e1ada6285de7bcf8e91b6c0a9c0b90b1ecdbde0d57b19de` |

Fresh frame stacks use native table structures from the
[Python LFP sample packages](https://github.com/behnam/python-lfp-reader/tree/d1a5081008ea6379b3ad8f340db3bf442e8cc0e1/samples).
The independently built
[`lfpsplitter`](https://github.com/nrpatel/lfptools/tree/1204b0c840d6b96c4d600d3ce747efb926f70d46)
extracted every JPEG and H.264 block without changes. It recovered every
value of the two depth/confidence tables. FFmpeg decoded the independent
H.264 blocks to 3 and 4 pictures, respectively, in presentation order.

| Package | File SHA-256 |
| --- | --- |
| Desktop 1, three 16 × 16 JPEGs and 20 × 20 lookup table | `26ec196202d36a9e3a79efd74d70ade7cb13f2cfd46f8b8fa0171f810f5a71d4` |
| Desktop 2, two 330 × 330 float tables | `b9404b7b572259b085b80407505a4c58d09758105bf16d4ef770b8a8c36ece53` |
| Desktop 2, two 32 × 32 H.264 blocks and 330 × 330 depth table | `b2013041ce8a6e7311bbc6988059ed21b62efe8ab11ffd78bcf28aad0e6b9038` |

The [imageio F01 and Illum originals](https://github.com/imageio/imageio-binaries/tree/master/images),
the TNT raw-to-package output and all three original Desktop companions
reassembled byte-for-byte, with their original payload order and names.
Original Desktop application import of those fresh processed variants
remains to be established.

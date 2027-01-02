# HEIF: uncompressed, JPEG 2000 and H.266 items, and image sequences

This note covers what was added on top of the HEVC/AVC still-image reader: ISO/IEC 23001-17
uncompressed items, ISO/IEC 15444-16 JPEG 2000 items, H.266 items and ISO/IEC 23008-12 clause 7
image sequences. Pixels leave the reader as RGB24 in every case; alpha and samples deeper than 8 bits
are reduced (alpha dropped, deeper samples keep their top 8 bits, shallower ones are scaled to
full range).

## Uncompressed items (`unci`, ISO/IEC 23001-17)

Sources: ISO/IEC 23001-17:2024 and Amd 2 (generic compression) as described in libheif's
`libheif/codecs/uncompressed/` at revision 12a259a5 (LGPL-3.0, rung 1: converted, see
THIRD-PARTY-NOTICE.libheif.txt).

* Properties: `uncC` (version 0: per-component index, bit depth minus one, format, alignment;
  sampling type, interleave type, block size, block flags, pixel size, row align, tile align,
  tile columns/rows minus one. Version 1: one of the profiles `rgb3 rgba abgr v308 v408 i420 nv12
  nv21 yu22 yv22 yv20`), `cmpd` (component types; 0x8000+ carry a URI), `cmpC` (compression
  `defl`, `zlib`, `brot`, unit type) and `icef` (unit offsets/sizes, offset code 0/2/3/4/8 bytes,
  size code 1/2/3/4/8 bytes).
* Interleaves: component (0), pixel (1), mixed (2, chroma pairs after the luma plane), row (3),
  tile-component (4). Sampling 4:4:4, 4:2:2, 4:2:0. Pixel, row and tile alignment are counted from
  the start of the pixel, row and tile as libheif does. Tiling divides the item evenly.
* Colour: R/G/B components as is; Y/Cb/Cr through the item's `colr` nclx, or BT.601 full range
  (libheif's default) when there is none; monochrome or Y alone as grey.
* Refused by name: blocks (`block_size` and its flags), multi-Y interleave (5) and 4:1:1, signed,
  float and complex formats, components deeper than 16 bits, little-endian components wider than
  8 bits, palette, filter-array, depth/disparity-only and CMYK component sets.
* Sizes: the tile data sizes and the decompressed total are computed in 64 bits and checked
  against the payload before any plane is allocated; decompression is streamed with the expected
  size as its limit.
* Writing: 8-bit RGB, component interleave, `uncC` version 0 with `cmpd`, brand `mif1`.

Verification: all 85 unci and generic-compression files of libheif's tests/data were decoded by
a local libheif 1.23.7 `heif-dec` built with WITH_UNCOMPRESSED_CODEC. 77 match exactly; the 5/6-bit
and 16-bit ones differ by at most 1 and 2 levels, which is ImageMagick's rounding of libheif's
PNG, not the sample walk. That `heif-dec` reads the writer's files to exactly the source.

## JPEG 2000 items (`j2k1`, ISO/IEC 15444-16)

Sources: ISO/IEC 15444-16:2021 as described in libheif's `jpeg2000_boxes.cc` (structure only,
nothing converted); the codestream is decoded by this library's JPEG 2000 decoder, including
HTJ2K code-blocks.

* Brand `j2ki`, item type `j2k1`, header property `j2kH` with optional `cdef` (channel order),
  `cmap`/`pclr` children. The codestream's SIZ extent must agree with `ispe` before decoding.
* Refused by name: `pclr` palettes.
* Components: libheif treats the three components as Y, Cb, Cr and converts them with the item's
  `colr` nclx (its default when there is none); a lossless file states matrix 0 (identity), and the
  components are then G, B, R. `cdef` is not consulted, as in libheif.
* Writing: a lossless (5/3, RCT) Part-1 codestream with five decomposition
  levels holding G, B, R, an empty `j2kH`, and `colr` nclx 1/13/0 full range — the form
  `heif-enc --jpeg2000 -L` writes. Brand `j2ki`.

Verification: libheif 1.23.7 `heif-enc --jpeg2000` (OpenJPEG 2.5.4) lossless and lossy files and
`--htj2k` (OpenJPH 0.33) lossless files decode to libheif's own decode (lossless: identical to the
source); `heif-dec` reads the writer's files to exactly the source.

## H.266 items (`vvc1`, ISO/IEC 23008-12)

Sources: the boxes as in libheif's `vvc_boxes.cc` at revision 12a259a5 (structure only, nothing
converted), the record after ISO/IEC 14496-15 clause 11.2.4.2, the pictures by this library's H.266
decoder ([its specification](../../Codecs/H266/SPEC.md)).

| Part | Rule |
| --- | --- |
| Brands | `vvic` for pictures, `vvis` for sequences; `mif1` and `msf1` beside them |
| Item | type `vvc1`; the payload is one access unit, a length before every NAL unit |
| `vvcC` | full box with the decoder configuration record; its parameter sets come before the payload |
| Size | `ispe` states the picture inside the conformance window |
| Size, older writers | Nokia's files state the coded size there; the picture is then shown without the window |
| Odd sizes | libheif pads to whole coding blocks, states the padded size in `ispe` and cuts with `clap` |
| Colour | `colr` nclx, else what the sequence parameter set says, else BT.601 in full range, unlike H.265 items |
| Samples | 8 to 16 bits; monochrome, 4:2:0, 4:2:2, 4:4:4, and RGB with the identity matrix |
| Layers | of a picture with several layers the highest output layer is shown |
| Grids, tracks | `grid` and `iden` take H.266 tiles; `vvc1` tracks are sequences |

The bit depth and chroma format of `vvcC` are not used: Nokia's file states 15 bits for a stream of
10. Refused by name: subpicture items (`vvs1`), and items without the `vvcC` property.

Not read: files with the `mini` box (brand `mif3`), for any codec.

There is no writer: a licensing pool claims patents on the coding. An H.266 file is saved as H.265,
as one with H.264 is.

Verification: the pictures of VVenC and VTM in HEIF agree with libheif 1.23.7 with VVdeC within 4
levels (10 bits: 9), which is its plainer spreading of halved chroma; monochrome and lossless RGB are
equal. Nokia's photo of 2048x1368 agrees with VVdeC's planes, converted by FFmpeg, within 4 levels.
Sequences of 5 and 12 pictures agree with `heif-dec -S` within 4 levels.

### Authoring a still item from existing H.266 data

This profile takes one already-coded H.266 access unit and its decoder
configuration. Keep the NAL bytes intact, including their two-byte
headers and emulation prevention bytes. Follow ISO/IEC 14496-15
clause 11.2.4.2 for the configuration record. Use the existing
`vvic` primary brand and `mif1`, `vvic`, and `miaf` compatible
brands for the verified still layouts.

- Write a version-0 `vvcC` full box. Its decoder configuration starts
  with five one bits, then two bits giving the sample NAL length width
  minus one, then the PTL presence flag. Use a width of 1, 2, or 4 bytes
  according to the largest picture NAL in the item. These widths put
  `F9`, `FB`, or `FF` in the first record byte when PTL is present.
  Store picture lengths as unsigned big-endian integers and remove
  Annex B start codes.
- When remuxing an existing configuration, change only its length-width
  selector and preserve its PTL fields and NAL arrays. In a newly built
  configuration, copy the actual selected output-layer set and profile,
  tier, level, chroma and sample-depth values from the coded stream or
  encoder. For each array, the header has the completeness bit at 7
  and NAL type in its low five bits. Follow it with a big-endian u16
  count and per-NAL u16 lengths and bytes. DCI and OPI arrays omit the
  count and carry one NAL. These lengths remain two bytes when the
  picture's length width changes.
- Declare the primary item with `infe` version 2 and type `vvc1`.
  Associate its existing `vvcC`, `ispe`, `pixi`, `colr` and
  transformation properties in `ipma`. Keep `vvcC` essential as in
  the verified fixtures. Associate transforms in the MIAF order
  `clap`, `irot`, `imir`. Use the clean aperture before rotating and
  mirroring. An `irot` body byte of 1 gives 90 degrees counterclockwise.
  An `imir` byte of 1 reverses column order after rotation. Keep
  unmodified transform properties and their associations in a remux.
- A `colr` with subtype `nclx` contains the numeric colour declarations.
  An additional `colr` subtype `rICC` or `prof` carries complete ICC
  profile bytes immediately after the subtype. Keep both properties when
  supplied. Libheif exposes both independently in the verified files.
  The managed RGB decoder continues to use the numeric declaration.
- A version-1 `iloc` can place the access unit in either `mdat` or
  `idat`. Use construction method 0 with absolute offsets to bytes
  inside `mdat`, or method 1 with offsets from the beginning of the
  `idat` body. Four-byte offsets and lengths, zero base offset, zero
  data-reference index and one extent per item work in both readers.
  Recalculate offsets when metadata or properties change.
- Exif TIFF and XMP can be separate items. Declare type `Exif` or
  type `mime` with content type `application/rdf+xml` and an empty
  content encoding. Give each its own `iloc` extent. A version-0
  `iref` can carry two `cdsc` references, one from each metadata item
  to the primary picture, using 16-bit item IDs. Store four bytes
  before the Exif TIFF, with the big-endian offset to the TIFF from
  immediately after that field. Use zero for TIFF bytes placed
  immediately after the offset. Store uncompressed XMP XML as its
  item bytes.

For compatibility with libheif 1.23.7 keep the profile-tier-level
fields present. This version refuses to open a `vvcC` without PTL.
The managed reader reconstructs the same picture from the checked
PTL-free file with otherwise identical configuration arrays and
coded picture.

#### Verified carrier combinations

Four source fixtures from the HEIF suite were repacked with fresh
metadata items and offsets. The matrix uses every fitting NAL width
in both `mdat` and `idat`. One vector adds a 90 degree
counterclockwise rotation. Another removes the optional PTL fields
while retaining the parameter sets. The managed reader gives the
expected RGB24 pixels in all 29 cases, including the transformed
vectors. Libheif 1.23.7 opens all 28 PTL-bearing cases and exposes the
expected geometry and both metadata items byte for byte. FFmpeg n9.1
decodes the reconstructed Annex B bitstream in each source profile.

| Source fixture | Picture | Largest picture NAL | Valid widths in these vectors | Managed RGB24 SHA-256 without rotation |
| --- | --- | ---: | --- | --- |
| `vvc_deep` | 50 × 38, 10-bit 4:2:0 | 52 | 1, 2, 4 | `01f90011ea00e0ebb7eec07decb2fe44c9d16af0112af8dc85c014ecdfcf0e72` |
| `vvc_444` | 48 × 32, 10-bit 4:4:4 | 48 | 1, 2, 4 | `dbb97e1aee41e7f3ef4396ca7fb4f86f2b8737e936eb8805e785e573a4e721de` |
| `vvc_grey` | 50 × 38, monochrome | 232 | 1, 2, 4 | `8d577d8bccffd6ec74d2d414336a88e1b79e163a321af443b8f10cb95eb14401` |
| `vvc_rgb` | 32 × 24, lossless RGB | 817 | 2, 4 | `3a2205e3e2adb1803cf8e8b8a3a8d48c97321fceb865a6f95b3bf9ef58f18547` |

The metadata fixtures use a minimal little-endian TIFF under item ID 2
and an XMP description under item ID 3, both referencing primary
item 1. Four colour variants attach a 588-byte sRGB profile via
`rICC` or `prof`, each in both extent layouts. Use Exif offset 6
and write the six bytes `45 78 69 66 00 00` before the TIFF.
Libheif retrieves both the ICC bytes and the original `nclx`
values without changing the 24-byte Exif blob or XMP item.
The combined transform vector crops `vvc_deep` to 48 × 36, one
pixel in from each edge, rotates by 90 degrees counterclockwise
and mirrors left to right. The 36 × 48 output RGB24 SHA-256 is
`0084bf4242c8314578a1cf337e5f0516e1d91a417a4c55c10f54ccfcec2fef0a`.

These checks cover one primary still. Extend the item graph and validate
additional properties separately for layers, auxiliaries, grids and
sequences.

## Image sequences (ISO/IEC 23008-12 clause 7)

Sources: ISO/IEC 14496-12 clause 8 (moov/trak/tkhd/tref/edts/mdia/mdhd/hdlr/minf/stbl/stsd/stts/
stsc/stsz/stz2/stco/co64/stss) and 23008-12 clause 7 (brand `msf1`, handler `pict`) as described
in libheif's `libheif/sequences/` (structure only).

* The first non-auxiliary `pict` or `vide` track coded `hvc1`/`hev1` (H.265, decoded by the shared
  H.265 stream decoder, inter prediction included), `avc1`/`avc3` (H.264, by the H.264 stream
  decoder shared with the video package) or `vvc1`/`vvi1` (H.266) becomes `HeifFile.Frames`, with
  per-frame durations from `stts`. A `clap` in the sample entry is applied. Frames are the file's pages; the still primary
  item that libheif writes as a cover remains the top-level picture.
* Every table count is checked against its box, every sample against the file, and the decoded
  frames against a 384 MiB budget computed from the sample entry before decoding.
* When a file has still items too and its track uses something this reader lacks, the stills are
  kept and `SequenceRefusal` says why the frames are missing.
* Not applied: alpha (`auxl`) tracks, edit lists other than the repeat flag, `sbgp`/`sgpd`
  sample groups, other codecs (refused by name when there are no stills).
* Writing: one `hvc1` track whose samples are PCM-coded IDR pictures (the only HEVC coding this
  library produces), brands `msf1 iso8 hevc`, a `clap` for odd sizes; no still item.

Verification: libheif 1.23.7 `heif-enc -S` sequences (x265 lossy, x265 lossless intra, x264)
decode within 3 levels of FFmpeg 9.1's decode (lossless: exactly the source). The colour comes
from the sample entry's `colr`, else from the coded sequence's VUI, as FFmpeg does. The writer's
files are read by FFmpeg 9.1 and by `heif-dec -S`; neither applies the sample entry's `clap`, so
both show odd-sized frames padded to the even coded size, and their decodes agree within 4 levels.
The loss against the source is the 4:2:0 chroma of the PCM pictures.

### Authoring a sequence from existing H.266 samples

Keep the primary still item separate from the timed track. The
verified libheif `vvc_seq.heif` layout has an `ftyp` major brand
`vvis`, a `moov` with a `pict` handler and `vvc1` sample entry,
a top-level `meta` with the cover, and two `mdat` boxes. Each
media-data box carries one kind of payload, first the cover item
and then the video samples. Keep the cover's item `vvcC`
separate from the track's sample-entry `vvcC`.

Given already-coded samples with no presentation reordering, keep
them in their original coded order, preserve their sync-sample
markers and use `stts` for their durations. Choose the `mdhd`
timescale and the per-sample delta before writing the table.
Consecutive samples with the same delta form one count-and-delta
entry. The sum of sample deltas in media time units gives the
`mdhd` duration. Convert it to movie time units for the `tkhd`
and `mvhd` durations of a single-track sequence. A matching
timescale in `mdhd` and `mvhd` avoids rounding. If the source
already has a separate composition-time map or edits, preserve that
metadata for a structural rewrite and validate its timing profile
separately.

Use the actual byte sizes for `stsz`. An `stz2` version-0 full box
can instead use three reserved zero bytes, the field width byte, a
u32 sample count and the packed sizes. The tested 8- and 16-bit
variants store each size in a byte or a big-endian u16
respectively. Require that every sample fits the selected field
width. Choose one `stco` or `co64` file-offset entry per physical
chunk. Write matching `stsc` runs with a one-based first chunk
number, samples per chunk and sample description index. Keep
the sample sizes and chunk ranges within their respective
media-data box. Relocate the cover item's `iloc` extent as well
when refreshed movie tables shift either media-data box.

The checked five-frame fixture uses 48 × 32 pictures and 1,000
media and movie ticks per second. Its `stts` entries are (2,70),
(1,130), (1,210) and (1,120). The PTS values are 0, 70, 140,
270 and 480 ms, and the total duration is 600 ms. Its sample
sizes are 159, 57, 47, 52 and 48 bytes. Keep sample 1 as the
sync sample. Store the samples across chunks of 2, 2 and 1,
with `stsc` entries (1,2,1) and (3,1,1). The cover stays in
the first `mdat` and uses its original single extent.

All six combinations of `stco` or `co64` with `stsz`,
8-bit `stz2` or 16-bit `stz2` retain the five coded packet
hashes and the five picture hashes in FFmpeg n9.1. The
managed reader matches every original decoded pixel, the
cover image and each new frame duration. Native profile
changes within a track and sequence auxiliary or edit
layouts remain separate verification cases.

## Not verified

* uncC version 1 profiles other than `rgb3`, `rgba` and `i420` (no sample file).
* `icef` units with 8-byte offsets/sizes, `cmpC` unit type 4 (tile-row units).
* `co64` and `stz2` sample tables (no sample file uses them).
* H.266 items with 4:2:2, more than 10 bits or several layers, and tracks coded `vvi1` (no sample file; the decoder
  itself is checked with such streams).

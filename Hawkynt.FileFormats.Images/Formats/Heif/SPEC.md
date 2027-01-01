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

## Not verified

* uncC version 1 profiles other than `rgb3`, `rgba` and `i420` (no sample file).
* `icef` units with 8-byte offsets/sizes, `cmpC` unit type 4 (tile-row units).
* `co64` and `stz2` sample tables (no sample file uses them).
* H.266 items with 4:2:2, more than 10 bits or several layers, and tracks coded `vvi1` (no sample file; the decoder
  itself is checked with such streams).

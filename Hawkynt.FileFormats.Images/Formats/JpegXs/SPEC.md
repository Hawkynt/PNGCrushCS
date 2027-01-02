# JPEG XS (`.jxs`, `.jxsc`)

ISO/IEC 21122: a wavelet codec for video links and cameras with a delay of a few lines. One picture is a codestream, bare
(`.jxsc`) or in boxes (`.jxs`). It is read only: there is no writer, because coding JPEG XS is covered by patents of a licensing pool.

## Sources

- **Rung 1**: [SVT-JPEG-XS](https://github.com/OpenVisualCloud/SVT-JPEG-XS) (BSD-2-Clause-Patent), commit `0ac67429`, for
  packets, quantisers, lifting, transforms and output curves;
  [oxideav-jpegxs](https://github.com/OxideAV/oxideav-jpegxs) (MIT), commit `763650ae`, for the boxes and the order of bands
  and packets. See the two `THIRD-PARTY-NOTICE` files. The patent grant of
  SVT-JPEG-XS is that of its contributors only.
- **Oracles**: the reference software ISO/IEC 21122-5 (its licence allows evaluation only, no code of it was used), the
  streams of ISO/IEC 21122-4, and streams of the encoder of SVT-JPEG-XS.

## Layout

```mermaid
flowchart LR
  subgraph codestream
    direction LR
    SOC[SOC FF10] --> CAP[CAP FF50<br>capabilities] --> PIH[PIH FF12<br>picture header] --> CDT[CDT FF13<br>components] --> WGT[WGT FF14<br>gain, priority per band] --> O[NLT, CWD, CTS, CRG, COM<br>optional] --> S[SLH FF20 + precincts<br>per slice] --> EOC[EOC FF11]
  end
  subgraph precinct
    direction LR
    H[24-bit length, Q, R<br>2 bits per band] --> P[packets: raw flag, three lengths<br>run flags, bit-plane counts, data, signs]
  end
  S --- H
```

A coefficient loses its lowest `T` bits, `T` following from `Q`, `R` and the gain and priority of its band. Four coefficients
share a bit-plane count, eight counts a run flag; the counts are raw or predicted from the row above. The number of steps
is 1 to 5 across the columns (5/3 wavelet) and 0 to 2 down the rows.

## Authoring one progressive still

[ISO/IEC 21122-3:2024](https://www.iso.org/standard/86420.html) Annexes A and B
define the boxed still. A bare `.jxsc` starts with SOC and ends with EOC.
A boxed `.jxs` holds that complete codestream. The Annex B compatibility
brand requires a picture that can decode without temporal reference state.
For an opaque codestream copy, preserve every marker and entropy byte,
including the original padding within the coded picture.

| Structure | Fields to write |
| --- | --- |
| `JXS ` | First 12 bytes are `00 00 00 0C 4A 58 53 20 0D 0A 87 0A`. |
| `ftyp` | Immediately follows the signature. For the still profile use major brand `jxs `, unsigned 32-bit minor version 0, and a compatibility entry `jxs `. |
| `jp2h` | One top-level image header superbox, before `jp2c`. Write `ihdr` first and the `colr` boxes contiguously. The managed reader also accepts `jxsh`. Table B.1 identifies `jp2h` as `6A 70 32 68`. |
| `ihdr` | 14-byte payload with unsigned big-endian height and width (32 bits each), component count (16 bits), then four bytes for uniform unsigned depth minus one, compression 12, unknown-colour flag, and rights-box flag. Set the last two flags to 0 or 1. Keep dimensions, count and depth in agreement with PIH and CDT. |
| First `colr` | Ten bytes. Write method 5, then zero precedence and approximation bytes. Append H.273 primaries, transfer and matrix as three big-endian unsigned 16-bit integers. Put the full-range flag in bit 7 of the final byte and clear bits 0–6. Use `(1,13,0,0)` for sRGB, `(1,1,1,0/1)` for limited/full BT.709, or `(9,16,9,0/1)` and `(9,18,9,0/1)` for PQ and HLG with BT.2020 nonconstant luminance. A later colour description can carry an equivalent interpretation. The managed reader uses the first method-5 box. |
| `cdef` | For auxiliary channels or a reordered colour layout, write a 16-bit description count followed by 16-bit triples `(component, type, association)`. For R/G/B or Y/Cb/Cr in coded order the triples are `(0,0,1)`, `(1,0,2)`, `(2,0,3)`. A fourth plane with straight or premultiplied opacity for the whole picture adds `(3,1,0)` or `(3,2,0)`. For premultiplied storage, multiply each colour sample by alpha divided by the maximum alpha before coding. The managed reader recognizes whole-image premultiplication of the fourth component. Per-colour opacity and channel remapping need separate projection support. |
| `Exif` | Place inside `jp2h`. Use the `ExifDataBlock` from [ISO/IEC 23008-12](https://www.iso.org/standard/83650.html) A.2.1, with a big-endian unsigned 32-bit offset to TIFF measured from immediately after the offset field. For new metadata put TIFF directly after it and write zero. Both TIFF byte orders work. Preserve a supplied nonzero prefix and offset when copying the box. |
| Top-level `uuid`, `xml `, `jp2i` | Adobe XMP uses UUID `be7acfcb-97a9-42e8-9c71-999491e3afac`, followed by the packet bytes. Other UUIDs carry their own bytes. An `xml ` payload is one XML document. Set the rights flag in `ihdr` when a `jp2i` box is present. Keep the opaque rights data and private UUID records on a lossless remux. |
| Optional `jpvs` | For video-origin metadata, keep `jpvi` first and `jxpl` second. Keep the original `bmdm`, `dmon` and `jptp` payloads if present. See the [video profile](../../../Hawkynt.FileFormats.Video/Codecs/JpegXs/SPEC.md) for rate and sampling fields. A progressive still does not require this superbox. |
| `jp2c` | Write one complete picture for this profile. Use a big-endian box length including the 8-byte header. For extended size the 32-bit length is 1 and the 64-bit total includes the 16-byte header. The last top-level `jp2c` may use length 0 to consume the remainder of the file. |

Given an independently decoded `.jxsc`, wrapping it must preserve the
codestream and its decoded component planes byte for byte. Given RGB
without a codestream transform, the boxed sRGB description must identify
the R, G and B planes by their actual order. A bare three- or four-component
codestream with no transform or other colour indication does not distinguish
RGB from YCbCr. Given existing box metadata, preserve unknown boxes when
remuxing the box tree. The current managed reader projects XMP and Exif and
retains top-level `uuid`, `xml ` and `jp2i` bodies. It skips arbitrary unknown
types. Type `Exif` with offset 6 and the `Exif\0\0` identifier is a valid
`ExifDataBlock`. In the tested reader the raw block survives but its TIFF
tags are unavailable. Bare TIFF and `Exif\0\0` followed by TIFF are accepted
as compatibility inputs.

### Reference encoder profiles

[SVT-JPEG-XS 0.11](https://github.com/OpenVisualCloud/SVT-JPEG-XS/tree/0ac6742972e095c71a27a3ba382ab86f10e0c00a)
produces progressive codestreams directly. Its source is the reusable
reference for the supported entropy, wavelet and rate-control options.
The packed file consists of the completed picture packets in order.

- For planar input, supply complete planes in R/G/B/(A) or Y/Cb/Cr/(A)
  order. The chroma planes of 4:2:0 and 4:2:2 are half-width, and 4:2:0
  is also half-height. The alpha plane is full size. The matrix below uses
  even dimensions for subsampled input and 8-bit bytes or little-endian
  words with the sample in the low bits for higher depths.
- Lossless output has `Fq=0` and `Bw` equal to the uniform input depth.
  For the verified MLS.12 profile use depth 8, 10 or 12 and disable
  per-packet raw mode. An accepted encoder depth does not necessarily
  qualify for a declared profile. SVT also encoded 9, 11, 13 and 14 bits
  with the unrestricted lossless syntax. Lossy output in this matrix
  has `Fq=8` and `Bw=20`. Its target rate applies to the whole sampling grid
  and includes headers and entropy data.
- `Cpih=1` is the reversible colour transform, with equally sampled RGB
  planes. SVT's lossless implementation rejects it at depth 13 and 14.
  The tested version also rejects 16-bit input for any use of its RGB
  encoder. Use a separate oracle for 16-bit, single-component, nonlinear
  curve and Star-Tetrix/CFA authoring.
- Select a Part 2 profile and level only after checking its layout, precision,
  wavelet, quantization, packet mode, slice geometry, size, rate and
  buffering limits. The reference encoder accepts a numeric override. One
  14-bit vector signalled Main 422.10 after a mismatch warning and both
  decoders recovered its planes. Treat forced tags as declarations that
  require separate validation. For example, the Light profiles also have a
  smoothing-buffer limit outside SVT's profile checker.

The named lossy declarations below were generated with source rate
`60000/1001`, target 6 bits per pixel, horizontal level 5, 16 sample rows
per slice and dead-zone quantization. They all signalled level and sublevel
`0x0408` at 96 × 50 pixels. Disable packet raw mode except for CHigh.

| Profile | PIH profile | Tested input | Vertical levels |
| --- | --- | --- | ---: |
| Light 422.10, Main 422.10 | `0x1500`, `0x3540` | 4:2:2 10-bit | 1 |
| Light-Subline 422.10 | `0x2500` | 4:2:2 10-bit | 0 |
| Light 444.12, Main 444.12 | `0x1A00`, `0x3A40` | RGB 12-bit | 1 |
| Main 420.12 | `0x3240` | 4:2:0 12-bit | 1 |
| Main 4444.12 | `0x3E40` | RGBA 12-bit | 1 |
| High 420.12 | `0x4240` | 4:2:0 12-bit | 2 |
| High 444.12, CHigh 444.12 | `0x4A40`, `0x4A44` | RGB 12-bit | 2 |
| High 4444.12 | `0x4E40` | RGBA 12-bit | 2 |

### Authoring evidence

The SVT and managed decoders produced equal component bytes for 117 fresh
codestreams. At 96 × 50 pixels this covered lossless and 6-bit-per-pixel
lossy encoding at every integer depth from 8 to 14 for seven layouts.
Those layouts were RGB, RGBA, YCbCr 4:2:0, 4:2:2 and 4:4:4, and YCbCr with
full-size alpha at 4:2:2 and 4:4:4. Three more lossless RGB streams used
the reversible transform at 75 × 41 pixels and depths 8, 10 and 12.
All 52 lossless streams restored the original planes. Four 130 × 66
10-bit 4:2:2 streams exercised all four rate-control modes at 6.25 bits
per pixel, with horizontal/vertical levels 4/1, eight sample rows per
slice, uniform quantization and varied sign and prediction modes.
The other twelve streams cover the eleven named declarations and the
forced-tag example.

The input for each plane is defined by its own zero-based coordinates
`x,y` and plane index `k`. Put `scale = 2^(depth - 8)`. The sample is
`(((13*x + 17*y + 53*k) XOR (31*(floor(x/7) + floor(y/5) + k))) mod 256)*scale + ((x + 3*y + k) mod scale)`.
To reproduce the following streams, use SVT's scalar mode, one frame and
default decomposition and slice height. In lossless mode disable packet
raw mode. Use the reversible transform only for the RCT row. Hash the
decoded bytes as complete planes in coded component order, using an
8-bit byte or an unsigned little-endian word per sample.

| Input | Codestream bytes | Decoded SHA-256 |
| --- | ---: | --- |
| 96 × 50, lossless 10-bit 4:2:2 | 15,735 | `9503c2e070d3b32ae1f710593bd596cadad1ecf5afa677536c978aa743e0bf53` |
| 96 × 50, lossless 14-bit RGB | 31,888 | `18dddb9d46c513ebaf3e102b25b59bdf1ac420466c098680a7ded7d09802d4c7` |
| 96 × 50, lossless 8-bit RGBA | 23,942 | `2b3c446011e27d608436635c4bc03f0c365e2e385d7cb09125f84e9d15749cdb` |
| 75 × 41, lossless 12-bit RGB with RCT | 19,139 | `b87ccf67f1ad86d5ad90fcd77aaf1df61a45e5be36591bc4980f7b418c33a2d8` |

The 131 authored boxed files preserved their extracted codestreams and
the managed reader recovered the same coded planes. The checked cases
include both header spellings and all three outer codestream lengths,
12-bit sRGB with two `colr` boxes, full-range BT.709, limited PQ,
full-range HLG, both alpha flags, XMP, XML, private UUID, rights data and
the Exif variants above. A separate comment edit kept both decoders'
planes unchanged after inserting two `FF15` segments before the first
slice and updating the nonzero codestream length in PIH. Each comment
segment contains a big-endian 16-bit kind and opaque bytes after its
length word. The managed reader returned both kinds and bytes, including
an embedded `FF20` byte pair inside the first comment. New CFA, grey and
16-bit codestreams, other encoder feature combinations, and the full
optional-box and channel-mapping matrix need more authoring evidence.

## Temporal coding (TDC profiles)

Bit 6 of the second capability byte (`CAP` data `00 40`) says that a picture may refer to the one before it. Coefficients are
predicted, not samples, each from the one at the same place, so there is no motion and no reordering.

| Part | Change |
| --- | --- |
| `WGR` FF1B | gain and priority of every band as in `WGT`, for bands that are refreshed |
| `TPC` FF1A | bit-plane groups per flag (8), two signed numbers of 4 bits `Qbi`, `Qbr`, then for bands from the first on: first group of a refresh cycle, binary logarithm of its length (1 to 7) |
| slice | begins with `SLI` FF21 instead of `SLH` |
| precinct header | `Q`, `R`, then `Qf`, `Rf` of the kept picture; after the 2 bits per band another 2 bits `Di` per band |
| packet | after its lengths one bit for every 32 coefficients of each line whose band has `Di` = 3, padded to a byte |

`Di` is 0 for coefficients that stand for themselves, 1 for the same with the truncation of `WGR`, 2 for differences, 3 where the
bits say it group by group. With `h = max(0, Qbi, Qbr)`:

```mermaid
flowchart LR
  C[coefficient c] --> P{predicted?}
  P -- no --> I["c << h - Qbi"]
  P -- yes --> G{group's turn<br>in the refresh cycle?}
  G -- yes --> R["c << h - Qbr"]
  G -- no --> D["(c << h) + kept"]
  I & R & D --> W[wavelet]
  I & R & D --> K["kept for the next picture:<br>magnitude without its lowest T(Qf, Rf) + Fq bits"]
```

It is a group's turn when its number less the first group of the cycle, modulo 256, is a multiple of the cycle's length. `T(Qf, Rf)`
follows from `WGT` always. A sequence begins with kept coefficients of zero.

Films of such codestreams are decoded with `JpegXsSequence`; how containers carry them is in the
[specification of the video codec](../../../Hawkynt.FileFormats.Video/Codecs/JpegXs/SPEC.md).

## Detection and refusals

Detected by the signature box, or by `FF10 FF50`. Refused as invalid: a header field with a reserved value, a missing or
repeated segment, a slice or precinct out of order, packets beyond their precinct, a missing `EOC`, and a size whose
precinct headers and coefficients the data cannot hold, before anything of that size is allocated.

Refused by name:

| What | Why |
| --- | --- |
| temporal coding (TDC profiles) in a picture file | a picture is the difference to one before it, which a file with one picture lacks |
| several codestreams in a row | a film, which the video formats read |
| 2 or 5 to 8 components | nothing says what they show |
| sub-sampling other than 4:2:2 and 4:2:0 of the 2nd and 3rd component | no such pixel format |

## Mapping to `RawImage`

| Codestream | Picture |
| --- | --- |
| 1 component | `Gray8`, `Gray16` |
| 3, coded with the colour transform, or RGB by `colr` or `jpvi` | `Rgb24`, `Rgb48` |
| 3 otherwise | planar YUV 4:4:4, 4:2:2, 4:2:0 in 8, 9, 10, 12, 14 or 16 bits |
| 4 | the same with alpha, YUV as `Rgba32` |
| 4 with Star-Tetrix or a sensor registration | `Cfa16` mosaic |

Without boxes nothing tells RGB from YCbCr: 4:4:4 without the colour transform is taken for YCbCr, as five of the
conformance streams are. Depths of 11, 13 and 15 bits are shifted up to the next format. YUV is full range BT.709 unless
the file says otherwise.

## Verified

- 85 streams of ISO/IEC 21122-4: each plane equals the reference decoder's (`conformance.tsv`, test with `JPEGXS_CORPUS`),
  and so do those of FFmpeg's sample `lena.jxs`.
- 14 streams of the encoders of ISO and SVT with the hashes of the reference decoder's planes are committed: 4:2:0, 4:2:2,
  4:4:4, grey, RGB, RGB with alpha, the four Bayer arrangements, columns, long packet headers, all three output curves and
  bit-plane counts of five bits. For the last, the ISO encoder's rate control, which reckons with four bits, was corrected.

- Temporal coding: 50 sequences of 10 pictures of the ISO encoder (8, 10 and 12 bits, lossless and lossy, every `Di`, refresh
  cycles, `Qbi` and `Qbr` from -3 to 2) equal the reference decoder's; three of 6 pictures are committed (`temporal.tsv`).

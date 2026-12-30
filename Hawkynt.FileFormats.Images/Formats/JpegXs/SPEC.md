# JPEG XS (`.jxs`, `.jxsc`)

ISO/IEC 21122: a wavelet codec for video links and cameras with a delay of a few lines. One picture is a codestream, bare
(`.jxsc`) or in boxes (`.jxs`).

## Sources

- **Rung 1**: [SVT-JPEG-XS](https://github.com/OpenVisualCloud/SVT-JPEG-XS) (BSD-2-Clause-Patent), commit `0ac67429`, for
  packets, quantisers, lifting, transforms, output curves and weight tables;
  [oxideav-jpegxs](https://github.com/OxideAV/oxideav-jpegxs) (MIT), commit `763650ae`, for the boxes and the order of bands
  and packets. See the two `THIRD-PARTY-NOTICE` files. The rate control of the writer is our own.
  JPEG XS is covered by patents of a licensing pool; the patent grant of SVT-JPEG-XS is that of its contributors only.
- **Oracles**: the reference software ISO/IEC 21122-5 (its licence allows evaluation only, no code of it was used), the
  streams of ISO/IEC 21122-4, and the encoder and decoder of SVT-JPEG-XS.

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

In a file: signature `JXS `, `ftyp` with brand `jxs `, `jp2h` (as the one conformance file has it) or `jxsh` with `ihdr` and
`colr`, `jpvs` with `jpvi`, then `jp2c`. `Exif`, `uuid` with XMP and unknown boxes are kept.

## Detection and refusals

Detected by the signature box, or by `FF10 FF50`. Refused as invalid: a header field with a reserved value, a missing or
repeated segment, a slice or precinct out of order, packets beyond their precinct, a missing `EOC`, and a size whose
precinct headers and coefficients the data cannot hold, before anything of that size is allocated.

Refused by name:

| What | Why |
| --- | --- |
| temporal coding (TDC profiles) | a picture is the difference to one before it, which a file with one picture lacks |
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

## Writing

Lossless by default (profiles MLS.12 and MLS.16; sensor pictures Unrestricted), slices of 16 lines. `BitsPerPixel` sets a size to
keep to: `Q`, then `R`, is the finest that fits the precinct's share, and what one leaves over goes to the next. Boxes are written
only for what a codestream cannot say: alpha, colours, Exif, XMP and kept boxes. `jpvs` is not written back. An ICC profile has
no place: code points are the only colour description a conforming file may have.

The format needs two columns; 4:2:2 needs an even width of at least four, 4:2:0 an even height of at least four as well. A
narrower picture is refused; a sub-sampled one that is odd or too small becomes 4:4:4.

## Verified

- 85 streams of ISO/IEC 21122-4: each plane equals the reference decoder's (`conformance.tsv`, test with `JPEGXS_CORPUS`),
  and so do those of FFmpeg's sample `lena.jxs`.
- Ten streams of the encoders of ISO and SVT with their hashes are committed: 4:2:0, 4:2:2, 4:4:4, grey, RGB, two Bayer
  arrangements, columns, long packet headers, all three output curves.
- Written pictures of 11 layouts, 5 depths and the sizes the format allows: the reference decoder reads every sample as this
  reader does (test with `JPEGXS_DECODER`). SVT's decoder agrees where it reads them, but for pictures of up to
  four rows, where it differs from the reference decoder too; it refuses 16-bit pictures that need 5-bit counts.

## Hypotheses

- The `Exif` box holds a TIFF stream; a leading `Exif\0\0` or 4-byte offset is accepted. No real file with one was found.
- Files in boxes that are written here were opened by no other program; their layout follows the one conformance file with boxes.

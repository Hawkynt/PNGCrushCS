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

In a file: signature `JXS `, `ftyp` with brand `jxs `, `jp2h` (as the one conformance file has it) or `jxsh` with `ihdr` and
`colr`, `jpvs` with `jpvi`, then `jp2c`. `Exif`, `uuid` with XMP and unknown boxes are kept.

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

## Hypotheses

- The `Exif` box holds a TIFF stream; a leading `Exif\0\0` or 4-byte offset is accepted. No real file with one was found.

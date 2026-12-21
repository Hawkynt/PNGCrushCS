# JPEG coding processes beyond Huffman DCT

What the reader and writer in this folder do with the ITU-T T.81 processes other than
baseline, extended and progressive Huffman DCT (SOF0-SOF2). `JpegFile.Process` names the process
a file was read with, and the writer keeps it.

| SOF | Process | Read | Write |
|---|---|---|---|
| C3 | Lossless, Huffman (process 14) | yes, 2-16 bits, predictors 1-7, point transform, restarts, any sampling, several scans | yes, grey or RGB, 2-16 bits, any predictor and point transform |
| C9 | Sequential DCT, arithmetic | yes, 8-bit, DAC conditioning, restarts | yes (`ArithmeticSequential`) |
| CA | Progressive DCT, arithmetic | yes, every scan kind | yes (`ArithmeticProgressive`) |
| CB | Lossless, arithmetic | refused by name | no |
| C5-C7, CD-CF | Hierarchical (differential) | refused by name | no |

## Sources

- **Rung 1, converted**: libjpeg-turbo 3.2 (IJG licence, BSD-3-Clause; notice in
  `THIRD-PARTY-NOTICE.IJG.txt`). Arithmetic decoder from `jdarith.c`, encoder from `jcarith.c`,
  the probability state table from `jaricom.c` (copied exactly; it is T.81 Table D.2 plus libjpeg's
  fixed state 113). Lossless decoder from `jdlossls.c`, `jddiffct.c`, `jdlhuff.c`; encoder from
  `jclossls.c` and `jclhuff.c`. Colour-space rules from `jdapimin.c` `default_decompress_parms`.
- **Rung 3**: ITU-T T.81 Annexes D, F.1.4/F.2.4, G.1.3/G.2 and H for the procedures the
  converted code implements.

## Layout notes

- Arithmetic: the QM-coder with T.81's statistics areas (49 DC bins used of 64, 245 AC bins of
  256). DAC segments may appear before any scan and stay in force; without one, L = 0, U = 1,
  Kx = 5. A marker inside coded data is legal: zeros are fed from there. A magnitude or run that
  cannot end stops decoding until the next restart marker, as libjpeg does. The writer emits a DAC
  segment with the defaults before every scan, as libjpeg does.
- Lossless: each component's samples live at ceil(X·Hi/Hmax) × ceil(Y·Vi/Vmax). Restart intervals
  must be whole MCU rows (libjpeg refuses others too). Three components are RGB unless a JFIF
  segment or an Adobe segment with transform ≠ 0 says YCbCr. Subsampled components are upsampled by
  repetition, which is what libjpeg does in lossless mode. The writer lays the file out as
  `cjpeg -lossless` does: RGB components named R, G, B with an Adobe segment saying transform 0, one
  interleaved scan, one optimal Huffman table.
- `JpegFile.Samples` keeps a lossless picture at its own precision; `ToRawImage` gives Gray16 or
  Rgb48 above 8 bits. `JpegFile.FromRawImageLossless` keeps 16-bit input at 16 bits.

## Refused by name

- SOF11 (lossless arithmetic): neither libjpeg-turbo nor FFmpeg reads or writes it, so there is
  nothing to verify against.
- Hierarchical SOF5-SOF7, SOF13-SOF15: no oracle, no public sample.
- Lossless YCbCr (JFIF or Adobe transform ≠ 0 with three components): libjpeg-turbo refuses the
  colour conversion as well.
- Lossless with 2 or 4+ components (colour model unknown); `DecodeToPlanes` still hands their
  planes out.
- Transcoding a lossless file to DCT (`DecodeToCoefficients`).

## Verified

- `jpegtran -arithmetic [-progressive] [-restart N]` output decodes to the picture of its Huffman
  source in every chroma layout; our sequential encoder writes jpegtran's bytes from SOF on
  (blocks that only pad an interleaved MCU are written as libjpeg's transcoder writes them: no AC
  coefficients, the DC of the block before);
  djpeg decodes our sequential and progressive files to our pictures; libjpeg-turbo's
  `testimgari.jpg` matches djpeg's decode (captured SHA-256).
- `cjpeg -lossless psv,Pt -precision N [-restart]` for every predictor at 2, 8, 12 and 16 bits
  decodes to its source; djpeg decodes our lossless files to the samples they came from;
  FFmpeg's `ljpeg` (2×2 subsampled, several tables) decodes as djpeg decodes it; the nine
  DICOM-encapsulated codestreams of rii-mango/JPEGLosslessDecoderJS (16-bit predictors 1-7, 8-bit,
  RGB) were compared with djpeg locally (not committed).

## Not verified

- 12-bit arithmetic DCT: the DCT path reads 8-bit precision only, as before.
- Non-interleaved lossless scans of a subsampled component with restart markers: libjpeg resets
  prediction per iMCU row there, this per MCU row; no file exercising the difference was found.

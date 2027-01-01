# BBC Dirac / SMPTE VC-2

## Sources

* SMPTE ST 2042-1:2022, *VC-2 Video Compression*: the normative VC-2 syntax (sequence header, low-delay and high-quality slices, the version 3 transforms in 12.4.4 and 15.4.2 and fragments in 14, the seven lifting filters in 15.4.4 and Tables 16 to 22, the Annex D default quantisation matrices, the preset tables in Annex A to C).
* BBC *Dirac Specification* 2.2.3: the core syntax VC-2 is a subset of (arithmetic and exp-Golomb coefficients, codeblocks, motion data, OBMC, global motion, sub-pel prediction).
* FFmpeg `libavcodec/diracdec.c`, `dirac_arith.[ch]`, `dirac_dwt.c`, `dirac_dwt_template.c`, `diracdsp.c`, `dirac.c`, `diractab.c`, `dirac_vlc.c`, `qpeldsp.c` (master 0fdbea2f6, LGPL-2.1-or-later): the decoder is a conversion of these (rung 1); see `THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt`.
* The encoder is written from ST 2042-1 alone. FFmpeg's `vc2enc.c` was read only to learn what FFmpeg's decoder is used to seeing; nothing of it is in the encoder.
* The BBC `vc2_conformance` encoder and bitstream validator (GPL) were used as oracles only, and nothing of them is in the code.

## Decoder

* The stream is a sequence of data units: a 13-byte parse info header (`BBCD`, parse code, next and previous offsets big-endian), then a payload. Packets are scanned for `BBCD` as FFmpeg does. A unit with next offset 0 is a picture that takes the rest of the packet, or else a 13-byte unit. A unit claiming more bytes than the packet holds is skipped. The parse codes:
  * 0x00 is a sequence header, 0x10 end of sequence, 0x20 auxiliary data, 0x30 padding.
  * Pictures: arithmetic core 0x08/0x0C/0x0D/0x0E (intra, reference, one or two references), exp-Golomb core 0x48/0x4C/0x4D/0x4E, low delay 0xC8/0xCC (and the Dirac 2.2 0x88), high quality 0xE8/0xEC.
* The sequence header starts from one of the 23 base video formats and applies every override in the spec's order. Preset indices outside the tables are refused. Pictures are 1 to 16384 samples in each dimension, and the chroma sampling and field coding must divide the dimensions. A sequence whose picture would exceed 64 Mi samples is refused before anything that size is allocated. Repeated sequence headers are ignored while one is active, as in FFmpeg. End of sequence drains the reorder buffer and drops every reference.
* Auxiliary data reading `Schroedinger x.y.z` up to 1.0.7 selects the old (pre-1.0.8) codeblock delta-quantiser semantics, as FFmpeg does.
* Pictures are output in picture-number order through FFmpeg's reorder queue: up to five pictures are held back, and a picture whose number is behind the output is dropped. Up to eight references are kept. When a picture names a reference by number, the closest number is taken, as in FFmpeg.
* **Coefficients.** The buffer layout, coding order and parent links follow FFmpeg's `init_planes`. The details:
  * Core-syntax subbands carry a byte length and a quantiser (refused at 116 and over). Arithmetic bands are decoded level by level; exp-Golomb bands after all headers. Codeblocks carry a zero flag and, in codeblock mode 1, a quantiser delta.
  * A band whose data is cut short is filled from what there is. A picture with more than (3 × depth + 1) / 2 such bands is refused, as in FFmpeg.
  * Intra LL bands and DC-predicted low-delay pictures use DC prediction with FFmpeg's divide-by-three.
  * Dequantisation is `(|c| × qf + offset + 2) >> 2`. The intra offsets are 1, 2, then `(qf + 1) / 2`; the inter offsets are 1, then `(3qf + 4) / 8`.
* **Low-delay slices**: a 7-bit quantiser index, then the length of the luma part in `intlog2(8 × bytes − 7)` bits (ST 2042-1 13.5.3.1). Pictures with the parse code of Dirac 2.2 (0x88), which Schroedinger writes, state it in `floor(log2(8 × bytes)) + 1` bits. The two differ only when the slice size is a power of two. A slice holds at least one byte (12.4.5.2). Luma is followed by interleaved U/V coefficients. Bits past the end of either part read as ones, which is the spec's rule.
* **High-quality slices**: prefix bytes, an 8-bit quantiser index, then per component one length byte times the size scaler, and that many bytes of interleaved exp-Golomb coefficients.
* **Version 3** (major version 3 or more, sliced pictures only):
  * After the depth come two flags, each with a value behind it when set: the index of the filter along the rows (else the same filter both ways), and the number of further levels that halve the width alone (else 0).
  * Those levels are the coarsest. Each has one high-pass band (H) beside the low-pass band and is coded before the levels with three. The width is padded to a multiple of 2^(both numbers of levels), the height to one of 2^(levels both ways).
  * Synthesis starts with them, along the rows only. The shift after every level is that of the filter along the rows.
  * The default matrices are Tables D.1 to D.8: one filter both ways, or Haar without shift down and LeGall along the rows, up to 4 levels of either kind and 5 together. Anything else must bring its own matrix.
  * A fragment (0xCC, 0xEC) starts with the picture number (32 bits), a length without meaning and the number of its slices (16 bits each). With no slices it opens a picture and holds the transform parameters. With slices it goes on with the column and row of the first (16 bits each) and the slices, which come in raster order with none left out.
  * A slice out of turn, a fragment of another picture, or anything but auxiliary data, padding and sequence headers before the last slice is refused, and the picture is given up. A film that ends amid a picture leaves it out.
* **Inverse transform.** All seven filters (Deslauriers-Dubuc 9/7 and 13/7, LeGall 5/3, Haar without and with shift, Fidelity, Daubechies 9/7) are converted from FFmpeg's `dirac_dwt_template.c`, but for the two places named under the differences below. They run over the whole level, vertical lifting first, then horizontal, coarse to fine, on `int` samples. Depth 0 (no transform) is accepted for low delay and high quality. Up to 8 levels are decoded, those across only included. A transform for which Annex D defines no default matrix is refused if it brings none. Intra output is `clip(v + 2^(d−1))`.
* **Motion compensation** is converted from FFmpeg:
  * Prediction parameters with the block presets. Superblock splits, block modes, vectors and DC are each coded by their own arithmetic decoder, and the predictions are FFmpeg's (median vectors, the int16 DC average).
  * Global motion uses FFmpeg's per-block formula.
  * References are extended by edge replication. Half-pel planes come from the 8-tap (21, −7, 3, −1) filter, with quarter- and eighth-pel by averaging and bilinear weights.
  * OBMC uses FFmpeg's ramps and 16-bit accumulation. Reference weighting copies FFmpeg's double application of the weight.
  * Output is `clip(((acc + 32) >> 6) + residual)`.

### Refused by name

| What | Exception | Why |
| --- | --- | --- |
| Motion-compensated pictures with samples wider than 8 bits | `NotSupportedException` | FFmpeg and Schroedinger compensate at 8 bits only, so there is no oracle for deeper samples. |
| Luma and chroma of different depths | `NotSupportedException` | No `RawImage` format holds them. |
| Prediction blocks longer than 32 samples | `NotSupportedException` | FFmpeg refuses them too. |
| More than 8 transform levels; a picture over 64 Mi samples | `NotSupportedException` | Limits on memory and time. |
| Sample depths with no planar YUV format here (e.g. 11-bit) | `NotSupportedException` | No format to output. |
| Pictures before any sequence header, missing references, low-delay pictures with references, core pictures of depth 0, a transform without a default matrix that brings none, fragments out of turn | `InvalidDataException` | Malformed stream. |

### Known differences from FFmpeg

* **Daubechies.** FFmpeg rounds the last shift of each level down. ST 2042-1 15.4.3 rounds to the nearest, as do the BBC validator, Schroedinger and this decoder. Quantised pictures differ by up to 4 steps; lossless ones do not.
* **Narrow rows under the (13,7) filter.** With fewer than three high-pass samples in a row, FFmpeg reads low-pass ones in place of the repeated edge sample of 15.4.4.2.
* **Low-delay slices of a power of two bytes.** FFmpeg reads the length field of Schroedinger in standard pictures (0xC8) too, and draws noise.
* **Version 3.** FFmpeg does not know it.
* **Zero residual.** FFmpeg inverse-transforms a stale coefficient buffer for an inter picture flagged zero residual. This decoder adds nothing.
* **Wide prediction accumulator.** Where a superblock overshoots the frame padding, FFmpeg's prediction scratch row can wrap into the next row. This decoder's accumulator is wide enough for that not to happen.
* **SIMD.** FFmpeg on x86 with SSE2 runs its 8-bit inverse transforms in 16-bit lanes, where its C code promotes to `int`. The two disagree on coarsely quantised 8-bit pictures with four or five levels: the C path, the BBC validator and this decoder agree; the SIMD path differs. The tests therefore compare against `ffmpeg -cpuflags 0`. Every real sample tested decodes the same both ways.
* **16-bit coefficients.** FFmpeg holds 8-bit pictures' coefficients in `int16_t`. Lossless five-level Fidelity and Daubechies 9/7 pictures outgrow that, and FFmpeg's output is then wrong. This decoder works in `int`: it reproduces the source, as the BBC validator does.
* **Field coding.** FFmpeg refuses field-coded sequences (picture coding mode 1). This decoder decodes the two fields and weaves them into a frame: the first field is the even-numbered picture, and the base format's top-field-first flag decides its lines. This was verified against the BBC validator's field pictures.

## Encoder (VC-2 high quality, intra)

* Each frame is one complete sequence (as in FFmpeg's `vc2enc`), so every packet is a key frame and decodes alone. A frame is written as a sequence header, a high-quality picture (two, one per field, with field coding), then end of sequence.
* **Sequence header.** Version 2.0, or 3.0 when a version 3 option is used, profile 3 (high quality), level 0. The base format is 0, or 12 when field coding, for its top-field-first flag. Every parameter is stated explicitly:
  * Frame size, chroma sampling, scan format, custom frame rate, square pixels, clean area.
  * Signal range: 8-bit full or video, 10-bit video, or 12-bit video.
  * The colour specification preset for BT.709 or BT.601 (525/625), if the image says so.
* **Picture.**
  * Samples are offset by −2^(d−1). Padding to a multiple of 2^depth replicates the edges.
  * Analysis is the exact inverse of the 15.4.4 synthesis lifting, applied in reverse order, per level: shift, horizontal, then vertical.
  * Slices default to 32×16 transformed samples.
  * Coefficients are quantised by `(|v| << 2) / qf` toward zero and coded as interleaved exp-Golomb. The quantisation matrix is the Annex D default where there is one, and explicit flat elsewhere or at depth 0.
  * The size scaler is the smallest that fits the largest component.
* **Options** (`DiracEncoderOptions`):
  * Filter: 0–6, default LeGall 5/3.
  * Depth: 0–8, default 3.
  * Quantiser: 0–255, default 0 (lossless).
  * Bits per pixel: when given, each slice takes the finest quantiser that fits it.
  * Slice size.
  * Field coding.
  * Version 3: the filter along the rows, 0 to 8 further levels across only (8 together with the depth), and the slices in a fragment (0 for whole pictures).
* **Input.** 4:2:0, 4:2:2 and 4:4:4 at 8, 10 and 12 bits are written natively. Anything else is converted to 4:2:0 8-bit, or to 4:4:4 8-bit for odd dimensions.
* Low-delay pictures and inter coding are not written.

## Verification

* The decoder was compared against `ffmpeg -cpuflags 0`, sample for sample, on:
  * VC-2 streams from FFmpeg's `vc2` encoder: filters 0/1/3/4, depths 1–5, 4:2:0/4:2:2/4:4:4, 8/10/12 bits, flat and colour matrices, odd sizes.
  * 23 Schroedinger 1.0.11 streams written from synthetic pictures: all seven filters with arithmetic intra, exp-Golomb intra, 4:2:2/4:4:4, all four vector precisions, global motion, backward references, lossless intra and inter, and low delay.
  * The four public samples (`RL_420p_ffdirac`, `src3_422p_ffdirac`, `vts.profile-main`, `vts.profile-vc2-low-delay`: 449 pictures).
* The decoder was compared against the BBC reference decoder on 297 streams of the BBC encoder, sample for sample:
  * all 152 default matrices, and every pair of different filters with a matrix of its own;
  * fragments of 1 to 100 slices, high quality and low delay, with and without padding between them, and fields;
  * low-delay slices of every size from 9 to 69 bytes; 8/10/12 bits; 4:2:0/4:2:2/4:4:4; pictures from 1×1 on.
* Schroedinger 1.0.11 decodes the Daubechies stream of the test suite to this decoder's samples.
* 11880 damaged copies of those streams were read or refused.
* **Encoder.**
  * The BBC reference decoder accepts 167 streams written with every filter, 0 to 8 levels across only, filter pairs, fragments and fields, and decodes each to this decoder's samples.
  * Quantiser 0 reproduces every sample through every filter, every chroma format, 8/10/12 bits, depths 0 to 6 and odd sizes.
  * FFmpeg (C path) decodes every stream written at depths 1 to 5 exactly as this decoder does, except quantised Daubechies and lossless five-level Fidelity/Daubechies (see the differences above).
  * The BBC validator accepts every stream, including depths 0 and 6 and field coding, with "no errors found". Its pictures equal this decoder's for every filter except Fidelity: the validator's table carries a sign typo in the first Fidelity tap (−10 for +10). ST 2042-1:2022 Table 21, FFmpeg and this code agree on +10.

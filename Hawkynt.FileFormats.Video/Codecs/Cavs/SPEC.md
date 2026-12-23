# Chinese AVS video: AVS1-P2 JiZhun and AVS+ Broadcasting

Sources: GB/T 20090.2-2006 (AVS1-P2) and GY/T 257.1-2012 (AVS+), as implemented by FFmpeg's
LGPL-2.1-or-later `libavcodec/cavsdec.c`, `cavs.c`, `cavsdsp.c`, `cavsdata.c`, `cavs_aec.c` and
`cavs_parser.c` on FFmpeg master of December 2026 (commit 0fdbea2f6; blobs in
`THIRD-PARTY-NOTICE.FFmpeg.txt`). The decoder is a conversion of that code, function for function,
because the decoding process is normative and agreeing with FFmpeg sample for sample is the
requirement. Clause, table and figure numbers below are GY/T 257.1's, as in the source.

## Contract

`CavsVideoDecoder` accepts video streams tagged `cavs` (any case, so AVI's `CAVS` too) or with codec
id `cavs`. A transport stream's stream type 0x42 and a program stream's map entry 0x42 are reported
as `cavs`; so is a map-less program stream whose first video packet begins with an AVS sequence
header (FFmpeg's test: `00 00 01 B0` not followed by `00 01` in bytes 6 and 7). The `AVSV`
registration descriptor broadcasters add is not trusted on its own, because AVS2 streams carry it as
well; stream type 0x42 decides.

Packets may be whole pictures or any slice of the elementary stream. They are reassembled and cut
before the `B3`, `B6` or `B0` start code that follows a picture, as `cavs_find_frame_end` cuts them,
so a picture is decoded when the start code after it has arrived or on `Flush`. Output is
`Yuv420P8` at `horizontal_size` x `vertical_size` (chroma `(w + 1) / 2` by `(h + 1) / 2`), BT.601
limited range, in display order: with `low_delay` 0 an I or P picture is held until the next I or P
picture and B pictures come out at once; with `low_delay` 1 every picture comes out at once.
Inter pictures before the first I picture are skipped. A damaged picture throws
`InvalidDataException`, an unsupported one `NotSupportedException`; either is dropped with the
references unchanged, as FFmpeg drops it, and decoding continues with the next unit. `Flush` hands
back every picture before a damaged final one, then reports it. `UserData` keeps the payloads of the
last 64 `user_data` units.

## Decoded

- Sequence header: profile 0x20 (JiZhun) and 0x48 (Broadcasting), any level, progressive and
  interlaced sequences, the sizes that fit 8192x4320 coded samples. JiZhun streams from 2006
  encoders state `chroma_format` 0 and `sample_precision` 0 (FFmpeg's `cavs.mpg` among them); like
  FFmpeg, a JiZhun stream's `chroma_format` other than 2 and any `sample_precision` are decoded as
  8-bit 4:2:0. Broadcasting requires 4:2:0 and 8 bits.
- Picture headers of I and P/B pictures: `stream_revision` detection of the old clips, `low_delay`
  `bbv_check_times`, frame and field pictures (`picture_structure`), the field scan, `fixed_picture_qp`,
  `picture_reference_flag`, `pb_field_enhanced_flag`, `skip_mode_flag`, loop filter offsets; for
  Broadcasting `weighting_quant_flag` with its parameter sets and models (clause 9.2, 9.4.9) and
  `aec_enable`.
- Annex A: byte-aligned `00 00 02` loses its two low bits; stuffing before the next start code is
  rewritten so that start code stays aligned, and the real start codes are remembered for the slice
  parser.
- Slices: `slice_vertical_position` (with the 3-bit extension above 2800 lines), per-slice QP,
  second-field slices.
- Macroblocks: I_8X8 with the five luma and four chroma intra modes and their availability
  substitutions; P_SKIP, P_16X16, P_16X8, P_8X16, P_8X8 with up to four field references; B_SKIP,
  B_DIRECT, forward, backward and symmetric 16x16, the 16x8/8x16 combinations and B_8X8 with direct,
  forward, backward and symmetric sub-blocks, including temporal direct prediction from the co-located
  vectors (also across field parity in field pictures, and AVS+ `pb_field_enhanced`).
- Residuals by 2D-VLC (19 tables, escape coding) or AEC (clause 8.4.4, 323 context models), the
  coded block pattern, `mb_qp_delta`, dequantisation with or without the weighting matrix, the 8x8
  integer transform.
- Quarter-sample luma interpolation (the 6-tap and 4-tap filters of clause 9.9.2, referencing
  outside the picture by clamping), eighth-sample bilinear chroma, the in-loop deblocking filter with
  boundary strengths 0-2.

## Refused by name

- 4:2:2 (`chroma_format` 2): `NotSupportedException` "4:2:2 ... is not implemented". FFmpeg cannot
  decode the 4:2:2 FATE sample either.
- Weighted prediction (`slice_weighting_flag` 1): `NotSupportedException`. FFmpeg refuses it too
  ("patch welcome"); the first, intra, picture of such a stream still decodes.
- Profiles other than 0x20 and 0x48: `NotSupportedException` naming the profile.
- A picture size or macroblock grid that changes inside a stream, and coded pictures over 8192x4320:
  `NotSupportedException`, before anything is allocated.

## Encoder

`CavsVideoEncoder` writes JiZhun level 0x40, progressive, 4:2:0, 8 bit, `low_delay` 1, 2D-VLC:

- An I picture every 12 pictures, preceded by the sequence header (so every key packet is a random
  access point); P pictures in between predict from the previous picture (`picture_reference_flag` 1,
  `skip_mode_flag` 1). The frame rate code is the nearest of codes 1-8, 25 Hz when none is stated;
  aspect ratio 1; `bit_rate` and `bbv_buffer_size` all ones (not stated).
- One slice per picture, fixed `picture_qp` 26, loop filter on with no offsets, Annex A markers
  inserted wherever 22 zero bits would precede a byte's last two bits.
- I macroblocks: the most probable luma mode for every 8x8 block and DC chroma, both adapted by the
  decoder's availability rules. P macroblocks: P_SKIP when the skip prediction leaves a residual that
  quantises to nothing; otherwise P_16X16 at the better (by luma SAD) of the skip vector and a
  whole-sample vector searched within ±7 of zero and of the rounded skip vector; I_8X8 when that SAD
  exceeds the block's deviation from its own mean by more than 512.
- Forward transform: `C = 1024 · T R Tᵀ / (n_k² n_l²)` with `T` the clause 9.6.3 basis rows (squared
  norms 512, 442, 464, 442), which the decoder's `(Tᵀ C T) >> 10` inverts; dead-zone quantiser with
  rounding offsets 1/3 (intra) and 1/6 (inter) against the table's step `multiplier / 2^shift`.
  Level/run pairs are written exactly as `decode_residual_block` reads them, escape-coding the pairs a
  table lacks (an odd escape code number means a negative level).
- Reconstruction is the decoder's own macroblock process, run in the decoder's order with the
  encoder's decisions in place of parsed syntax, so the encoder's reference pictures are the decoder's.
- Odd sizes are padded to whole macroblocks by repeating the last column and row; the sequence header
  states the real size. Sizes from 1x1 to 8192x4320 coded samples.

Not written: B pictures, field coding, the other partitions, multiple references, QP changes,
weighted quantisation, AEC.

## Containers

Raw elementary stream (`.cavs`, `CavsVideoWriter`); AVI under `CAVS` with a BITMAPINFOHEADER;
MPEG-TS and MPEG-PS as stream type 0x42 (writers map codec `cavs` to it; the encoder's own stream
description carries a BITMAPINFOHEADER and is meant for AVI/Matroska, so for the MPEG systems
streams describe the stream as plain `cavs`).

## Verification

- Decoder against FFmpeg master (built out of tree, decoder `cavs`, demuxers `cavsvideo`, `mpegts`,
  `mpegps`), whole decoded output compared byte for byte: FATE `cavs/` — `bunny.mp4` (raw JiZhun
  1280x720, 60 pictures), `cavs.mpg` (program stream, 170), the three AVS+ 1080i transport streams
  (5, 3, 3; AEC and weighted quantisation), `guangdian-aec-cif.avs` (4), `guangdian-aec-field.avs`
  (4), `jizhun-field-cesi.avs` (7), `jizhun-lowdelay-broadcom.avs` (5), `jizhun-wp-cesi.avs` (1, then
  weighted prediction refused by both) — and samples.ffmpeg.org `AVS/issue767/stream01.avs` (9) and
  `stream03.avs` (6), and the first 25 MB of `AVS/stream01.avs` (2098 pictures). All identical,
  including with the input fed in 1- and 7-byte pieces. The MD5s are in
  `CavsVideoCodecTests.TheSampleCorpusDecodesAsFFmpegMasterDoes` (runs where `CAVS_SAMPLES` points
  at the files). `jizhun-422-hisilicon.avs` is refused as 4:2:2 (FFmpeg decodes no picture of it).
  `AVSFileFormat.es` from samples.ffmpeg.org fails in FFmpeg as here ("illegal intra chroma pred
  mode") and has no oracle.
- Encoder: FFmpeg n9.1 and master decode its streams (raw, AVI, TS) to exactly the pictures this
  decoder does, which are the encoder's own reconstruction; checked over natural video at QP 0, 10,
  26 and 63 and synthetic pictures from 1x1 to 352x288 (`EncoderOracleTests`
  `CavsEncoderOutputDecodesInFFmpegExactlyAsHere`). FFmpeg n9.1 prints "weighted prediction not yet
  supported" after each intra picture whose slice data begins with a one bit — its frame loop reads
  the slice header a second time after the picture is finished; it does so for `bunny.mp4` as well,
  and master does not.

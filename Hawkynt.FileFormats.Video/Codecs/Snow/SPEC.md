# Snow

Snow is FFmpeg's experimental wavelet video codec (AVI/Matroska FourCC `SNOW`, FFmpeg codec id
`snow`). This package decodes everything FFmpeg's decoder accepts and writes a subset of what
FFmpeg's encoder writes.

## Sources

Sourcing rung 1: the reference implementation, FFmpeg libavcodec (master, LGPL-2.1-or-later) —
`snow.c`, `snow.h`, `snowdata.h`, `snowdec.c`, `snowenc.c`, `snow_dwt.c`, `snow_dwt.h`,
`rangecoder.c`, `rangecoder.h` — and the bitstream description `doc/snow.txt`. Where
`snow.txt` has FIXME holes or disagrees, `snowdec.c` decides. Copyright and licence are in
`THIRD-PARTY-NOTICE.FFmpeg-Snow.txt`.

No real film of the current bitstream was found: the one sample under
`samples.ffmpeg.org/V-codecs/SNOW/` that is Snow (`snow-chroma-bug.avi`, mencoder 2005) is an
older revision FFmpeg itself rejects ("max_ref_frames is 85"), and the other file there is
MPEG-2. The conformance corpus is therefore FFmpeg's own encoder run on its synthetic sources.

## Bitstream, as implemented

* **Range coder** (`rangecoder.c`): 8-bit states, transition tables built by
  `ff_build_rac_states(0.05 * 2^32, 256 - 8)`; low/range 16-bit with byte renormalisation.
  `get_symbol` is unary exponent (states 1..10), mantissa bits (22..31) and a sign (11..21);
  an exponent above 31 is damage. `get_symbol2` is the run/magnitude code with a log2 hint.
* **Frame header**: a keyframe bit on a fresh state; on keyframes (or when `always_reset`) all
  contexts are reset. Keyframes carry version (must be 0), always_reset, temporal type/count
  (ignored), spatial decomposition count, colour space (0 YUV, 1 grey), chroma shifts (only
  (1,1), (0,0), (2,2)), spatial scalability, max_ref_frames-1 and the per-band qlogs (planes 0
  and 1, orientation 2 copied from 1, plane 2 from 1). Inter frames may update the motion filter
  (diag_mc, htaps/2-1 in 1..3, alternating-sign coefficients, centre = 32 - sum) and the
  decomposition count with new qlogs. Then delta-coded: spatial type, qlog, mv_scale, qbias,
  block_max_depth.
* **Refusals** (by name, as FFmpeg refuses): version != 0, colour space > 1, other chroma
  shifts, temporal decomposition, spatial type > 1, decomposition count 0, above 8 or too many
  for the plane size, a filter of more than six taps or a coefficient above 127, block depth
  > 1, mv_scale above 256, |qbias| above 127, more than eight references, an intra colour or
  reference index out of range, width above 65532, a change of sample
  layout part-way through a stream, an inter frame with no reference, and a frame whose bytes end
  before its block tree.
* **Blocks**: a quadtree of depth up to `block_max_depth` over 16x16 macroblocks
  (`decode_q_branch`): split bit, intra bit, intra colours as deltas from the left block, or a
  reference index (several references) and vector deltas from the median prediction
  (`ff_scale_mv_ref` across reference distances). Vectors are int16, colours uint8, as in FFmpeg.
* **Coefficients**: per plane, per level, per orientation: run-mode/context coding with parent
  context (`unpack_coeffs`), sign context `quant3bA`. LL band spatially decorrelated with the
  median predictor. Dequantisation `qmul = qexp[qlog & 31] << (qlog >> 5)`, bias by qbias;
  lossless is qlog -128 (multiplier 1).
* **Wavelet**: integer 9/7 (type 0) and 5/3 (type 1) lifting with mirrored edges, on int16 with
  FFmpeg's truncations, inverted in FFmpeg's slice schedule so intermediate overflow matches.
* **Reconstruction**: keyframes add 128<<4 and round `(v + 8) >> 4`; inter frames add the
  OBMC prediction — four overlapping block windows (`obmc32/16/8/4`), each block either flat
  intra colour or `mc_block` from its reference: half-pixel planes from the stream's 2-, 4- or
  6-tap (`htaps`) filter, quarter-pixel by averaging, the diagonal either interpolated or a
  four-way blend (`diag_mc`). Samples outside the reference repeat the edge. Lossless adds the
  coefficient times 16.
* **References**: up to eight previous pictures, newest first; a keyframe still keeps them,
  counted only as far as the last keyframe, exactly as `ff_snow_frames_prepare` does.

## Writer

Converted from `snowenc.c` for everything that is bitstream (header with delta coding and
`update_mc`, `encode_q_branch` leaves, `quantize`, `decorrelate`, `encode_subband_c0run`,
`calculate_visual_weight`); the decisions are simpler:

* lossless 5/3 at qlog -128 (default), or a fixed quantiser (`-qscale` 1..31, `qlog =
  32*log2(q) + 244`) with the 9/7 or 5/3 wavelet;
* a keyframe every N frames (default 12); between them inter frames from one reference with
  16x16 blocks only, a two-stage full-pixel search (step 4 then 1, range ±8 luma pixels, SAD),
  and a flat intra block where its SAD beats motion clearly;
* five decompositions or as many as the picture allows; mv_scale 4 (half-pixel units, only
  full-pixel values chosen); no rate control.

For testing the decoder's rarer paths the writer can also choose a 2-, 4- or 6-tap filter of
its own, the plain diagonal blend, `always_reset`, and fewer decompositions; FFmpeg's encoder
never writes those.

A nearly empty frame is padded with zero bytes so that FFmpeg's "bytes ran out before the block
tree" check does not fire; the decoder reads zeros there anyway.

## Verification

* Decoder vs `ffmpeg` n9.1 `-f rawvideo -pix_fmt <native>`: byte-identical on 25 locally
  generated streams (4:2:0, 4:4:4, 4:1:0, grey; lossless 5/3; lossy 9/7 and 5/3; hpel and qpel;
  mv4 splits; intra blocks in inter frames; 2, 3, 4, 8 references; GOPs; 97x61, 24x24,
  1920x1080; rate control), and on the eight committed fixtures through their framemd5.
* Encoder output decoded by `ffmpeg` equals this package's decode of it, which is the
  encoder's own reconstruction, for every layout, lossless and lossy, every rare header choice,
  sizes 4x4 to 1920x1080; lossless output equals the input.

Fixture commands (`Tests/.../Codecs/Snow/Fixtures`, `-fflags +bitexact` on all):

```
testsrc 128x64 6f yuv420p: -c:v snow -qscale 2 -flags +qpel -motion_est iter -dia_size 2 -cmp 12 -subcmp 12   -> snow-420-lossy-qpel
testsrc 128x64 6f yuv420p: -qscale .001 -pred 1 -flags +mv4+qpel                                             -> snow-420-lossless-mv4
ROT 64x48 6f yuv444p: -qscale 3 -flags +qpel+mv4 -motion_est iter -refs 2                                    -> snow-444-refs2-mv4
ROT 80x64 6f yuv410p: -qscale 3 -flags +qpel+mv4 -motion_est iter                                            -> snow-410-mv4
ROT 80x64 6f yuv410p: -qscale .001 -pred 1 -flags +mv4                                                       -> snow-410-lossless-mv4
ROT 64x48 8f gray: -qscale 5 -flags +qpel -refs 8                                                            -> snow-gray-refs8
testsrc 97x61 5f yuv420p: -qscale 0 -pred 1                                                                  -> snow-420-odd-lossless
ROT 64x48 9f yuv420p: -qscale 3 -g 3 -refs 3 -flags +qpel -motion_est iter                                   -> snow-420-gop3-refs3
ROT = testsrc2=size=WxH:rate=25,rotate=a=t*0.7:c=black
```

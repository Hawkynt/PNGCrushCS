# RealVideo 2 (RV20, RVTR)

Behavioural specification converted from FFmpeg's `libavcodec/rv10.c` (RV20 picture header and slice
walk), `ituh263dec.c`, `h263.c`, `h263data.c`, `h263dsp.c`, `mpeg4videodec.c` (direct mode) and
`mpegvideo_motion.c`/`hpeldsp.c` (motion compensation), all LGPL-2.1-or-later. RealNetworks never
published the bitstream; FFmpeg's decoder is the only public description that has been checked
against RealNetworks' encoders, so it is the reference here. Attribution is in
`../THIRD-PARTY-NOTICE.FFmpeg-RV20.txt`.

## Stream parameters

RealMedia's video type-specific data ends in at least eight bytes, which reach the decoder as the
stream's codec private data:

| Bytes | Meaning |
| ----- | ------- |
| `[1] & 7` | number of extra picture sizes ("RPR" table); 0 for none |
| `[3] & 1` | unrestricted (long) motion vectors |
| `[4..7]` | big-endian bitstream version: major `>> 28` (must be 2), minor `(>> 20) & 0xFF`, micro `(>> 12) & 0xFF` |
| `[6 + 2i]`, `[7 + 2i]` | width/4, height/4 of size `i + 1`, when the table is present (size 0 is the stream's own) |

Minor 0 and 1 streams are low-delay (I and P pictures only). Minor 2 and later may contain B
pictures; such a decoder holds each reference picture back until the next one arrives.

`RV20` and `RVTR` name the same bitstream; FFmpeg maps both to its RV20 decoder.

## Picture (slice) header

A RealMedia packet holds one picture, cut into slices; the container states where each slice begins
(`CodedPacket.FragmentOffsets`). Each slice opens with:

1. picture type, 2 bits: 0 or 1 intra, 2 predicted, 3 bidirectional;
2. one reserved bit, which must be 0;
3. quantiser, 5 bits, 1..31;
4. minor >= 2 only: one loop-filter bit (ignored; the filter is always on);
5. sequence number: minor <= 1: 8 bits (scaled `<< 7`); otherwise 13 bits (scaled `<< 2`);
6. with a size table: `av_log2(count) + 1` bits selecting a size; a value other than the current
   one changes the picture size and drops both references;
7. first macroblock address, `ff_mba_length` bits for the picture's macroblock count;
8. no-rounding bit (predicted pictures use rounding when it is 0);
9. minor <= 1 B pictures only: 5 skipped bits.

The sequence number drives B-picture timing: on a reference picture the distance to the previous
reference (`pp_time`, 16-bit wrap) is updated; on a B picture the distance from the past reference
(`pb_time`) is computed, and a B picture that does not lie strictly between its references is
skipped, as is one before two references exist.

## Slice walk

A slice ends when its macroblocks run out, or when the bits that remain in it (at most 16) are all
zero. A slice that over-runs into the next one's bytes is allowed and the next slice is then skipped,
as in FFmpeg. A picture whose slices do not cover all its macroblocks is refused here (FFmpeg
conceals it).

## Macroblock layer

H.263 baseline macroblock syntax with:

* **Annex I (advanced intra coding)** on every intra macroblock of an intra picture: an `ac_pred` bit
  and, if set, a direction bit; the intra coefficient VLC `ff_rl_intra_aic`; DC (and optionally the
  first row/column of AC) predicted from neighbours with 1024 for an unavailable neighbour; the
  quantiser-dependent DC scale `ff_aic_dc_scale_table`; dequantisation without the `qadd` offset.
  Intra macroblocks of P and B pictures use plain H.263 intra coding (8-bit DC).
* **Annex T (modified quantisation)**: DQUANT is one bit that indexes `ff_modified_quant_tab`, or
  `00` followed by a 5-bit absolute quantiser; chroma uses `ff_h263_chroma_qscale_table`; an escape
  level of -128 is followed by 5 low and 6 signed high bits of an 11-bit level.
* **Annex J loop filter** on every picture, applied after reconstruction with the macroblock's
  quantiser (chroma via the chroma table); a skipped macroblock filters as quantiser 0.
* Motion vectors predicted with the H.263 median rule; vectors wrap to [-32, 31] in half samples
  unless the long-vector flag is set.
* **B pictures**: H.263 B macroblock types (`ff_h263_mbtype_b_tab`, `cbpc_b_tab`): direct,
  forward, backward, bidirectional, with or without DQUANT and coefficients. Direct mode derives
  both vectors from the co-located vectors of the future reference (MPEG-4 style:
  `mvF = mvCol * pb / pp`, `mvB = mvCol * (pb - pp) / pp`), per 8x8 block; chroma uses
  `ff_h263_round_chroma` on the sum of the four. B pictures always predict with rounding.
* Inverse transform: FFmpeg's integer simple IDCT (`DvInverseDct` in this repository).
* Motion compensation: half-sample bilinear, edge samples repeated beyond the macroblock-aligned
  plane.

## Verification against FFmpeg

Compared with FFmpeg n9.1 (`-flags +bitexact`; plain C routines give the same output):

* films written by FFmpeg's own RV20 encoder at quantisers 1 to 31, at 176x144, 100x76, 320x240
  and 352x288, with and without `-mbd rd -trellis 1`: every picture identical;
* real films: `python_tribute.rm` (version 2.0.1, I/P) 992 of 992, `peindre.rm` (2.2, B pictures)
  622 of 622, `Dolby7.5fps1.rm` 314 of 314, the `RVTR` interview film 1186 of 1186 pictures
  identical up to the damaged packet at the end of each;
* `circuitnomusume.rm` (160x120) and `ffrv20.rm` (240x180): identical for every compared picture
  when the container states the macroblock-aligned height (128, 192). At the stated height FFmpeg
  itself decodes the same bytes differently: the last two visible rows above the internal block
  edge of a bottom-row macroblock change by 1 to 6 after a four-vector macroblock predicts from
  below the visible picture. Its decode of those rows depends on the container's height field and
  not on the bitstream; this decoder follows the bitstream and matches FFmpeg's decode at the
  aligned height;
* `G2_with_SVT_320_240.rm` differs from picture 113 on (a few macroblocks, up to 21), and
  `tv_watching_t1.rm` at its aligned height from picture 27 on: B pictures whose cause was not
  found. These two films are the open part of this decoder.

FFmpeg's encoder is not asked to vary the quantiser within a picture: with `-lumi_mask`,
`-p_mask` or `qp_rd` it writes DQUANT its own decoder cannot read back.

## Divergences from FFmpeg

* The last reference picture of a stream with B pictures is returned by `Flush`; FFmpeg's RV20
  decoder ignores the end-of-stream packet and never shows it.
* A predicted picture without a reference, a picture with missing or damaged slices, and a B picture
  in a low-delay stream are refused. FFmpeg decodes the first against a grey picture and conceals
  the second.
* Size changes through the size table follow FFmpeg's logic but are unverified: no sample using them
  was available.

## Encoder

`RealVideo2Encoder` writes bitstream version `0x20103001` (minor 1, micro 3) with codec private data
`00 00 00 08 20 10 30 01`, as FFmpeg's RealMedia muxer does for its own RV20 encoder. Simplifications
against RealNetworks' encoder, all within the syntax above:

* one intra picture then eleven predicted pictures; no B pictures, no size table;
* constant quantiser 8; no DQUANT;
* intra pictures use Annex I with DC prediction only (`ac_pred` = 0);
* predicted macroblocks are skipped, one-vector (diamond search plus half-sample refinement within
  [-32, 31]) or plain intra; no four-vector macroblocks;
* rounding is always on (`no_rounding` = 0); the sequence number is the picture index modulo 256;
* a picture is cut into slices of about 48 000 bytes; one that then still fits in a single RealMedia
  packet is padded so the muxer cuts it at its slices.

Each picture is reconstructed by decoding the written bytes, so prediction never drifts from what a
decoder holds.

## Observable behaviours

Given a film written by FFmpeg's RV20 encoder, when decoded, every picture equals FFmpeg's
`-flags +bitexact` decode byte for byte. Given the real films listed above, the pictures equal
FFmpeg's within the limits stated there. Given a
film written here and muxed into RealMedia, FFmpeg decodes every picture identically. Given private
data shorter than eight bytes, a major version other than 2, or a size beyond 16384 macroblocks,
the decoder refuses before allocating any picture. Given a truncated or damaged picture, the decoder
refuses it.

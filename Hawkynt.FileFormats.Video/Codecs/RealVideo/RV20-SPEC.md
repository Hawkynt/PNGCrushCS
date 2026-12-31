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

A picture is cut into slices. The container states where each piece it carried begins
(`CodedPacket.FragmentOffsets`); a piece is a slice, the rest of a slice, or a parity slice (see
"Slice walk"). Each slice opens with:

1. picture type, 2 bits: 0 or 1 intra, 2 predicted, 3 bidirectional;
2. one reserved bit: 0 in a slice, 1 in a parity slice;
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

```mermaid
flowchart TD
  P[piece] --> H{header repeats type, sequence and size,<br/>reserved bit 0, address further on?}
  H -- yes --> S[a slice of its own]
  H -- no --> C[joined to the slice before it]
  C --> E{bytes left when the slice ends?}
  E -- no --> D[decoded]
  E -- "yes, picture whole, reserved bit 1" --> X[parity, ignored]
  E -- "yes, otherwise" --> R[refused]
```

* **A cut slice.** RealNetworks' packetiser cuts a slice of up to 11 bytes more than a packet holds
  (pictures of 599, 600, 1000 or 1400 bytes) and marks it like any other piece.
* **Parity slices** follow the last slice of a picture, against packet loss. Byte 0 is the first
  slice's with the reserved bit set. The bytes after it are those of a group's slices combined by
  exclusive or, the shorter ones filled up with zeroes. The last byte holds the parity slice's number
  (high four bits, from 0) and their count (low four). With `c` of them, `n` slices form groups of
  `n / c`; other than `c` = 1 only ten slices with two parity slices were seen. The decoder does not
  rebuild lost slices from them.
* **The end of a slice** is where its macroblocks run out, or where the bits that remain in it (at most
  16) are all zero. A slice that over-runs into the next one's bytes is allowed and the next slice is
  then skipped, as in FFmpeg. A picture whose slices do not cover all its macroblocks is refused here
  (FFmpeg conceals it).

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
* a film that changes between four picture sizes through the size table: every picture identical;
* 32 real films from samples.ffmpeg.org, 65 864 pictures, versions 2.1 and 2.2, `RV20` and `RVTR`, one
  of them (`rv20errors.rm`) at a size of its table. Two pictures are refused, by FFmpeg as well: one
  that the end of its file cuts off, and one in "hime-chan's ribbon - 14" whose cause was not found.
  The pictures are FFmpeg's except where the three defects below reach. A copy of this
  decoder with those defects put in gives FFmpeg's bytes for every picture, up to the refresh that
  follows a picture FFmpeg drops.

| What FFmpeg n9.1 does | Where it shows | Why it is not followed |
| --- | --- | --- |
| Drops a picture whose cut slice has a macroblock ending exactly at the cut, or that carries parity | 26 pictures of 9 films, and the predicted ones after them | the pieces hold a whole picture, used up to its last byte |
| Overwrites a vector: predicting the third block of the first macroblock of a slice sets the lower right vector of the macroblock to its left to nought, and direct mode reads it later | up to 20 B pictures in each of 13 films, one 8x8 block at a time | the block fits its surroundings better with the coded vector: less difference across its edges in all 11 films compared, 59 pictures to 23 |
| Keeps the blocks of four-vector and direct macroblocks within the stated size, those of one-vector macroblocks within the coded one | films whose height is no multiple of 16: the last rows, by up to 57, until the next refresh | the rows are coded; the coded size leaves less difference between neighbouring samples in all 5 films compared, 1136 pictures to 763 |

FFmpeg's encoder is not asked to vary the quantiser within a picture: with `-lumi_mask`,
`-p_mask` or `qp_rd` it writes DQUANT its own decoder cannot read back.

## Divergences from FFmpeg

* The last reference picture of a stream with B pictures is returned by `Flush`; FFmpeg's RV20
  decoder ignores the end-of-stream packet and never shows it.
* A predicted picture without a reference, a picture with missing or damaged slices, and a B picture
  in a low-delay stream are refused. FFmpeg decodes the first against a grey picture and conceals
  the second.
* The three defects in the table above.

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
FFmpeg's but for the defects named there. Given a slice that the container cut at any byte, or a
picture with parity slices, the picture is the one the uncut slices give. Given a film written here and muxed into RealMedia, FFmpeg decodes every picture identically. Given private
data shorter than eight bytes, a major version other than 2, or a size beyond 16384 macroblocks,
the decoder refuses before allocating any picture. Given a truncated or damaged picture, the decoder
refuses it. Given a B picture of another size than its references, the decoder refuses it.

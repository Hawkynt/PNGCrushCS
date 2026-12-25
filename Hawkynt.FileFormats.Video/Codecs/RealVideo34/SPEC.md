# RealVideo 3 and 4 (RV30, RV40)

RealVideo 3 (2000, FourCC `RV30`) and RealVideo 4 (2002, `RV40`) are RealNetworks' H.264-era codecs:
4x4 integer transform, intra prediction, motion compensation in thirds (RV30) or quarters (RV40) of a
sample, B pictures and an in-loop deblocking filter. Both carry their pictures in RealMedia (`.rm`,
`.rmvb`); the container splits a picture into slices, and `RealMediaContainer` hands them back joined,
with the slice starts in `CodedPacket.FragmentOffsets`.

## Sources

| Source | Rung | Use |
|---|---|---|
| FFmpeg `libavcodec/rv34.c`, `rv30.c`, `rv40.c`, `rv34dsp.c`, `rv30dsp.c`, `rv40dsp.c`, `rv34vlc.h`, `rv34data.h`, `rv30data.h`, `rv40data.h`, `rv40vlc2.h`, `h264pred*.c` (9.1.git, LGPL-2.1-or-later) | 1 | Converted: the whole decoder. Tables generated value for value from the headers. See `THIRD-PARTY-NOTICE.FFmpeg-RV34.txt`. |
| FFmpeg 9.1 (`ffmpeg` binary) | oracle | Frame-exact comparison of the decoder on real files, and of the encoder's output. |
| NihAV `nihav-realmedia` (AGPL) | 2 | Not consulted for code. |

## Stream setup

RealMedia's `VIDO` description carries width, height and, after them, the codec private data. Bytes 4-7
are the bitstream version (RealProducer writes `0x30202002` for RV30 and `0x40002000` for RV40). For
RV30, the low three bits of byte 1 are the number of extra picture sizes, listed from byte 8 as pairs of
`width/4, height/4`; a slice header picks one by index, index zero meaning the container's size.

## Slice header

RV40: `0`, picture type (2 bits; 0 and 1 both intra, 2 predicted, 3 B), quantiser (5), `00`, code-set
modifier (2), one bit, timestamp (13), then the size — for intra slices always, for others only when a bit
says it changed — as a 3-bit index into standard widths/heights or an escape counted in units of four,
then the first macroblock in 6 to 14 bits depending on the picture size.

RV30: `000`, type (2), `0`, quantiser (5), one bit, timestamp (13), size index (`log2(max)+1` bits),
first macroblock, one bit.

## Picture layer

Macroblocks are coded in raster order. Each has a type (RV30: an interleaved exp-Golomb code; RV40: a
skip run and a type coded against the neighbours' most common type), intra prediction modes (16x16, or
sixteen 4x4 modes coded against their neighbours), motion-vector differences against a median
prediction, a coded-block pattern, and 4x4 blocks of levels coded as four 2x2 groups. 16x16 intra
macroblocks (and RV40's "mixed" P macroblocks) code the sixteen DC levels as a block of their own with a
second transform. The loop filter (RV30's simple one, RV40's adaptive one with strong edges at intra
macroblocks) runs over each macroblock row once the row after it is decoded; here it runs over the
whole picture after its last slice, which touches the same samples in the same order.

Output order follows FFmpeg: a reference picture leaves the decoder when the next reference arrives,
a B picture at once, and the last reference on flush. A predicted picture with no reference before it
predicts from mid-grey; a B picture without two references is dropped. Pictures are planar 4:2:0 at the
coded size.

## What the decoder refuses

- Picture sizes over 4096x4096, whether from the container or from a slice header (checked before any
  picture buffer is allocated).
- RV30 streams without private data (no slice header can be read without it).
- A first slice that does not start at macroblock zero, a slice of another type or size than the first,
  malformed slice headers, invalid codes, and pictures whose slices end before the last macroblock row.
  FFmpeg conceals such damage; this decoder stops with `InvalidDataException` instead — with one
  exception. RealNetworks' encoders write a picture that skips every macroblock as a skip run equal to
  the macroblock count, one more than FFmpeg's check allows (`mb_skip_run > mb_num`). FFmpeg then counts
  the whole picture as damaged, and its error concealment (`error_resilience.c`), with nothing undamaged
  to go by, copies the previous reference into a P picture and averages the two references into a B
  picture (rounding up), both at zero vectors. A P or B picture whose first macroblock already fails is
  handed out the same way; checked against FFmpeg on such pictures in two films.

## The encoders

`RealVideo30VideoEncoder` and `RealVideo40VideoEncoder` write a deliberately small subset: one slice per
picture, intra pictures of 16x16-predicted macroblocks (the best of DC, vertical, horizontal and plane by
SAD), and predicted pictures whose macroblocks are either skipped or code a residual over the co-located
block of the previous picture (a zero vector — no motion search). A fixed quantiser (10), a group of
twelve pictures, no B pictures, no 4x4 intra prediction. Sizes must be multiples of four (RV40 states
non-standard sizes in units of four); the picture is padded to whole macroblocks by repeating its last
row and column. Reconstruction runs the decoder's own prediction and inverse transform on the
dequantised levels, and each reference is the decoder's output for the bytes just written, loop filter
included. RealNetworks' encoders use the full toolset and produce far smaller files.

## Verification

- Real files (not committed): the decoder's output was compared picture for picture with FFmpeg's
  (`-flags +bitexact`, yuv420p). See the test `RealVideo34SampleComparison` (explicit; it reads local files
  named by `RV34_SAMPLES`). Result with FFmpeg 9.1, first 150 pictures of each (all 109 of `rv30.rm`),
  every one identical: RV30 `141a.rm`, `firstframenokey.rm` (opens with a P picture), `hi1.rm`,
  `rv30.rm` (FATE), `rv30_cmsg24_test.rmvb`, `sample.rm`, `teaser.rm`; RV40 `20040506.rm` and
  `test.rmvb` (both with the concealed all-skipped pictures), `dquant1.rm`, `issue747.rm`,
  `packet_timestamp.rmvb`, `paycheck_paramount_450k_480x.rmvb`, `Sample.rmvb`, `spygames-2MB.rmvb`.
- Encoder: `FFmpegDecodesTheEncodersOutputExactlyAsThisDecoderDoes` muxes the output into RealMedia and
  requires FFmpeg's pictures to equal this decoder's byte for byte.

## Not verified

- Streams that switch picture size mid-stream (RV30 size indices, RV40 size changes) were only exercised
  through the header parser tests, not against FFmpeg on a real file.
- A P picture that opens a stream reads beyond the visible picture of FFmpeg's mid-grey stand-in, where
  FFmpeg's buffer is not grey; such a first picture can differ at the right and bottom edges when the size
  is not a multiple of 16.

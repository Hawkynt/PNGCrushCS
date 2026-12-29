# ASUS V1

An intra-only DCT codec ASUSTeK wrote for its own TV tuner cards, read from Michael Niedermayer's
"ASUS V1/V2 Codecs" (asv1.txt, 2003–2016, GNU FDL/GPL) — a real bitstream specification and not a
paraphrase of anyone's decoder: every field width, both variable-length code tables and the
dequantisation formula are printed in full, with a six-entry changelog naming two authors and a worked
example decoder whose own description of the coefficient-group loop is exactly how a reader independent
of the document's prose confirms it was read correctly. Every picture is coded on its own — there is no
motion compensation and no prediction between pictures of any kind — so a packet always decodes to
exactly one picture and nothing is ever held back.

A macroblock is 16x16 luma as four 8x8 blocks and one 8x8 block each of Cb and Cr, the same 4:2:0 shape
and the same top-left/top-right/bottom-left/bottom-right quadrant order ITU-T H.263 uses, so this reuses
that codec's picture buffer, inverse transform and studio-range colour conversion rather than writing new
copies of them. What is ASV1's own: a single quantisation parameter carried once in the stream's
codec-private data rather than in every packet; coefficients dequantised against ISO/IEC 11172-2's own
intra matrix, scaled by a factor of sixty-four and floor-divided by that one quantiser; a block read as an
eight-bit DC field and up to ten groups of four coefficients, each group's own pattern code naming which
of its four positions are coded and an explicit End Of Block code standing in for an eleventh; and a
packet stored with every four-byte word's byte order reversed before any of that can be read.

**Two things the document states as a diagram and this settles by measurement.** Its coordinate diagrams
— the sixteen coefficient groups across a block, and the four positions within one group — are drawn as a
page reads, left to right then top to bottom, but a real encoded picture only reconstructs when the row
and column each diagram states are swapped, at both levels at once: a flat frame's every DC field matches
its known pixel value regardless, since that identity does not depend on where an AC coefficient lands,
but a frame with real detail only reconstructs against ffmpeg's decode once the swap is applied. And
"byte-swapped 32-bit words" needed no correction at all once tried literally — reversing each four-byte
group once, up front, leaves an ordinary most-significant-bit-first reader for everything after it.

**Right column and bottom row.** A picture whose size is not a whole number of macroblocks codes the
macroblocks that are, in raster order, then the partial-width column top to bottom, then the
partial-height row — including its own corner — left to right, exactly as clause 3.1's own worked example
draws it.

**Measured.** Five streams built here with ffmpeg's own encoder — 64x64 to 352x288, one of them 100x60
and so not a whole number of macroblocks in either direction, quantisers 1 to 31, and content from flat
colour through a hard-edged colour bar pattern to a fractal zoom — 325 frames in all, decoded here and by
ffmpeg and compared **plane by plane**, not in RGB, sampling every frame rather than the endpoints. Every
plane of every frame differs from ffmpeg's decode by at most one level, flat across every stream rather
than growing, which is the shape of the shared inverse transform's own rounding and not a defect — the
same residual this library's MPEG-1, H.263 and H.261 decoders measure against the same oracle, for the
same reason: none of these formats specifies the transform as an algorithm, only as a formula.

**Writing it.** The encoder is the decoder read backwards and nothing else: the same two variable-length
code tables inverted at start-up rather than transcribed a second time, the same coefficient-group scan,
the same macroblock walk, and the same word byte-swap — which is its own inverse, so applying it is
literally the call the decoder makes to undo it. The forward transform is the adjoint of the inverse
this package evaluates, so a coefficient quantised at the finest step comes back to what went in. What
the document leaves to the encoder, this settles once: one quantisation parameter of eight for the whole
file, every picture whole (there is nothing else it could be), trailing empty coefficient groups never
written because End Of Block ends the block anyway, and a level chosen by evaluating the decoder's own
`(level * f) >> 4` for the two candidates that can win — that shift rounds down on both signs, so the
plain quotient would reconstruct half a step low everywhere.

**Forty positions of sixty-four.** Clause 3.3 states coefficient groups ten to fifteen "cannot be coded
(they must be 0)", and End Of Block is why: there is no way to reach a later group without writing every
earlier one. So the twenty-four highest-frequency positions are dropped before quantisation decides
anything rather than written and then refused. That is the whole of what ASV1's coding cannot express
and the whole of why its pictures are coarser than ASV2's at the same effective step.

**Measured, the other way round.** A writer checked only by its own reader is worth less than no writer,
because the two can share a misunderstanding. So the reading direction was re-confirmed first: eight
streams **ffmpeg's own encoder** wrote — 34x18 to 352x288, quantisers 1 to 31, 72 frames — decoded here
and by ffmpeg and compared plane by plane, every plane of every frame within one level and two of the
eight identical. Only then is this package's decode admissible as the second opinion below.

Ten streams written here — 34x18 to 352x288, four of them not a whole
number of macroblocks, content from a flat colour through `testsrc2`, `mandelbrot`, `smptebars`,
`rgbtestsrc` and a gradient to uniform noise, 82 frames in all — were muxed to AVI by this package's own
writer and handed to ffmpeg 9.0.1. It accepted every frame of every file with no message at all and
produced all 82 pictures. Compared **plane by plane** against this package's own decode of the same
bytes: 14838 differing samples of 2869164, none by more than one level, which is the same
transform-rounding residual the read direction shows. Against the pictures that went in, the mean peak
signal-to-noise ratio over the nine non-flat streams is 37.2 dB and the flat one is exact. On the same
ten clips at the same quantiser, ffmpeg's own ASV1 encoder writes 331868 bytes of AVI where this one
writes 261704, and is closer to the source on two of the ten (by 0.05 dB and 0.01 dB), further on five
and level on the other three.

What refuses, by name: a quantisation parameter of zero, which the dequantisation divides by; a
coefficient group's pattern naming the block's own DC position, which the document states must always be
coded as zero and read from the separate DC field instead; a block reading an eleventh coefficient group
without having reached End Of Block first; and codec-private data shorter than the eight-byte global
header the document's own bitstream clause needs. The encoder refuses a stream that is not video, a
picture size the container never stated, and a picture of a size other than the one the stream was
opened at — the bitstream carries no picture size, so a stream cannot change one.

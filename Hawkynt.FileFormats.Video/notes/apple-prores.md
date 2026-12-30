# Apple ProRes

Written from SMPTE RDD 36:2022, which is the published description of the bitstream and is cited by
clause throughout the source. Intra only, so there is no reference handling at all: every frame is a
whole picture, a seek needs nothing decoded before it, and a difference in one frame cannot become a
difference in the next.

One bitstream under six names. The profiles — Proxy, LT, Standard, HQ, 4444 and 4444 XQ — differ in
how hard an encoder quantises and whether it writes 4:2:2 or 4:4:4, both of which a decoder reads out
of the frame rather than off the tag. **There is no sample depth in a ProRes frame at all**: 7.5.1
gives the conversion from the transform's output to samples of any depth and leaves the choice to the
decoder, so the depth taken here is the one the profile is coded for — ten bits for the 4:2:2
profiles and twelve for the 4:4:4 ones.

Coefficients are coded with Golomb-Rice/exponential-Golomb combination codes whose codebook adapts to
the previous symbol, with three adaptations running at once and each reset per component per slice to
a stated non-zero value rather than to nothing. Two details are easy to get wrong and neither fails
loudly: **a DC difference is negated when the one before it was negative**, so the sign is state and
not just the magnitude; and **the four 4:4:4 chroma blocks of a macroblock run top to bottom then
left to right where the four luma blocks run left to right then top to bottom**, which the
specification prints a note of its own about.

Measured against ffmpeg on the planes, at the coded depth, before any reduction to eight bits —
against `-pix_fmt yuv422p10le` and `yuv444p12le` — because this library interpolates chroma where
ffmpeg replicates and a comparison on packed colour measures that disagreement instead of the decode.
Re-measured against ffmpeg 9 over 80 ffmpeg-written 4:2:2 movies — profiles 0 to 3 of both
`prores_ks` and `prores_aw`, two sources, 40x24 to 1280x718, five frames apiece, 200,407,040 samples
of `yuv422p10le`: **every sample is within one level**, 720,615 of them differing and one being the
only difference that ever occurs. That residue is the inverse transform and nothing else — RDD 36
specifies no particular IDCT and requires only the accuracy of its Annex A, so this evaluates the
defining sum in double precision rather than reproducing anyone's fixed-point approximation.
**Alpha is exact**: 8- and 16-bit alpha both decode to ffmpeg's values with no sample differing
anywhere, which it should, since ProRes codes alpha losslessly with no transform in the path.

The clamping bounds are the second of the two 7.5.1 offers — the permissible video levels rather than
the full 0 to 2^b−1 — and the permissible video levels scale with the depth: 4 to 1019 at ten bits and
16 to 4079 at twelve. Taking the wider pair instead puts a scatter of samples exactly four levels
apart at the extremes of a heavily quantised picture and nowhere else, which is how the choice was
found.

**At twelve bits ffmpeg does not scale them, and that is the whole of the 4:4:4 disagreement.** Its
`CLIP_MIN` is the constant 4 at both depths, so it clamps a twelve-bit sample to 4 and 4091 where
RDD 36 asks for 16 and 4079. Over 20 ffmpeg-written `ap4h` and `ap4x` movies, 75,152,640 samples of
`yuv444p12le`: 1,571,468 differ by one — the transform residue again — and **66,133 differ by more,
every single one of them a sample this decoder put at exactly 16 or exactly 4079** and ffmpeg put
somewhere in 4 to 14 or 4081 to 4091, for a largest difference of twelve. There is no third case. So
the "within one level everywhere" that holds for the 4:2:2 profiles does not hold for the 4:4:4 ones
against this decoder, and the difference is a clamping rule rather than a decode: away from the two
extremes of the range the two agree to within one level there as well.

Reducing the samples to the eight bits a `RawImage` holds is folded into the colour conversion so
that a sample is rounded once. It is worth saying why this is not `ChannelScaling`'s reduction:
that one narrows a channel which fills its range, `v * 255 / max`, whereas 7.5.1 fixes black at
`16 * 2^(b-8)` and white at `235 * 2^(b-8)`, so moving a Y′CbCr sample between depths is an exact
power of two. Ten-bit white is 940, and `round(940 * 255 / 1023)` is 234 where the format says 235.
Alpha is the opposite case — 7.5.2 does define it as filling its range — so that one is
`ChannelScaling.Reduce16` exactly. Reducing the planes first and converting afterwards, rather than
folding the two together, moves up to three levels of RGB on a fifth to a third of the samples.

What refuses: a bitstream version later than the two RDD 36 describes; a reserved `chroma_format`,
`interlace_mode` or `alpha_channel_type`; a `quantization_index` outside the permitted 1 to 224; a
packet that is not a compressed frame; any structure whose stated size does not fit inside the one
containing it; and non-zero frame stuffing where RDD 36 permits only zero bytes.

What is read although 6.4 says it should not exist: a bitstream version 0 frame stating 4:4:4 or an
alpha channel. 6.4 fixes both at version 0's values, and this was refused until the read-direction
oracle was pointed at ffmpeg 6.1 and found that every ProRes 4444 frame ffmpeg wrote before it began
stamping version 1 is exactly that — and that ffmpeg's own decoder reads them. Version 1 added no
field to the header and moved none, so the frame is read as the version that does carry the syntax
and `ProResFrameHeader.DeviatesFromItsStatedVersion` records that it was not written by the letter of
the clause. The writer here still stamps version 1 whenever it writes 4:4:4 or alpha.

The same oracle run found the second half of it. Those ffmpeg versions also leave the **last sample of
every alpha slice out of the file**: `encode_alpha_plane` emits the first sample and then
`num_coeffs - 1` more, and ffmpeg's decoder never notices because reading past the end of its bit
reader yields zeroes. This decoder reads zeroes there too, so the sample neither file contains is
reconstructed identically by both and the comparison against ffmpeg stays exact;
`ProResPlanes.TruncatedAlphaSamples` counts them. The zeroes are a fixed small supply rather than an
endless one, because a slice that stops a hundred samples short is damaged and a plane of synthesised
alpha would be exactly the plausible wrong picture the rest of this decoder refuses to produce.

**Writing covers all six profiles and both picture structures the format has.** `apco`, `apcs`,
`apcn` and `apch` are ten-bit 4:2:2; `ap4h` and `ap4x` are twelve-bit 4:4:4. The 4:2:2/no-alpha
combination stays at bitstream version 0, while 4:4:4 or alpha uses version 1 as 6.4 requires. A
32-bit 4444 sample description writes the frame's alpha losslessly, choosing the eight- or sixteen-bit
alpha syntax from the source representation; a 24-bit description writes colour only. Every packet
is still a key frame because ProRes has no P or B pictures and no forward or backward references.

Interlace is two independently coded field pictures, not prediction. An existing QuickTime `fiel`
child selects top-first (`0x0201`) or bottom-first (`0x0206`), which become RDD 36 interlace modes 1
and 2 and select the interlaced coefficient scan. QuickTime's two orders whose coded and displayed
orders disagree (`0x0209` and `0x020E`) are refused: the ProRes frame header has no second field-order
flag with which to preserve that distinction. The writer also refuses an unknown profile tag, a
picture whose size is not the stream's, and a sample entry whose own size cuts off the child atoms it
would otherwise be tempting to parse past.

**The outward check runs in both directions, because one direction is not enough.** Twenty-four
generated frames are muxed and handed to **ffmpeg**: all six profiles progressive, both field orders
in `apcn` and in `ap4h` at a height whose fields are twenty-five rows, a varying matte at both depths
in both 4:4:4 profiles, a binary matte, a wholly opaque one, a 4444 stream that states no alpha at
all, and an interlaced 4444 frame with a matte that changes on every row. Twelve more frames go the
other way: ffmpeg writes them — every profile, `alpha_bits` 16, 8 and 0, both field orders — and this
package reads them beside ffmpeg's own decode of the same file. The comparison is on `yuv422p10le`,
`yuv444p12le` and `yuva444p12le` component planes, and ffmpeg reports no decoding error on any of the
thirty-six.

Three tolerances, each for a different reason. Between the two decoders over one bitstream, **one
coded level** — the inverse-transform residue, and nothing else, once the source is band-limited so
that ringing at a hard edge does not widen it. Between ffmpeg's decode and the *source picture*,
**the quantisation each profile's data rate buys**: 40 levels for Proxy down to 4 for 422 HQ, and 16
at twelve bits for both 4444 profiles. And for alpha, **nothing at all** — it is run-length coded
with no transform and no quantiser, so ffmpeg's plane has to be the matte that went in, sample for
sample.

That middle comparison is the one a round trip cannot replace and a two-decoder comparison cannot
either. An encoder that wrote a field picture with the progressive coefficient scan produces a
perfectly conforming frame of the wrong picture: every decoder reads it with the scan RDD 36 says to,
they all agree with each other, and the detail is scrambled in all of them identically. Measured
against the source that defect misses by 271 levels where the tolerance is 6. The same check catches
a lost field parity at 31, and the alpha check catches a matte replaced by opacity at every sample
that was not already opaque.

Each half of the encoder sits in the file its decoding half sits in, and the tests assert the pairs
are inverses rather than merely plausible: the Golomb-Rice/exponential-Golomb writer beside the
reader in `ProResGolombCode`, the run-and-level coder beside the decoder in `ProResCoefficients`, the
forward transform against the inverse over the same `ProResDctBasis`. The block scan and the block
arrangements of Figures 6 to 8 are not duplicated at all — the encoder calls the decoder's own.

**A profile is a policy, not a bitstream mode.** RDD 36 has one decoding process and no profiles;
every frame carries its own weight matrices and every slice its own quantisation index, so a name
selects two things and both of them on this side. The first is the pair of weight matrices in the
frame header, and those are copied rather than derived — the specification prints none of them,
because a decoder is told them by every frame, so the only written statement of a profile's matrices
is in an encoder. All five distinct tables are FFmpeg's `prores_quant_matrices` in `proresenc_kostya.c`: the four
4:2:2 pairs, 422 HQ's again for ProRes 4444, and entry 5 for 4444 XQ's luma, which `prores_ks` writes
only when it is asked for with `-quant_mat 5`. They are interoperability constants carried in each
frame rather than executable encoder logic, and every one was read back out of a frame header FFmpeg
wrote. Provenance is in `Codecs/ProRes/THIRD-PARTY-NOTICE.FFmpeg.txt`. No oracle can check them —
a frame states the matrix it was written with and every decoder believes it — so they are asserted
against those values directly instead.
The second choice is the data rate, taken from the *Apple ProRes White Paper* and divided by the 8160
macroblocks of 1920x1080 and by 29.97 frames a second. That gives bits per macroblock of 184 for Proxy,
417 for LT, 601 for 422, 900 for 422 HQ, 1349 for 4444 and 2024 for 4444 XQ. The last two use the
white paper's 330 and 495 Mbit/s colour-only figures; current Apple support rounds XQ to approximately
500 Mbit/s. Lossless alpha is outside the colour budget because its size is determined by the matte.

**One quantisation index a picture, bisected against that budget.** The index is the smallest of the
1 to 224 that 6.3.1 permits whose coded slices together fit, and 1 wherever the picture already does,
so a simple frame is coded at the finest quantiser the profile's matrices allow and only a frame that
overruns is coarsened. One index for the picture rather than one per slice is not a simplification —
it was measured against the alternative. Capping each slice at its own share of the budget leaves the
easy slices' unspent share unspent and quantises the busy ones far past what the picture as a whole
could afford: on a detailed 1280x718 frame at 422 that coded to under a third of the profile's
allowance while pushing 79 of its 450 slices off the finest quantiser and the busiest of them to an
index above a hundred. Over the same forty streams the picture-wide index is never worse and is up to
**29.4 dB** better, the gain being largest exactly where the content is busiest.

**Measured by ffmpeg's decoder, on the planes.** 64 streams written here, 272 frames, were decoded by
ffmpeg 9 at `-pix_fmt yuv422p10le` — the ProRes decoder's own output format, so swscale is not in the
path — and compared with this package's decode of the same bytes: 150,087,847 samples, 567,418 of
them differing, **and one level is the largest difference anywhere**, which is the same inverse
transform residue the decoder direction shows. ffmpeg emitted no warning on any of the 64, read back
the frame count written in each, and reported the four-character code, the pixel format and the exact
raster every time. The set is the four profiles over 40x24, 176x144, 320x240, 640x360, 720x480,
1280x718 and 1920x1080 from `testsrc2` and `smptehdbars`, plus geometries ffmpeg's own tools decline
to produce as 4:2:2 planes at all — 7x5, 17x17, 33x18 and 41x25, odd in width, in height or in both.

Against the planes that went in, and beside ffmpeg's own encoder on the same source at the same
profile: over the 40 natural-source streams the mean peak signal-to-noise ratio is **57.2 dB here
against 51.7 dB** for `prores_ks`, higher on 29 of the 40 and 11% more bytes in total. The eleven
where it is lower are all rate control rather than coding, and they share one cause: the allowance is
a flat figure per macroblock taken from a 1920x1080 raster, where Apple's own published rates give a
smaller raster proportionally more. Every one of the eleven is at 40x24, 176x144 or 320x240, seven of
them at 40x24 alone — a picture 68 times smaller in macroblocks than any raster ProRes was defined
for — where the budget binds hard and costs 0.2 to 8.2 dB at two thirds of ffmpeg's size. **At
640x360 and above this one is ahead on all sixteen.**

Two smaller choices are worth stating. The frame header says `matrix_coefficients` 2, unknown, as
ffmpeg's encoders do, and the conversion into the planes uses the same height-based fall-back the
decoder applies to an unlabelled frame — BT.601 up to 576 lines and BT.709 above — so a picture
converted here and displayed there goes through one matrix and its inverse rather than two different
ones. And the slices are eight macroblocks, the largest of the four sizes 6.2.1 permits and what
every ProRes file examined here is written with. Padding to whole macroblocks repeats the last row
and column: those samples are transformed and transmitted like any other and 7.5.3 has the decoder
throw them away, so repeating the edge is both the cheapest and the only choice that cannot bleed an
invented value back into the block it shares a transform with.

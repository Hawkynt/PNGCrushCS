# H.265 / HEVC

## Several layers: SHVC and MV-HEVC

What is decoded and shown, and what is refused, is in
[SPEC.md](../../Hawkynt.FileFormats.Images/Codecs/H265/SPEC.md). Measured:

| Checked against | Result |
| --- | --- |
| The 83 SHVC and MV-HEVC conformance streams of the JCT-VC and JCT-3V, by the picture hashes in the streams and the published sums | 82 equal; `HYBRID_A` needs a base layer from outside and is refused |
| FFmpeg 9.1, base view of two spatial videos in MP4, its own test stream and `MVHEVCS_A` to `H` | equal |
| FFmpeg 9.1, both views of those three and of `MVHEVCS_B` and `C` | equal, left and right too |
| 2654 damaged streams | decoded or refused, never another failure |

FFmpeg decodes no scalable stream and refuses three views or views of different sizes, so the published sums are the only
check there. The archives of `SREXT_A` and `SREXT_C` name MD5 sums that fit no file; their sums by picture fit.
To run the streams as a test, unpack each into a folder of its own and name the folder above them in `SHVC_CONFORMANCE`.

HEVC out of MP4 and QuickTime is read by its `hvcC` and `lhvC` boxes.

## One layer

Intra pictures, decoded from ITU-T H.265 itself rather than from anybody's implementation: NAL and
Annex B parsing with emulation prevention, the video, sequence and picture parameter sets, the CABAC
engine with its contexts entered from the normative initialisation tables, the coding tree quadtree,
all thirty-five intra prediction modes with reference substitution and both smoothing filters, four
transform sizes including the 4x4 sine transform the smallest luma blocks use, dequantisation with
scaling lists, residual coding with sign data hiding, per-unit quantiser derivation, wavefront
entropy synchronisation, the deblocking filter, the sample adaptive offset, and Annex C output
bumping.

Forty-two intra streams were compared plane by plane against ffmpeg on every frame — sizes from 34x18
to 640x360, every x265 preset from ultrafast to placebo, coding tree units of 16, 32 and 64, quantiser
groups of 8 to 64, transform depths 1 and 4, the sample adaptive offset and deblocking and sign data
hiding each on and off, transform skip, lossless, quantisers 4, 32 and 48, and runs of 100 and 200
frames. **Every sample of every plane of every frame is identical**, against ffmpeg's default integer
transform and against `-idct faani` alike.

**Predicted and bidirectional slices are refused, and the reason is the interesting part.** The inter
path is written and mostly works: reference picture sets, list construction, merge and advanced motion
vector prediction, temporal candidates, the eight-tap luma and four-tap chroma interpolation, weighted
prediction. Forty-four of fifty measured predicted-slice streams are bit-exact, including long-GOP
runs. The other six build the motion candidate list differently from the reference for certain coding
structures, differing in a tenth of a percent to one percent of samples. A codec here is exact or it
is refused, so it refuses — naming `slice_type` and Table 7-7, and saying that intra pictures are
exact. The code stays in the tree, unreachable, with the reason recorded against it, because the
distance left to run is small and throwing it away would mean finding it again.

Also refused by name: tiles, dependent slice segments, 4:2:2, 4:4:4, monochrome, more than eight bits
a sample, separate colour planes, and the range, screen content and three-dimensional extensions.
There is no `catch` anywhere that returns a blank, a copied or a partial frame.

Coding units coded as raw samples used to be refused there too and are now read. A `pcm_flag` means
leaving the arithmetic decoder where it stands, taking the luma and chroma samples as raw bits at the
sequence's own PCM depths, shifting them up to the reconstructed depth, and restarting the arithmetic
decoder at the byte after them — **keeping the probability contexts it had adapted**, because
`pcm_sample()` restarts the registers and nothing else. Reinitialising them is the mistake that a
round trip cannot see: this package's own decoder would be the only decoder reading the stream that
way, and the `split_cu_flag` in front of the next coding unit is context coded, so every other decoder
would diverge immediately. The check is therefore ffmpeg's decode of the same slice, required to be
identical to this decoder's.

**Encoding writes a group of twelve: one IDR picture, then eleven predicted ones.** The IDR is made
of PCM coding units, which store their samples exactly and need no transform, quantiser or residual
syntax. The eleven after it are ordinary inter coding units, and getting there meant building the
half of the coder that was missing.

The CABAC engine used to **decode only**. Writing a prediction unit, a motion vector difference or a
quantised coefficient means producing arbitrary bins, so the arithmetic *encoder* came first, sharing
its probability tables with the decoder so the two cannot hold different numbers. Carry propagation
is the part the decode direction has no counterpart for: adding to the low end of the interval can
reach bits decided thousands of bins ago, so a byte of all ones is held back until a byte that can
absorb a carry settles it. On top of that sit the residual writer — a mirror of the reader, pass for
pass and context for context, because the contexts are derived from what has already been coded — and
the forward transform and quantiser, which are the inverses of the normative ones.

**A motion vector is never sent whole**, and that decided the shape of the encoder. What the
bitstream carries is a merge index, or a difference against a predictor, and both are derived from
the neighbouring blocks. An encoder cannot say what to write until it knows what the decoder will
predict, and the only safe way to know is to run the decoder's own derivation — a second copy of
clause 8.5.3.2 would produce a stream that decodes cleanly to the wrong samples whenever the two
disagreed, with nothing in the stream to say so. So `H265MotionPrediction` and
`H265MotionCompensation` now run against an interface the frame decoder and the picture encoder both
implement, and the encoder predicts with the decoder's own code.

The reconstruction is built as the picture is coded, because the next picture predicts from what a
decoder will have rather than from the source. Deblocking and sample-adaptive offset are switched off
in the parameter sets, which costs a little quality at block edges and means the encoder does not
have to run the filters to stay in step.

**Reference index, prediction unit shape and coding unit size are now chosen rather than fixed.**
Motion is searched to quarter-sample precision against every active reference, by running the
decoder's own interpolation and measuring what it leaves behind, so the search cannot disagree with
the decoder about filter rounding or edge extension. Square, horizontal-half and vertical-half
prediction units compete, as do 32x32 and 16x16 coding units, on distortion plus a quantiser-derived
estimate of what the syntax costs. It is a bounded search rather than HM's exhaustive one: the rate
term estimates bins instead of trial-encoding each candidate through a cloned CABAC state.

Half prediction units are only offered where the sequence allows the root transform to stay unsplit.
Clause 7.4.9.8 infers a transform split for an inter coding unit whose partition is not 2Nx2N when
`max_transform_hierarchy_depth_inter` is zero, and this writer emits one transform leaf per coding
unit, so the video sequence parameter set advertises one level of inter transform hierarchy and the
still-picture one does not offer the shapes it could not write.

**The vertical split is where the shared derivation turned out to be wrong.** Clause 6.4.2 asks first
whether a neighbour lies inside the coding block being decoded: one that does is available outright,
and only one that does not is put to the z-scan availability of clause 6.4.1. This package ran
everything through the z-scan. Prediction blocks are decoded in partition order, which is not the
z-scan order of the minimum blocks they cover, and for the right-hand block of an `Nx2N` split the two
disagree — the z-scan places the left neighbour, the bottom of the block decoded immediately before,
*after* the current block and calls it unavailable. So the A1 candidate vanished from motion vector
prediction, the written difference was a difference from a predictor no conforming decoder derives,
and the block came back from somewhere else entirely. A `2NxN` split orders the same way as the
z-scan and was unaffected, which is why horizontal halves were exact and vertical ones were not.

It was invisible until the encoder emitted the shape: nothing in the decoder's corpus needed the rule,
and once the encoder did, encoder and decoder read the same wrong derivation and agreed with each other
perfectly. ffmpeg did not, and drift accumulated down each group of pictures — a mean absolute error
per frame climbing from nothing to twenty-five while every round trip in this package stayed green.

What the writer still does not do: asymmetric motion partitions, quartered prediction units, and
trial-encoding candidates through a cloned CABAC state. Each costs compression; none costs
conformance.

What the writer does produce is ordinary Main profile, not Main Still Picture — the still profile
permits one picture and a video track is not one picture — with VPS, SPS and PPS carried in an
`HEVCDecoderConfigurationRecord` and length-prefixed samples, so a Matroska or ISO-media container
needs nothing out of band. Because PCM samples are exact, the only difference a correct decode can
show is the 4:2:0 conversion an RGB source went through; a 4:2:0 source comes back unchanged. Odd
dimensions are refused rather than quietly rounded, because rounding them changes the display
geometry the caller asked for.

Verification runs outward as well as in a circle. The arithmetic encoder and the residual writer are
held against the reader they have to agree with — over blocks that reach the corners of the syntax,
and asserting that both directions end with the same context states, not merely the same values,
because a coder that agreed on the bins but diverged on the states would pass a shorter test and fail
on the first slice long enough to matter. A predicted and a bidirectional picture are then
coded and handed to **this package's own decoder**, whose reconstruction has to match the encoder's
sample for sample -- not closely, exactly, because the encoder predicts the next picture from its
reconstruction and the decoder from theirs, and a difference of one sample is drift. Finally a
twenty-four-picture clip crossing two group boundaries goes to **ffmpeg** as a raw byte stream and
every frame is compared in display order. The two checks answer different questions: ours says the
two halves of this package agree, ffmpeg's says they are both right -- which is what caught the
Table 9-30 transcription above. Displacing one written vector by a single sample fails either.

Twice now the round trip has been the check that passed while the stream was wrong, so the outward
one was made exact rather than approximate. Each shape the writer can emit -- a horizontal half, a
vertical half, a split coding unit, a second reference index, a bidirectional picture whose two halves
predict from different lists -- is coded on its own, handed to ffmpeg, and **required to come back
identical to the encoder's own reconstruction, sample for sample in all three planes**. Decoding HEVC
is normative, so the encoder's reconstruction is a prediction about what every decoder will do, and
ffmpeg either confirms it exactly or the stream does not conform. A tolerance would measure quality;
the question here is agreement. Reinstating the clause 6.4.2 mistake fails three of those cases and
the twenty-four-picture clip; writing every reference index as zero fails the multi-reference one;
wiping the CABAC contexts at a PCM restart fails the PCM one.

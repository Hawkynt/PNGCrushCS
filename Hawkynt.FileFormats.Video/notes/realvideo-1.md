# RealVideo 1

RealVideo 1 is ITU-T H.263 from the macroblock layer down with a different picture header on top, so
it is the H.263 decoder above with its own header reader and its own idea of where a picture begins
and ends. Nothing of the block layer is written twice.

What the header replaces: H.263 states the picture size as one of five named formats, where RealVideo
carries none at all and takes it from the container — a stream whose container lost the size is one
nothing can decode. H.263 codes a picture as one run of macroblocks broken by optional group headers,
where RealVideo cuts a picture into independently coded runs, each restating the picture's type and
quantiser and naming the macroblock it begins at and the number it carries, and sends each run in its
own packet so that losing one costs part of a picture rather than all of it. And H.263 keeps its
vectors inside the picture unless Annex D is signalled, where RealVideo always lets them point
outside it and reads the edge sample — there is no bit to turn that off with.

The runs carry no start code and the padding between them is not fixed, so where each begins is taken
from `CodedPacket.FragmentOffsets` rather than searched for. That is the seam working: the container
knows where it cut because it did the cutting, the decoder needs it and cannot recover it, and neither
has to know anything else about the other.

**Measured.** Twenty-seven encoded streams, 238 frames, compared with ffmpeg plane by plane and frame
by frame — 96x64 to 352x288, quantisers 2 to 31, intra-only and groups of pictures up to fifty.
Against `-idct faani`, **235 of 238 frames are identical sample for sample**; the other three differ
in five samples between them, always by one level. Against ffmpeg's default integer transform, 87 197
samples of 24 million differ at a maximum of two levels — the same size as the difference between
ffmpeg's own two transforms, which is the residual H.263 Annex A exists to allow.

**What it refuses, by name.** RealVideo 2, 3 and 4 are not accepted at all rather than accepted and
then failed, so a caller asking whether anything reads an `RV40` stream is told no once. Within
RealVideo 1 only revision 0 of the bitstream — version word `0x10000000`, which is what ffmpeg's own
encoder writes — is implemented; the recordings on the sample servers state `0x10001000` and
`0x10003001`, and those are a different bitstream below the picture header rather than the same one
shifted, since no offset into one of their pictures decodes even three macroblocks with the H.263
tables. A first run that leaves its macroblock position out is refused for the same reason: no
measured stream does it, so the shape of such a header is unverified, and reading it wrongly would
produce noise shaped like a picture instead of an error. A PB-frame is refused where it is signalled.

**Encoding writes intra and predicted pictures.** The shape is the one MPEG-1 and H.261 use here —
groups of twelve, prediction taken from a decoder this encoder drives with its own output rather than
from the source, a whole-pixel search whose incumbent is the zero vector so a background macroblock
can reach the state that lets it go untransmitted — but two things in the macroblock layer are H.263's
alone and are where a writer built from the MPEG one would go wrong.

The first is the vector predictor. Clause 6.1.1 predicts from the **median of three neighbours** —
left, above, above-right, with substitutions at the edges applied in the Recommendation's own order —
and not from the previous macroblock's vector. The predictor a decoder forms therefore depends on
macroblocks a whole row apart, so an encoder keeping a running vector of its own would agree with the
decoder about the first macroblock of a picture and about nothing after it. The rule is read here in
the same order it is read there, which is what makes the first macroblock predict from zero instead of
from whatever the arrays happen to hold.

The second is CBPY, which **states the complement of an inter macroblock's luminance pattern** and the
plain value of an intra one's. Writing it uncomplemented names exactly the blocks that were coded as
pure prediction: a picture, and the wrong one. Alongside it, COD (5.3.1) is the bit that makes a
predicted picture cheap at all — set, and the macroblock is not transmitted, is the co-located
macroblock of the reference, and counts as a zero vector for every later predictor.

Vectors are whole-pixel in luminance and so land between chrominance samples half the time, where the
prediction is formed by the decoder's own interpolation rather than rounded to the nearer sample; the
search is kept inside the -16 to 15.5 whole pixels the baseline allows, because each Table 14 code
stands for two differences sixty-four half-pixels apart and a vector beyond the range comes back as
the other member of the pair.

Verification runs outward: a twenty-four frame clip crossing a group boundary is written out and
decoded by **ffmpeg**, every frame compared rather than only the first — the registry's own oracle asks
for frame one, which in a group is the intra picture, so a vector coded against the wrong predictor, a
CBPY written uncomplemented or a misplaced COD bit would pass it and fail in a real player on frame
two. A still scene is also required to converge, which is what actually demonstrates COD firing.

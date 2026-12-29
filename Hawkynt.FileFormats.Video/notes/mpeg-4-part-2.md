# MPEG-4 Part 2

Intra, predicted and bidirectionally coded pictures at Advanced Simple Profile, less quarter-sample
motion: the block layer with both coefficient tables and all three escape forms, prediction of an
intra block's DC and first row or column from its neighbours with the scan that goes with the
direction chosen, both inverse quantisation methods with the default and any loaded weighting
matrices, one and four motion vectors per macroblock, vectors that point outside the picture, the
direct prediction mode of a bidirectionally coded macroblock, and video packets. Frames come out in
display order, so an anchor is held until the next one arrives and `Flush` is not empty at the end of
a stream.

A stream in an ISO base media file usually carries its headers in the sample entry rather than in its
packets, so the codec walks the `esds` descriptor to find them — which is the codec's business and
not the container's, and is why the container hands over the sample entry verbatim.

Twenty-seven encoded streams, one thousand and eighty-three frames, were compared with ffmpeg's
decode of the same bitstreams plane by plane and sample by sample — sizes from 64x48 to 352x288,
quantisers 1 to 25, both quantisation methods, one and four vectors per macroblock, up to four
bidirectionally coded pictures between anchors, video packets, and groups of pictures from a single
frame to a hundred. Seventeen of the twenty-seven match on every sample of every frame; the rest
differ in at most sixty samples of a frame out of thirty-eight thousand, by one level. That residual
is the transform's, which Annex A specifies as an accuracy bound rather than as an algorithm.

The long streams are the ones that matter. A group of pictures that starts afresh every few frames
displaces any error before it can be seen, so a wrong reference or a wrong time base looks like
rounding; the streams here that carry one intra picture and a hundred frames after it are what a
bidirectionally coded picture's time base is actually measured against.

Two decisions are worth reading the code for, because both are places where following the standard's
words literally produces a decode that disagrees with every encoder in existence: the mismatch
control of clause 7.4.4.5 is applied to non-intra blocks only, and the inverse transform rounds an
exact half to the even value. Each is measured in the remarks beside it.

What is not implemented refuses and says so, naming the clause: quarter-sample motion vectors,
sprites and global motion compensation, interlaced coding, overlapped block motion compensation, data
partitioning, scalability, non-rectangular shape, samples of any depth but eight, chroma formats
other than 4:2:0, newpred, reduced-resolution pictures and the complexity estimation header.

The vendor four-character codes were measured the same way the pictures were. `XVIX`, `BLZ0`, `DM4V`,
`DXGM`, `HDX4`, `SEDG`, `SMP4` and `WV1F` each name this bitstream in ffmpeg's own AVI tag table, and
each was checked against two elementary streams rather than taken on that word: 176x144 over fifty
frames and 352x288 over a hundred with one intra picture at the front, written into an AVI under each
code in turn so that only the four letters differ. Under every code the decode here is identical to
the decode of the same stream under `XVID` — 3.8 and 30.4 million samples, none differing — and the
difference from ffmpeg's decode of the same file is the same in every case, which is the transform's
residual and not the code's. A code that is only a name costs nothing to take, and refusing it costs
a file every other tool plays.

`DVX3` was checked the same way and is **not** one of them: it names Microsoft's MPEG-4 version 3, so
it is claimed by the version 2 decoder beside this one and refused there by name. Matroska's
`V_MPEG4/MS/V3` is the same bitstream under that container's name and is refused with it.
**Encoding writes I, P and B pictures with searched motion in every predicted one.** Twelve displayed
pictures to a group, two B-VOPs between anchors, and the reference a picture is built on is read back
out of this encoder's own reconstruction rather than taken from the source.

Three rules here are the ones a writer gets wrong, and each of them is invisible until something
exercises it.

**low_delay has to be stated, not left out.** `vol_control_parameters` carries it, and a decoder that
finds no `low_delay` does not treat the question as open — it takes the stream as low-delay, and then
meets a B-VOP it was told could not exist. FFmpeg says so in as many words ("low_delay flag set
incorrectly") and refuses the picture. The block is written because this encoder reorders.

**A B-VOP's vector predictor is the last vector of the same direction**, not a median of neighbours
and not something that restarts each macroblock row. It runs from the start of the video packet, or
of the picture where there are no resync markers, and only a macroblock that actually carries a vector
of that direction moves it: a forward-only macroblock advances the forward predictor and leaves the
backward one alone. The decoder in this package reset both predictors at the head of every macroblock
row until this encoder gave it a B-VOP with real motion in it — a mistake that costs nothing for as
long as every B vector is zero, and then makes every macroblock after the first in a row reconstruct a
vector nobody coded. FFmpeg reading the same stream correctly is what located it.

**A macroblock the following anchor did not code is not in a B-VOP at all.** That is a rule about
where syntax elements are and not only about what they mean, so an encoder that writes one anyway
puts every macroblock after it in the wrong place. It follows `not_coded` in the P-VOP, which is what
makes a predicted picture cheap in the first place — and for that to fire at all the search has to
return a zero vector for a macroblock that did not move, which is why the zero vector is the incumbent
and only a strictly better candidate displaces it.

The chrominance vector is derived from the sum of the macroblock's four luminance vectors through
7.6.2's rounding table — four times the single vector, for a macroblock that carries one — and not by
halving. The two agree on some vectors and not others, and the disagreement is a colour fringe on
moving edges that no luminance comparison sees, so the derivation used here is the decoder's own
routine rather than a restatement of it.

Verification: a twenty-four frame clip of genuinely moving content, crossing a group boundary, is muxed
and decoded by **ffmpeg** with every frame compared. Counting the pictures back proves the reordering
and nothing else — a vector coded against the wrong predictor, folded the wrong way, or halved for
chrominance with the wrong operator still yields the right number of pictures, just not the right ones.

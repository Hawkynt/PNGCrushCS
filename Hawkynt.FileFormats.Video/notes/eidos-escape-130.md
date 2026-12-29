# Eidos Escape 130

The FMV codec that replaced Escape 122 and Escape 124 for the PC Tomb Raider era, carried in the
ARMovie/RPL container above and sharing almost nothing else with either predecessor: no codebook and no
quadtree, just a picture built from 2x2 blocks in a mixed Y'Pb'Pr' colourspace, each block a flat
colour, a four-way brightness pattern around one, or a clone of the block before it. Read from the
format's own "EIDOS ESCAPE Codec 130" technical description — mirrored at
`multimedia.cx/mirror/dec130-spec.txt`, a reverse-engineer's account of disassembling Eidos' own
`dec130.dll` rather than a paraphrase of any other project's decoder — and checked against real files
at every point real files could settle it, four of which turned out to need a different reading than a
literal one gives.

**Every skip code is decremented by one, not only the frame's first.** The specification's own table
gives a skip code's four tiers as stating `1`, `v+1`, `v+8` and `v+263` blocks skipped, and says only
the picture's first skip code is decremented by one to address its own top-left block. Read literally, a
keyframe — which the same specification states may only ever skip zero blocks — could never actually
skip zero anywhere but its own first skip code, since every tier's stated minimum is one. Measured
against real keyframes, every skip code decodes to that minimum and every one of them has to mean zero:
applying the `-1` correction uniformly is what turns a full 320x240 keyframe into exactly 19,200 explicit
block codes with nothing skipped, consuming the bitstream to within a handful of bits of its own stated
length.

**A block code's "previous block" resets to zero at the start of every frame, not only the very first
one.** The specification's own "Persistent Storage" section states Y'/Pb'/Pr' are initialised to zero
"before decoding the first frame" and are otherwise carried across frame boundaries. Read literally, a
delta-coded block at a later frame's own top-left corner would adjust against whatever the picture's
*last* block held several frames back — measured against a real interframe whose own first coded block
is a Y-adjust code, that reading is off by a magnitude no adjustment code can cover, where treating every
frame's own first coded block as adjusting from a fresh zero reproduces the file exactly. Only the
delta and reuse reference resets each frame; the picture's own per-position state a *skip* copies
forward is untouched.

**A four-brightness block's five-bit Y' field is doubled to the shared six-bit scale in all three of its
own variants**, not only the two the specification calls it out for. Its own words — "ccccc0 ⇒ New Y'.
(Note the trailing 0)" — appear only where a Pb'/Pr' field follows, and say nothing for the plain
"Set Y" variant. Fit against 71,267 pixels of one real file's own keyframe, its four-brightness and
single-colour blocks together, doubling that field uniformly reproduces every one exactly; leaving the
one undoubled variant as read reproduces none of them — corroborated afterward by all five files' own
full decodes matching ffmpeg byte-exact end to end.

**"Reuse previous block" clones the whole rendered block, sign pattern included** — the specification's
own word for it is "cloning," and a real file's own reuse code following a four-brightness block
reproduces that block's non-uniform four pixels rather than a flat repaint of its shared base colour.
Every other single-colour code that only restates Y' leaves the previous block's own sign pattern behind
and paints flat, which is what the rest of every file measured needs.

**MultimediaWiki's own correction to the chroma adjustment table was not carried here.** Its Escape 130
page states plainly that the source document above "had errors" in this one table and prints a
different reading for three of its eight entries. Measured against 202,374 absolute Pb'/Pr' block codes
and every adjustment code reachable from them, on the one real file found with genuine colour rather
than the near-flat greyscale most of the others open on, the source document's own table, unmodified,
reproduces every Cb and Cr sample of every picture with no difference at all — settling which of the two
tables real files were actually encoded against, without needing to try the wiki's own three altered
entries against the same data at all.

The colourspace conversion itself uses the specification's own nonlinear Pb'/Pr' table rather than the
plain linear one it also offers as an alternative: fit the same way, `U = round(256 × table[Pb'] + 128)`
and `V = round(256 × table[Pr'] + 128)` reproduce every chroma sample exactly, where the linear mapping's
own best-fit line reproduces well under half of the same samples.

**Measured.** Five real files from `samples.ffmpeg.org/game-formats/rpl/` — 320x240, 25 to 869 pictures
apiece, 1,297 in all, one of them a Watch advertisement's own intro carrying genuine colour rather than
the greyscale most of the others open on — were decoded here and by ffmpeg and compared against ffmpeg's
own decoded `yuv420p` planes, sample by sample, every frame of every file: Y, Cb and Cr are all bit-exact
on every one. A direct YCbCr comparison rather than an RGB one is what settles it, for the same reason
id RoQ's own decoder here is measured that way — this decoder converts to RGB for its own output, but
ffmpeg's `swscale` RGB is not perfectly faithful to its own decoded planes, where the codec's native
colourspace is.

What refuses, by name: a picture whose width or height is not a whole number of 2x2 blocks, and — in
`RplContainer` rather than here, since it is the demuxer's own business — an ARMovie/RPL chunk stating
more than one frame.

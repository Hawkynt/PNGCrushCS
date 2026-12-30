# On2 VP3.1

The codec Theora was built from, and all of it: the run-length coded block flags, all eight macro
block coding modes with the eight schemes for coding the modes themselves, motion vectors from either
of two reference frames at half-pixel accuracy, the eighty built-in DCT token codebooks, DC prediction
from four weighted neighbours, the normative integer inverse DCT with its DC-only shortcut, and the
deblocking loop filter.

On2 donated VP3 to Xiph.Org, who built Theora on it, so the free and complete Theora specification is
also the specification for most of VP3 — the two share the frame layout, the transform, the
quantisation, the coding modes, the motion vector coding and the loop filter, and Appendix B of that
document writes down the tables VP3 has hard-coded where Theora carries them in a setup header. What
it does not write down is VP3's own frame header, which it says only is "substantially different".
That was derived from VP3 streams and the derivation is written out where the code parses it: the
number of bits before the coded-block flags was found by decoding whole frames at each candidate
length and keeping the one where every coded block's coefficients were accounted for, and which six
bits hold the quantisation index was settled by decoding both ways and comparing against a reference
decoder. The same goes for where the picture sits inside the coded frame when the size is not a
multiple of sixteen: the specification says the lower left, VP3 files say the upper left, and the
files win.

Seven streams and 3,182 frames — 640x480, 640x272, 480x256, 350x141, 320x240 and 280x200, the last two
of which are not a whole number of macro blocks — were decoded here and by ffmpeg and compared plane
by plane, sample by sample. Every plane of every frame is identical: not close, not on average, the
same bytes, on the 1,505th frame of a run as on the first. That is the only acceptable result, because
the loss happened in the encoder and both decoders are reading what came out of it — and because an
error of one anywhere in the transform or the loop filter is added to the next frame's error and the
one after that, growing until the next intra frame. Counting what two of the streams contain, between
them they use all eight coding modes — including the four-vector mode and both golden-frame modes —
both ways of coding a motion vector, quantisation indices between 17 and 63, and 645,877 half-pixel
predictions.

What is not implemented refuses and says so: a `VP30` stream, which is the earlier VP3.0 bitstream and
cannot be read with VP3.1's rules at any bit offset; a stream whose container states no picture size,
since VP3 carries none of its own; a stream that begins at an inter frame; a packet that ends in the
middle of a frame; a run of block flags longer than the frame has blocks; a coefficient token that
would write past the end of a block; and a frame whose tokens do not account for every coefficient of
every coded block. None of them hands back a picture. That matters more here than in most codecs,
because a frame in which nothing changed is a normal thing for a VP3 stream to contain — so a decoder
that repeated the previous frame on failure would be producing exactly what working looks like.
**Encoding writes intra and inter frames.** A group opens with a key frame and continues with eleven
inter frames, each predicted from the frame before it — read back out of a decoder this encoder drives
with its own output rather than taken from the source, so what the residual is measured against is what
the receiving decoder will hold.

Three of the encoder's choices are worth stating because each is a real property of the bitstream rather
than an internal detail.

**Codedness is decided a whole super block at a time**, and that is not only simplicity. The
block-level pass of the coded-block flags is run-coded with runs that alternate and — unlike the super
block passes — have no escape for a run longer than the table can state. Such a run cannot be split into
two of the same value, because the reader flips between them. Deciding per super block leaves that pass
empty and the question does not arise; the writer refuses an over-long short run outright rather than
emitting a stream that reads back inverted from that point on. The cost is that a super block with one
moving block in it codes all sixteen, which on a codec whose frames are mostly untouched background buys
a whole class of unwritable stream cheaply.

**Modes and motion vectors are written in their literal forms** — three bits for a mode, five bits and a
sign for a vector component. Both are ordinary VP3, selected by flags the decoder reads before either
field, and both avoid a second transcription of tables that exist here only to be read.

**A macro block whose blocks are all uncoded carries no mode at all.** The reader takes its silence as
"inter, no motion" and moves on, so writing one would put every macro block after it a codeword out of
place — and the encoder's own mode array has to agree with that silence, because the DC predictor asks
every block which reference its macro block used before it will use it as a neighbour.

The golden frame is never referenced: every inter macro block predicts from the previous frame, with or
without a vector. The modes that reach for the golden frame, the two that reuse an earlier vector and
the four-vector mode are all read and none is written.

Verification: a twenty-four frame clip crossing a group boundary is muxed and decoded by **ffmpeg** with
every frame compared, not only the first — the registry's own oracle asks for frame one, which is the key
frame, so a miscounted coded-block run, a mode written for a macro block that carries none, or a vector
in the wrong units would pass it and fail in a real player on frame two. A still scene is also required
to converge, which is what demonstrates the coded-block flags firing at all.

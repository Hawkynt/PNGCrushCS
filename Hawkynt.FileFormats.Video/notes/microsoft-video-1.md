# Microsoft Video 1

Vector quantisation over 4x4 blocks: a block is one colour, two colours chosen per pixel by a
sixteen-bit mask, or eight — the block split into four 2x2 quads with two colours each, chosen by the
same mask. A fourth code skips a run of blocks, and that is the whole of the inter-frame coding: a
skipped block is one that did not change, so the frame before has to still be there to be left alone.
Blocks run bottom to top as a bitmap's rows do, and left to right within a row.

Both depths are one decoder because they are one algorithm. What differs is how wide a colour is and,
at sixteen bits, that the choice between two colours and eight is made by the spare top bit of the
first colour rather than by the second flag byte.

The quantisation is the encoder's, so a decoder reading the same bitstream has nothing to round.
Eleven streams were compared with ffmpeg frame by frame — 4x4 up to 320x240, fifty frames of moving
content, noise, colour bars, in AVI and in Matroska — and every frame of every one is identical,
sample for sample. The eight-bit variant is measured the same way against hand-built streams, since
ffmpeg's own encoder writes only the sixteen-bit one.

Colours are 5-5-5 with red in the high bits, which is what ffprobe calls the codec's pixel format and
what decoding a frame each way and comparing with ffmpeg settles; the format description on
multimedia.cx names the channels the other way round. Five bits are widened to eight by repeating
the pattern rather than shifting, the same rule this library's bitmap reader arrived at against the
same tool.

What is not implemented refuses and says so: a depth other than eight or sixteen, a picture whose
sides are not whole blocks, an eight-bit stream with no palette, a skip run reaching past the last
block, a frame that stops before every block is accounted for, and an opcode wanting more bytes than
the packet holds. A skip run of *no* blocks is refused too, and for a different reason: read as the
format describes it the run is a no-op, where ffmpeg abandons the rest of the frame at one. Both
readings produce a picture, they differ across everything after the run, and nothing in the file says
which was meant.

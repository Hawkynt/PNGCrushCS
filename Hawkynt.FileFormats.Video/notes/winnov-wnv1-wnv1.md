# Winnov WNV1 (WNV1)

YUV 4:2:2 from the Winnov Videum capture boards, as Huffman-coded deltas: eight header bytes and then
the picture as a bitstream. The third header byte's high nibble asks for the picture's shift — six
asks for two, the value the FATE films carry, and any other nibble for eight minus the nibble,
clamped to one through four the way ffmpeg's own decoder clamps it while asking in its log for a
sample of the odd value. The little-endian width and height at bytes four through seven are the
picture's own size restated; ffmpeg reads neither and this decoder reads neither either, the geometry
coming from the stream description alone. A macropixel is two pixels and the one chroma pair covering
them, coded in the order luma, Cb, luma, Cr, row after row across the whole picture: the luma chain
runs unbroken from the end of one row to the start of the next, the second luma of a macropixel
predicts from the first beside it, the two chroma chains run unbroken within their own planes, and
every chain starts at nought with each picture — the codec is intra-only and every picture a key
frame.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/wnv1.c`,
Copyright (c) 2005 Konstantin Shishkov, is LGPL-2.1-or-later, which this package's LGPL-3.0-or-later
can absorb — rung 1 of the ladder, taken because the format's own films and ffmpeg's own decoder
could check it. What came across: the sixteen-row code table {symbol, length} exactly as the reference
sets it down; the assignment of the codes in table order; the offset of seven applied to the table's
symbols, which is what makes the code's output a signed number from minus seven to seven with eight
reserved for the escape; the escape taking the picture's value from the eight-minus-shift bits behind
it; the macropixel order and the three prediction chains; the shift's derivation and clamping; the
packet floor of the eight header bytes and a byte for every eight macropixels; the least-significant-
first bit order; and the eight-bit stores that wrap. The attribution sits in
`Codecs/THIRD-PARTY-NOTICE.FFmpeg.Wnv1.txt` beside the code. Converted rather than vendored for the
same reason as `frwu.c`: the decode is a hundred-odd lines of VLC wiring welded to FFmpeg's
internals, so a verbatim subtree would carry a shim layer thicker than the code itself.

**The codes are assigned in table order, not by length class.** This is the one place a canonical
DEFLATE-style reading goes wrong: every code is followed by one bit shifted to the width of the code
that took it, which is why the escape's code is `11111111` and not the `11111110` a length-class
assignment would give — and the reference builds its table for a least-significant-first reader,
which lands every code's bits in the window in the order they appear in the stream. The table's
symbols then carry the reference's offset of seven, so what comes out of a code is a signed number
from minus seven to seven — the deltas are that number times one bit shifted to the picture's shift —
or eight for the escape, which takes the picture's value from the eight-minus-shift bits behind it,
first bit read least significant, shifted back up onto the picture's grid.

**The wiki's shape is right; its shift is not.** The MultimediaWiki's "Winnow Video" page describes
the code as unary runs with a sign bit and a shift of six. The shape is true of the table once the
offset of seven is applied: every code is a run of ones — the magnitude — then a zero and a sign bit,
with the all-ones eight-bit pattern standing apart as the escape, exactly as the page says. The shift
is not: the FATE film's own header asks for two, and every one of its 3,302,400 samples sits on a
grid of fours.

**A tag without evidence is not accepted.** The issue's identity table lists `YUV8` beside `wnv1` and
`WNV1`. No source publishable or otherwise found ties that tag to this codec — not FFmpeg's tag
tables, not this repository's — so the decoder accepts `WNV1` without regard to case and `YUV8` is
not accepted; the over-acceptance a tag without evidence would invite having been the lesson of an
earlier codec here.

**Measured, in both directions and on the samples themselves.** The decoder against the real world:
all eighty-six pictures of the FATE `wnv1-codec.avi` (160x120 — the capture board vendor's own test
movie, its bundle carrying a note that the Winnov player DLL decoded it) decoded here and compared
against ffmpeg's own `yuv422p` decode of the very same packets: **not one of the 3,302,400 bytes
differing**. The code table, the shift, the macropixel order, the prediction chains and the wraps are
all checked by that comparison and not by reading alone. An odd-width film was measured for the
refusal: ffmpeg decodes such a picture but codes nothing for its last luma column, leaving it to
whatever the frame pool held — differing from frame to frame — so there is no defined picture to hand
back. The encoder against ffmpeg's own decoder: packets written here, muxed into an AVI and read back
at 320x240, 64x48 and 16x17 — three frames each — and at 1920x1080, **every picture byte for byte
what was written** for the pictures already on the grid the encoder codes onto. FFmpeg has no WNV1
encoder, so the encoder is this package's own inverse of the decoder, checked the other way round;
the real-film comparison runs as an opt-in test — `WNV1_SAMPLES` names a directory holding the film —
because this repository keeps no room for the file itself.

**The encoder codes at the finest shift the reference honours.** The header's nibble asks for eight
minus the nibble, and seven asks for a shift of one without the reference filing a complaint — the
smallest grid a picture can be coded onto, the grid of even values. A picture already on that grid
goes in and comes back identical; one off it has every sample moved to the nearer even value — ties
upward, and two hundred and fifty-five snapping to two hundred and fifty-four, the grid's top — a
worst case of one level anywhere. The escape carries any value the deltas cannot reach, seven bits of
it behind the code, so nothing is lost to the code's reach; only to the grid.

What comes out is the samples, not colour, for the reasoning the ten raw pixel layouts above give:
the decode is a rearrangement of eight-bit samples and nothing more, so the picture is handed back as
`Yuv422P8`.

What refuses, by name: a packet shorter than the floor ffmpeg checks against before it reads a single
bit — the eight header bytes and a byte for every eight macropixels; a bitstream that runs out of
bits before the picture's last sample is coded, which ffmpeg papers over with zeroes and this decoder
refuses; a picture one pixel wide or less, which ffmpeg's own decoder refuses at init; and an odd
width, for the reason measured above.

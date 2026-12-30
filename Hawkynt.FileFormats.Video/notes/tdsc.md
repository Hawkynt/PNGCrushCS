# TDSC

Tiles onto a canvas, the whole packet behind zlib. A frame is a `TDSF` block — a tile count, a
`BITMAPINFOHEADER` restating the picture size, and then `TDSB` tiles each carrying a rectangle and
either raw BGR24 rows or a whole JPEG — optionally followed by a `DTSM` cursor record, which can also
arrive as a packet of its own with no picture data at all.

**The four-character code is `TDSC` and the reference decoder's own file header says `TSDC`.** Its
registration table says `TDSC`, every sample carries `TDSC`, and the comment at the top of the file is
simply wrong. Both spellings are accepted here rather than one of them being guessed at. The raw tile
mode reads `' WAR'` in a little-endian 32-bit field, which is `RAW ` written backwards; taking the
letters in the order they read rather than the order they are stored is the same mistake in a different
place, and it makes every raw tile in every file unreadable.

**The reference decoder writes JPEG tiles with red and blue transposed.** It declares its picture
`BGR24`, copies raw tiles into it byte for byte — which is what makes them BGR — and then writes
`R, G, B` for every pixel of a JPEG tile, so a single frame carrying both comes out with two different
channel orders in it. That is not copied here. The evidence is in the frames themselves: on FATE's
`tdsc/tdsc.asf` the raw tiles agree with the reference decoder to the byte over 368,640 pixels, and the
JPEG tiles agree only once red and blue are exchanged.

JPEG tiles go through the image package's own JPEG reader rather than a copy of one. That reader
reconstructs chroma properly where the reference decoder takes the nearest sample, so the two differ
slightly inside a JPEG tile — most pixels by nothing or a count or two, and up to a hundred on a sharp
colour edge, which is where a nearest-sample reconstruction is at its worst.

**Measured against ffmpeg 9.0.1** on FATE's `tdsc/tdsc.asf`, 1440x900. The sample is truncated and both
decoders stop at the same frame, 41. Raw tiles were compared against ffmpeg's own `bgr24` output over
two of the largest — 276,480 and 92,160 pixels — with **no difference at all**, and the cursor paths
were measured on hand-built streams muxed into AVI and read back out of ffmpeg: a 32-bit BGRA sprite,
its move to a second position, and a monochrome sprite with its AND and XOR planes. The numbers ffmpeg
returned are what the tests assert.

What refuses, by name: a picture with no pixels or one implausibly large; a `BITMAPINFOHEADER` that is
not 40 bytes, not one plane or not 24 bits; a tile that is not `TDSB`, reaches outside the canvas, or
is too small for the rows it claims; a tile mode that is neither raw nor JPEG; a cursor larger than
256 pixels either way; a cursor format the reference decoder does not define either; a packet that is
not a zlib stream, or that inflates past what its own frame size can account for. A JPEG tile that will
not decode leaves that part of the canvas alone rather than failing the frame, an unknown cursor action
leaves the cursor where it was, and a packet whose leading tag is neither `TDSF` nor `DTSM` hands back
the canvas unchanged — each of which is what the reference decoder does.

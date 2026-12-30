# VMware Screen Codec (VMnc)

An RFB/VNC session written to a file. A packet is a two-byte prefix, a rectangle count, and then that
many rectangles, each with a position, a size and a 32-bit encoding: 0 for raw pixels, 5 for Hextile,
and seven `WMV`-prefixed magic numbers VMware added for its cursor and for the RFB server's own
`ServerInitialization` record. Nothing in the format is compressed.

**The pixel layout is stated twice and the two statements can disagree.** The container carries a
depth, and the `WMVi` rectangle carries a whole RFB `PIXEL_FORMAT` — bits, depth, an endian flag, a
true-colour flag, a maximum and a shift for each channel. The reference decoder reads the depth, checks
the endian flag and skips the remaining thirteen bytes, painting from the layout the container stated;
this decoder reads the whole descriptor and adopts it when it is one it can paint from, which is what
lets an 8-bit true-colour screen decode at all. Where the two disagree the container wins here as it
does there, because a stream that plays everywhere else must not stop playing here.

A five-bit channel widens to eight by repeating its own bits, not by proportional rounding: three
becomes 24 and seven becomes 57. The difference is one count at two of the thirty-two levels, and it
is the difference between agreeing with every other decoder of this format and not.

**A Hextile sub-rectangle is bounded by its rectangle, not by its own tile.** Its position is four bits
and its size four more, so it can reach 31 pixels across a tile only 16 wide. The reference decoder
allows exactly that, clipping against what is left of the rectangle; a decoder that clipped against the
16-pixel tile instead would refuse streams that decode. Painting order makes the spill invisible — the
next tile fills its own area before anything reads it — so the looser bound changes which files open,
not what they look like.

**The cursor is composited onto the returned picture and never into the reference canvas.** The
reference decoder does the opposite: it paints the cursor into its own picture, saves what was under it
first, and restores that region at the top of the next frame. The two produce the same pictures, and
the second is simply the first with an extra copy. Where they part is a cursor hanging off the top or
left edge, which the reference decoder clips by height and width while still reading the sprite from
its first row and column — drawing the wrong part of the pointer. This decoder offsets the source as
well, so a cursor half off the screen shows its correct half.

**Measured against ffmpeg 9.0.1** on both of FATE's own VMnc files — `VMnc/test.avi`, 192 frames of
720x400 at 16 bits, and `VMnc/VS2k5DebugDemo-01-partial.avi`, 1268x961 at 32 bits — decoded here and by
ffmpeg to `rgb24` with frame duplication turned off, and compared frame by frame. **Every byte of every
one of the 241 frames is identical**, cursor composition included. The 32-bit file is a truncated
capture and both decoders stop at the same frame, 49, for the same reason: a Hextile tile whose data
ends mid-sub-rectangle. Five smaller streams were built by hand for the cases those two files do not
reach — the whole 32-level widening table, a sub-rectangle leaving its tile, an undefined rectangle
encoding, the 32-bit channel order, and the cursor — muxed into AVI, read back out of ffmpeg, and the
numbers it returned are what the tests assert.

What refuses, by name: a stored depth other than 8, 16, 24 or 32; a picture with no pixels; a rectangle
reaching outside the canvas; an RFB endian flag that is neither 0 nor 1; an 8-bit screen that never
stated a true-colour descriptor, since the packet carries no palette to draw one with; and a packet
that ends inside a field. An encoding the codec does not define ends the packet and keeps the picture
decoded so far, which is what the reference decoder does with one.

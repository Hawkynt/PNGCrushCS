# Mirillis FIC (fic, FICV)

Mirillis' screen-capture video, as slices of 8x8 DCT-coded blocks over a persistent picture. A packet
carries a twenty-seven-byte header — the slice count, a skip-frame flag, the quantisation-matrix
selector and the size of a cursor region that follows — then that region, then a big-endian table of
the slices' cumulative offsets, then the slices' coded data. Each slice is a band of the picture read
as three planes, all the luma blocks then all the U then all the V; every block is a skip bit or a
seven-bit coefficient count and that many signed Exp-Golomb coefficients through one of the two
quantisation matrices the header's selector names, scattered through the zigzag, then the format's own
two-pass fixed-point transform and a clip to bytes. A block whose skip bit stands keeps the pixels it
covers from the picture before it; the picture is decoded in place over that picture, so an unchanged
region costs one bit per block. A packet whose seventeenth byte stands for a skip frame parses nothing
past it and hands back the picture before it whole, cursor and all. The cursor is a thirty-two-by-
thirty-two blue-green-red-alpha sprite at a fixed offset of fifty-nine in the cursor region, composited
onto the picture with the sprite converted to YUVA and the blend a row pair at a time.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/fic.c`,
Copyright (c) 2014 Konstantin Shishkov and Copyright (c) 2014 Derek Buitenhuis, is LGPL-2.1-or-later,
which this package's LGPL-3.0-or-later can absorb — rung 1 of the ladder, taken because the format's own
films and ffmpeg's own decoder could check it. What came across: the header's fields and the cursor
region's layout; the big-endian slice table and the slice geometry built from it, the aligned height
divided by the slice count and rounded to the block grid the way the reference rounds it, the last slice
taking all the data left and its own height; the band read as three planes in the order luma, U, V; the
two quantisation matrices and the zigzag, copied exactly rather than re-derived; the block's skip bit,
coefficient count and signed Exp-Golomb coding with the range the reference stops on; the two-pass
fixed-point transform with its constants, its wrapping products, its reinterpretations, its arithmetic
shifts and its truncations to a signed short, reproduced operation for operation; the skip-frame repeat;
and the cursor's compositing, its chroma a 2x2 box average and its blend carrying the reference's own
off-by-one chroma column. The attribution sits in `Codecs/THIRD-PARTY-NOTICE.FFmpeg.Fic.txt` beside the
code. Converted rather than vendored for the reason `frwu.c` and `wnv1.c` give: the decode is a few
hundred lines of bitstream and transform wiring welded to FFmpeg's internals — `AVCodecContext`, the
slice execute, the frame buffers — so a verbatim subtree would carry a shim layer thicker than the code
itself.

**A slice that runs out of data does not refuse the packet.** The reference hands a null return array
to its slice execute, which swallows the slice's error, and the picture goes out with the undecoded
blocks standing; this decoder stops the slice the same way, and the eighty-sixty-five verified pictures
include slices that stop exactly so. The cursor, though, is drawn into a writable copy of the picture —
the reference's reget copies a frame nothing else holds a writable reference to — so the picture the
next packet decodes over is the one before the cursor, and a cursor that moves leaves no smear of
itself in what follows; this decoder keeps the pre-cursor picture as the one it decodes over and
composites onto a copy. Where the reference's bit reader would answer a read past a slice's end with
stale or nought bits — a version's habit, not the format's — this decoder stops the slice; only a
corrupt packet ever reaches it, and both answers leave the picture's remaining blocks standing.

**Measured against the format's own films, in both of the shapes that exist.** Every picture of
`samples.ffmpeg.org`'s `ficv.avi` — seven hundred and forty-four of them, at a height the block grid
does not divide evenly — and every picture of the FATE `fic-partial-2MB.avi` film, one hundred and
twenty-one, decoded here and compared against ffmpeg's own `yuv420p` decode of the very same packets:
**not one of the eight hundred and sixty-five pictures differing on any plane**, the FATE film's own
framecrc references, which ffmpeg's decode of it matches, standing behind that oracle. The real-film
comparison runs as an opt-in test — `FIC_SAMPLES` names a directory holding the films — because this
repository keeps no room for the files themselves; hand-built packets of every geometry the block grid
rounds oddly, from one pixel to 1920x1080, run in the normal suite against ffmpeg's decode.

**The encoder writes the simplest legal variant, and FFmpeg reads it back.** FFmpeg has a decoder and
no encoder for the format, so the writer (`FicVideoEncoder`) is checked the only way the issue allows:
FFmpeg's decode of its packets against this package's decoder, byte for byte. It needs no exact inverse
of the fixed-point transform: the levels come from a conventional floating-point forward DCT at the scale
the format's inverse expects (DC eight times the block mean, no level shift), divided by the
high-quality matrix and rounded, and the encoder then runs the decoder's own fixed-point inverse, so the
reference picture it keeps is the one every decoder rebuilds. A block skips when the picture before it
is no farther from the source than the coded block would be; a picture where every block skips is a
skip frame; the first picture and every sixtieth after it code every block, which FFmpeg marks as a key
frame. No cursor region and no low-quality matrix are written. The header fields FFmpeg ignores are
filled the way both public films fill them: the packet length as a big-endian word at offset seven, the
aligned 8x8 luma block count as a big-endian 24-bit value at fourteen, width and height as big-endian
words at eighteen and twenty, and whole frames per second at twenty-two. Measured: FFmpeg and our decoder
agree on every picture of four-picture runs (smooth, repeated as a skip frame, hard-edged, shifted) at
1x1, 33x17, 64x48, 320x600 (two slices) and 1920x1080; the round trip keeps at least 40 dB PSNR on smooth
content and 30 dB on black-on-white bars. What the decoder hands back is `Yuv420P8`, the format the
codec codes, cropped from the block-padded planes the way ffmpeg's rawvideo output carries it.

What refuses, by name: a packet too short for the header and one slice's table entry; a skip frame
before any picture; a packet stating no slices; a cursor region larger than the packet carries past its
header; a packet whose slice data cannot cover the blocks the geometry states; and a slice whose stated
size runs behind its offset. A slice whose coded data runs out mid-picture is not a refusal — the slice
stops and the picture goes out with its remaining blocks standing, as FFmpeg's does.

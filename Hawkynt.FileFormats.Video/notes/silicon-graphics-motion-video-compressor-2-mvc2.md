# Silicon Graphics Motion Video Compressor 2 (MVC2)

Sourcing rung 1: FFmpeg `libavcodec/mvcdec.c`, copyright (c) 2012 Peter Ross,
LGPL-2.1-or-later; the original notice accompanies the decoder. The encoder is the inverse
of the documented packet grammar, not a port of an external encoder. See [the packet specification](../Codecs/Mvc2.md).

Constructed vectors cover all four block forms, both scan orientations, adjacent repeated
blocks crossing a row boundary, cropped dimensions and invalid/truncated packets. The writer
uses a frame-local palette (exact for at most 128 colours, otherwise a 125-entry RGB cube) and
farthest-pair quadrant coding; general RGB inputs are lossy and alpha is discarded. Every
packet is a key picture. The bitmap feature has no public implementation and is refused.
FFmpeg has no run/repeat opcode for MVC2; there is no invented encoding for one.

Measured against FFmpeg n9.1's `bgra` output, the packets read from each file at the offsets
`ffprobe` reports (`Mvc2RealSampleOracleTests`): every picture of the five MVC2 films in FATE's
`mv/12345.mv` and `samples.ffmpeg.org/sgi/` (`Anasnof.272.movie`, `Anasnof.300.movie`,
`Paperweight.mv`, `vtx_16560_16691.mv`) is identical, 365 pictures in all; FFmpeg stops `12345.mv`
after 60 of its 225 pictures (see the SGI Movie container notes). FFmpeg has no MVC2 encoder and no AVI
tag for it; forcing its MVC2 decoder on the packets this encoder writes into AVI gives the pictures
this decoder gives. The encoder's oracle claim waits for a container FFmpeg reads MVC2 from without
being forced, which is SGI Movie (#1489).

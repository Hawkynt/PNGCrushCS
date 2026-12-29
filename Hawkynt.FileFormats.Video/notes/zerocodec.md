# ZeroCodec

ZeroCodec (`ZECO`) carries one complete zlib stream per picture. In the independently implemented
layout available for comparison, inflating a packet produces exactly `width * height * 2` bytes of
packed UYVY 4:2:2, with rows stored bottom first. FFmpeg fixes its ZeroCodec output to that layout.
The original VFW codec advertised RGB, UYVY and YUY2 application-facing input/output and said it
converted internally through RGB24, but no independently described or sampled ZECO wire layout for
a non-16-bit stream was found. Those container depths remain refused rather than being guessed as
UYVY.

The packet key flag is part of the coding. A key packet is an I-picture and every inflated byte is
literal, including zero. Every other packet is a P-picture against the immediately preceding decoded
picture: an inflated zero copies the byte at the same position from that reference, while a nonzero
byte replaces it. A P-picture before a reference exists is invalid. The format has no B-picture,
future reference or display/decode reordering; the original author's observation that its deliberately
simple difference processing is weak for reverse playback is consistent with that one-picture chain.

That I/P distinction matters. Treating zero as "unchanged" on every packet, as the first decoder here
did, corrupts a later key picture that legitimately writes zero over a nonzero reference. The decoder
now follows the container key flag and returns native `Yuv422P8` samples instead of baking an
unadvertised YUV-to-RGB matrix into a lossless codec.

**Writer.** The first picture is an I-picture. Later pictures use the P representation whenever it is
lossless: bytes equal to the previous picture become zero and changed nonzero bytes are literal. A
byte changing from nonzero to zero cannot be represented by that syntax because zero means
"unchanged", so the writer emits an I-picture for that picture instead of retaining the old sample.
Each coded picture is zlib-compressed independently. AVI carries the I/P distinction in its ordinary
key-frame index flag, which this package maps to `CodedPacket.IsKeyFrame`.

**Reference and oracle.** The wire rules are checked against FFmpeg's
[`libavcodec/zerocodec.c`](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/zerocodec.c), whose
file header grants permissive use/copy/modify/distribute rights compatible with this package's
LGPL-3.0-or-later. The implementation here expresses the small bitstream rules through the package's
own packet and packed-YUV abstractions rather than translating FFmpeg's C structure. The original
codec author's release description is preserved through
[GIGAZINE's contemporary report](https://gigazine.net/gsc_news/en/20090709_zerocodec/). The writer is
marked `[VerifiedBy(FFmpeg)]`, so the common encoder oracle writes a multi-picture clip through this
package's AVI muxer and requires FFmpeg to decode it; the package's own decoder is not accepted as
independent evidence.

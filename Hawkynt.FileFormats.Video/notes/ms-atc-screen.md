# MS ATC Screen

Converted from FFmpeg's `libavcodec/mss3.c` and `mss34dsp.c`, Konstantin Shishkov, LGPL-2.1-or-later
(rung 1); `Codecs/Msa1/SPEC.md` and the notice beside it carry the details. A packet is a 27-byte header
and a range-coded rectangle of 16x16 macroblocks, each plane's block a fill, palette/escape, DCT, Haar
or skip block. Pictures come out in their native `Yuv420P8`, so the comparison is free of any RGB
conversion.

Measured against FFmpeg's `yuv420p` output: all 232 pictures FFmpeg produces from
`samples.ffmpeg.org/V-codecs/MSA1.wmv` (1920x1200, 234 packets) are identical. Both decoders reject
packet 87 (FFmpeg: "Error decoding block 2,0"; here "invalid AC run") and then wait for the next key
frame, and the pictures after it still agree.

FFmpeg has no MSA1 encoder, so the encoder is the package's own. It writes fill, palette/escape and
skip blocks, which hold the native samples exactly. Re-encoding the first twelve pictures of
`MSA1.wmv` into AVI gives a file FFmpeg decodes to the same planes as this decoder, and those planes
equal the source's (PSNR infinite).

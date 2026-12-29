# VP8

The encoder is intentionally all-intra. Every input picture is written as a version-0 key frame at quality 75 through the image package's existing VP8 encoder, so packets carry no dependency on earlier reference frames. That spends compression ratio to keep the bitstream implementation in one place. The video adapter is separately exercised through the registry's FFmpeg oracle, which muxes three packets and asks FFmpeg to decode a frame back at the stated geometry.

The codec WebM was built around, and all of it: the boolean entropy decoder, segmentation, both loop
filters, up to eight token partitions, all fourteen intra prediction modes, prediction from any of
the three reference frames with the six-tap and bilinear sub-pixel filters, and the probability state
that carries from one frame to the next. A frame the stream asks not to be shown — an alternate
reference built from several frames at once — is decoded, kept as a reference, and not handed back.

Fifty-three encoded streams and six built by hand — 3,189 coded frames, 3,116 of them shown — were
compared with ffmpeg's decode of the same bitstreams plane by plane and sample by sample. Every plane
of every frame is identical: not close, not on average, the same bytes. That is the only acceptable
result, because the loss happened in the encoder and both decoders are reading what came out of it —
and because an error in prediction or in the loop filter shows up as a small difference everywhere
that grows with every frame until the next key frame.

The streams cover both filters, sharpness zero to seven, all four bitstream versions, one to eight
token partitions, segmentation, hidden reference frames, motion vector sign bias, every split
partitioning, every subblock mode, every range token, and picture sizes from 16x16 to 1280x720
including sizes that are not a whole number of macroblocks. The reference-buffer copies and the
segment-based filter levels, which no encoder here will emit, were reached with hand-written frame
headers — decoded by ffmpeg as well, so agreement is still the measurement.

What is not implemented refuses and says so: a bitstream version RFC 6386 reserves, a key frame that
sets the reserved colour space or clamping fields, a stream that begins at an interframe, a truncated
packet, and a partition table that does not fit in one.

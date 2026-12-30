# Intel Indeo 2

The simplest of the Indeo family and nothing like the three that follow it: no blocks, no motion
vectors, no transform. A plane is a stream of Huffman codes read least-significant-bit first, and a
code either names a pair of entries in one of four delta tables or a run of pairs that change nothing.
An intra frame's first line takes the entries as sample values outright and every line after it as
differences from the line above; an inter frame takes them as differences from the same plane of the
previous frame, at three quarters of their stated strength. The three planes come out in the order
luminance, red difference, blue difference — that crossing over is the format's, not a slip.

Neither table is in any file. The Huffman table is never named at all, and a frame states which of the
four delta tables its luminance uses and which its chrominance uses in two bit pairs of one header
byte. That is the whole reason this decoder carries them, and the reason they are copied exactly
rather than derived: see `Codecs/Indeo/THIRD-PARTY-NOTICE.FFmpeg.txt`.

**Measured.** Six real files from `samples.ffmpeg.org/V-codecs/RT21/` — all 160x120, 103 to 815 frames
apiece, 1,984 in all — were decoded here and by ffmpeg and compared against ffmpeg's own decoded
`yuv410p` planes, sample for sample, every frame of every file: all 42,854,400 samples are identical,
Y, Cb and Cr alike, with no difference at all on any frame of any file. The planes and not RGB settle
it: the RGB is a display convention this decoder chose, and the planes are the decode.

What refuses, by name: a picture whose width does not divide by eight or whose height by four — every
code writes a pair of samples and a chrominance plane is a quarter of the width, so a quarter of the
width has to be even; a frame shorter than its own 48-byte header; a chrominance table index outside
the four the codec defines; a run overrunning the line it starts on; a plane whose bits run out before
its samples do; and any bit pattern that is not one of the 143 codes.

# ScreenPressor

Converted from FFmpeg's `libavcodec/scpr.c`, `scpr.h`, `scpr3.c` and `scpr3.h`, LGPL-2.1-or-later.
A frame's first byte names it: 2, 18 and 34 are key frames of the first, second and third generations, 0
and 1 inter frames of whichever generation the last key frame was (0 changing nothing, which yields no
picture, as in FFmpeg), and 17 and 33 a picture of one colour. The two generations share their models and differ in
their range coder: the second scales the range by each total, the first divides exactly and keeps a second
code. A new colour is three components, each through one of 4096 adaptive frequency tables chosen by the
components before it, each table keeping sixteen running sums to find a value quickly; every table halves
once its total passes 65,536. A key frame codes runs of new colours until a row and a pixel are done, and
from then on each run first names how it is made — a new colour, the last pixel, the one above, a gradient or
the one above-left — through a table chosen by the run before. An inter frame names the range of 16x16 blocks
it touches and fills each with a kind: left alone, recoded as runs (which may also copy the last picture),
narrowed to a sub-rectangle, or moved from the last picture by a vector. FFmpeg's pixel models are allocated
here only when first used, since most of the 12,288 never are.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 105 pictures of `samples.ffmpeg.org`'s
`V-codecs/SCPR.avi`, a second-generation film, are identical.

The third generation keeps the frame layout — the same runs, the same block kinds and the same run
operations — and replaces everything that codes it. Its coder is a byte-wise rANS over a 4096-wide code
space: the state is a 32-bit word kept at or above 2^23 by reading bytes, each symbol takes its slot from
the state's low twelve bits, and every 131,072 symbols a fresh state is read outright. Raw bytes for the
colour models that take them come from the same stream between the coder's own. The fixed tables (runs,
operations, block kinds, counts, rectangles, vectors) keep counts that grow by sixteen and halve past
4096, with a 32-entry lookup by the slot's top bits. A colour model changes shape as it learns: it takes
raw bytes while it collects the symbols seen (types 0 to 3), codes up to four and then sixteen symbols
adaptively with the unseen ones spread evenly between them (4 and 5), keeps up to sixty-four in frequency
order with scaled shares (6), and ends as a full 256-symbol table (7), each step taken when a symbol is
seen again or a limit is reached. A moved block opens with an even binary choice between the last
vector and a new one. The arithmetic is FFmpeg's to the bit, unsigned wrap-arounds and the 16-bit
storage of every frequency included.

No third-generation film is published — `samples.ffmpeg.org`, the FATE suite and FFmpeg's tracker were
searched, and the tracker's ScreenPressor files are of a fourth generation FFmpeg does not read — so
the generation is measured on streams the package writes with an internal third-generation encoder,
which runs every symbol through the decoder's own models and codes the result backwards. FFmpeg n9.1
decodes them to exactly this decoder's pictures, which are exactly the pictures given, at 16x16, 37x21,
160x96 and 560x420. The films are built to reach what a real one would: every colour-model type and
every transition between them, every intra and inter run operation, all four block kinds with the last
vector both kept and replaced, and a key frame long enough to cross a fresh coder state. That encoder
is not the one the package hands out: on `SCPR.avi` its output is a fifth larger and slower to make
than the second generation's, so the public encoder stays on the second.

The encoder is this package's own, FFmpeg having none, and lossless at 24 bits: the second generation's key
frame, then inter frames that leave unchanged blocks alone and recode the rest. Each run is the longest any
copy reproduces from where it starts, or else a run of one new colour. Its range coder propagates carries into
what it has written, because FFmpeg's decoder renormalises without the carry-less trick. FFmpeg decodes what it
writes, at odd sizes too, to exactly the pictures given.

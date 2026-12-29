# Adobe Filmstrip (`Filmstrip`, `.flm`) container

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavformat/filmstripdec.c` and `libavformat/filmstripenc.c`) and Rung 4 (MultimediaWiki Adobe Filmstrip).
Reads and writes vertically stacked 32-bit RGBA frames followed by the 36-byte big-endian `Rand` trailer (`num_frames`,
`packing=0`, `width`, `height`, `leading`, `fps`). `VideoFormatRegistry.Detect` checks the 36-byte trailer for buffers and
files longer than 4,096 bytes while keeping exact-size validation so Flimatic `.flm` images are never claimed. Remuxing
FFmpeg's `.flm` output is byte-identical, and decoded pixels match live `ffmpeg` bit-for-bit.

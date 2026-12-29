# Brute Force & Ignorance Video (`BFIV`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/bfi.c` and `libavformat/bfi.c`) and Rung 4 (MultimediaWiki BFI).
Quantises pictures into a 256-colour 6-bit VGA palette carried in the 960-byte `.bfi` header (`CodecPrivateData`), writing
key frames with literal and solid-fill opcodes (`0x00..0x3F`, `0xC0..0xFF`) and inter frames with skip opcodes (`0x80..0xBF`)
over unchanged runs. `BfiWriter` writes FPS at header offset 28 and defaults `sampleRate = 11025, channels = 1` at offsets
828..835 when no audio stream is present so FFmpeg's `libavformat/bfi.c` accepts video-only `.bfi` files without error.
Verified bit-for-bit against both `BfiVideoDecoder` and live `ffmpeg` (`BFIV` in `.bfi`).

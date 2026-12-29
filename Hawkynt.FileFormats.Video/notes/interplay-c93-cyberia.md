# Interplay C93 (Cyberia)

Rung 1: FFmpeg `libavcodec/c93.c` (Anssi Hannula, 2007, LGPL-2.1-or-later). See [packet specification](../Codecs/C93.md). Nine opcodes, two alternating reference pictures, RGB8 palette updates and literal-only intra encoding. Constructed block tests and a native single-frame FFmpeg oracle test are provided; no real corpus or external run has yet been verified. Native container integration is tracked separately in #1293.

# Interplay C93 container

Rung 1: FFmpeg `libavformat/c93.c` (Anssi Hannula) and `libavformat/voc_packet.c` (Aurelien Jacobs), both LGPL-2.1-or-later. The writer is new; no other exists. Layout and limits are in the [specification](../Formats/C93/SPEC.md).

Real films: four from [samples.ffmpeg.org](https://samples.ffmpeg.org/game-formats/cyberia-c93/), ten from [sembiance.com](https://sembiance.com/fileFormatSamples/video/c93Video/), 12 different ones. Set `C93_SAMPLES` to their directory to run the comparison.

- Sound is the same everywhere: one block of 14,184 samples, 8 bits, mono, 16,129 Hz, in the first picture of a block. Four films are silent.
- Sound of several Voice blocks occurs in no known film. It is checked against FFmpeg's reader of `.voc` files. FFmpeg drops silence blocks and SoX misreads the blocks after the first, so silence has no judge and stays opaque.

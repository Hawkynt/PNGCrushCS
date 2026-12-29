# Apple ProRes RAW (aprn, aprh)

Sourcing rung 1: FFmpeg's LGPL-2.1-or-later [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/prores_raw.c) and scalar IDCT. See [the frame specification](../Codecs/ProResRaw/SPEC.md) and attribution notice. Native RGGB CFA16, versions 0/1, metadata and adaptive tile codebooks. Synthetic coefficient fixtures only; no independent comparison has been executed. Encoder absent because no verified writing process is available. Camera and viewer validation remain outstanding.

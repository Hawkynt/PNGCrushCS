# Mobiclip MOFLEX container

Rung 1: FFmpeg `libavformat/moflex.c` (LGPL-2.1-or-later); endpoint framing and timing corroborated by mobipeg and MoLiveDemux. See `Formats/Moflex/SPEC.md` and the adjacent attribution. Handcrafted stereo/audio/timeline and truncated packet fixtures exercise demuxing, with a fragmented PCM packet-copy round-trip. FFmpeg sample corpus: https://samples.ffmpeg.org/game-formats/moflex/ (B7.moflex). Real-file packet, decoded video/audio, hardware and index seeking comparisons have not yet been run; no writer oracle is claimed.

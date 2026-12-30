# Cryo UBB2 (HNM5)

[Wire specification and provenance](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/ubb2-format.md). Rung 2: ScummVM GPL-3.0-or-later behaviour only, corroborated by MultimediaWiki and the related LGPL FFmpeg HNM4 reader. Constructed packet fixtures only; NihAV HNM5, real RGB/PCM comparisons and viewer playback have not been verified. Packet-copy mux omits TAB, refuses unknown tags and does not encode native video or audio. Actual audio chunks determine stream presence; silent video uses the documented 80 ms interval even if the header claims sound. Audio-bearing timing uses the preceding SD buffer's sample count for video and cumulative decoded sample counts for audio, where the first table is complete. The first complete audio table supplies the reference player's size-based channel heuristic (not an authoritative header field).

HNM5 picture decoding now implements the published column modes and width/displacement tables with bounds checks, a persistent six-bit palette and alternating frame buffers. Constructed tests cover palette snapshots, literals, mirrored motion and malformed input. Independent NihAV output and actual game palettes remain unmeasured.

The typed Ubb2AudioDecoder reconstructs interleaved signed PCM16 using per-channel wrapping predictors and replaceable delta tables. Constructed tests cover mono, stereo, table replacement and malformed operands. Native PCM equivalence to NihAV is not yet measured.

A trailing same-group palette update defers picture emission without reordering stored packets. Audio-timed packets retain group identity separately from derived timestamps for exact packet-copy grouping. Timing and deferred palette behavior have constructed tests; oracle measurements remain outstanding.

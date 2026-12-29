# AVS1-P2 (`CavsVideo`), AVS2-P2 (`Avs2Video`), AVS3-P2 (`Avs3Video`), and MPEG-5 EVC (`EvcVideo`) elementary streams

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavformat/cavsvideodec.c`, `avs2dec.c`, `avs3dec.c`, `evcdec.c`, and
`libavcodec/avs2_parser.c`, `avs3_parser.c`, `evc.h`, `evc_ps.c`) and Rung 3 (GB/T 20090.2, IEEE 1857.4, IEEE 1857.10,
ISO/IEC 23094-1).
- `CavsVideo` (`.cavs`), `Avs2Video` (`.avs2`, `.avs`), and `Avs3Video` (`.avs3`) parse their respective `00 00 01 B0`
  sequence headers (width, height, profile, 8/10-bit precision, frame rate table, and AVS3 HDR `0x0A` extension), disambiguate
  by sequence header payload length (`< 21` bytes for CAVS1 vs `>= 21` for AVS2) and AVS3's five mandatory marker bits without
  colliding with MPEG-4 Part 2's 5-byte VOS, and split coded pictures (`00 00 01 B3` / `B6`) identically to live `ffprobe`.
- `EvcVideo` (`.evc`) parses 4-byte big-endian NAL unit length prefixes, 2-byte NAL headers, and EBSP-unescaped SPS NAL units
  (Baseline and Main profiles, geometry, bit depth) and merges access units (`SPS`/`PPS`/`APS`/`SEI` + `IDR`/`Non-IDR` slices)
  identically to live `ffprobe` (`evc_frame_merge`).

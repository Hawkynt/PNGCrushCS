# Loki SMJPEG, Sega FILM / CPK, MTV, NC camera feed, and TechnoTrend PVA

Five classic video containers with full demuxing and muxing, cross-checked against FFmpeg's
LGPL-2.1-or-later `smjpegdec.c`/`smjpegenc.c`, `segafilm.c`/`segafilmenc.c`, `mtv.c`, `ncdec.c`,
and `pva.c`:

- **Loki SMJPEG (`Smjpeg`)**: 8-byte `\0\nSMJPEG` header, `_TXT`/`_VID`/`_SND`/`HEND` header chunks,
  `vidD`/`sndD`/`DONE` packet chunks with millisecond timestamps, verified bi-directionally with FFmpeg.
- **Sega FILM / CPK (`SegaFilm`)**: `FILM`/`FDSC`/`STAB` chunks carrying Sega Cinepak (stripping on
  demux and re-inserting on mux the 2-byte extra Cinepak frame header) or top-down RGB24 plus PCM/ADX
  audio, verified against FFmpeg.
- **MTV (`MtvVideo`)**: 512-byte `AMV`/`MP3` header interleaving 512-byte MP3 audio slots ahead of
  bottom-up RGB565BE video frames, verified bit-exact against FFmpeg.
- **NC camera feed (`NcVideo`)**: 16-byte `00 00 01 A5` + little-endian 16-bit payload size headers
  framing MPEG-4 Part 2 packets, verified against FFmpeg.
- **TechnoTrend PVA (`Pva`)**: 8-byte `AV` + `0x55` reserved + PTS-flagged 90 kHz MPEG-2 video
  packets (split across 6136-byte PVA payloads and reassembled into pictures) and PES-wrapped MP2
  audio packets, verified against FFmpeg's `pva` demuxer.

# Material eXchange Format (`Mxf`, `.mxf`) container

Rung 1 conversion of FFmpeg's `libavformat/mxfdec.c`, `mxfenc.c`, `mxf.c` and `mxf.h` (LGPL-2.1-or-later),
see `Formats/Mxf/THIRD-PARTY-NOTICE.FFmpeg-MXF.txt`. Universal labels were cross-checked against the BBC
bmx `mxf_labels_and_keys.h` (BSD-3-Clause); no bmx code was taken and no bmx tool was run.

- **Demux:** KLV/BER walk with run-in skip and resync, partition pack scoring (closed and complete
  partitions win over open ones), primer-mapped local sets, Preface → ContentStorage → Material/Source
  package → Track → Sequence → SourceClip/EssenceGroup → (Multiple) descriptor resolution, essence
  container and coding label tables, frame/clip/D-10 wrapping (OP-Atom is clip-wrapped regardless of its
  label, as in FFmpeg), CBE/VBE index tables with FFmpeg's temporal-offset PTS reconstruction, D-10 AES3
  sound unpacked to PCM, start timecode (drop-frame aware), identification metadata, essence nobody
  references carried as an extra stream rather than dropped, growing files read up to the last whole
  edit unit, and index-table seeking to the governing key frame.
- **Mux:** OP1a, frame-wrapped, one picture track (MPEG-2, DV, VC-3, ProRes, UYVY, v210) plus any number
  of 16/24-bit little-endian PCM tracks; closed complete header, body and footer partitions, primer pack,
  VBE index in the footer with MPEG-2 flags and temporal offsets as FFmpeg computes them, and a random
  index pack. Labels are taken from FFmpeg's `mxfenc.c` tables. The one-track files of IMF packages, with
  JPEG 2000 or clip-wrapped PCM, are a separate writer: see `Formats/Imf/SPEC.md`.
- **Refused by name:** encrypted essence (SMPTE ST 429-6), OP2/OP3 edit decisions (tracks are read, the
  edit list is not applied), AS-02 bundles and multi-file OP-Atom groups (one file at a time), AS-11/RDD 9
  descriptive metadata schemes, and writing AVC, JPEG 2000, D-10, OP-Atom or clip-wrapped files.
- **Oracle:** `MxfContainerTests` compare streams and every packet (size, MD5, PTS, DTS, key flag) with
  `ffprobe -show_packets -show_data_hash md5` on FFmpeg-muxed OP1a (long-GOP MPEG-2 with 16/24-bit PCM,
  DNxHD, ProRes), OP-Atom (video, audio), DV and D-10 files; check that FFmpeg decodes this package's
  OP1a output for all six picture codecs; and that the frame-wrapped MPEG-2 essence equals
  `ffmpeg -c copy -f mpeg2video`. Run against FFmpeg n9.1 locally and FFmpeg 8.0.1 in CI.

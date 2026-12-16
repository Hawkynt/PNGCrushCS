# CPiA webcam video (CPIA)

Packet format for the original Vision CPiA camera, not CPiA2. Sources: [FFmpeg cpia.c](https://ffmpeg.org/doxygen/trunk/cpia_8c_source.html), copyright 2010 Hans de Goede, LGPL-2.1-or-later (rung 1); [Linux CPiA v2.6.12 driver](https://github.com/torvalds/linux/blob/v2.6.12/drivers/media/video/cpia.c), GPL, used only for wire-format facts.

## Bitstream

One frame per packet. The 64-byte header starts 19 68 (hex). Byte 16 is camera resolution mode; byte 17 selects 420 (0) or 422 (1), byte 18 selects YUYV (0) or UYVY (1), bytes 24–27 describe ROI (column units of eight, row units of four), byte 28 selects literal (0) or delta (1), byte 29 selects full rows (0) or decimated rows (1). Bytes 30–39 and 41 contain camera thresholds/status and FPS; they do not affect pixel reconstruction. Container dimensions describe the output; camera status is not exposed as image metadata.

Each transmitted row starts with a little-endian uint16 count including the terminal FD, followed by that many bytes. Rows run top to bottom. In 422 every row carries four bytes per two pixels (Y0 U Y1 V or U Y0 V Y1). In 420 even rows use that layout; odd rows carry only luma bytes. On delta rows a token with bit 0 set is a skip of token >> 1 pixels from the previous reconstructed frame; skips are even on every row to preserve pixel-pair alignment. Otherwise read a literal pair (four bytes on chroma-bearing rows, two bytes on luma-only rows). The second luma sample may have bit 0 set. Both the historical Linux driver and [libv4lconvert cpia1.c](https://github.com/gjasny/v4l-utils/blob/master/lib/libv4lconvert/cpia1.c) (LGPL-2.1-or-later) use pair tokens, including on odd rows; FFmpeg instead walks odd-row samples individually and can misinterpret an odd second luma sample. Prefer the camera implementations for that case. In literal frames all sample values are allowed. Decimation transmits even rows only; reconstruct missing luma rows by averaging adjacent rows (floor), repeating the last even row at the bottom; 422 chroma is interpolated likewise. 420 chroma is already complete. Camera packets end with four FF bytes; allow absent trailer for container packets and optional zero padding after a complete trailer.

A frame must cover exactly the stated width on each coded row. Reject truncated rows, wrong markers, zero/overlong skips, invalid flags, odd geometry, and a skip without a matching previous layout. Do not commit partial reconstruction to reference state. Empty packets repeat the previous image if present; a fresh decoder requires a full frame. Output tightly packed Y, U, V planes as Yuv420P8 or Yuv422P8. Limit geometry to the camera's maximum 352x288.

## Writer

Write independent uncompressed 420 YUYV packets (no decimation), preserving all native 420 samples, including odd luma values. Use existing YUV420 conversion for other input layouts (chroma reduction and RGB matrix rounding are lossy). Write ROI in camera units; writer dimensions must be multiples of eight and four. AVI uses CPIA FourCC; Matroska uses its generic V_MS/VFW/FOURCC mapping. FFmpeg does not map CPIA in its RIFF table, so its AVI oracle selects the CPiA decoder explicitly. No native dependency.

## Observable behaviour

- Given a literal packet in either chroma layout and byte order, when decoded, then native planes match the row samples.
- Given a reference frame and a delta skip, when decoded, then skipped pixels remain unchanged; previously returned images are not mutated.
- Given a truncated or overlong row, when decoded, then throw InvalidDataException without altering reference state.
- Given a native 420 picture, when encoded and decoded (including through AVI), then every sample is unchanged.
- Given generated AVI, when FFmpeg decodes the writer's 420 packets, then its native yuv420p bytes match the source. FFmpeg refuses 422, UYVY and decimation, so those modes require constructed vectors and eventual hardware evidence.
- Given decimated rows, reconstruct missing rows by interpolation. Given a fresh decoder and a skip, refuse rather than invent reference pixels.

No real camera captures located. Oracle tests must report actual execution rather than assuming it.

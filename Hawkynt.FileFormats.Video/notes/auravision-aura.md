# Auravision AURA

Specification for #1425. Sources: [Auravision](https://wiki.multimedia.cx/index.php/Auravision)
and FFmpeg's [cyuv.c](https://ffmpeg.org/doxygen/trunk/cyuv_8c_source.html)
(LGPL-2.1-or-later, Mike Melanson, rung 1). The latter also resolves the raw
packet shape and modulo arithmetic. AURA differs from CYUV in table offsets,
not nibble order. AUR2 is a separate codec.

* AVI FourCC AURA (case insensitive), 8-bit components, width divisible by four,
  positive height. Every nonempty packet is independently decodable.
* Coded packet: 48-byte header, conventionally beginning with ASCII YUV411;
  bytes 16–31 are signed luma differences, 32–47 shared Cb/Cr differences.
  Tables are per **frame**, not per row. Exactly three bytes per four pixels,
  rows top-down. At the start of each row the first byte's high/low nibbles
  seed Cb/Y0, and the second byte's high nibble seeds Cr (shift left four).
  Other nibbles are delta indices: second byte low is Y1, third byte low
  is Y2, third byte high is Y3. Subsequent groups use the first and second
  high nibbles for Cb and Cr differences, first low for Y0; remaining order
  unchanged. Each addition wraps modulo 256.
* The reference decoder also accepts an exactly width × height × 2 byte
  packet of bottom-up UYVY, without tables. No other lengths are valid.
  Display conversion follows the existing CYUV BT.601 RGB24 path.
* Encoder policy: write coded 4:1:1, with both delta tables containing
  multiples of 16 modulo 256. Quantise each plane sample to the nearest
  multiple of 16 in [0,240], ties upward. The maximum absolute error is 15
  on the 4:1:1 grid, before RGB conversion and excluding chroma resampling.
  This is an independently chosen quantisation policy, not a vendor
  encoder reconstruction. No inter-frame prediction.
* Given two rows with different seeds and nonidentical luma/chroma tables,
  when decoded, then each row starts independently and every sample follows
  its own table. Given an encoded frame, when FFmpeg reads its AVI packet,
  then its planar samples equal the expected quantised samples. Given bad
  dimensions or packet sizes, refuse by name. Empty packets produce no new
  picture; container-level repeat handling remains separate.

Container mapping: AVI uses the AURA bitmap compression FourCC. Matroska uses the existing
V_MS/VFW/FOURCC fallback with that same BITMAPINFOHEADER. No AURA-specific QuickTime
sample-entry mapping is documented; no MOV/MP4 writer mapping is claimed.
The AVI and Matroska tests compare three independently quantised pictures, including
changing chroma and wrapped differences, against FFmpeg's native planar output.

Corpus locations: [AURA samples](https://samples.ffmpeg.org/V-codecs/AURA/)
and [FATE](https://fate-suite.ffmpeg.org/auravision/). Real sample comparison,
encoder interoperability and performance measurements are not yet executed.

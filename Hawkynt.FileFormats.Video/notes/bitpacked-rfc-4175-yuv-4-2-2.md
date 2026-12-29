# Bitpacked (RFC 4175 YUV 4:2:2)

RFC 4175 packed YUV 4:2:2 decoder and encoder (`BPCK` / `bitpacked` / 20-bpp `UYVY`), supporting
both 8-bit (`UYVY` layout) and 10-bit (5 bytes per 2 pixels MSB-first `U, Y0, V, Y1`, output as
`Yuv422P10`). Cross-checked against FFmpeg's LGPL-2.1-or-later `bitpacked_dec.c` and
`bitpacked_enc.c`: encoded frames match `ffmpeg -c:v bitpacked` byte-for-byte.

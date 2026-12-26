# CD-i Delta YUV (DYUV)

Source: the CD-i Full Functional Specification (Green Book, 1994), chapter V, sections 3.4.1 (coding) and 4.4.2 (decoding), figure V.16 (the table). librempeg's `libavcodec/dyuv.c` (GPL) was used only as an oracle (rung 2).

Each line is coded on its own as pixel pairs of two bytes, `U Y0` and `V Y1` from the high nibble down. A nibble indexes the differences 0, 1, 4, 9, 16, 27, 44, 79, 128, 177, 212, 229, 240, 247, 252, 255, added modulo 256 to the previous value of the same component; each line starts from absolute values set by the display control program. The decoder takes the start values from codec private data (Y U V for every line, librempeg's mode Y U V, or Y U V per line) or a packet's container data (per line), else black (16, 128, 128), and returns the decoded samples as Yuv422P8. The encoder codes from black, choosing for each sample the reachable value nearest the source without wrapping (section 3.4.1.3).

Verification: the decoder matches librempeg exactly (a captured SHA-256 of a 384x8 decode is committed; `DYUV_ORACLE` re-runs librempeg on that input and on a picture coded by the encoder).

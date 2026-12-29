# id Cinematic Video (`IDCV`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/idcinvideo.c` and `libavformat/idcin.c`) and Rung 4 (MultimediaWiki CIN).
Builds 256 order-1 Huffman trees on the first frame into the 65,536-byte `CodecPrivateData` table, and writes each frame with
the 768-byte 8-bit palette (marking unused slot 255 bright if all active colours are `<= 63` so decoders do not misclassify
the palette as 6-bit VGA) followed by the `chunkSize` (including the 4-byte `decodedPixelCount`) and Huffman bitstream.
Verified pixel-for-pixel against both `IdcinVideoDecoder` and live `ffmpeg`.

# Eidos Escape 130 encoder

Lossy 2x2 YCbCr block encoder for ARMovie/RPL codec id 130, cross-checked against FFmpeg's
LGPL-2.1-or-later `libavcodec/escape130.c`. Writes the 16-byte Escape 130 frame header followed by
LSB-first coded skip runs, absolute or delta luma adjustments, and 5-bit chroma updates. Multi-frame
RPL clips decode pixel-for-pixel identically in FFmpeg and in `Escape130VideoDecoder`.

# LEAD MCMW 2.0 (LCW2)

Rung 2 (LEAD's `LCMW2.dll` run as a black box under Wine and read for constants, no code taken) and
rung 3 (ITU-T T.800). Packets are headerless JPEG 2000 tile-parts coded by the repository's own
JPEG 2000 codec; the 60-byte block after the BITMAPINFOHEADER is turned into the main header. See the
[stream specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Lcw2/LCW2.md).
Unit tests carry two vendor-captured packets with the vendor decoder's output. No performance
numbers are claimed.

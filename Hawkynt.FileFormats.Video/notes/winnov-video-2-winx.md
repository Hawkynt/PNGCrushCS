# Winnov Video 2 (WINX)

- Sourcing rung 2: the vendor's `wnvwinx.dll` 1.3, read statically and run as a black box in a Video for Windows host under Wine; rung 4 write-ups (Kostya Shishkov 2023, MultimediaWiki) agree on the code book but not on the tile header, shifts or escape. See the [specification](../Codecs/Winx/SPEC.md).
- Measured: all 202 pictures of the public `winx-codec.avi` decode to the vendor DLL's YUY2 output byte for byte; the encoder's packets (both tile modes, key and delta pictures, up to 1280x1024) decode in the vendor DLL to exactly what this decoder returns. The vendor's RGB and planar output conversions are not reproduced.

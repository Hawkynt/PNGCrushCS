# Sierra VMD Video encoder

Lossless 8-bit palettised rectangle encoder for `VMDV` codec version 2, cross-checked against
FFmpeg's LGPL-2.1-or-later `libavcodec/vmdvideo.c`. Key frames emit full-frame method-2 raw data
with the 6-bit VGA palette carried in the VMD header; subsequent frames emit the minimal changed
bounding rectangle using the smaller of method-1 RLE and method-2 raw. FFmpeg decodes its `.vmd`
output pixel-for-pixel identically to `VmdVideoDecoder`.

# SGI RLE 8-bit video (rle1)

Reference: [FFmpeg sgirledec.c](https://ffmpeg.org/doxygen/trunk/sgirledec_8c_source.html), Peter Ross, 2012, LGPL-2.1-or-later. This is SGI movie RLE, not SGI still-image RLE or QuickTime Animation. The public sample corpus is [mag.qt and teapot.qt](https://samples.ffmpeg.org/V-codecs/rle1/).

A packet is an intra picture in top-down, left-to-right raster order, with no header, row padding or row delimiter. Dimensions come from the container. Each command is one byte:

- 1..191: repeat the next byte that many times.
- 193..255: copy the following opcode minus 192 bytes.
- 0 and 192: undefined, refused by name.

Runs may cross any number of rows. A packet must fill the picture; truncated operands, underfilled pictures and undefined commands before the picture is complete are errors. Like the reference, excess pixels of the final run and trailing packet bytes are ignored, provided the final run supplies the pixels needed. Empty packets yield no picture; they are not predictive frames.

The coded byte is RRRBBGGG; the native oracle byte is BBGGGRRR. The latter is represented as Indexed8 with a fixed 256-entry RGB palette (3-bit channels expanded to nearest 8-bit level and 2-bit blue multiplied by 85). There is no transmitted palette. All 256 packed values round-trip losslessly. Other RGB pictures are quantized by taking the upper 3/3/2 bits of RGB channels; alpha is discarded. This is lossless only at the native precision, not at arbitrary RGB24 precision.

The writer emits only full keyframes, using repeat runs for equal pixels and literal runs otherwise. No state is needed to seek or decode after a dropped packet. MOV/QuickTime uses a configuration-free visual sample entry named rle1 at depth 8. SGI .mv container support is separate; no native .mv writer is introduced.

## Behaviour

- Given a packet containing both run kinds crossing a row boundary, decoding produces the exact native BGR8 raster.
- Given every possible packed pixel, encoding the decoded indexed picture and decoding again preserves all native bytes.
- Given any complete keyframe, a new decoder returns the same image as an existing decoder, independent of previous frames.
- Given an incomplete or undefined command before the picture is filled, decoding refuses without reading beyond the packet.
- Given an encoded MOV, FFmpeg must return the same BGR8 bytes for every frame.

# ATI VCR1

Sources: [FFmpeg vcr1.c](https://ffmpeg.org/doxygen/trunk/vcr1_8c_source.html) (Michael Niedermayer, LGPL-2.1-or-later, sourcing rung 1) and [MultimediaWiki](https://wiki.multimedia.cx/index.php/ATI_VCR1).

VCR1/vcr1 is an intra-frame AVI capture codec. Output is tightly packed top-down Y, Cb, Cr (8-bit 4:1:0). Width must be a positive multiple of eight and height a positive multiple of four; current FFmpeg rejects rather than rounds other sizes. No additional profile or metadata is defined.

A packet has sixteen little-endian 16-bit delta words, followed by groups of four rows. Only the low byte of each delta affects modulo-256 reconstruction. Each group starts with four initial luma bytes, one per row. The first row contains four-byte groups in wire order: packed indices for pixels 2/3, Cr, packed indices for pixels 0/1, Cb. The other three rows contain four-byte groups for eight pixels in pair order 4/5, 6/7, 0/1, 2/3. Within a pair the earlier pixel is in the low nibble. The first pixel of each row is its initial byte regardless of its index; subsequent pixels add the indexed delta to the preceding reconstructed byte modulo 256. Chroma bytes are literal and shared over the 4x4 block. Minimum packet size is 32 + height + 5*width*height/8. Extra trailing bytes are ignored. Truncated nonempty packets are invalid; empty packets produce no picture, leaving container-level repeat handling to the caller. No inter-picture prediction.

The writer uses sixteen evenly spaced modular deltas (0, 16, ..., 240), reconstructing each next luma with the closest delta to the target on the circular byte range. To avoid a wraparound error near black/white it chooses the closest reconstructed byte in ordinary absolute distance. The sixteen candidates share the same residue modulo 16; the endpoints may be up to 15 away, so the absolute error is at most 15 per native luma byte, no accumulation. The first pixel of each row and all native chroma bytes are exact. Other input layouts are converted through the shared image converter; this adds the usual color conversion and chroma subsampling loss. All emitted packets are independent keyframes.

## Observable behavior

- Given a packet with distinct row seeds, delta indices and chroma bytes, when decoded, then native planes match the specified pair order, predictor reset and wraparound.
- Given an incomplete packet or illegal geometry, when decoded, then it is rejected before reading outside the packet.
- Given native YUV410P8 frames, when encoded and decoded (including after a seek), then geometry and chroma are unchanged and luma differs by at most 15.
- Given AVI containing emitted packets, when demuxed and decoded, then the native planes equal the direct packet decode; FFmpeg should return the same planes.

Published samples: [ATI-VCR12](https://samples.ffmpeg.org/V-codecs/ATI-VCR12/) and [FATE](https://fate-suite.ffmpeg.org/vcr1/). Sample and external-oracle measurements are not yet recorded.

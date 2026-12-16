# Imagination Pilots Matte Animation (Ipma / Ip20)

Sources: [Daniel Marschall's reverse engineering and samples](https://misc.daniel-marschall.de/spiele/panic_in_the_park/ipma_codec/), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Imagination_Pilots_Matte_Animation), [Apache-2.0 frame extractor](https://github.com/danielmarschall/ipe_artfile_utils/blob/master/ipma_frame_extractor.c). The original 16-bit VFW drivers and extracted sample frames are available on the first site. No external implementation text is incorporated. Sample redistribution rights are not established.

## Packet contract

AVI supplies a positive-height 8-bit BITMAPINFOHEADER and RGBQUAD palette (up to 256 entries). One packet is one frame, tightly packed bottom-up indices, no row alignment bytes. Compression is GIF-style LZW without GIF's minimum-code-size byte or sub-block lengths: least significant bits first, initial width 9, growing to 12, clear 256, end 257, first dictionary entry 258. A full dictionary can remain frozen until clear. The decoded byte count must equal width times height; invalid codes, premature termination and excess output are rejected without changing the canvas.

IPMA's initial frame establishes an immutable background. On subsequent frames index 0 retains the current pixel, index 1 restores the background pixel, and indices 2–255 paint palette colors. The meaning of 0/1 in the initial background is not established; refuse those indices rather than silently inventing behavior. IP20 starts with a transparent canvas; 0 retains, 1 erases to transparent, and other indices paint opaque colors. Empty packets repeat the preceding canvas (initial IP20 canvas may be transparent). Decode to BGRA32 in display order; transparent pixels are zero BGRA. Only the first IPMA frame is independently seekable when later erases refer to it. AVI retains empty matte chunks as timed repeat packets and ignores later IPMA key flags. For safety, geometry is limited to 16,777,216 pixels.

## Writing

Use a fixed palette supplied by the stream or established by the first indexed frame's palette or the distinct colors in the first RGB(A) frame, reserving slots 0 and 1 for matte operations. Refuse colors outside the fixed palette, partial alpha, and transparency for IPMA rather than silently quantizing. Write unchanged pixels as 0 and background/transparent restores as 1, otherwise the corresponding palette index. Mark only independently decodable packets as key frames. The encoder may emit a compressed all-zero repeat instead of an empty packet.

## Observable behavior

- Given a bottom-up packet, when decoded, then its palette colors appear in top-down display order.
- Given an IPMA background and two delta packets, when a pixel is retained or erased, then it shows the preceding canvas or the original background respectively.
- Given IP20, when an erase follows an opaque pixel, then the pixel becomes transparent, including after a repeat packet.
- Given a malformed LZW packet, when decoded, then the decoder refuses it without mutating its state.
- Given representable frames and a fixed palette, when encoded and decoded, then visible colors and binary alpha survive exactly.

## Unverified

Real samples LB05M03.AVI, lripa07.avi, 27mwza00.avi and AVI_TEST.AVI and original-driver interoperability need execution outside the connector. The SUGR VFW state block is not a FourCC or packet format; its structure remains undocumented. No claim is made about in-game compositing configuration. The optional encoder-oracle test accepts the Windows extractor executable through IPMA_EXTRACTOR; it checks raw indices from AVI, not composited output.

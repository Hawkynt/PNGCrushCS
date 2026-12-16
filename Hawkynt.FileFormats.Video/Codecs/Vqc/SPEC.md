# ViewQuest VQC (issue #1500)

Sources: [FFmpeg vqcdec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/vqcdec.c) (Peter Ross, 2022, LGPL-2.1-or-later, sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/ViewQuest_VQC), [FATE sample](https://fate-suite.ffmpeg.org/vqc/samp1.avi). The FFmpeg implementation takes precedence over the incomplete wiki.

## Packet contract

VQC1/VQC2 use independent 8-bit YUV 4:2:0 frames. Width must divide by 32 (the chroma transform loads groups of 16 coefficients); height must divide by four. A defensive allocation limit is 16,777,216 pixels. A seven-byte header precedes an MSB-first coefficient stream. Bits 1–3 of byte 0 must equal five; byte 2 bit 0 selects variant. Gamma (byte 0 high nibble) and contrast (little-endian word at byte 2 shifted right one) have no documented reconstruction; refuse nonzero values. VQS1/VQS2 and other subversions are not claimed.

The little-endian 24-bit seed at byte 4 contains three bias exponents (bits 7, 4, 1) and four scale exponents (19, 16, 13, 10). Bias exponents 1–5 yield 2^e, others zero; scale exponents 1–4 yield 2^e, others one. For signed index i, book 0 is 2*i*scale; books 1–3 are i*scale plus the signed bias (zero remains zero).

Each group of 32 signed indices begins with two literal bytes. Prefix 10 terminates the group, leaving zeros; 00 is one zero index (FFmpeg consumes 0000 as a zero pair); 0100–0111 skip 3–6 entries. 1100/1101 represent ±1; 111000–111010 represent +2,+3,+4; 111100–111110 represent -2,-3,-4. 111011 and 111111 introduce signed 8- and 6-bit literals respectively. Reject truncated groups and runs crossing their group. The reference decoder stops at the penultimate position of the final group; the writer leaves its last index zero.

For every four luma rows the group sequence is Y (two rows), Cb (two half-width rows), Y (two rows), Cr (two half-width rows). Groups contain two low-pass indices per row, then two, four and eight high-pass indices per row at successive scales. Expand using the four books, combine corresponding coefficients vertically as difference and sum, then perform three horizontal inverse lifting stages. Preserve the reference's signed 16-bit intermediate wrapping, arithmetic shifts, and reversed saturation at the final two samples of each row. Output tightly packed Y, Cb, Cr.

The writer uses zero bias and unit scales, independently derives approximate forward lifting, quantises/clamps signed indices and emits the same entropy syntax. It is lossy; the full-range worst-case absolute per-sample error is 255, with exact neutral and representable flat pictures expected. No vendor encoder is available. Empty packets produce no picture; no previous frame is required.

## Behaviour and tests

- Given a valid zero-vector packet of either variant, when decoded, then all samples are 128.
- Given a nonzero low-pass vector, when decoded, then the expected signed vertical and horizontal reconstruction appears.
- Given a truncated packet, unsupported dimensions, subversion or metadata, when decoded, then a named exception is raised without reading outside a buffer.
- Given native YUV or convertible RGB input, when encoded, then a key packet with the requested variant and geometry is produced and decoded independently.
- Given a muxed AVI, compare the native planes with FFmpeg's decoder, not RGB conversion. Real sample and vendor variant coverage remain unverified until the oracle is run.

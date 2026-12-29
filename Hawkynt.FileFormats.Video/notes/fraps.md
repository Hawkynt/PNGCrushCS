# Fraps

The Fraps game recorder's own codec, lossless and intra only, in six versions that all share the
`FPS1` four-character code. Version 0 is a reordered YUV 4:2:0 — six thirty-two-bit words to a group of
eight pixels, two luminance rows, a chroma row's worth of Cr and then Cb — and demands a picture a
multiple of eight wide and two tall. Version 1 is a twenty-four-bit BGR picture stored upside down, the
way a bitmap stores its rows. Versions 2 to 5 code three planes with Huffman: 2 and 4 over YUV 4:2:0,
3 and 5 over RGB, and in every one a plane is a green with the blue and red held as deltas from it,
stored bottom row first and then coded as deltas down its own columns, so a frame predicts from nothing
but itself.

Two things are load-bearing and both are easy to get wrong. **The coded data is in byte-swapped
words**, so every four bytes of a plane have to be turned round before a single codeword can be read,
and the bits are then taken most-significant-bit-first. And **the Huffman tree's shape is not
negotiable**: the bitstream was written by the Fraps recorder, and the tree is rebuilt from the 256
symbol counts the plane itself carries. A different but equally valid tree over the same counts would
hand out the same code lengths and assign different bit patterns, and the same bytes would decode to
noise. So the sort, the tie-breaking between equal counts, the depth-first order the codewords are
assigned in and the running `code += 1 << (32 - len)` are reproduced operation for operation from
FFmpeg's Huffman builder rather than re-derived.

The version-1 palette mode — a frame whose second header byte is two, carrying a 256-entry palette and
indexed bytes — is not implemented. No published Fraps film uses it, FFmpeg's FATE suite carries none,
and this package's pictures carry no palette to write it into; refusing it by name beats decoding it to
a blank picture.

**Measured against ffmpeg** over the six Fraps films FFmpeg's FATE suite carries, one for each version,
95 pictures in all. A film's pictures come out in one of two native layouts — YUV 4:2:0 for the even
versions, BGR24 for the odd — and ffmpeg is asked for that layout so it hands back the coded samples
untouched; every picture is identical to ffmpeg's, sample for sample. The encoder, which FFmpeg does
not have, was measured the other way round: its pictures were muxed into AVI and handed to ffmpeg,
whose `bgr24` output was compared against the pictures that went in over five sizes from 1x1 to
320x240 — thirty pictures, none differing.

What refuses, by name: a version above five, which FFmpeg itself marks as a feature nobody has written;
the version-1 palette mode; a raw or palette frame whose length is not what the picture and header say
it must be; a coded frame that does not open with the tag its plane offsets are described by, or whose
offsets run out of the packet or overlap; and a coded plane too small to hold its 256 counts. None is
swallowed into a blank or repeated picture, because a genuine Fraps frame can be almost entirely one
repeated value and a refusal would be indistinguishable from working.

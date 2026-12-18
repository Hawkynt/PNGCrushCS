# Eidos Escape 122 — decoder specification

Sources: [Escape 122](https://wiki.multimedia.cx/index.php/Escape_122), [ESCAPE](https://wiki.multimedia.cx/index.php/ESCAPE), [ARMovie](https://wiki.multimedia.cx/index.php/ARMovie). Sourcing rung 2: the [NihAV Escape decoder](https://github.com/chiririll/nihav/blob/eda2fb2ffb58391a4a7b0bd24d97b260e0401309/nihav-acorn/src/codecs/escape.rs) (AGPL-3.0, incompatible with this package's LGPL-3.0-or-later) corroborates the previously derived algorithm and corrects the wiki's framing and palette order. No upstream implementation code is copied. NihAV's author [reports checking the original DOS player](https://codecs.multimedia.cx/2025/03/random-nihav-news/). The Scotch project advertises a decoder but its source was inaccessible. The [INTROSND.RPL sample](https://samples.ffmpeg.org/game-formats/rpl/bigredracing-escape122/) is listed but could not be retrieved for measurement.

## Packet contract

The ARMovie numeric codec ID is 122. The family FourCC ESCP does not by itself distinguish 122, 124 and 130; do not claim ambiguous ESCP packets. Each video packet starts with a little-endian 32-bit codec marker 0x116 and a little-endian 32-bit inclusive frame length, not two video/audio lengths as the wiki claims. RPL's catalogue separates video and audio; the video region may contain several length-prefixed frames. The demuxer splits those exactly as for Escape 124, preserving the header in each packet. Audio is not part of this decoder. A frame's stated length must equal its packet length.

The payload starts with a little-endian unsigned 16-bit palette byte count, then that many bytes. Complete groups of three are R, G, B VGA DAC components (the wiki says BGR, but NihAV hands the bytes in their original order to its RGB24 palette format), beginning at entry zero; a remainder of one or two bytes is padding. No more than 256 entries are allowed. Previous entries not updated by this frame remain unchanged. Interpret VGA DAC components as six-bit values and expand to eight bits by bit replication. Initial palette and raster are zeroed. NihAV confirms these initialization and expansion rules. Values above 63 and palettes with over 256 entries are refused rather than silently wrapped.

The rest is a least-significant-bit-first stream. The canvas is a raster of 8-bit palette indices, in whole 8x8 superblocks in row order. Partial edge superblocks have no documented representation and are refused. Each superblock comprises sixteen 2x2 macroblocks, in row order.

A skip value is the sum of successive unsigned fields of widths 1, 3, 7 and 12; continue only when the current field is all ones. It skips that many superblocks, preserving their indices. If the skip reaches the end, the frame is complete. A skip beyond the end is invalid. Otherwise update the next superblock:
- A zero flag introduces a shared macroblock and a 16-bit selection mask; repeat until a one flag. Each set bit replaces the corresponding macroblock.
- A second zero flag introduces a 16-bit selection mask followed by one separately coded macroblock per set bit. A one flag omits this pass.
- A macroblock begins with a 4-bit pixel mask. Masks zero and fifteen indicate a single index: seven high bits follow and the low bit is zero or one respectively. Other masks carry two 8-bit indices; set bits select the second one.

Frame results are independent snapshots. An empty packet repeats an existing frame; before the first frame it is invalid. A truncated packet, invalid palette, or excessive skip is refused with InvalidDataException and must not commit partial state. Dimensions must be positive, multiples of eight, and bounded to 16,777,216 pixels. This is a decoder safety limit, not a claim about the original player's supported resolutions.

## Observable behavior

- Given a fresh decoder and a complete solid or patterned superblock, when decoded, then indices and expanded RGB palette are exactly as specified.
- Given shared and individual updates, when decoded, then the latter override selected macroblocks; all untouched positions retain their prior indices.
- Given an earlier picture and a skip-only packet, when decoded, then the indices repeat, while any palette update changes their displayed colors.
- Given a truncated or mutated packet, when decoded, then it either yields a bounded valid raster or throws InvalidDataException; previously committed state is unchanged on failure.
- Given a new decoder and an independently coded frame, when decoding starts again, then the output is reproducible.
- Given an unsupported partial superblock or ambiguous family tag, then it is refused rather than guessed.

## Writing

`Escape122VideoEncoder` writes the frames this decoder and NihAV read; the encoder decisions are original (no encoder exists in either source). Framing follows the INTROSND.RPL frames measured locally: marker 0x116, inclusive length, a palette byte count covering entries zero to the highest changed one (all used entries for the first frame, two padding bytes when nothing changed) padded so the bitstream starts on a four-byte boundary, and the frame zero-padded to a multiple of four bytes. Palettes must be six-bit VGA levels widened by bit replication; anything else is refused rather than rounded.

Unchanged superblocks are skipped; a run past the 4,230 the skip code reaches is broken by one superblock coded with no updates (two one bits). A changed superblock rewrites only changed macroblocks, a value into the shared pass when its eleven or twenty bits times its uses beat the seventeen-bit overhead, the rest into the individual pass. Every 2x2 block of at most two indices is exact. Blocks of three or four indices have no representation; they are reduced to the pair of their own indices closest in RGB (squared distance), so the codec is lossy for such pictures and lossless for pictures whose blocks hold at most two indices. Dimensions must be multiples of eight.

Verification: round trips through this decoder; `Escape122VideoEncoderTests.NihavDecodesTheSamePictures` runs NihAV's nihav-tool (rung 2, run as an external oracle only; `NIHAV_TOOL`) on a muxed RPL. Re-encoding all 3,300 decoded pictures of INTROSND.RPL (`RetroRealSampleReencodeTests`, `ESCAPE122_SAMPLES`) reproduces every index and palette exactly, NihAV decodes the result identically, at 1.01x the original video bytes. That file leaves one unused byte after each chunk; the RPL reader now accepts gaps between catalogue entries (overlaps are still refused). RplWriter writes 0 for the even/odd chunk sizes and "bits per pixel RGB" where the original says "bits per pixel"; the original Acorn/DOS player was not run.

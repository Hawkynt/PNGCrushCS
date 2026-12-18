# Defcon 5 VID — implementation specification

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Defcon_5_VID), [reverse-engineering notes (October 2022)](https://codecs.multimedia.cx/2022/10/) and [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0). The tool was built locally and used only as a black-box oracle (`na_game_tool -ifmt defcon5 input.vid -ofmt imgseq out%05d.ppm`) and as a behavioural reference for the points the wiki leaves open (rung 2: specification and tests derived from it, no code copied or transliterated). No public sample has been found; the game's VID files were not available.

## Container contract

There is no signature. All 16-bit fields are little-endian. The 16-byte fixed header holds eight words:

| Offset | Meaning |
| --- | --- |
| 0 | Frame count |
| 2 | Width / 8 |
| 4 | Height / 8 |
| 6 | Audio bytes per channel per frame |
| 8 | Unknown (written as 0) |
| 10 | Unknown (written as 0) |
| 12 | First palette entry each frame updates |
| 14 | Number of entries each frame updates (1–256, start + count ≤ 256) |

Then follow the complete 768-byte initial VGA palette, one byte counting the square sizes, those size bytes, and one 16-bit video length per frame. The wiki's "N*3 palette" reads as if the initial palette had the per-frame entry count; NihAV reads a full palette, and the per-frame range applies to the records only. Fresh files use the range 0..256, where both readings agree.

Each frame record is the per-frame palette update (count × 3 VGA bytes for the header's range), the left audio channel, the right audio channel, then the square-coded picture. The table counts the picture bytes only. Audio is unsigned 8-bit stereo at 22050 Hz and the picture rate is 12 fps (NihAV's values); the reader keeps audio opaque (`defcon5-audio`, both channel chunks in one packet, yielded before its picture) and invents no timestamps.

The reader exposes video stream zero with textual codec ID `defcon5`. Codec private data is the initial palette and square-size list; container private data is the whole prefix before the length table. A video packet is `[u16 start][u16 count][count × 3 palette bytes][picture]`, so the decoder does not need the header. The first frame and any frame updating all 256 entries are key frames. Dimensions, palette components (0–63), the range, the size list, the table and every length are checked before slicing; truncation is reported when the record is reached, after the earlier records. Detection is by extension or explicit format only.

## Square-coded picture payload

The picture starts as a zeroed raster of palette indices. For each square size in stored order, read a colour byte; zero ends that size. Otherwise read big-endian 16-bit offsets until a high byte of FF; each offset counts **pixel pairs** (pixel offset = value × 2, as NihAV reads it) and places a square of the current size there. Later squares overwrite earlier ones. After all sizes, one literal byte follows for every raster position still zero, in row-major order; a literal zero is legal. Missing terminators, out-of-bounds squares, missing literals and trailing bytes are refused. VGA components are expanded by bit replication.

## Writer and encoder

The writer copies packets with the original prefix, or synthesises a header for a fresh stream (no audio, unknown words 0, range 0..256). The header's range must cover every palette entry a packet changes; a running palette fills the whole range in every record. The table entries are 16-bit, so a picture larger than 65535 bytes is refused.

`Defcon5VideoEncoder` is lossless over a VGA palette. It writes the square sizes 32, 16, 8, 4, 2 (those that fit the picture) and places uniform squares of non-zero colour greedily, largest first: first on a grid of the square size, then on one of half the square size where at least half of the square is still uncovered. A square must cover at least three pixels no larger square covers yet, and its offset must fit below FF00 pixel pairs. Pixels no square covers become literals. Pictures must be multiples of 8 in each dimension, at most 2040 pixels. RGB frames are quantised to 256 colours (exact when they have at most 256 distinct opaque colours); indexed frames keep their indices.

## Verification

NihAV Game Tool decoded encoded files (8×8 to 320×200, palette changes, colour-zero specks, noise) pixel-exactly against the source frames (`Defcon5VideoEncoderTests`, category ExternalTool, `NIHAV_GAME_TOOL` set). Unverified: the meaning of the words at 8 and 10, whether the game accepts a zero there, the game's own playback, and real VID files of any kind.

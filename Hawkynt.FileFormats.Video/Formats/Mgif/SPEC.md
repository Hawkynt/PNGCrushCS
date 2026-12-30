# Gates of Skeldal MGIF97

Sources: [Napoleon Games engine (MIT)](https://github.com/ondra-novak/gates_of_skeldal/tree/main/libs), files mgifmem.h, mgifmem.c, mgfplay.c, mgifplaya.c; [MultimediaWiki](https://wiki.multimedia.cx/index.php/MGIF); [NihAV oracle](https://nihav.org/game_tool.html). Rung 1, original engine. No GPL code used.

## Wire format

All integers are little-endian. Header is 595 (0x253) bytes: signature MGIF97 (6), EOF marker (1), version (2), block count (4), audio channels (2), sample rate (4), 256 signed 16-bit audio amplitude entries (512), reserved (64). Preserve the complete header for packet-copy remux, updating only block count.

Each block has a chunk count byte and a 24-bit payload size excluding its four-byte header. Exactly that many chunks follow, each a type byte and 24-bit payload length excluding its header. Types: 0 private/empty, 1 LZW full picture, 2 LZW delta, 3 RGB555 palette (up to 256 little-endian words; the original player copies the payload into the palette), 4 differential audio, 5 text (16-bit duration then NUL-terminated text), 6 raw 57600 indices, 7 sound initialization. Unknown types remain opaque. No index. Reject truncated or inconsistent blocks at enumeration, after yielding preceding complete blocks.

The video stream uses tag mgif, 320x180, one complete block per packet (including ancillary chunks), as in the repository's BFI packet convention. Audio chunks are additionally exposed as a coded MGIA stream, with amplitude table as codec private data, one coded byte per interleaved channel sample. Audio PTS is cumulative channel frames. The original engine's platform/sdl/sound.cpp establishes the PCM rule: each unsigned coded byte indexes the signed amplitude table and is added modulo 65536 to its channel's running accumulator, initially zero. The separate MGIA decoder supports mono/stereo; the video registry has no audio playback interface. Type 7 is preserved, not interpreted (the current game player ignores it). The original silent player waits 50 ms per block (20 Hz); video timestamps use that nominal rate, not a claim of exact variable audio pacing. A block is independently decodable only if it includes a full picture and a full palette. The authoritative block retains exact chunk order, unknown types, and audio; mux accepts matching audio views only, not replacement audio. Text and initialization remain in the block, not separately decoded.

Picture decoding applies the last palette and last image command in a block, with palette changes affecting only pixels actually drawn (existing RGB555 pixels are not recolored). Type 1 and 2 use LSB-first LZW, literals 0–255, clear 256, end 257, first dictionary slot 258, initial width 9, grow when next slot equals (1 << width)-1, maximum 14. Expanded bytes are accumulated modulo 256, reset to zero at dictionary clear. Delta data starts with a 32-bit offset relative to the byte after that field; then skip/copy pairs in units of two pixels, or a marker 0xC0–0xFF ending the row and skipping the low six bits additional rows. Pixel data follows the map. Reject out-of-range operations. Output RGB24 uses RGB555 channel expansion.

## Observable behaviour

- Given a valid header and complete blocks, when probed and demuxed, then the signature, dimensions, chunk bytes, timestamps and key flags are exposed.
- Given a palette and raw or LZW picture, when decoded, then each RGB pixel matches its palette entry; a later delta updates only the addressed pixels.
- Given a cut or oversized chunk, when enumerated, then complete preceding blocks remain available and the damaged block raises InvalidDataException.
- Given demuxed streams and packets, when muxed, then the original bytes are reproduced, including private chunks and the reserved header.
- Given mismatched audio or unsupported stream metadata, when muxed, then the writer refuses rather than dropping it.

No general-purpose video encoder is promised (issue's read-only exception). Packet-copy mux and raw constructed fixtures only. Opt-in NihAV test: set NA_GAME_TOOL to the 0.6.0 executable; `MgifPacketCopyIsReadableByNihav` muxes a one-block LZW picture (na_game_tool decodes picture chunks 1 and 2 only, not the raw chunk 6) and compares its RGB24 picture. Set MGIF_SAMPLE_DIR to a directory of actual game .mgf files to enable MgifRealSampleOracleTests (RGB24, PCM and byte-exact remux). The [freeware release listing](https://www.dosgamesarchive.com/play/gates-of-skeldal) is a possible acquisition source; no redistributable standalone MGF corpus has been verified. Full game-file validation, audio PCM comparison and text rendering remain open. The writer profiles below have independent LZW and picture comparisons.


## Writing compressed pictures

Type 1 expands to exactly `320 × 180` indices. Type 2 expands to the
little-endian map length, the map bytes and then the literal palette
indices. Each skip and copy byte counts pairs of pixels. A row marker
`0xc0 | n` ends the current row and skips `n` additional rows. Finish
with row markers that reach the bottom of the raster. Write a copy byte
from 1 through 160 for an operation that fits on one row. The original
convention for zero copy count means 256 pairs and exceeds this raster's
width. Retain the source palette and earlier RGB555 pixels. A new palette
changes the color of subsequent writes, including writes that reuse an
earlier index. Pixels that the delta does not address keep their old RGB555.

For each LZW chunk, start prediction from byte value zero. Transform the
expanded stream into differences modulo 256 and LZW-code those difference
bytes. The first code in an original-engine-compatible chunk is a literal.
After a clear code 256, restart at width 9 with the next free code 258,
reset the difference accumulator to zero, and emit a literal. For every
data symbol after the first in a dictionary epoch, the decoder inserts
one entry. Increase width after that insertion when the next free slot
reaches `(1 << width) - 1`. Write codes least-significant bit first.
Terminate with code 257 at the current width and zero-pad unused final bits.
An encoder can use only literals and clear codes, or select phrases from
its dictionary using the same width transitions and reset boundaries.

The original engine has 16,384 dictionary entries. Clear at width 14
before an insertion would increase the code width to 15. NihAV Game Tool
0.6.0 caps the width at 13. For files intended for both readers, clear
before the width would increase from 13 to 14. For literal-only output,
clearing after 7,900 data symbols satisfies the latter requirement.
The original-engine 14-bit vector uses 16,000 symbols per clear interval.
[Original `mgifmem.c` at `f9e84522`](https://github.com/ondra-novak/gates_of_skeldal/blob/f9e845228c6cf834954befaa2f37efe5584ecbad/libs/mgifmem.c).

### Independent verification

Use EOF byte 26, version 256, two blocks, a two-channel 22,050 Hz audio
header with a zero amplitude table, and no audio chunks. In block 1
write a 256-entry palette and a type-1 picture. RGB555 entry `i` has
components `(3*i mod 32, 5*i mod 32, 7*i mod 32)`. Pixel `(x,y)` has
index `(17*x + 13*y) mod 256`. In block 2 set palette entries 0 and 1
to full red and full green. Write a type-2 chunk whose expanded bytes
are `05 00 00 00 00 01 ff ff f3 00 01`. It replaces only the first two
pixels. The end markers advance 64, 64 and 52 rows. The compressed
bytes for that chunk are `05 f6 01 00 00 20 80 3f 00 f4 1a 04 08 08`.

| File | Bytes | SHA-256 |
| --- | ---: | --- |
| Common profile, width reaches 13, clear after 7,900 literals | 88,307 | `92cef9a3f022fd41e0f5b47def194ef44e022a056c5534bf9349806ed63143ab` |
| Original-engine profile, width reaches 14, clear after 16,000 literals | 94,665 | `baf5c023d04961861874176b3e734f19e1c6a576f01962eb110c1ed969a775db` |

The original engine's `lzw_decode` recovered the expected bytes from the
full and delta chunks. `na_game_tool -ifmt mgif input.mgf -ofmt imgseq
output-%02d.ppm` recovered both pictures from the common profile. Its
PPM writer widens RGB555 components as `value << 3`. The two raw RGB24
rasters in that output have SHA-256 digests
`443c0ee8fb5823f1b51fad0443005cd7c89605b0277b4a58994d737da5aedc28`
and `e461d6a95e0a8189e81f37c48410adec756e6017bea0fd1b3321a5c98162536e`.

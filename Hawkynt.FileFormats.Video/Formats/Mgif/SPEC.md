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

No general-purpose video encoder is promised (issue's read-only exception). Packet-copy mux and raw constructed fixtures only. Opt-in NihAV test: set NA_GAME_TOOL to the 0.6.0 executable and install FFmpeg; EncoderOracleTests exercises our raw packet-copy mux. NihAV comparison, game-file validation, audio PCM comparison and text rendering are not yet verified; no claim of external writer conformance.

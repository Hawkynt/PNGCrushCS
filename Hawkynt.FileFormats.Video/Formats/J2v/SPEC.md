# Jazz Jackrabbit 2 cutscene (J2V)

## Wire contract

The 52-byte little-endian header is: eight ASCII bytes `CineFeed`; uint32 file size and filename CRC; uint32 width and height; uint16 depth (8) and frame delay in milliseconds; uint32 frame count; four uint32 maximum inflated chunk sizes and one maximum compressed chunk size. The filename CRC is retained as opaque metadata, not a content checksum.

Four logical RFC 1950 streams are multiplexed in repeating order: instructions, absolute horizontal offsets, relative vertical offsets, palette/literals. Each physical piece begins with a uint32 compressed byte count (zero permitted). Compression history persists across pieces of a logical stream; sync flushes are not independent zlib members. Legacy game files can end after a sync flush without an end marker or Adler trailer. Each inflater walks its logical chunks directly from the input buffer, without copying the complete compressed stream.

A frame starts with an instruction byte 0 or 1; 1 consumes 256 four-byte RGBX palette entries from stream 3. Each row terminates with 0x80 even when fully covered. A row tail not explicitly written retains its prior indices. Run table:

| Opcode | Count | Source |
|---|---|---|
| 0 | uint16 from stream 0 | stream 3 |
| 1–127 | opcode | stream 3 |
| 128 | end row | previous row tail |
| 129 | uint16 from stream 0 | previous raster |
| 130–255 | opcode minus 106 | previous raster |

Previous-raster runs take a uint16 X from stream 1 and byte Y from stream 2 (relative row = Y minus 127); the source is a linear index into the previous raster. A run must fit its destination row and reference bounds. RGB output ignores the palette's fourth byte. Palette changes affect the current frame. The first reference raster and palette start zeroed. No embedded audio or index exists; sound effects are external Data.J2D assets, not a J2V track.

## Package contract

The codec id is `jazz2` (package tag `J2V `). Demux exposes one packet per frame, with four consecutive uncompressed fragments and offsets identifying their starts; this preserves frame coding and palette bytes for packet-copy remux. The timestamp is the frame ordinal, time base delay/1000, and duration one tick. A key frame supplies a palette and describes every pixel with literals. The decoder expands the index raster to RGB24. The muxer re-interleaves and compresses the four fragments with persistent zlib state; it preserves the filename CRC if supplied, but does not encode arbitrary pictures or synthesize the external sound data. It refuses incompatible streams, inconsistent timing, unsupported depth and malformed runs. Geometry is capped at 16 million pixels as a resource guard. Seeking requires decoding from a key frame; there is no index.

Given a CineFeed header and interleaved zlib streams, when packets are walked, then each complete frame has its own fragments and exact ordinal timing. Given a literal frame, predicted frame and palette replacement, when decoded, then indices are retained/copied and the replacement palette applies immediately. Given those packets, when remuxed and read back, then all four fragments, timing and key flags match. Given a truncated physical chunk, when walking, then preceding complete frames remain readable and the walk reports invalid data. Invalid lengths, references and non-video streams are rejected.

## Evidence

- [MultimediaWiki J2V](https://wiki.multimedia.cx/index.php/Jazz_Jackrabbit_2_J2V): general layout; the short predicted length and signature typos are corrected by the sources below.
- [Neobeo, 2011 format notes](https://www.jazz2online.com/jcf/showthread.php?p=476568): header field meanings, row terminators, run counts, persistent zlib and external sound.
- [Jazz2 Resurrection](https://de4th.dev/jazz2/), GPL-3.0, confirms RGBX palette, row-tail retention and short predicted run count. [NihAV game tool](https://nihav.org/game_tool.html), GPL-3.0, is the intended independent decoder oracle. No code from these sources is copied.
- [Public sample index](https://sembiance.com/fileFormatSamples/video/jazzJackrabbit2Video/): Ending, God, Intro, Logo, P2 and their LQ variants. Locate without vendoring copyrighted assets. Oracle execution and sample comparisons remain unverified.


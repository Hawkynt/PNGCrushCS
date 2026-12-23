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

The codec id is `jazz2` (package tag `J2V `). Demux exposes one packet per frame, with four consecutive uncompressed fragments and offsets identifying their starts; this preserves frame coding and palette bytes for packet-copy remux. The timestamp is the frame ordinal, time base delay/1000, and duration one tick. A key frame supplies a palette and describes every pixel with literals. The decoder expands the index raster to RGB24. The muxer re-interleaves and compresses the four fragments with persistent zlib state, one chunk group per frame; it preserves the filename CRC if supplied, but does not synthesize the external sound data. It refuses incompatible streams, inconsistent timing, unsupported depth and malformed runs. Geometry is capped at 16 million pixels as a resource guard. Seeking requires decoding from a key frame; there is no index.

Given a CineFeed header and interleaved zlib streams, when packets are walked, then each complete frame has its own fragments and exact ordinal timing. Given a literal frame, predicted frame and palette replacement, when decoded, then indices are retained/copied and the replacement palette applies immediately. Given those packets, when remuxed and read back, then all four fragments, timing and key flags match. Given a truncated physical chunk, when walking, then preceding complete frames remain readable and the walk reports invalid data. Invalid lengths, references and non-video streams are rejected.

## Encoding

Issue #1908. `J2vVideoEncoder` writes arbitrary pictures as the game's own files are written. Measured on God, GodLq, Logo and LogoLq (read locally, never committed): the delay is 67 ms (15 fps) or 42 ms; the first chunk group holds exactly one frame, a palette and one `op 0` literal run per row each followed by 0x80; later groups hold several frames. na_game_tool refuses width above 640, height above 480, delay of 10 ms or less and 16384 frames or more, so pictures inside those limits play there; the encoder itself accepts up to 65535 pixels wide (the X field) and the package's 16-million-pixel guard.

- The delay is the frame duration in milliseconds, rounded (time base, then frame rate, then the game's 1/15).
- Pictures are indexed losslessly when they are Indexed8 or hold at most 256 colours, quantized otherwise; palette slots are kept stable between pictures, and flag 1 with a new palette is written only when the palette changed (always on the first frame).
- The first frame and each frame after a palette change without any copy is a key frame; the first frame is all literals.
- Each row is coded left to right: when its remaining pixels equal the previous picture's, 0x80 ends it early; otherwise the longest previous-raster match within reach (rows −127..+128, any X) of at least four pixels (six when moved) is copied, else literals are gathered. Counts 1–127 and 24–149 use the short opcodes, others op 0/129 with a 16-bit count.
- Packets carry the frame ordinal as timestamp and the four fragments; the muxer compresses each group with persistent sync-flushed zlib streams as the originals do: one dynamic-Huffman block per chunk, closed by an empty stored block. The originals never hold a stored block with data, and na_game_tool's inflater drops the contents of one, so the muxer's own deflater (`J2vDeflater`) never writes one, where a general-purpose zlib would for incompressible stretches.
- na_game_tool also refuses files of 16 MiB or more.

Verification: the package's decoder agrees with na_game_tool on all four original files (`J2vNihavOracle`); encoded clips decode in na_game_tool exactly to the source pictures, and the four originals, decoded and encoded again, decode to the same pictures in both (`J2vVideoEncoderTests`, gated by `NA_GAME_TOOL` and `J2V_SAMPLE_DIR`). Not verified: playback in the game itself.

## Evidence

- [MultimediaWiki J2V](https://wiki.multimedia.cx/index.php/Jazz_Jackrabbit_2_J2V): general layout; the short predicted length and signature typos are corrected by the sources below.
- [Neobeo, 2011 format notes](https://www.jazz2online.com/jcf/showthread.php?p=476568): header field meanings, row terminators, run counts, persistent zlib and external sound.
- [Jazz2 Resurrection](https://de4th.dev/jazz2/), GPL-3.0, confirms RGBX palette, row-tail retention and short predicted run count. [NihAV game tool](https://nihav.org/game_tool.html) 0.6.0, GPL-3.0, read as a specification and run as the independent decoder oracle. No code from these sources is copied.
- [Public sample index](https://sembiance.com/fileFormatSamples/video/jazzJackrabbit2Video/): Ending, God, Intro, Logo, P2 and their LQ variants. Locate without vendoring copyrighted assets. God, GodLq, Logo and LogoLq were compared with na_game_tool as described above.


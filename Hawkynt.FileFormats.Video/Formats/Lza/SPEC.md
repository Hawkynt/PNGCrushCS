# LZANIM (.lza), versions 1 and 2

Authoritative source: [Brian Strack Jensen, LZA.TXT, July 1996](https://files.mpoli.fi/unpacked/software/programm/general/lzanim2.zip/lza.txt). The [original distribution](https://files.mpoli.fi/unpacked/software/programm/general/lzanim2.zip/) contains PLAYLZA.EXE, FLI2LZA.EXE and CAR01.LZA. It supersedes the incomplete [MultimediaWiki description](https://wiki.multimedia.cx/index.php/LZA) and the LZO1X wording in #1314: the original uses **LZO1C-9**.

The [sample hex view](https://files.mpoli.fi/unpacked/software/programm/general/lzanim2.zip/car01.lza) confirms little endian, version 2, 72 declared frames, 78 x 29, 40 ms, a palette at offset 17 and a pixel frame at offset 788 with one LZO block of 945 bytes. It is not redistributed. The first 945-byte LZO1C payload (file offset 798) was reconstructed from the published hex view and decoded with independent LZO 2.10 lzo1c_decompress_safe: 2,262 bytes (29 full lines), SHA-256 3382407160d41b89178cad4ec30ba5e5a6a0734ed408d8608945a2e4332f622c. Compressed payload SHA-256 b5ca5401cbcd75b3d530bd45a23e8d0c96f2712e25841f43bf111fc8519383ba. The optional sample fixture compares this captured oracle output; later frames are not independently validated.

## Wire layout

The 17-byte header has six ASCII signature bytes LZANIM, one version byte (1 or 2), then unsigned 16-bit frame count, width and height, and 32-bit milliseconds per frame. All multibyte values are little endian. Width and height must be positive. The frame count counts records, including palette frames; each record consumes one delay according to the author's playback pseudocode.

Each frame starts with type (byte) and block count (u16). Type 2 must have exactly one block: 768 uncompressed bytes in RGB order, with VGA six-bit components expanded to eight bits by bit replication. Type 1 has the stated number of pixel blocks. Each has u16 skipped lines, a method byte in v2 (implicit 1 in v1), u32 compressed byte count, then that many bytes. Zero-length blocks move past the skipped lines but carry no pixels. Method 1 is LZO1C, method 2 is skip/copy (v2 only). The pixel cursor starts at zero for each pixel frame. Advance by skipped lines times width, then by the number of decoded pixels; sparse packets advance by skip byte and copy byte, followed by copy bytes. Previous pixels persist, including skipped lines and sparse gaps. LZO output must occupy whole lines. No additional stream, index or key flag is specified; conservatively do not mark packets as independently decodable. Palette state persists. The initial screen and palette are zeroed; palette frames also display the existing canvas.

Demux emits the complete record (including header) as an opaque packet, with equal PTS/DTS at record ordinal times delay, millisecond time base and one-byte version codec private data. CodecId is LZANIM (not a FourCC). Reject invalid lengths, unknown frame types, unsupported versions and truncated records without allocating from their lengths. No writer or encoder is registered, per the explicit read-only scope of #1314.

## LZO1C token semantics

Source for this independent specification: LZO 2.10 (GPL-2.0-or-later), [config1c.h](https://github.com/nemequ/lzo/blob/master/src/config1c.h), [lzo1b_de.h](https://github.com/nemequ/lzo/blob/master/src/lzo1b_de.h), [lzo1b_d.ch](https://github.com/nemequ/lzo/blob/master/src/lzo1b_d.ch). No implementation code is copied. The 5-bit run / 6-bit long-distance configuration defines:

- In ordinary state, byte 1..31 copies that many literal bytes and enters post-literal state. Byte zero reads an extension e: e < 248 copies 32+e bytes and enters post-literal state; e=248 copies 280 bytes, e>248 copies 256 shifted left by e-248; these long runs return to ordinary state.
- In post-literal state, byte 0..31 instead denotes a 3-byte match at distance 1+token+32*next byte, followed by one literal byte, remaining in post-literal state.
- Byte 64..255 copies (token >> 5)+1 bytes at distance 1+(token & 31)+32*next byte, then returns to ordinary state.
- Byte 32..63 copies (token & 31)+3 bytes, except token 32 uses length 34+255 per zero extension byte plus the terminating nonzero extension byte. Two distance bytes follow: distance is (first & 63)+64*second. The high two bits of first give the count of literals following the match; a nonzero count enters post-literal state, otherwise ordinary state. Distance zero is the end marker (33,0,0); no trailing input is allowed.
- Matches may overlap; both input and output are bounded, the end marker is mandatory, and returned output size is the number of pixels actually written, not the capacity.

## Observable behaviour

- Given v1/v2 header and complete records, when demuxed, then stream geometry, timing, record count, version and packet bytes are retained; detection requires the signature.
- Given a palette and pixel records, when decoded, then the palette and previous indices persist, v1/v2 LZO blocks expand to exact line counts, and v2 sparse skips preserve pixels.
- Given invalid length, type, compression method, palette count, sparse packet or LZO token, when read or decoded, then a named exception is raised rather than returning an incomplete frame or writing beyond the canvas.
- Given LZA as a save target, when querying writers, then no writer is offered.
- Real-file playback and comparison with original DOS software are still required; synthetic vectors exercise the defined wire syntax, not an independent LZA implementation.

# Crunch (.crn)

Issue #746. Rich Geldreich's crunch format: DXT or ETC blocks whose endpoints and selectors are
drawn from shared palettes, everything Huffman-coded. Read (both codecs, every format they
transcode) and write (Binomial codec, DXT formats; a simple encoder, see below).

## Provenance

- Rung 1, converted:
  - `inc/crn_decomp.h` of Binomial's crunch (public domain, BinomialLLC/crunch at 36479bc);
  - the same file of Unity's fork (zlib licence, Unity-Technologies/crunch at 8708900);
  - the channel conversions of `crnlib/crn_image_utils.cpp` and `crn_color.h` (Binomial, public
    domain).

  See THIRD-PARTY-NOTICE.Crunch.txt.
- Huffman code lengths for the writer come from the existing conversion of basisu's
  `huffman_encoding_table` (`Formats/Basis`).
- Oracle: both `crunch` command-line tools, built locally.
  - Every sample in `CrunchTests` was made by them from a synthetic 26x14 picture: 9 Binomial
    formats and 9 Unity formats, 5 levels each.
  - The expected hashes are of their own decodes: all level blocks from `-fileformat dds`, the top
    level from `-fileformat png`.
  - The tools are not run in CI. `CRUNCH_SAMPLES` names a folder of larger `.crn` files with the
    tools' `.dds` decodes beside them.

## Header (big-endian, packed, 70 + 4 × levels bytes)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | u16 | signature `Hx` (0x4878) |
| 2 | u16 | header size |
| 4 | u16 | CRC-16 of bytes 6 .. header size |
| 6 | u32 | data size (whole file) |
| 10 | u16 | CRC-16 of bytes header size .. data size |
| 12 | u16 | width, 1–4096 |
| 14 | u16 | height, 1–4096 |
| 16 | u8 | levels, 1 to the full mip chain |
| 17 | u8 | faces, 1 or 6 |
| 18 | u8 | format (below) |
| 19 | u16 | flags |
| 21 | u32 | reserved |
| 25 | u32 | user data 0 |
| 29 | u32 | user data 1 |
| 33 | 4 × 8 | palettes: colour endpoints, colour selectors, alpha endpoints, alpha selectors; each u24 offset, u24 size, u16 entry count |
| 65 | u16 | tables size |
| 67 | u24 | tables offset |
| 70 | u32 × levels | level offsets; a level runs to the next one, the last to the data size |

The CRC-16 is crunch's own (CCITT polynomial, computed nibble-wise, start and result inverted).

| Format | Blocks | Pixels |
| --- | --- | --- |
| 0 DXT1 | BC1 | |
| 1 DXT3 | — | refused: neither decoder transcodes it |
| 2 DXT5 | BC3 | |
| 3 DXT5 CCxY | BC3 | Y in alpha, Cb−123 in red, Cr−125 in green, converted to RGB |
| 4 DXT5 xGxR | BC3 | red from alpha, blue rebuilt as normal Z |
| 5 DXT5 xGBR | BC3 | red from alpha, opaque |
| 6 DXT5 AGBR | BC3 | red and alpha swapped |
| 7 DXN XY | BC5, X block first | blue rebuilt as normal Z |
| 8 DXN YX (3Dc) | BC5, Y block first | blue rebuilt as normal Z |
| 9 DXT5A | BC4 | an alpha-only picture: black with that alpha |
| 10 ETC1, 11 ETC2 | ETC1 / ETC2 RGB | Unity only |
| 12 ETC2A | ETC2 RGBA | Unity only |
| 13 ETC1S | ETC1 | Unity only |
| 14 ETC2AS | ETC2 RGBA | Unity only |

The pixel conversions are what the `crunch` tool applies when it writes a picture. DXT blocks are
decoded with crnlib's own interpolation:
- 5:6:5 widened by bit replication;
- thirds and halves truncated;
- the 3-colour mode honoured in every colour block, DXT5's included;
- alpha in sevenths and fifths, truncated.

ETC goes through the shared ETC1/ETC2 decoders. The top level of all 18 committed samples equals the
tool's PNG byte for byte.

## Streams

All streams are MSB-first bit streams; reading past the end yields zeros.

**Huffman tables** are sent as:

1. a 14-bit symbol count (0 is an empty table);
2. a 5-bit count of code-length-code lengths, 3 bits each, in the order 17, 18, 19, 20, 0, 8, 7,
   9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15, 16;
3. the code lengths: 0–16 literal, 17 = 3 + 3 bits zeros, 18 = 11 + 7 bits zeros, 19 = 3 + 2 bits
   repeats of the previous length, 20 = 7 + 6 bits repeats.

Codes are canonical, at most 16 bits.

**Tables stream:**

1. the chunk-encoding table (Binomial) or reference-encoding table (Unity);
2. for colour: an endpoint-delta table and a selector-delta table;
3. for alpha: the same pair.

**Palettes** (identical in both codecs unless noted):

- Colour endpoints: two tables (5-bit and 6-bit components), then per entry six running deltas
  R0 G0 B0 R1 G1 B1, giving two 5:6:5 colours. Unity's ETC formats use one table and four byte
  deltas per entry, added as one 32-bit word.
- Alpha endpoints: one table, two running byte deltas per entry.
- Colour selectors:
  - Binomial: eight symbols per entry, each moving two linear 2-bit selectors by −3..3
    (symbol = d0 + 3 + 7 × (d1 + 3));
  - Unity: the previous entry XORed with eight 4-bit symbols, then a Gray-like decode, and a
    transposed copy for ETC sub-blocks.
- Alpha selectors:
  - Binomial: as colour, 3-bit selectors moved by −7..7 (15 × 15 symbols);
  - Unity: two 24-bit halves XORed with 6-bit symbols; ETC2A/ETC2AS pack EAC selectors
    directly.

Linear selectors map to DXT codes by {0, 2, 3, 1} (colour) and {0, 2, 3, 4, 5, 6, 7, 1} (alpha).

**Levels:**

- Binomial:
  - Blocks go in 2x2 chunks, chunk rows alternately left-to-right and right-to-left, faces
    outermost.
  - A chunk-encoding symbol carries three 3-bit encodings, one per chunk. Each encoding says how
    many endpoint tiles the chunk has (1–4) and which block uses which.
  - Per chunk:
    1. alpha endpoint deltas per tile (DXN: all of block 0 first, then block 1);
    2. colour endpoint deltas per tile;
    3. per block: alpha selector deltas, then colour selector delta.
  - Indices wrap once at the palette size.
  - Blocks past an odd edge still consume their selector symbols.
- Unity:
  - Blocks go in raster order over a grid padded to even sides.
  - DXT: a reference symbol per 2x2 group holds two 2-bit references for each of its top blocks.
    The bottom row reuses the top row's second references.
  - A reference of 0 reads new endpoint deltas, 1 keeps the previous endpoints, 2 copies the
    block above.
  - Selector indices are plain symbols.
  - ETC1/ETC2/ETC2A: two endpoints per block, an 8-bit reference symbol per top block, a diagonal
    reference (3), and the flip bit from the reference. The block bytes are assembled in
    differential mode when the endpoints are close enough, individual mode otherwise.

## Telling the codecs apart

The header is identical, and nothing marks which codec wrote a file. Formats 10–14 are Unity
only. For the rest the reader decodes the whole file with Binomial's codec, then Unity's, and keeps
the one that decodes without error. A wrong codec usually fails outright: a missing code, an index
past a palette, or a stream that runs out. If both succeed, the reader keeps the one that leaves
fewer stream bytes unread.

All committed samples, and 20 larger files of both tools, come out as the right codec.

## Writing

`CrunchWriter` returns the bytes as read. If the file's stream was cleared, `CrunchEncoder.Pack`
writes a new Binomial stream from the blocks:

- DXT1, DXT5 and its swizzles, DXN and DXT5A;
- every level and face;
- each distinct endpoint pair and selector set becomes one palette entry, so the blocks come back
  bit-exact.

Limits, stated plainly:

- **Not crunch's encoder.** No endpoint clustering, no rate–distortion trade-off; files are larger
  than crunch's at the same quality.
- **Palette cap.** A palette holds at most 8192 entries, the Huffman symbol limit. When there are
  more, endpoints lose low bits until they fit (the affected blocks get fresh selectors), and the
  rarest selector sets are replaced by a 2x2-averaged version. Noise loses detail this way.
- **Simple block compression.** `FromRawImage` compresses DXT1 (opaque) or DXT5 itself, one block
  at a time:
  - colour endpoints span the bounding box, the diagonal turned by the covariance sign;
  - alpha endpoints are its range;
  - each pixel takes the nearest entry.
- **One level.** `FromRawImage` writes a single level, no mipmaps.
- **Binomial only.** No ETC output, and no Unity-codec output: Unity's decoder (and the Unity
  engine) cannot read the result.

Written files were checked with Binomial's `crunch` tool (decode to DDS): blocks identical.

## Refused

- DXT3 (format 1), by name.
- Formats above 14.
- Checksum mismatches.
- Sides above 4096, face counts other than 1 and 6, more levels than the mip chain.
- Offsets outside the data, and levels too short for their size: every 2x2 chunk costs at least
  four bits in either codec. This check runs before any block buffer is allocated.

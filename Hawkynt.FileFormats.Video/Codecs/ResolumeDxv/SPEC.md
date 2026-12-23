# Resolume DXV (`DXDI`, `DXD3`)

Resolume's VJ codec: every frame a GPU texture — DXT1, DXT5 with premultiplied alpha, or (DXV 3 high
quality) YCoCg planes as BC4/BC5 — under DXV's own back-reference coding, LZF or nothing. Unrelated
to Celestial Impact's `.dxv` container.

## Sources

* Rung 1: FFmpeg `libavcodec/dxv.c` (Vittorio Giovara, Paul B Mahol) and `dxvenc.c` (Emma Worley),
  LGPL-2.1-or-later; FFmpeg `texturedsp.c` (MIT) for the block decoders. Converted to C#; the hash
  multiplier `0x9E3779B1` and all thresholds copied exactly. DXT1 block compression: the package's Hap
  encoder (FFmpeg `texturedspenc.c`, MIT). LZF: the shared `Codecs/Lzf/LzfDecompressor`.

## Header

The first le32 is a texture tag — `DXT1`, `DXT5`, `YCG6`, `YG10` as FFmpeg's `MKBETAG` (bytes
`1TXD`, `5TXD`, `6GCY`, `01GY`) — followed by version, minor, a raw flag, one unknown byte and the le32
payload size. Otherwise it is the DXV 2 header: size in the low 24 bits, type in the top byte (0x80 raw
else LZF; 0x40 DXT5; 0x20, or a major version of 1, DXT1; anything else refused). The size must equal
the bytes that follow.

Coded size: width aligned to 16, height to 4; a coded height under 8 is refused. Texture bytes:
`cw / (16/4) * ch / 4 * 8` (DXT1), `*16` (DXT5); YCG6 luma `cw/4*ch/4*8`, YG10 `*16`; chroma
`cw/2/4 * ch/2/4 * 16` (C integer order kept).

## Texture coding

* DXT1/DXT5: 2-bit operations from le32 words (0 literal word, 1 one unit back, 2 a byte's worth of
  units back + 2, 3 a le16's worth + 0x102), the unit 2 words (DXT1) or 4 (DXT5); DXT5 adds long block
  copies and runs. References before the texture are refused.
* YCG6/YG10: per stream an operation table (stored, one repeated byte, or prefix-coded: a length table
  of 1024 slots read from 10-bit fields, symbols spread with step `-383 mod 1024`, codes read backwards
  from the end of the table's bit block), then eighteen operations over 8-byte BC4 blocks with two
  256-entry hash tables of earlier positions. YG10 and YCG6 chroma interleave two streams over the two
  halves of 16-byte BC5 blocks. An empty hash slot, an out-of-range table code or a run past the
  texture is refused. Operation codes above 17 write nothing, as in FFmpeg.
* The texture buffer persists from frame to frame: an LZF frame that expands short keeps the rest of
  the previous texture, after 64 cleared padding bytes, as FFmpeg does.

## Pictures

Blocks are decoded in raster order over the coded size (whole blocks only). DXT1 as texturedsp's
`dxt1_block` (opaque), DXT5 as `dxt4_block` (un-premultiplied `min(c*255/a, 255)`). YCoCg: luma
`rgtc1u_gray` at full size (YG10: alpha from the second half of each block), chroma at half size with
Co from the first and Cg from the second half. FFmpeg hands these out as YUV 4:2:0 (U = Cg, V = Co);
here the planes are kept for tests and the public picture is `Rgb24`/`Rgba32` via
`R = Y + Co - Cg, G = Y + Cg, B = Y - Co - Cg` (chroma centred on 128). Chroma rows past the last
whole block row (coded heights that are not a multiple of 16) are undefined in FFmpeg and zero here.

## Encoder

DXV 3 DXT1 only, as FFmpeg's `dxvenc`: the picture padded with zeros to 16x16, header `1TXD 04 00 00
00 <le32 size>`, the first two words literal, then per word pair a pair copy, or per word a colour or
index copy, from exact-match look-back tables reaching `0x20202` words. DXT5 and YCoCg are read but not
written (FFmpeg writes neither). Lossy, as DXT1 is; alpha is dropped.

## Refused

* unknown DXV 2 types, size mismatch, coded height under 8;
* raw textures shorter than needed; references before the texture or past it; operation tables larger
  than the picture allows or cut short; empty hash slots; prefix codes outside the table;
* pictures above 16384 a side or 16 megasamples (run operations make a tiny packet valid for any size).

## Verified

* FATE samples `dxv-na`, `dxv-wa`, `dxv3-nqna`, `dxv3-nqwa`, `dxv3-hqna` and `dxv3-hqwa`: FFmpeg's
  committed framecrc checksums.
* The same six and the vendor film `Orange-Strings-07_640_DXV.mov` (30 pictures): identical to FFmpeg
  n9.1, as `rgba` for the DXT kinds and as `yuv420p`/`yuva420p` planes for YCoCg.
* Encoder output at 64x48 and 37x21: FFmpeg decodes it identically, and FFmpeg's own `dxv` encoder
  (`-format dxt1 -threads 1`) writes the same packet byte for byte.

## Unverified

* The minor version and the unknown header byte.
* Resolume's handling of the undefined chroma rows.

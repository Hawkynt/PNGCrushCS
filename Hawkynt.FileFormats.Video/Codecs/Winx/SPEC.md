# Winnov Video 2 (WINX)

Tracked by [#1506](https://github.com/Hawkynt/PNGCrushCS/issues/1506). The capture and
videoconferencing codec of the Winnov Videum boards, sibling of WNV1.

## Sources and rung

- No licence-compatible implementation exists (rung 1): FFmpeg, NihAV and MPlayer have no WINX
  decoder.
- Rung 2, the vendor's own codec: `wnvwinx.dll` ("Winnov WAVI1-WINX 1.3", 93,184 bytes, from
  the [historical driver archive](https://samples.ffmpeg.org/drivers32/newcodecpack/)). It was
  read statically (the tile loop, the code and value tables, the per-tile sample loop) to write
  this specification, and run as a black box under Wine in a small Video for Windows host to
  decode and encode chosen inputs. No code, layout or identifier of it is carried over; the two
  code tables below are constants and are copied exactly.
- Rung 4: Kostya Shishkov's [2023 write-up](https://codecs.multimedia.cx/2023/11/a-look-at-winnov-winx/)
  and the [MultimediaWiki grammar](https://wiki.multimedia.cx/index.php/Winnow_Video#Winnov_Video_2_(FOURCC:_WINX)).
  Their code book agrees with the vendor's tables. Their tile header (a coded flag *followed by*
  a four-bit mode), their mode-1 shift of four and mode-3 shift of five, and their reading of the
  escape as a raw *delta* do not agree with the vendor decoder and are superseded below; read the
  wiki's way, every packet of the public sample begins with an impossible mode 9.
- Samples: [`winx-codec.avi`](https://samples.ffmpeg.org/V-codecs/WINX/) (MD5
  `6cbab3e7e435800927b1a2dd85385b28`), 160x120, 202 pictures, two key frames.

## Stream description

AVI FourCC `WINX` in both `fccHandler` and `biCompression`. The vendor writes `biBitCount` 24 and
no extradata; its decoder only checks `biSize` = 40 and the FourCC. The picture is YUV 4:2:2
(the decoder's native output is YUY2; RGB, YV12, YVU9 and YVYU outputs are conversions of it).
Width and height must both be multiples of eight; the vendor decoder decodes nothing for other
sizes and refuses (ICERR_BADSIZE) any picture wider than 1280 or taller than 1024, although its
encoder writes such pictures.

## Packet

A packet is a bitstream with no header. Bits are read least-significant-first within each byte,
and multi-bit fields are assembled least-significant bit first.

The picture is divided into 8x8 tiles, visited in raster order. For each tile:

1. Look at the next bit. If it is 0, the tile is skipped: one bit is consumed and the tile keeps
   the samples it held after the previous picture.
2. Otherwise the next **four** bits (that 1 included, as bit 0) are the tile mode:
   - 1: coded tile, raw width n = 5, delta shift 3;
   - 3: coded tile, raw width n = 6, delta shift 2;
   - 15: end of picture: every remaining tile is skipped;
   - any other value: the vendor decoder stops the picture there, leaving the rest untouched. This
     decoder refuses such a packet by name.

The vendor decoder also has a fast path that consumes eight zero bits as eight skipped tiles; it
is equivalent to the rule above.

A picture in which every tile is coded may end without the end mode. The vendor encoder always
writes the end mode (also after the last tile), then pads with zero bits to a multiple of four
bytes and appends twelve more zero bytes (its decoder fetches ahead in 16-bit words). An empty
picture is therefore the 16-byte packet `0F 00 .. 00`.

## Coded tile

The tile is coded as 32 macropixels — eight rows of four, row by row, left to right — each as the
four samples Y0, U, Y1, V (the YUY2 byte order). Three predictors, one for Y, one for U and one
for V, are set to zero at the start of every tile and run on through the whole tile, across row
ends; Y1 predicts from Y0 and the next Y0 from the previous Y1.

Each sample reads one code:

- if the next eight bits are all ones, they are the escape: the following n bits are a raw value
  r, and the sample becomes `r << (8 - n)` — an absolute value, not a delta;
- otherwise a code from the table below gives a delta d in -7..7, and the sample becomes
  `(predictor + (d << shift)) mod 256` (eight-bit wrap-around, no clamping).

The sample becomes the predictor of its component.

### Code book (constants copied from the vendor tables)

Codes are listed in stream order, first bit on the left. A magnitude m > 0 is m ones, a zero, and
a sign bit (0 positive, 1 negative); zero is a single 0.

| Delta | Code | Delta | Code |
| ---: | --- | ---: | --- |
| 0 | `0` | | |
| +1 | `100` | -1 | `101` |
| +2 | `1100` | -2 | `1101` |
| +3 | `11100` | -3 | `11101` |
| +4 | `111100` | -4 | `111101` |
| +5 | `1111100` | -5 | `1111101` |
| +6 | `11111100` | -6 | `11111101` |
| +7 | `111111100` | -7 | `111111101` |
| escape | `11111111` | | |

As stored in the vendor DLL (LSB-first code words by length 1..9, then the value of each):
positive codes `0, -, 1, 3, 7, F, 1F, 3F, 7F`, negative codes `-, -, 5, B, 17, 2F, 5F, BF, 17F`.

Consequently every sample of a mode-3 tile is a multiple of four and every sample of a mode-1
tile a multiple of eight.

## Pictures and key frames

A picture with every tile coded is a key frame. Skipped tiles copy the previous picture; before
the first picture every sample is zero (measured: a lone delta picture decoded by the vendor DLL
shows zero samples in its skipped tiles). The vendor encoder emits a key frame when asked for one
and delta pictures otherwise; the public sample has key frames at pictures 0 and 132.

## This package

- The decoder outputs `Yuv422P8` (luma plane, then the U and V planes at half width), the samples
  the vendor decoder writes as YUY2. RGB conversion is left to the caller; the vendor's own
  RGB conversion tables are not reproduced.
- Refused by name: sizes that are not multiples of eight, tile modes other than 1, 3 and 15, and
  a packet that ends inside a tile.
- The encoder writes mode-3 tiles (samples quantised to the nearest multiple of four, 255 to 252)
  and switches a tile to mode 1 when its quantised samples are all multiples of eight and the
  mode-1 coding is shorter. Deltas use the eight-bit wrap; an escape is written where no code
  reaches. After the first picture, a key frame is written every 30 pictures; in between, a tile
  whose quantised samples equal what the decoder already holds is skipped. Packets end the way
  the vendor's do: end mode, zero padding to four bytes, twelve zero bytes. Streams larger than
  1280x1024 are refused, as the vendor decoder refuses them.

## Verification

- Decoder: all 202 pictures of `winx-codec.avi` match the vendor DLL's YUY2 output byte for byte;
  pictures coded with mode 1 (written by the vendor encoder at quality 5000) also match. The
  SHA-256 of the vendor's decode of the whole film is pinned in an opt-in test (`WINX_SAMPLES`),
  and two hand-built packet sets (both modes, escapes, wrap, skips, end mode) carry the vendor's
  output for them in the ordinary test run.
- Encoder: packets written here for 8x8, 24x40, 160x120 (35 pictures, two key frames),
  1280x1024 and a 64x32 sequence on the multiples of eight (every tile in mode 1), muxed into AVI
  by this package and decoded by the vendor DLL, give back exactly what this package's decoder
  gives back (captured hashes committed with the tests).
- Not verified: the vendor's RGB, YV12, YVU9 and YVYU output conversions.

# Mimic (ML20 / LM20)

Reference: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Mimic) and [FFmpeg mimic.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mimic.c) (LGPL-2.1-or-later). Where the two disagree, follow the FFmpeg decoder.

## Packet contract

A 20-byte little-endian header contains quality (offset 2, u16), width (4), height (6), inter flag (12, u32; zero = intra), coefficient count (16, u8). Writers set the initial word to 256. The canonical AVI/Matroska VfW tag is LM20 (the FFmpeg RIFF codec mapping); ML20 is the webcam transport tag. Both identify the same packet syntax. The payload is MSB-first in successive little-endian 32-bit words. Only 160x120 and 320x240, eight-bit YUV 4:2:0, are supported. Geometry is fixed for a decoder instance. Planes are coded Y, V, U; raster blocks are 8x8, bottom row first, with padding above the visible chroma plane.

Each intra block starts with unsigned DC (times 8 for standard IDCT), then the FFmpeg Mimic VLC table: high nibble is amplitude width, low nibble is zero run, zero symbol ends the block. The amplitude mapping alternates negative and positive magnitudes from (2^width - 1) down to 2^(width-1). The first two AC positions scale by 16, remaining ACs by clamped (10000-quality) times 4 / 1001, truncating towards zero; clamp minimum is 2000 for luma, 1000 for chroma, maximum 10000. Use the Mimic column-first zigzag and the shared FFmpeg-derived integer IDCT, clipping to byte range. Exact FFmpeg rounding across the sample corpus remains an oracle requirement.

Inter blocks start with a skip bit (1 for luma, 0 for chroma). Non-skipped luma has a second bit: 0 = intra, 1 = four-bit reference distance (1 to 15). Non-skipped chroma is intra. The decoder retains 15 previous coded pictures in addition to the current picture, including padded chroma. Empty packets repeat the previous displayed picture without consuming a reference slot; malformed data invalidates the history. The returned YUV image must not alias reference storage.

The encoder uses quality 8000, quantises a forward DCT and emits key frames for changed pictures, skip-only inter frames for repeated source pictures, and periodic key frames for seeking. It does not need to use every prediction mode to write a valid stream. Loss is due to quantisation and coefficient run limitations; exact constant blocks round trip. No claim of an arbitrary small worst-case pixel error.

## Observable behaviour

- Given a legal flat key packet, when decoded, then all three planes have their independently specified values in YUV order.
- Given a key packet and a skip-only packet, when decoded in order, then the second picture equals the first.
- Given a valid non-adjacent reference, when decoded, then the indicated historical luma block is used.
- Given malformed or truncated data, when decoded, then reject without publishing a partial reference; a subsequent key picture can recover.
- Given either legal geometry, when encoded and decoded, then constant samples are preserved; an unchanged source is marked inter and a changed source is marked key.
- Given another size or unsupported depth, when creating the encoder, then reject by name.
- Given real sample files or an externally decoded encoded clip, compare native YUV planes, documenting any IDCT rounding difference. Independent verification is required before claiming conformance.

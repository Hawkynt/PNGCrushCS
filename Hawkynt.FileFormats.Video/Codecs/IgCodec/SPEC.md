# IgCodec (`IGC1`–`IGC4`)

IgCodec 1.00 (x-row, 2009) is a Video for Windows codec for screen video. It grew out of ZeroCodec,
the codec of the author's ZeroRemote remote-desktop tool. There is no published bitstream
description and no open-source implementation. This specification was derived for issue
[#1542](https://github.com/Hawkynt/PNGCrushCS/issues/1542) from the vendor driver `igcodec.dll`
(58 368 bytes, in `igcodec100.zip` of 24 September 2009, the author's
[repost](https://blog.x-row.net/?p=5259)): static analysis of the driver, and black-box
encoding and decoding of synthetic inputs through its `DriverProc` under Wine. No vendor code was
copied. The FastLZ stage is converted from the upstream MIT-licensed source (see
`THIRD-PARTY-NOTICE.FastLZ.txt`); the zlib stage uses the runtime's zlib.

## Variants

The driver selects its back end and key-frame policy from the FourCC handler it is opened with.
Lower-case handlers (`igc1`…`igc4`) are treated identically.

| FourCC | Back end | Encoder key frames |
| --- | --- | --- |
| `IGC1` | FastLZ, level 2 | RGB input: one whenever the wall-clock second changes |
| `IGC2` | FastLZ, level 2 | RGB input: never |
| `IGC3` | zlib (1.2.3, level 9, zlib header) | as `IGC1` |
| `IGC4` | zlib | as `IGC2` |

The driver also links an LZF decompressor, but no handler selects it. Packed 16-bit input
(`UYVY`, `YUY2`) is coded as a complete picture every time, flagged as a key frame, in all four
variants.

The stream header always states `biBitCount` 16, whatever the application handed to the encoder.
The coded stream therefore does not say whether the source was RGB or packed YUV.

## Packet

A packet is one back-end stream (FastLZ block or zlib stream) and nothing else: no header, no
extradata. Decompressed, it is a sequence of **pair records**, one for each two consecutive pixels in
storage order, `width × height / 2` records:

- `00`: the pair is unchanged from the previous picture;
- `U Y0 V Y1` (four bytes, `U` never zero): the pair's chroma and its two luma samples.

There is no key-frame flag in the bitstream. A packet whose records are all four bytes long is
self-contained. The previous picture before the first packet is all zero (the driver allocates its
state with zero fill), which is how `IGC2` and `IGC4` start without a key frame.

FastLZ level is stated by the top three bits of the first byte, as upstream FastLZ: `0` is level 1,
`1` is level 2. The encoder always writes level 2, also below the 64 KiB at which upstream
`fastlz_compress` would choose level 1; the decoder accepts both and refuses any other level.

Rows are stored in the order of the application's DIB. RGB DIBs are bottom-up, so RGB-sourced streams
store the bottom row first; this implementation reads and writes every stream bottom-up.

### Truncated zlib streams

The vendor encoder gives deflate an output buffer as long as the uncompressed records. When the data
does not compress, the zlib stream is cut off at that length (observed: a 256-byte random picture
produced a 256-byte packet that inflates to 249 bytes). The vendor decoder inflates what is there into
a buffer that persists between pictures, so the missing tail is whatever the previous packet left in
that buffer. This decoder keeps the same persistent buffer so such vendor files decode as the vendor
decodes them. This encoder never truncates.

## Encoder

### Packed 16-bit input

`YUY2` is first byte-swapped within each 16-bit word into `UYVY` order. Every zero byte is replaced by
`01`. The result is the picture's records (every pair four bytes, `U ≥ 1`), coded as a key frame.

### RGB input (24 or 32 bits)

24-bit pixels are widened to 32 bits with a zero fourth byte. Pixels are taken in pairs `P0 P1` of
little-endian `B G R X` words.

- Key frame: every zero byte of the picture is replaced by `01`; the picture becomes the reference.
- Other pictures: if `B0` is zero it becomes `01`; if all of `P1` is zero its `B` becomes `01`. A pair
  equal (all eight bytes) to the reference pair is replaced by zero; otherwise it becomes the
  reference pair.

Each pair then becomes a record: `00` if `B0` is zero, otherwise four bytes computed in 32-bit signed
arithmetic with arithmetic right shifts:

    Y0 = clampE((19594·R0 + 38469·G0 + 7470·B0) >> 16)
    U  = clampE((((−11075·R0 − 21692·G0 + 32767·B0) >> 16) + 128) | 1)
    V  = clampE((((32767·R0 − 27459·G0 − 5308·B0) >> 16) + 128) | 1)
    Y1 = clampE((19594·R1 + 38469·G1 + 7470·B1) >> 16)

    clampE(x) = 1 if x < 0, 255 if x ≥ 255, else x

Chroma comes from the first pixel of the pair only. `U` is odd, so never zero.

## Decoder

Decompress into the persistent buffer, read the records, replace each `00` by the previous picture's
pair and keep the result as the next reference. The vendor driver then delivers the requested
application format:

- `UYVY`: the records as bytes; `YUY2`: the same, byte-swapped within each 16-bit word.
- RGB (24 or 32 bits), per pair:

      R = clampD(((Y << 16) + (V − 128)·91880) >> 16)
      G = clampD(((Y << 16) − (U − 128)·22544 − (V − 128)·46791) >> 16)
      B = clampD(((Y << 16) + (U − 128)·116128) >> 16)

      clampD(x) = 1 if x ≤ 0, 255 if x ≥ 255, else x

  with `Y = Y0` for the first and `Y1` for the second pixel, the fourth byte zero, and an unchanged
  pair repeating the previous RGB pair (initially zero).

The vendor's packed-YUV outputs apply "zero byte means previous byte" to the whole buffer instead of
reading records; that only agrees with the records for streams without `00` records, which is every
stream its own encoder makes from packed YUV. This decoder always reads records.

This implementation returns `Yuv422P8` pictures with the record samples unchanged (full-range BT.601,
chroma sited on the first pixel), and offers the RGB conversion above as the vendor computes it. A
pair no packet has written yet (possible only after a cut-short zlib packet or a stream that starts
without a key frame) keeps zero samples; the vendor shows it black.

Encoder key frames for `IGC1`/`IGC3`: one per second of stream time when the frame rate is known,
otherwise every 25 pictures. A packet is flagged as a key frame exactly when it holds no `00` record.

## Constants

FastLZ: as upstream 0.1.0 (`MAX_COPY` 32, `MAX_LEN` 264, `MAX_DISTANCE` 8191 for level 1 and
`MAX_FARDISTANCE` 65535 + 8191 − 1 for level 2, 13-bit hash).
RGB→YUV: `0x4C8A`, `0x9645`, `0x1D2E`; `−0x2B43`, `−0x54BC`, `0x7FFF`; `0x7FFF`, `−0x6B43`, `−0x14BC`.
YUV→RGB: `0x166E8`, `0x5810`, `0xB6C7`, `0x1C5A0`.

## Verified

- Vendor encoder output, decompressed, equals this encoder's records for RGB32, RGB24, UYVY and YUY2
  input in all four variants (16×8, four pictures including zeros, partial change, no change
  and black) and RGB32 at 320×240 (FastLZ level 2 above 64 KiB, zlib).
- FastLZ: the vendor packets are byte-identical to upstream FastLZ 0.1.0 `fastlz_compress_level(2, …)`
  built locally, and the converted compressor reproduces them byte for byte.
- zlib: the vendor's 320×240 packet equals CPython zlib's level 7–9 output byte for byte.
- Vendor RGB32, RGB24, UYVY and YUY2 decoder output equals this decoder plus the stated conversions,
  including a truncated zlib stream.

## Not verified

- Wall-clock key-frame timing of `IGC1`/`IGC3` (not reproducible; this encoder places key frames by
  stream time instead).
- Odd widths and odd pixel counts (the driver pairs pixels across rows; this implementation refuses
  odd widths).
- Real recordings: none are publicly available.

## Refused

Odd widths, empty pictures, pictures over 64 Mi pixels, FastLZ levels other than 1 and 2, back-end
streams that are corrupt or expand past one picture's records, and handlers other than the four.
Records that run past the decompressed data read what the previous packet left, as the driver does.

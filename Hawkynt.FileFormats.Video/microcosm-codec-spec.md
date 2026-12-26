# Digital Anarchy Microcosm (Mczm) — specification

Tracking: [#1544](https://github.com/Hawkynt/PNGCrushCS/issues/1544).
Status: decoded and encoded (`MicrocosmVideoDecoder`, `MicrocosmVideoEncoder`, codec name "Digital Anarchy Microcosm (Mczm)"). Not to be confused with the unrelated Psygnosis game format "Microcosm CA2".

## Sources and provenance

- Digital Anarchy's [Microcosm 1.3 Windows archive](https://digitalanarchy.com/downloads/micro13.zip) contains an NSIS installer with the PE/x86 QuickTime components `MicrocosmDecode.qtx` (41,302 bytes) and `MicrocosmEncode.qtx` (91,583 bytes). The ZIP SHA-256 is `a0540c8bfd24c9c84a570ccb1a0fb363a60d905bcf53755e4cec07f184765344`. The source is proprietary.
- Rung 2 of the sourcing ladder: Ghidra analysis informed this specification and the reference model. Native comparison requires a compatible 32-bit QuickTime host, and no such comparison has been verified.
- The one public sample, [`Mczm.mov`](https://samples.ffmpeg.org/V-codecs/Mczm.mov) (MD5 `c072b079bf2918fbad9c1b6ee2e21e9e`; 164 frames, 320x136, compressor name `Microcosm`, vendor `Thry`), is the only real data. It was written by an encoder older than 1.3 (see "Two layouts").

## Stream

- QuickTime `VisualSampleEntry` with format `Mczm` (case sensitive). Depth is the source pixel format's: 24 (RGB), 32 (ARGB), 40 (8-bit grey), 48 (`b48r`), 64 (`b64a`), 16 with the grey flag (`b16g`).
- After the 86-byte entry comes one extension atom, then four zero bytes: size 16, type `Mczm`, version `0x00010001`, source pixel format code (`0x18`, `0x20`, `0x28`, `b16g`, `b48r`, `b64a`). In the sample: `00000010 4D637A6D 00010001 00000020`. The vendor decoder only uses it to choose an output format. Decoding needs none of it: channel count, sample width and every coding choice are in each frame, and width and height come from the sample entry.
- Every packet is a key frame. The decoder keeps no state between frames.

## Frame

All header fields are big-endian. `frame := frame_header(24) plane[channels]`. Each plane starts at the previous plane's start plus its size rounded up to a multiple of 4. The first plane starts at offset 24.

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | version `0x00010001` (`0x00010000` also accepted) |
| 4 | 4 | total size including this header, at least 24 and at most the packet length |
| 8 | 3 | zero |
| 11 | 1 | flags; bits 4-7 zero |
| 12 | 2 | zero |
| 14 | 2 | plane count, equal to the channel count |
| 16 | 2 | channels: 1, 3 or 4 |
| 18 | 2 | bits per sample: 8 or 16 |
| 20 | 2 | colour transform: 0 or 1 (1 needs 3 or 4 channels) |
| 22 | 2 | zero |

Flags: bit 0 = 16-bit raw and run-length-raw payloads are little-endian (clear: big-endian). Bit 1 = some plane uses method `0x8000`/`0x8001`. Bit 2 = some plane is predicted. Bit 3 = the payload carries the 1.3 trailer. Bits 1 and 2 are informational.

Planes are R, G, B[, A] or Y. With the transform, the first three planes are P0, P1, P2 (below) and alpha stays plane 3. All planes are W x H samples, rows top-down, with no subsampling or padding.

## Plane

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | version `0x00010000`, `0x00010001` or `0x00010002` |
| 4 | 4 | plane size: at least 24, at most `((bytes_per_sample * W * H + 3) & ~3) + 24`, and inside the frame |
| 8 | 4 | zero |
| 12 | 2 | method: `0x0000` raw, `0x0001` range coder, `0x8000` run-length raw, `0x8001` run-length plus range coder |
| 14 | 2 | predicted: 0 or 1 |
| 16 | 6 | version `0x00010002` only: predictor table, each byte 0-3 |
| 22 | 2 | version `0x00010002` only: zero |

The header is 24 bytes for version `0x00010002` and 16 bytes otherwise. The payload starts after the header and **is always `plane size - 24` bytes long**, whatever the header length (the vendor decoder does the same). Reads past the payload's end return zero.

For a predicted plane, version `0x00010002` uses its own table, `0x00010000` the fixed table `03 02 00 02 00 03`, and `0x00010001` the adaptive predictor (decoding only, since no known encoder writes it).

## Run/literal segments (methods 0x8000, 0x8001)

A control code `c` starts each segment. With 8-bit samples, `c < 0x80` means `c + 1` literals follow, and otherwise one value follows that repeats `c - 0x7D` times (3-130). With 16-bit samples, `c < 0x8000` means `c + 1` literals, and otherwise one value repeated `c - 0x7FFD` times (3-32770). A segment longer than the samples still missing is refused. Method `0x8000` stores codes and values as plain bytes or 16-bit words, byte order by flag bit 0.

The encoder's segmentation, which must be followed for identical output, at position `i` with `left` samples remaining:

    if left >= 3 and x[i] == x[i+1] == x[i+2]:
        L = 1; while L < left and x[i+L] == x[i] and L < MAXRUN: L++          -> run(L)
    else:
        k = 1; while k < left and k < MAXLIT:
                   if k + 3 <= left and x[i+k] == x[i+k+1] == x[i+k+2]: break
                   k++                                                      -> literals(k)

with `MAXRUN` = 130 / 32770 and `MAXLIT` = 128 / 32768.

## Range coder

Each range-coded plane starts with a fresh coder and 513 freshly reset models: `A[256]` indexed by the previous sample (its high byte for 16-bit), `B[256]` indexed by the current high byte, and `RUN`. The previous sample starts at 0. An 8-bit sample is coded with `A[prev]`. A 16-bit sample is coded as `h` with `A[prev >> 8]`, then the low byte with `B[h]`. Method `0x8001` codes control codes with `RUN` (16-bit: high byte, then low byte), and the literals and the run value as above. Repeated run copies do not touch the models.

Model (256 symbols, total 4096): cumulative frequencies `cf[0..256]` (`cf[0] = 0`, `cf[256] = 4096`), 16-bit counts `newf[256]`, and `left`, `nextleft`, `rescale`, `incr`. Reset: every `newf` = 16, `rescale = 18`, `nextleft = 0`, then rescale. Rescale:

    if nextleft > 0: incr += 1; left = nextleft; nextleft = 0
    else:
        if rescale < 2000: rescale = min(2 * rescale, 2000)
        c = missing = 4096
        for i = 255 down to 1: c -= newf[i]; cf[i] = c; newf[i] = (newf[i] >> 1) | 1; missing -= newf[i]
        newf[0] = (newf[0] >> 1) | 1; missing -= newf[0]
        incr = missing / rescale; nextleft = missing % rescale; left = rescale - nextleft

After coding a symbol: `if left <= 0: rescale`, then `left -= 1`, then `newf[sym] += incr`. The decoder also keeps `search[0..128]` (`search[128] = 255`), rebuilt after every rescale: `search[k] = i - 1` for `k` from `cf[i-1] >> 5` to `(cf[i] - 1) >> 5`, for `i` = 256 down to 1.

Encoder (32-bit `low`, `range = 0x80000000`, held byte `buffer = 0`, pending count `help = 0`):

    normalize: while range <= 0x800000:
        if low < 0x7F800000:      emit buffer, help x 0xFF; help = 0; buffer = (low >> 23) & 0xFF
        elif low & 0x80000000:    emit buffer + 1, help x 0x00; help = 0; buffer = (low >> 23) & 0xFF
        else:                     help += 1
        range <<= 8; low = (low & 0x7FFFFF) << 8
    encode: lt = cf[s]; sy = cf[s+1] - lt; normalize; r = range >> 12; low += r * lt
            range = (lt + sy < 4096) ? r * sy : range - r * lt
    finish: normalize; t = (low >> 23) + 1
            t < 0x100 ? emit buffer, help x 0xFF : emit buffer + 1, help x 0x00
            emit t & 0xFF, then two zero bytes (sample layout) or three (1.3 layout)

Decoder: `buffer = data[1]`, `pos = 2`, `low = buffer >> 1`, `range = 0x80` (byte 0 is skipped). Normalize: while `range <= 0x800000`, `b = data[pos++]` (0 past the end), `low = (low << 8) | ((buffer & 1) << 7) | (b >> 1)`, `buffer = b`, `range <<= 8`. Decode: `help = range >> 12`, `t = min(low / help, 4095)`. Search `cf` for `sym` from `lo = search[t >> 5]` to `hi = search[(t >> 5) + 1] + 1`. Then `low -= help * cf[sym]` and update `range` as the encoder does.

## Prediction

Residuals and reconstruction wrap modulo 2^bits. Neighbours are compared **as signed** 8- or 16-bit values. A = left, B = above, C = above-left. Pixel (0,0) is stored as is, the rest of row 0 is predicted from A, and column 0 of the other rows from B.

Table predictor: `ctx = (C < B ? 4 : 0) + (C < A ? 2 : 0) + (B < A ? 1 : 0)` (2 and 5 cannot occur). The prediction is `{0: A + B - C, 1: C, 2: B, 3: A}[T[ctx]]`. The header bytes 0-5 hold `T[7], T[6], T[3], T[1], T[4], T[0]`.

Adaptive predictor (version `0x00010001`): `ctx = C < B ? (B < A ? 1 : 2) : (C < A ? 0 : 2)`. Each of the three contexts keeps four unsigned 32-bit error sums, which start at 0 per plane. The candidates are `g = B - C + A` (untruncated), C, B and A. The prediction is the candidate with the smallest sum (first on ties), taken modulo 2^bits. With the reconstructed X taken as signed, `E[ctx][j] += |X - cand_j|` for all j, saturating at `0xFFFFFFFF`. Row 0 and column 0 do not update the sums.

## Colour transform

With `s()` the signed value of the width and `>>` arithmetic, all results modulo 2^bits:

    encode: P1 = R - B;  P2 = B - G + (s(P1) >> 1);  P0 = G + (s(P2) >> 1)
    decode: G = P0 - (s(P2) >> 1);  B = P2 - (s(P1) >> 1) + G;  R = P1 + B

## Encoder decisions

The vendor defaults, also used here, are colour transform "automatic" and prediction "automatic". Per sequence there are running totals per transform variant and per prediction variant, plus a frame count. While fewer than five frames have been coded, both alternatives are tried and the totals collected. After that, an alternative is skipped when the other has a nonzero total below its own.

- Per frame: the transformed variant first, then the untransformed one (only the latter with one channel). The total is 24 plus the plane sizes, and a variant replaces the best only if strictly smaller.
- Per plane: predicted first (table chosen as below), then unpredicted. In automatic prediction mode the plane is range-coded with segments (`0x8001`) and kept if smaller than the raw size; otherwise it is stored raw. With prediction forced on or off, the run-length-raw size decides: below raw, try `0x8001`, else fall back to `0x8000`; at or above raw, try plain range coding (`0x0001`), else raw. A candidate replaces the best only if strictly smaller. The payload is zero-padded to a multiple of 4, and the table bytes are written only for predicted planes.
- Table choice: `cost[d] = trunc(16 * ln(d + 1) / ln 2 + 0.5) & 0xFF` for d = 0-65535 (the vendor truncates with the FPU in chop mode; no entry is near a rounding boundary). Over every pixel off row 0 and column 0, all values signed, add `cost[|X - s(A + B - C)| & mask]`, `cost[|X - C| & mask]`, `cost[|X - B| & mask]`, `cost[|X - A| & mask]` to the four sums of the pixel's context. Each context takes the cheapest (first on ties).
- The unlicensed vendor encoder overwrites a cross (columns `W/2-2 .. W/2+1`, rows `H/2-2 .. H/2+1`, when W and H exceed 4) before coding. It uses `0x7F`/`0x7FFF` in plane 0 and in all planes of the untransformed variant, and 0 in planes 1-3 of the transformed variant. The sample shows this cross. This encoder never draws it.

## Two layouts

The 1.3 components write frame flags `9 | bits 1, 2`, three zero bytes after the range coder's final byte, and 16-bit raw payloads little-endian. The sample's encoder wrote flags with bits 0 and 3 clear and two zero bytes. This encoder writes the sample's layout, the only one real data confirms. Its 16-bit raw and run-length-raw payloads are big-endian, as flag bit 0 clear demands: the sample has no 16-bit planes, so what the older encoder did there is unknown. The decoder reads both layouts.

## Pixel formats

Decoded: four 8-bit channels give `Rgba32`, three `Rgb24`, one `Gray8`. At 16 bits they give `Rgba64`, `Rgb48` and `Gray16` (big-endian). Encoded: every layout the vendor encoder writes, chosen with `MicrocosmLayout`: four or three 8-bit planes from anything that converts losslessly to `Rgba32` / `Rgb24`, one 8-bit plane from `Gray8`, four or three 16-bit planes from `Rgba64` / `Rgb48`, and one 16-bit plane from `Gray16`. Without a choice, a request that is a Microcosm sample description keeps the source pixel format of its extension atom (re-encoding keeps the layout); otherwise 64 and 48 bits per pixel give four or three 16-bit planes, 40 (QuickTime's 8-bit grey depth) one 8-bit plane, and anything else four 8-bit planes. The sample description is the sample's own entry with the size, depth and source format code of the stream: source format codes `0x20`, `0x18`, `0x28`, `b64a`, `b48r`, `b16g` with depths 32, 24, 40, 64, 48 and 40. The depth stated for `b16g` is a choice: QuickTime defines no grey depth above 8 bits, the decoder ignores the depth when the extension atom is present, and no file with this layout was available.

## What is refused

- A geometry that is not positive, or whose four planes would exceed 2^26 samples (refused before allocating). For the encoder, also a width or height above 65535.
- Every check of the vendor decoder: bad frame or plane versions, nonzero reserved fields, a frame size outside 24..packet length, a plane count unequal to the channel count, channels other than 1/3/4, bits other than 8/16, the transform with one channel, plane sizes out of range, unknown methods, prediction flags above 1, and predictor table bytes above 3.
- Also: a segment past the end of its plane, and a raw or run-length-raw payload too short for the plane. The vendor stops silently there.

## Verification

- Real sample, decoding: all 164 frames decode, the planes consume each packet exactly, and the range decoder never reads more than 2 bytes past a payload. The pictures form a film clip with two scene cuts and carry the demo cross. The SHA-256 of every packet and every decoded picture are pinned in `MicrocosmRealSampleTests`, which runs when `MCZM_SAMPLES` names a directory holding the file.
- Real sample, encoding: one encoder fed the decoded pictures in order writes packets 0-152 byte for byte (pinned in the same test). In frames 153-163 the older encoder chose a different predictor table for plane 0 (forcing its table makes them identical too). Its table heuristic differs in a detail that only matters for near-tie contexts and could not be recovered. Those frames are checked as lossless round trips.
- Synthetic vectors from the reference model (`MicrocosmVideoCodecTests`): 68 sequences over 1, 3 and 4 channels, 8 and 16 bits, all four methods, with and without prediction and transform, and forced and automatic modes over eight frames. They are pinned in both layouts (the 1.3 hashes are those of the model's captured files) and must match byte for byte and decode back to the input. Six hand-built frames cover plane versions `0x00010000` and `0x00010001`.
- Why no vendor oracle runs: the components are QuickTime Image Codec components. `MicrocosmDecode.qtx` exports only `DllMain` and `Mczm_ImageCodecComponentDispatch` and imports nothing from QuickTime, so it could in principle be driven without QuickTime, but only by a host that builds QuickTime component calls (`ComponentParameters` blocks for the image codec selectors). The black-box host used for this package's VfW codecs cannot do that, and no other host is approved.
- **Unverified**, since no vendor oracle could run: everything the sample does not exercise. That is 16-bit planes, one- and three-channel frames, methods `0x0000`, `0x0001` and `0x8000`, unpredicted planes, the untransformed variant, plane versions `0x00010000`/`0x00010001` (the adaptive predictor has no encoder at all), the 1.3 layout including little-endian 16-bit raw, the older encoder's 16-bit byte order, and the cost table's truncation (the sample cannot tell it from rounding). These rest on the static analysis alone.

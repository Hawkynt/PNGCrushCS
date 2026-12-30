# Apple QuickTake 100/150 (.qtk)

The managed registration reads QuickTake 100 and 150. The authoring profiles below cover both sensor codecs and the observed wrapper variants. [#605](https://github.com/Hawkynt/PNGCrushCS/issues/605).

## Container and sensor

* Identify by ASCII `qktk` (100) or `qktn` (150), with the latter's version bytes 4 and 5 zero. QuickTake 200 is not the 150 and is refused.
* Read the big-endian height and width at offsets 544 and 546. The two camera modes are 640×480 and 320×240. Portrait headers transpose these fields; the sensor remains in landscape order. The data begins at 738 if the big-endian word at 552 is 30, otherwise at 736. These rules follow dcraw/LibRaw and are confirmed against the headers of TEST100.QTK and TEST150.QTK.
* Decode an MSB-first bitstream. QT100 first predicts green photosites with weighted neighbours and 4-bit residual indices, then the red/blue sites with adaptive 2-bit residual indices. Reconstruct the chroma sites using adjacent greens, then apply the fixed 256-entry linearisation curve (10-bit result).
* QT150 uses the Kodak RADC codec: each four-row group starts with three six-bit nonzero multipliers. Each of three planes restores scaled predictor history, then decodes context-selected prefix codes, absolute samples or predictor runs, scanning pairs right to left. The green plane has two passes; other planes one. Interleave the samples in GRBG order, reconstruct chroma with adjacent greens and apply the piecewise linear Kodak curve (14-bit result). The shared codec operates on an MSB-first payload independently of the QTK header, so Kodak readers can reuse it.
* Return unscaled sensor samples in CameraRawSensor, with GRBG CFA (1,0,2,1), zero black and white 1023/16383. Render the picture through the existing SensorRenderer. Header-only ImageInfo describes the rendered RGB24 image.
* Refuse invalid dimensions, corrupt header, zero RADC multipliers, truncated symbols or compressed data. Bound allocations by the known geometry.
* Serial transfers can supply the 80 × 60 thumbnail separately. The original PICT-wrapped files also carry it at a declared offset. Read the record only after validating the wrapper bounds and type.

## Behaviour and tests

* Given either valid signature and a supported header, when detecting or reading image info, then the registered reader reports the mode without decoding the payload.
* Given a constructed QT100 stream or QT150 stream, when decoded, then the sensor values match known predictor/linearisation results and the rendered image has the expected geometry.
* Given an externally supplied real corpus, when compared with LibRaw's unprocessed_raw -T, then every sensor sample and the dimensions agree.
* Given unrelated BMP, PNG, JPEG, unsupported version, invalid dimensions or truncated/corrupt payload, when passed to the reader, then it refuses.
* Given a QTK file, when converting through the registry/viewer, then the picture can be written to ordinary image formats, but QTK is not a write target.

## Provenance

Rung 1: Dave Coffin, dcraw 9.28, non-Foveon code explicitly free for all uses: https://github.com/ImageMagick/dcraw/blob/main/dcraw.c (quicktake_100_load_raw, kodak_radc_load_raw, identify). Cross-check behavior and corruption guards with https://github.com/LibRaw/LibRaw/blob/master/src/decoders/kodak_decoders.cpp and https://github.com/LibRaw/LibRaw/blob/master/src/metadata/identify.cpp (LGPL-2.1 or CDDL-1.0).
Header signature: https://github.com/file/file/blob/master/magic/Magdir/images.
Camera thumbnail transfer (not file layout): https://github.com/gphoto/libgphoto2/blob/master/camlibs/quicktake1x0/qtk-thumbnail-decoder.c.
Corpus (external, not redistributed): https://github.com/colinleroy/a2tools/tree/master/src/quicktake/tests — set CAMERA_RAW_CORPUS to the downloaded folder. Oracle: unprocessed_raw -T.

## Authoring inputs

Use a landscape GRBG mosaic and explicit model, capture mode and orientation. These two codecs quantize their input. A decoded linear sensor sample can be mapped to the nearest value in the model's linearisation curve before prediction. A writer may choose a different quantization path. Compare the output against its own reconstructed mosaic, using the reference decoder for acceptance. For byte-exact remux retain the original compressed payload, prefix and any wrapper or preview bytes.

For QT100 use 320 × 240 with quality word 4 or 640 × 480 with quality word 8, as observed. The native QT150 examples use 640 × 480 for both quality words. LibRaw also decodes the synthesized QT150 320 × 240 profile. Sensor rows stay landscape. To signal portrait, swap the header dimensions at 544 and 546. LibRaw chooses flip 6 when the low two bits of the BE u16 at `payloadOffset - 6` are both one, and flip 5 for the other combinations. A writer should preserve the original word on a native repack. The field also carries the camera's quality word in the upright PICT wrappers.

### Bare file and PICT wrapper

A bare profile needs the four-byte model marker, the BE dimension words, the payload offset selector and the sensor payload. Preserve any transferred camera header. Appending four zero bytes gave LibRaw's bit reader lookahead at the exact end of bare fixtures. These bytes are outside the QT100 fixed-length picture. Do not require them when the wrapper or reader already provides lookahead.

The original desktop files have a PICT starting at `0x200`. Use a matching model, geometry and orientation header as a template for a structured rewrite. The table gives tested offsets when the only moved fields are the sensor and thumbnail sections. Let S be the payload start, N its byte length and T the thumbnail record start. In all 15 wrapped specimens `T = S + N + 132`. Use big-endian integers.

| Location | Value for native wrapper serialization |
| --- | --- |
| `0x00` | `qktk` or `qktn` |
| `0x04` | BE u32 quality word 4 or 8 |
| `0x08` | BE u32 T |
| `0x0F` | BE u24 N, in the camera header |
| `0x12`, `0x14` | Camera sensor width and height in landscape order |
| `0x17..0x1C` | Camera month, day, two-digit year, hour, minute and second, one byte each |
| `0x1D` | Original flash mode byte |
| `0x200` | Low 16 bits of `T - 0x200` |
| `0x220`, `0x222` | Display height and width |
| `0x228` | Offset selector. Use 30 for S=738 and the observed zero for S=736 |
| `S - 170` | BE u32 compressed QuickTime opcode body size, `N + 166` |
| `S - 98` | ImageDescription start. BE u32 value 86, followed by the codec fourcc |
| `S - 54` | ImageDescription dataSize, `N + 12` |
| `S - 12` | Inner codec marker, followed by u16 codec revision 1 for QT100 or 2 for QT150, u16 quality word, u32 N |
| `S` | Compressed sensor bytes |
| `S + N` | 132-byte PICT fallback instruction sequence from the matching template, ending in `00 ff` |
| `T` | Model marker, BE u16 codec revision, BE u16 `0x0100`, BE u32 2400 |
| `T + 12` | 2400 packed thumbnail bytes |

The camera prefix and PICT carry distinct geometry fields. Keep the PICT template's resolution, crop, drawing instructions, version and opaque padding. When the payload length changes, update every occurrence in the table before relocation. QT100 stores exactly `width*height*3/8` coded bytes. The six native QT150 payload lengths are multiples of 32. Round the tested generated RADC wrapper payload up to that boundary with zero bytes. Keep original pad bytes on a native repack. Store the two-digit year and flash byte without guessing an epoch or an unknown value. The serial field mapping comes from the independent camera client. [QuickTake serial client](https://github.com/colinleroy/a2tools/blob/29e3d8102618f784fdd9c07e2cc3988198a5e8a9/src/quicktake/cameras/qt1x0/qt1x0-serial.c).

### Embedded thumbnails

Write high nibble before low nibble. A QT100 preview stores the 80 × 60 four-bit values in raster order. QT150 uses 80 bytes per two rows. For each adjacent pair of columns write the two upper values and the lower-left value in order, then append the 40 lower-right values for those column pairs. The grayscale oracle expands a nibble to eight bits by shifting left four. This describes the observed preview payload and grayscale interpretation. Native color development of that preview needs additional verification. [libgphoto2 thumbnail decoder](https://github.com/gphoto/libgphoto2/blob/master/camlibs/quicktake1x0/qtk-thumbnail-decoder.c).

## QT100 picture encoding

Pack fields MSB first. Reuse the fixed green and color residual arrays and 256-value curve from `QuickTakePredictiveDecoder.cs`. Use a byte work grid with a two-cell border initialized to 128. Coordinates below are in that padded grid and `P` is the latest reconstructed byte at a position.

- Write the green pass row by row from padded y=2, x starting at `2 + (y&1)`, increasing x by 2. At each position choose a four-bit residual index for the prediction `(P(x-1,y-1) + 2*P(x+1,y-1) + P(x-2,y))/4`, rounding down. Add the selected residual and clip to 0–255. For the first green of each row also set `P(x-2,y)` and `P(1-(y&1),y+1)` to the reconstruction. On y=2 also set `P(x+1,y-1)` and `P(x-1,y-1)`. Duplicate the final green to the following green border position.
- Write the two color passes in y-parity order, scanning rows then x, starting at `3 - (y&1)`. Let A, B and C be the reconstructed color bytes at `(x-2,y)`, `(x,y-2)` and `(x-2,y-2)`. The predictor is `(A+B)/2` rounded down. The residual class is the number of thresholds met by `2*(max(A,B,C)-min(A,B,C))` from `4,8,16,32,48`, forcing class 2 for x<4 or y<4. Choose a two-bit index from that class's four entries. Add and clip. For y<4 also update `P(x+2,y-2)`. For x<4 also update `P(x-2,y+2)`.
- For reconstruction, correct each color result C using the adjacent green bytes L and R as `clip(((L+4*C+R)>>1)-256, 0, 255)`, then apply the curve. An encoder can choose its color index by minimizing error after this correction using the already reconstructed greens. There is no frame-level entropy terminator.

## Kodak RADC picture encoding

The QT150 and Pixtura profiles use five-bit absolute samples. The shared Kodak DC40/DC50 decoder also defines six-bit absolute samples selected by the Kodak TIFF tag `0x9102` value 243. The six-bit camera carrier requires separate writer verification. Pack all fields MSB first. Reuse the 18 prefix tables and linearisation breakpoints in `KodakRadcDecoder.cs`. The tables are ordered by prefix intervals, not sorted by length. To derive a code, start each table with interval cursor zero and assign each length L the top L bits of that cursor. Advance by `256 >> L`. Start the next table once the cursor is 256.

Each four-row group starts with three six-bit multipliers in green, red and blue plane order, all from 1 through 63. Keep three rows of signed 16-bit state per plane, initialized to 2048. The previous multipliers start at 16. For each group and plane rescale the state once before encoding. With previous A and current B compute `f = ((floor(0x1000000/A)+0x7FF)>>12)*B`. Use shift 10 and multiply f by four if its initial value is greater than 65564, otherwise use shift 12. For each old sample S replace it with the signed 16-bit representation of `min(0x7FFFFFFF, S*f+(1<<(shift-1))-1)>>shift`.

Green makes two passes and the other planes make one. At pass start initialize the two right-edge cells to multiplier × 128. Set the current tree to 1. Visit two columns at a time from the right, and within each block visit the upper row first and columns right to left.

| Token read from current tree | Block authoring |
| --- | --- |
| 1 through 7 | Change the current tree to the token. Write four signed residual symbols from table `10 + token`. Reconstruct predictor plus 16 times the symbol. |
| 8 | Change the current tree to 8. Write four absolute indices q, five bits in the verified profiles. Reconstruct `(8*q+4)*multiplier`. For six-bit coding this lattice is `(4*q+2)*multiplier`. |
| 0 | Change the current tree to 0. Write the run length minus one from table 9, except when only the last block remains and length one is implicit. Predict each block. After the second, fourth, sixth and eighth block read a drift symbol from table 10 and add 16 times that symbol to all four reconstructed samples in the block. The special length nine emits eight blocks and another run length in the same run. |

For a green cell at (x,y) in the working plane, use `(P(x+1,y-1)+2*P(x,y-1)+P(x+1,y))/4`. For other planes use `(P(x,y-1)+P(x+1,y))/2`. Truncate signed division toward zero and store updates as signed 16-bit values. At the end of each pass copy its last row to the top predictor row with a one-cell offset for green. For the output calculate `max(0, trunc(16*P/multiplier))` and interleave GRBG. Green pass p maps plane rows y=0,1 to mosaic rows `groupRow + 2*p + y` at columns `2*x + y`. Red and blue are plane c=1 and 2, respectively, and map to rows `groupRow + 2*y + c - 1` and columns `2*x + 2 - c`.

Correct each chroma sample C as `max(0, 2*(C-2048)+(L+R)/2)` using adjacent greens L and R, duplicating the available green at the outer edge. Apply the fixed curve after the correction. A fresh encoder can invert this target transform to approximate the coded-domain values, then choose the multiplier, tree transition and coefficients by reconstruction error and code length. Tree 8 is available from the initial tree 1 and can repeat indefinitely, so any block can be represented in the absolute lattice using an all-absolute pass. Residual and zero-run choices improve rate and can improve precision. Maintain the actual reconstructed predictor state across choices.

## Independent checks

LibRaw 0.22.3 matched every sensor sample in the following generated bare files. The expected mosaics were calculated directly from the selected symbols and reconstructed state. Their hashes are of little-endian u16 samples in landscape order.

| Profile | File bytes | Mosaic SHA-256 |
| --- | ---: | --- |
| QT100 320 × 240 | 29540 | `cc0046153cb3501843002eaa8d02f0c7824cbb468d2858d3b8c34059c6b60ce7` |
| QT100 640 × 480, upright or portrait flip 5/6 | 115940 | `eaad788ba79d69e6e712a09df7686c3e353b329213a11bc840649ed0826280fd` |
| QT150 320 × 240, mixed predictive | 46925 | `837c1744559c7cb588bcae4b4fdfb76fe01b8894fe8ec483a6305286b308040d` |
| QT150 640 × 480, absolute | 222112 | `35275fe42d45e958b196824394983047da7ffdedccb4c4bfb560d78fcaf5b8b6` |

For the QT100 fixtures use index `(floor(x/2)+3*y)%16` for green and `(floor(x/2)+y)%4` for color in the padded grid. All six residual classes occur. For the absolute QT150 fixture use multiplier `1+(groupIndex+7+11*c)%63`, where c is the plane number. At a sample destined for mosaic (x,y), use index `12+(floor(x/8)+floor(y/8)+3*c)%10`. For the mixed QT150 and Pixtura fixtures use multiplier 16 throughout. Start each pass with tree tokens 1 through 8 in order, then zero. For tree t from 1 to 7, sort its residual values numerically and use index `(planeX+planeY+t-1) % count`, with plane rows 1 and 2 and zero-based columns. After tree zero, use run length nine followed by three and drift symbols 0, 2, −2 and 0 in the first run, then 0 in the next. Finish with tree 8 blocks using the same index formula as the absolute fixture. The tests exercise all mode tokens and the extended predictor run.

For a wrapper fixture use `IMAGE01.QTK` as QT100 template and `TEST150.QTK` as QT150 template from the pinned corpus. Replace the full sensor payload with the corresponding generated 320 × 240 QT100 or 640 × 480 QT150, remove the four lookahead-only bytes for QT100 and round the QT150 block to 32 bytes. Replace the preview with nibble `(3*x+5*y)%16` at each coordinate. Both generated QTK files decoded to the same mosaics as the bare fixtures. The libgphoto2 reference decoded both new previews to identical RGB bytes with SHA-256 `0cdc46e7102eaae18917756cdf7cc1234f2f6502cb5163db401ed02b41762b92`. The wrapped file SHA-256 values are `16eacdbcee95a91ccae70493f495ddbcc6fb947da5dca0db82ab7b4f4c7a249f` and `0e05b763963a398b8b019750729ef0a3a4213b1beccf9ff38c7f0286feccb07b`. [Pinned QuickTake corpus](https://github.com/colinleroy/a2tools/tree/29e3d8102618f784fdd9c07e2cc3988198a5e8a9/src/quicktake/tests).

The native Win16 `QTAKE-I.DLL` identifies its image processing library as version 2.0. Its SHA-256 is `e3113fc8c74cbe6015bdaff67f0b4d3d0afd2b2883ee19a46b984817b8ff8d22`. Headless Ghidra inspected the `IPCONVERTIMAGETORGB` and `IPCONVERTTHUMBNAILTORGB` decoding entry points. REA's target loader rejected this NE executable. Runtime acceptance by the Windows application still needs verification, along with interpretation of the remaining exposure fields. [Archived Apple QuickTake Windows software](https://archive.org/details/Apple-Quicktake-PC-Software).

## QuickTake 200 card files

The 14 QuickTake 200 card images in the pinned corpus are ordinary 640 × 480 JPEG with 4:2:2 chroma sampling, Exif Make beginning with `Apple`, and Model `QT-200`. Keep their original APP data, Exif directory and offset-relative metadata when repacking. Fresh writing can use the existing JPEG and Exif encoders for this standard carrier. The camera's exact quantization choices, embedded Exif preview and private settings remain outside the verified QTK authoring profiles.

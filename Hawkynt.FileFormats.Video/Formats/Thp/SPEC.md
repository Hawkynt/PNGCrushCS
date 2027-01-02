# Nintendo THP and MTH

Films of GameCube and Wii games (`.thp`), of some Switch games in the other byte order, and the silent ones of
*Super Smash Bros. Melee* (`.mth`). Every picture is a JPEG of its own.

## Sources

* FFmpeg `libavformat/thp.c` and `libavcodec/mjpegdec.c` (LGPL-2.1-or-later): container and pictures, converted (rung 1).
* vgmstream `ngc_dsp_decoder.c`, `blocked_thp.c`, `thp.c` (ISC): sound, tracks and little-endian films, converted (rung 1).
* thakis, [thp.txt](http://www.amnoid.de/gc/thp.txt): names of the fields.
* MTH: read from two real films; no description of its header was found.

## THP file

```mermaid
flowchart LR
  H[header, 48 bytes] --> C[component table, 20 bytes] --> V[video data] --> A[audio data, if any] --> F1[frame 1] --> F2[frame 2] --> L[… last frame]
  F1 --- P[next size, previous size, picture size, audio size] --- J[picture] --- B[audio block of each track] --- Z[zeros up to a multiple of 32]
```

Numbers have four bytes, the high one first; on the Switch the low one first, which the version tells.

| Offset | Header |
| ---: | --- |
| 0 | `THP`, 0 |
| 4 | version: `0x00010000` or `0x00011000` |
| 8 | bytes of the largest frame |
| 12 | most samples of an audio block, 0 without sound |
| 16 | pictures a second, as a float (29.97 is `0x41EFC28F`) |
| 20 | number of frames |
| 24 | bytes of the first frame |
| 28 | bytes of all frames |
| 32 | offset of the component table (48) |
| 36 | offset of a table of frame offsets; 0 in every film at hand, not read |
| 40 | offset of the first frame |
| 44 | offset of the last frame |

* Component table: number of components (1 or 2), then 16 bytes naming them: 0 pictures, 1 sound, `0xFF` none. Pictures come first.
* Video data: width, height; version 1.1 also the interlacing (0 in every film at hand), which is kept and not used.
* Audio data: channels (1 or 2), samples a second, samples in all; version 1.1 also the number of tracks.
* The sizes form a ring: the last frame names the first as its next, the first names the last as its previous one.
* The audio size in a frame is the size of one track's block. It is missing in films without sound.

## Picture

* Baseline JPEG, 4:2:0, full-range BT.601, with its own tables: SOI, DQT, DHT and SOF in either order, SOS. No JFIF header.
* A byte `0xFF` of the scan stands alone; no zero follows.
* At a restart the scan goes on at the next whole byte, without a marker. No film at hand has restarts; FFmpeg reads them so.
* Behind EOI come zeros up to a multiple of four bytes, which count to the picture size.
* The size of the picture is the JPEG's. Inverse transform: FFmpeg's `simple_idct`.

## Audio block

| Offset | Size | |
| ---: | ---: | --- |
| 0 | 4 | bytes of one channel; 0 in a mono film, whose samples fill the block |
| 4 | 4 | samples of one channel |
| 8 | 64 | eight pairs of factors for each of two channels, 16 bits with 11 behind the point |
| 72 | 8 | the last sample and the one before, for each of two channels |
| 80 | | samples of the first channel, then those of the second |

* The header has room for two channels in mono films too.
* Eight bytes hold fourteen samples: a byte with the pair of factors (bits 4 to 6) and the scale (bits 0 to 3), then four bits a sample, signed, high half first.
* `sample = (value × 2^scale × 2048 + 1024 + factor1 × last + factor2 × before) >> 11`, cut to 16 bits.

FFmpeg's `adpcm_thp` leaves out the 1024, goes on with its own last samples instead of those in the header, and takes the
samples of a mono film from offset 44. The films decide it: a header states the encoder's own last two samples, which
have to be what the block before decodes to.

| Film | Blocks and channels | with 1024 | without |
| --- | ---: | ---: | ---: |
| `AfterCredits` | 764 | 749 | 39 |
| `losegame` (mono) | 240 | 236 | 15 |
| `dolby30` | 258 | 252 | 18 |
| `razor30` | 820 | 804 | 247 |
| `xplosiv25` | 398 | 384 | 1 |
| `pikmin2-opening1-partial` | 140 | 138 | 1 |

## MTH file

A header of 64 bytes, all numbers with the high byte first, then the frames. No sound.

| Offset | Header |
| ---: | --- |
| 0 | `MTHP` |
| 4 | `0x00080000` |
| 8 | 2; meaning unknown |
| 12 | bytes of the largest frame |
| 16 | width, height |
| 24 | pictures a second, a whole number |
| 28 | number of frames |
| 32 | offset of the first frame (64) |
| 36 | 0 |
| 40 | bytes of the first frame |
| 44 | 0 up to the first frame |

A frame is the size of the next one (the last names the first), a THP picture, and zeros up to a multiple of 32 bytes.

## Writing

* The encoder is this package's own: JPEG quality 90, Huffman tables made for each picture.
* A film read from a THP file keeps its version, byte order and interlacing. Others are written as version 1.1.
* A track with fewer blocks than pictures is filled up with blocks of no samples; one with more is refused.
* THP ADPCM is copied, not encoded.

## Verification (2027-01-02)

| Films | Oracle | Result |
| --- | --- | --- |
| 8 `.thp` (1,807 pictures), 2 `.mth` (706, put into THP files) | FFmpeg n9.1 | every sample equal |
| the 8 `.thp`, 3,243 packets | ffprobe n9.1 | every size, time and duration equal |
| sound of the 6 `.thp` that have it | vgmstream | every sample equal |
| 5 of these, written in the other byte order | vgmstream | every sample equal |
| all 10 but one that is cut | | written again byte for byte |
| 941 pictures of all 10 films encoded anew | FFmpeg n9.1 | every sample as decoded here, 51 to 64 dB |

No film of the Switch, none with several tracks and none with a table of frame offsets was at hand.
FFmpeg reads no MTH file and no little-endian THP film.

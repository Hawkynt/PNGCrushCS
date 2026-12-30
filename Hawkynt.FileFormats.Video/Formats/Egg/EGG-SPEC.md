# Independence Day EGG / YQS (issue #1287)

## Wire format and scope

EGG (Saturn) uses big-endian integers and a 2048-byte file header:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII EGG followed by zero |
| 4 | 4 | Variant marker 0x350 |
| 8 | 4 | Frame count |
| 12 | 2036 | Opaque sector extension and padding |

Each EGG frame occupies exactly 20 KiB (10 sectors), including its six 32-bit plane-data offsets. The container has no audio. The demuxer preserves the entire coded frame (including offsets and padding) without interpreting the internal coding. It exposes stream zero with codec id `egg`, and an ordinal packet walk; dimensions, time base and key-frame flags are not inferred from undocumented fields. An incomplete frame or bytes beyond the declared frames are invalid, reported on iteration rather than discarding earlier complete packets.

YQS (PC) uses little-endian integers and a 2048-byte file header. The tested reader uses a u16 frame count at offset 0 and a u16 audio rate at offset 2. A published layout lists a u32 rate. Set the upper word to zero in fresh files and preserve it in native copies. There is no magic. Explicit input selection or validated frame structure is needed to distinguish YQS from unrelated files.

Both variants use 320 × 200 five-bit luma and two 160 × 100 five-bit chroma planes in the tested reader, with 15 pictures per second. The repository currently exposes opaque EGG packets. The verified fresh picture format below also defines a YQS stream and its audio. Original platform timing and renderer behavior require native checks.

### Packet-copy test fixture

A test-only EGG assembler accepts complete 20480-byte packets for video stream zero in their original order, writes the 2048-byte header with zero padding and the actual packet count, and copies each packet byte-for-byte. It refuses other stream indices and non-sector-sized packets. This does not encode pictures or claim that arbitrary synthetic payloads are playable. It is not registered as a production muxer.

## Observable behaviour

- Given a correct EGG marker and two complete fixed-size frames, when reading streams and enumerating packets, then one opaque video stream and two unchanged slices are returned in order.
- Given a different marker or variant, when probing, then it is not claimed.
- Given a declared second frame cut short, when enumerating, then the first complete frame is available and the next step throws InvalidDataException.
- Given a huge declared count, then the reader does not allocate from it.
- Given a complete declared frame sequence followed by extra bytes, then iteration reports invalid trailing data.

- Given complete EGG packets, when reassembled in a fixture and read again, then the stream count, frame count and every coded byte match the original.
- Given a packet for an audio or other stream, or of incorrect size, then the fixture assembler rejects it rather than silently dropping data.
- With real EGG samples and the NihAV executable available, compare the number of pictures in the oracle's AVI to the demuxed frame count, and compare the oracle's decoded packet bytes and dimensions for the original and the reassembled file. This tests packet-copy integrity, not a local picture decoder.

## Evidence and outstanding validation

- [MultimediaWiki EGG](https://wiki.multimedia.cx/index.php/EGG) — wire layout.
- [Kostya Shishkov, 24 April 2025](https://codecs.multimedia.cx/2025/04/one-game-two-rare-letter-formats/) — endian distinction and coding.
- [NihAV game tool](https://nihav.org/game_tool.html) 0.6.0 (GPL-3.0; oracle only, not a code source); both formats listed since 0.4.0.
- [Saturn sample directory](https://samples.ffmpeg.org/game-formats/egg/) — three video-only files independently decoded and structurally repacked.

The fresh fixtures and three original Saturn files below exercise the NihAV reader. Playback on the original Saturn and PC applications requires separate verification.

Opt-in corpus validation: set `EGG_SAMPLES` to the directory containing `*.egg` files and `NA_GAME_TOOL` to the path to the NihAV executable. The external test invokes `-f egg` on the original and packet-copy fixture, with bounded execution time and temporary output cleanup. It is inconclusive when the inputs or tool are unavailable.

## Frame authoring

Use a 2048-byte sector boundary for every frame. In EGG, begin with the six BE u32 offsets, followed by 32 luma codebook entries of four bytes each. Payloads start at or beyond `0x98`. Write 20,480 bytes per frame including the header and final padding. In YQS, write a LE u32 total frame size including itself, the six LE u32 offsets, then LE u32 audio offset and byte count. Follow the 36-byte prefix by the same 128-byte luma codebook. Payloads start at or beyond `0xA4`. Pad to a multiple of 2048. NihAV admits YQS frame sizes from 2048 through 131,072 bytes.

Offsets are relative to the frame start and are ordered Y samples, Y flags, U samples, U flags, V samples, V flags, followed by YQS audio when present. The simplest verified fresh layout places sections in that order. The three original EGG files instead place the flag section first within each Y, U and V pair, with all six starts aligned to four bytes. Use that layout for matching their physical organization without changing offset-table order. Fresh EGG with that ordering, four-byte section alignment and the original sector extension also decoded successfully. Bounds-check all offsets and slices. In native remuxes retain original padding, codebooks, offsets, audio state and opaque header bytes. No descriptive text or separate metadata index has been identified.

Pack every three five-bit sample values into bits 0–4, 5–9 and 10–14 of a 16-bit word in the dialect's byte order. Leave bit 15 zero. Codebook samples are stored as bytes in row-major order. EGG stores control bits least-significant first in big-endian u32 words. YQS stores these bits least-significant first within bytes. Pad a partial flag word or byte with zero bits.

### Plane commands

Traverse top-level blocks in raster order and child quadrants top left, top right, bottom left, bottom right. The reference starts with Y=0, U=15 and V=15. Skips retain existing component values. An independent frame must populate all needed component blocks or establish their starting values separately.

| Block | Control sequence |
| --- | --- |
| Luma 8 × 8 or chroma 4 × 4 | `0` preserves it. `10` fills it with one plane sample. `11` splits it into four quadrants, each preceded by a presence bit. |
| Present luma 4 × 4 | `0` fills it with one sample. `1` splits it into 2 × 2 units. |
| EGG luma 2 × 2 | `00` holds, `01` fills with one sample, `10` reads four samples in raster order, and `11vh` reads one codebook index and flips vertically if v is one and horizontally if h is one. |
| YQS luma 2 × 2 | A zero presence bit holds. After a one, read a two-bit integer with the low bit first. Mode 0 fills, mode 1 selects one codebook entry, mode 2 reads four samples in raster order and mode 3 selects an entry and flips it vertically. Horizontal flips can be represented as another entry. |
| Present chroma 2 × 2 | `0` fills with one sample. `1` reads four raster-order samples. |

Author in the five-bit component domain. Every chroma sample covers a 2 × 2 luma region. Fill and skip modes can fit smooth or unchanged areas. Choose codebook entries for common 2 × 2 patterns and reserve literal modes for details. EGG's fixed 20 KiB packet budget can force approximation for complex images. Account for flag padding, codebook overhead and all three planes when selecting a partition.

### PC audio

Use a continuous mono IMA ADPCM predictor beginning at sample zero and step index zero. There are no per-chunk predictor headers. Feed high nibble then low nibble to the IMA state. The decoder uses signed difference magnitude `((2*m + 1)*step)>>3` for nibble magnitude m. A fresh encoder should use the same arithmetic and update the reconstructed state after each chosen nibble. A zero audio byte count carries no samples, and a zero file audio rate selects picture-only playback.

At 22050 Hz and 15 fps, 735 coded bytes per picture represent 1470 samples. The NihAV reader emits at most one 2940-sample block after each picture as soon as it has enough decoded samples. Provide whole output pairs for this profile to avoid an incomplete tail. Preserve the native audio chunking and continuous state during a structural rewrite.

## Independent fixtures

Use four pictures and a shared codebook beginning `04 0b 11 1a 0b 04 1a 11` with 120 zero bytes after it. The stream recipes below concatenate bit lists in consumption order. Pack sample lists after appending two zero samples, padding their last word with zeros.

- First picture Y flags are `11 11`, then the four 2 × 2 commands, then `10 10 10` for the other three quadrants and 999 repeated `10` top-level fills. For EGG use `1100 1110 10 01` as the four commands. For YQS use `110 111 101 100`. The Y sample list is `0,0,1,8,19,30,12,21,16,5` followed by 999 copies of 12.
- First picture U and V both use `11 10 11 0 10` followed by 999 `10` fills. Each sample list is `15,13,16,17,18,14` followed by 999 copies of 15.
- Second picture Y starts with `11 11`. Use `1101 1111 00 01` for EGG with samples `0,0,23` and `110 111 0 100` for YQS with samples `1,1,23`. Follow with three zero presence bits and 999 skipped blocks. U and V are all skipped.
- Third picture only changes V. Use `10` and sample 20 for its first block and skip all other blocks. Fourth picture skips all planes.
- YQS has 735 audio bytes in each frame. Set the first byte to `0x10` and all following bytes to zero. This single DC step verifies nibble order and predictor continuity without a music track.

| File | Bytes | SHA-256 |
| --- | ---: | --- |
| EGG | 83968 | `34fe835451dd9043a966e0f5f1940dd5ffae3766362ea6ba0ff1b15fa6b1f2ae` |
| YQS | 12288 | `aadadefabb51b682ced5788801086b9b349ecd93b663b0bf7f84786b34bb3433` |

NihAV Game Tool 0.6.0 decoded both files to the same independently generated pictures. Use `-ifmt egg` or `-ifmt yqs` with `-ofmt imgseq frame-%02d.ppm`. The concatenated 320 × 200 RGB payloads have SHA-256 `b65a361c034c892d0c2fe99b2288cf2693cfc9ef1db5def24c7e1bf37c28003a`. These PPM files represent each RGB555 channel by shifting its five-bit value left by three. For this oracle, let u and v be the stored chroma values minus 15. Use the rows below, add 0.5, clamp to 0–31 and truncate for each RGB555 component.

| Channel | Coefficient of Y | Coefficient of u | Coefficient of v |
| --- | ---: | ---: | ---: |
| R | 1.00309 | 0.964849 | 0.61786 |
| G | 0.99677598 | −0.270706 | −0.644788 |
| B | 1.0085 | −1.11049 | 1.6995699 |

NihAV `-ifmt yqs input.yqs -ofmt wav output.wav` produced 5880 signed 16-bit mono samples at 22050 Hz, all 2. The little-endian PCM SHA-256 is `297bc187088bf120659b0f5657fe6ad272e31dac4a93358558537f6a078d15a0`. These fixtures establish the stated independent reader behavior. Original Saturn and PC applications, the sector extension semantics, and audio rates beyond the demonstrated profile remain open.

## Original EGG sector layout

The three archived Saturn files have identical bytes from offset 12 through the first sector. The first 32 extension bytes are `00 00 00 0a 00 00 02 df 00 00 56 22 00 00 00 10 00 00 00 00 1d 3e 43 00 00 00 00 00 00 00 05 be`, followed by 2,004 zero bytes. Preserve the full extension in native repacks. Its meaning is unverified. In every original frame, the offsets are distinct and ascend in the order Y flags, Y samples, U flags, U samples, V flags, V samples. The Y flags start at `0x98` in the first frame of all three files. The codebook samples are all within 0–31.

Reconstructing the file and frame headers, codebook and the remaining frame bytes reproduced every original file byte for byte. NihAV decoded all 529 pictures. The hashes below are of raw `rgb555le` output produced through NihAV's AVI writer and FFmpeg.

| Sample | Pictures | Raster SHA-256 |
| --- | ---: | --- |
| `foxi.egg` | 211 | `68d3c999ec1b54ded49e1815ffbbfa34e296f8622dc0d949f7c018a264fb4842` |
| `radi.egg` | 174 | `7ddb0a81774b5328ad48dde17ac09cde189a88a7431296870543b8c8ef08330b` |
| `titl.egg` | 144 | `5052a0dec49ea99cadff5d7a023e4327ca0a3cd302f3e1286ae34e8473fdb333` |

The four-picture EGG fixture above also decodes identically when rebuilt with the original sector extension, flags first and zero alignment bytes after each sample section. That variant's file SHA-256 is `ad7b27b1fb8a361fa78df5d6c589b5052d9c96e329fd6e79245e69e317a216f3`.

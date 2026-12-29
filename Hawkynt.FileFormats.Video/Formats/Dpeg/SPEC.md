# DPEG (.dpg) container

Scope: packet-level handling of the Escal Software game video format, including the documented version 3 picture coding, not the Nintendo DS Moonshell DPG format.

## Evidence

- https://wiki.multimedia.cx/index.php/DPEG (revision 15639)
- https://codecs.multimedia.cx/2022/09/german-pegs/ (reverse engineer's description)
- https://codecs.multimedia.cx/2025/07/ (July 24, 2025 follow-up identifying a distinct version 2)
- [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0 reference
  reader, verified with the independent vectors below).

The later reverse-engineering report identifies version 2 as a separate square-based
picture codec. It does not publish its binary layout or a reliable version discriminator;
the current implementation handles the later tile profile. NihAV selects the
older square-based profile through header marker 3. The marker-3 recipe below
has independent reader verification.

No compatible implementation or independently downloadable DPEG sample was
located. These sources document the following structure, but not every field's
meaning. Do not equate synthetic fixtures with independent verification.

## Header and records

All container integers below are little endian. The header occupies 256 bytes.
Two strings begin at offsets 0x00 and 0x28 (the issue's 0x50 second-string
offset conflicts with the format description). The reported marker at 0x50 is
7. Width and height are 16-bit fields at 0x5A and 0x5C; audio sample rate
and channel count at 0x6C and 0x6E. A 32-bit offset at 0x8C points to
trailing information. Preserve the header verbatim; unknown fields are not
interpreted. A zero trailer offset denotes no located trailer for synthetic
fixtures. A nonzero offset bounds the packet walk; no trailer index semantics
are claimed. Undocumented bytes between the terminator and trailer are refused.

The records begin at 256: a 32-bit size, byte flags and payload. A zero size
and zero flags terminates the walk. Flag bits: 1 audio present (tentative in
the published description), 2 intra picture with 768-byte palette, 4
horizontal doubling of an intra picture, 8 inter picture. No other flag
bits are documented. Audio-only records are not supported because their
packet framing and timing have not been established. If audio is declared, a 16-bit audio byte count precedes
the audio bytes and the remaining video bytes. A nonempty audio block
begins with a 16-bit sample count, then predictor and step-index bytes, and
low-nibble-first IMA codes. The DPEG-specific audio block is not a WAVE IMA
block. Keep audio coded; do not label it as directly interchangeable.

The size field's inclusion of the record prefix is not stated by the source.
For a first intra record, infer its extent only when the documented exact raw
picture length (palette plus width times height, halved horizontally for
flag 4) and audio length establish one of the three possible size conventions
(payload only, flags plus payload, or entire record). Use that convention
throughout; refuse an initial inter record whose size cannot be established.
This is a defensive interpretation, not a verified list of on-disk variants.
Do not invent a frame rate from unknown header fields; video timestamps are
frame ordinals with unknown time base (timestamps are ordinal, not seconds). Audio timestamps count coded samples
where the sample count is unambiguous (mono).

## Packet contract

Video stream zero has tag dpeg and eight-bit palette indices. Audio stream
one, when declared, has tag `dpad` (a local identifier for the DPEG-specific IMA layout). Video packet bytes
retain palette and coded tile data unchanged, with the original flag byte
and the original size word (the complete five-byte prefix) in packet-local container private data. Audio packet bytes retain the
complete coded block. Report intra frames as key frames. Never interpret
unknown flags as a known mode. Reject malformed or truncated records during
enumeration, after yielding preceding complete records.

The public reader is deliberately conservative about probing: two nonempty
printable strings within their respective 40-byte fields, marker 7, and
nonzero dimensions; no universal magic is known. A mutation of one printable
character cannot in general be distinguished from another valid string.

Writing is restricted to packet-copy fixtures with an original 256-byte
header (video stream container private data), original five-byte record
prefixes, and a zero trailer offset. Do not fabricate
unrecovered footer/index fields or advertise a general-purpose encoder.
Preserve original flags and coded bytes; refuse unsupported packet ordering,
unknown flags or incompatible stream descriptions. No audio decoding or general-purpose writing is implied by demuxing.

## Observable behavior

- Given a synthetic header and raw intra followed by inter, when walked,
  then dimensions, payload bytes, frame ordinals and key flags are retained.
- Given an audio-bearing frame, when walked, then its complete audio block
  and video bytes are separate, ordered audio then video.
- Given a damaged subsequent record, when enumerated, then complete earlier
  records remain available and an InvalidDataException reports the cut.
- Given a trailer offset, when walked, then trailer bytes are not frames.
- Given supported trailer-free packets, when remuxed, then header, framing,
  audio/video order, flags and payloads survive.
- Given a non-DPEG header or unsupported mode, then it is not guessed.

The implemented reader subset needs comparison with these authoring profiles.
Native game playback and trailer or index interpretation remain open.

## Picture decoding (documented subset)

- An intra packet (key-frame flag) holds 256 RGB palette triples with six-bit VGA components, followed by raw palette indices, either full width or half width (each index repeated horizontally). The packet length distinguishes these two layouts. Expand a six-bit component to eight bits by repeating its top two bits. A later intra packet replaces the palette and reference picture atomically.
- Inter pictures require an earlier intra picture and dimensions divisible by eight. Tiles are 8x8, visited left-to-right, top-to-bottom. Prediction reads the previous complete picture, never the partly decoded current one. The first three opcode classes use a signed 14-bit linear pixel displacement (big-endian two-byte word, low 14 bits).
- Class 0 copies all 64 predicted pixels. Class 1 starts with a count of predicted pixels; each exhausted run is followed by one literal pixel and a new predicted run count. Class 2 alternates runs of predicted and literal pixels: at a transition read the next run count and emit the first pixel of the new kind immediately, then that many additional pixels. Follow the published run-count semantics, not an ordinary run-length convention.
- Opcode FF reads 64 literal indices; CF reads 16 indices for a 4x4 tile, expanding each to a 2x2 square. C1 reads a signed 14-bit displacement and signed 16-bit big-endian delta, applies the delta to each predicted index and clamps to 0..255. C0 is a fill tile with one literal index (the source describes a fill; the operand width follows from the one-byte index).
- C3 is refused: the source describes scaling a 4x4 tile by four, inconsistent with the 8x8 tile size. Other class-3 opcodes lack a sufficiently defined behavior and are refused. Out-of-range prediction, short data, trailing bytes, bad palette components, or inter before intra are errors. Failed packets must not change the previous picture or palette.
- Output RGB24 in raster order; packet-copy data are not altered. No audio decoder is introduced.

Given an intra palette and indices, decoding yields the corresponding RGB values. Given a later palette, it takes effect on that exact frame. Given motion, mixed literal runs, scaled tiles or clamped deltas, the result must match independently constructed indices. Given an ambiguous or truncated operation, reject without advancing the reference. These are synthetic expectations, not oracle-captured output.


## Verified DPEG authoring profiles

Set the little-endian 16-bit profile marker at `0x50` to `7` or `0` for the
8 × 8 tile profile or `3` for the earlier square profile. The 16-bit field
at `0x6a` is the frame rate in hundredths of one frame per second. NihAV
uses a video time base of `100 / field`. The adjacent fields at `0x6c` and
`0x6e` are sample rate and channel count. Use channel count 0 for no audio
or 1 for mono in these profiles. Keep the 256-byte header's other fields
from an original file for a preservation workflow. Use zero trailer offset
for the verified fresh output. Original index and stereo variants need
a separate producer or capture.

### Markers 7 and 0

The length includes the entire record, starting at its four-byte size field.
Write one flag byte after the size. For an audio stream with positive
channel count, always write a 16-bit audio byte count, even when it is zero
or the low flag bit is clear. The verified audio format is mono IMA ADPCM.
The audio block stores a 16-bit even sample count, a predictor byte and a
step-index byte, then one low-nibble-first coded byte for each pair of
samples. Start the signed 16-bit predictor at `(predictorByte - 128) × 256`
and apply standard IMA state updates to each nibble. A predictor byte of
128, step index 0 and zero-coded bytes produce silence. A channel-zero file
omits the audio length and payload. Close this profile with five zero bytes.

Use flag `02` for a full-width indexed intra picture, `06` for a half-width
indexed intra picture and `08` for an inter picture. Preserve the low flag
bit when copying existing records. Intra pictures start with 256 VGA RGB
triples. The half-width variant doubles every source column on the same row.
These bit combinations can accompany audio according to the stream header.

Visit 8 × 8 inter tiles row by row. For widths at most 320, compute pixel
motion in a reference buffer with stride 320, even when the displayed
raster is narrower. At larger widths the stride is the full width in NihAV.
Allow only references that resolve to complete valid tiles. Table values
below include the opcode byte and any immediately following fixed operands.
Motion offsets are signed 14-bit big-endian values under the class bits.

| Opcode | Authoring rule |
| --- | --- |
| Class 0 | Write its two-byte motion word, then copy 64 predicted pixels. |
| Class 1 | Write the motion word and initial predicted-run byte, then one literal index and a new predicted run at each exhausted run. |
| Class 2 | Write the motion word and initial predicted-run byte. Each transition writes the next run byte and switches mode. The transition pixel precedes the specified number of additional pixels in the new mode. Literal runs also write their indices. |
| `ff` | Write 64 literal indices in row order. |
| `cf` | Write 16 indices in a 4 × 4 raster, each expanded into a 2 × 2 square. |
| `c3` | Write four indices in a 2 × 2 raster, each expanded into a 4 × 4 square. |
| `c1` | Write a two-byte motion offset and a signed 16-bit big-endian additive bias. Clamp resulting indices to 0 through 255. |
| `c0` | Write one index for the full tile. |

### Marker 3

This marker uses a different record layout. Write flags, a 16-bit audio
length and that many unsigned 8-bit PCM bytes. Set bit 0 for a picture,
bit 1 for intra and bit 2 for scaled intra. If the record has a picture,
write the palette first for intra, then two length-prefixed substreams for
intra or three for inter. Use unsigned 16-bit substream lengths. Write an
opaque four-byte word at the end of every record. Zero was accepted for
that word. The verified file ends immediately after its last word.

For a full intra, divide each pair of rows into groups of four pixels.
Write the two passes for group positions `(0,1)` and `(2,3)`. Each pass
stores all first-position samples before all second-position samples.
Within each half, iterate row pairs and store the upper row's samples
from left to right, then the lower row's samples. For scaled intra, fill
2 × 2 squares with one index each from the first substream. A zero-length
second substream leaves the result intact. The optional second substream
has a separate odd-row update rule and needs an independent vector.

For inter, the three substreams use squares of sides 4, 2 and 1 in that
order. A zero length leaves that pass unchanged. Within a pass scan
complete squares in raster order. Write a skip count in squares and one
index. After skipping, a nonzero index fills the next square and advances
the position by one square. A zero index advances only by the skip count.
Use a final skip to reach the end of the last strip. Prediction uses the
current index raster, with later passes overwriting earlier squares.

### Independent verification

Use ASCII `Studio X` and `Scale study` in the header strings. Set the rate
fields to 1,500 and 22,050, and write palette entry `i` as
`(i mod 64, 3*i mod 64, (63-i) mod 64)`. Set remaining unused fields to
zero. For markers 7 and 0 use 32 × 16, one audio channel, and three
pictures. Each audio block has 1,470 samples, predictor 128, step 0 and
735 zero bytes. Use flag bytes `03`, `08` and `07`. The first raster is
`(3*x + 9*y) mod 256`; the last half-width raster is `(7*x + 11*y) mod 256`.
The inter frame applies these eight tile records in order.

| Tile | Bytes before any literal array |
| ---: | --- |
| 0 | `01 40` (copy one 320-byte reference row down) |
| 1 | `40 00 02 63 3d` |
| 2 | `80 00 01 01 79 7a 3c` |
| 3 | `ff` then literal indices 0 through 63 |
| 4 | `cf` then literal indices 0 through 15 |
| 5 | `c3 02 03 04 05` |
| 6 | `c1 3e c0 01 2c` (copy a reference row up and add 300) |
| 7 | `c0 61` |

For marker 3 use 8 × 4 and zero audio channels. Use flags `03`, `07`,
`01`. The full intra is the raster of indices 0 through 31 and the
scaled intra uses first-substream bytes `08 13 17 25 2c 37 3d 48`.
Its second substream is empty. The three inter passes are
`00 58 01 00`, `01 64 06 00` and `00 7b 1f 00`.

| Vector | Bytes | SHA-256 |
| --- | ---: | --- |
| Marker 7 | 4,911 | `d9bee399156ebb49774b1fef717e0188f157f47fcf6399baed9cd3809ee78fda` |
| Marker 0 | 4,911 | `169bfa658a78126ab615fbce520e2ede3f188e4bf3f4dff70bb6f3c1c6fd60fc` |
| Marker 3 | 1,879 | `d2e9830f62f7ecb1d34373c73baf5c5f4b426b1f43c91480acd512b5d06d08d6` |

`na_game_tool -ifmt dpeg input.dpg -ofmt imgseq output-%02d.ppm`
recovered all the expected pictures from all three files. The inter RGB24
image hashes to `3ef04d001346738434e63b141191433da610470501ea52da549a078146037254`
for markers 7 and 0, and to
`677c43e2dd163e844779dc108b9e0cb6570a39f39d2a8496ebb236fffb284034`
for marker 3. WAV output from marker 7 contained exactly 4,410 zero-valued
signed 16-bit PCM samples. Its sample bytes have SHA-256
`07ea5ea17707a76161bbd844ce43df20f0c7aa4dd344d6ebbade6adff1324096`.

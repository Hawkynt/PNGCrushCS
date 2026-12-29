# ICOM IMV container

Issue #1282. This specification covers the sector-linked IMV profile documented
for Sherlock Holmes: Consulting Detective Vol. I (VIS/DOS). All fields are little-endian.

## Layout

Each block starts with its total byte length (u32), the preceding block's length
(u32), and its type (u16). The first two blocks are (40, 0, 2) and (28, 40, 1).
The type offsets are 8 and 48, not 6 and 46 as stated in the issue (those overlap
the preceding-length fields). The second block contains the declared frame count
at absolute offset 52 (u32), width at 56, height at 58, fps at 60 and audio rate
at 62 (u16 each).

Each segment starts with a 40-byte type-2 block, previous length zero. Its u16
at relative offset 10 identifies the next segment's absolute 2048-byte sector;
zero marks the last segment. A zero-length block ends the current segment.
Validate forward links and previous lengths; no block may cross a segment
boundary. A truncated segment may yield complete preceding packets before
reporting InvalidDataException. Reject unknown non-padding block types by number.

## Packet contract

Stream 0: IMV (synthetic FourCC 'IMV ', textual id imv), indexed 8-bit video,
time base 1/fps. Stream 1: unsigned 8-bit mono PCM, time base 1/sample rate.
The VIS measurement reports a fixed audio run of sample rate / fps bytes starting
at relative offset 16 of frame blocks 04, 08 and 20. Require an integral positive
run and the measured subheader value 1488 for this 22050 Hz / 15 fps profile;
other audio layouts are refused rather than guessed. Keep the remaining frame
bytes opaque, including any codec-internal framing or embedded palette. Preserve
the eight bytes from relative offsets 8 through 15 as packet private data
(including the block type). Mark 08 and 20
as intra frames according to MultimediaWiki, 04 as delta. Standalone palette
blocks (40) are zero-duration video packets at the next frame timestamp, with
their original payload from offset 10 and type (offsets 8–9). Keep the initial type-200 global header block as opaque
stream container-private data; refuse a repeated type-200 header. Frame timestamps advance by one per frame block and audio
timestamps by the audio sample count.

The container does not decode picture data. MultimediaWiki describes raw,
delta-mask and palette modes, but the VIS measurements disagree with its frame
subheader interpretation and do not establish later intra-frame payloads. Do not
pretend that an opaque packet is a decoded picture. No public muxer: issue #1282
explicitly describes writing as read-only, and no interoperable writer is established.

## Behaviour

- Given a valid two-header signature, detection identifies IMV; a changed first
  byte or an incomplete signature does not match.
- Given a complete frame and a subsequent truncated block, packet enumeration
  returns the earlier frame/audio and then raises InvalidDataException.
- Given two linked segments, packets are enumerated in storage order, with
  cumulative timestamps; padding is not a packet.
- Given a palette block, its payload is retained before the next frame.
- Given a malformed block length, back-link or non-forward segment pointer,
  reject it without allocating based on untrusted lengths.

## Evidence and outstanding verification

- https://wiki.multimedia.cx/index.php/ICOM_video (block types and coding).
- https://github.com/vs-sr-dev/vis-sherlockholmes-doc/blob/master/docs/04-imv-format.md
- https://github.com/vs-sr-dev/vis-sherlockholmes-doc/blob/master/docs/06-imv-sound.md
  (independent measurements on 157 files, factual fields only; no code reused).
- [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0, behavior only).
- https://samples.ffmpeg.org/game-formats/sherlockholmes/readme.txt describes
  SCENES.MC as a multi-scene DOS file, not a standalone IMV clip.

## Verified IMV authoring profile

For linked segments, set the first type-2 header's link to a positive
absolute 2,048-byte sector number. The final type-2 header has link zero.
A block with a positive length includes its ten-byte common header. Set
its backlink to the full length of the preceding block in that segment.
For a type-4, type-8 or type-0x20 picture at the end of a linked segment,
author a zero as the length and keep the rest of the block. The following
sector determines the block's extent. Pad after the last complete picture
syntax to reach the sector. A zero word at the end of the final segment
is a terminator. The current reader stops at a zero length, so this
last-picture convention needs reader support for a complete round trip.

After the type at byte 8 of a picture record, put a 32-bit picture
ordinal at byte 10 and a 16-bit audio boundary at byte 14. For the
verified 22,050 Hz and 15 fps profile, set this boundary to 1,488.
The next 1,470 bytes are unsigned 8-bit mono PCM. Follow them with two
opaque bytes, zero in this profile. The picture payload then starts at
byte 1,488. A value of zero at offset 14 omits both audio and the two
following bytes in NihAV. The end-of-link size convention and clear
separation at 1,488 are required even when an existing demuxer retains
the two opaque bytes with the video payload.

Use these picture payloads with the known stream dimensions.

| Type | Payload |
| --- | --- |
| `0x08` | `width × height` palette indices in row order |
| `0x20` | 16-bit `width × height + 2`, all indices in row order, then 16-bit first palette index, 16-bit entry count and that many RGB triples |
| `0x04` | Eight-pixel groups. The mask's high bit selects the first pixel. Write one index for each set bit, including zero as a valid replacement. To skip whole groups write `05 02` and a little-endian 16-bit group count. |

For fresh deltas with an update mask of `05`, include one unchanged
position in the mask and repeat its prior index. This avoids the reserved
escape byte without altering the picture. Intra type `0x08` retains the active
palette. Type `0x40` is a standalone palette update starting at index
0. Its first four payload bytes are opaque. Interpret the following
bytes as up to 256 RGB triples. The verified profile uses six-bit VGA
components, expanded as `(value << 2) | (value >> 4)`. Preserve the
original palette values in the writer.

### Independent verification

Use 16 × 2 pixels, 15 fps, 22,050 Hz and three pictures. The first
segment links to sector 1. Its type-1 block declares three pictures and
zeros in the unused fields. Add type `0x40` with four zero bytes and
32 entries `(i, 2*i, 63-i)` for `i = 0..31`. End the first segment with
an implicit-length type-8 picture whose indices are 0 through 31 and
whose ordinal is 0. Pad with zeros to byte 2,048.

The second type-2 header uses link zero. Its type-0x20 picture has
ordinal 1, indices 31 through 0 and a two-entry palette update starting
at index 16 with RGB6 values `(61, 12, 23)` and `(5, 50, 6)`. At ordinal 2,
write type `0x04` with picture payload `05 02 01 00 80 10 01 11`.
This changes the indices at positions 8 and 23 to 16 and 17. End with
a zero four-byte word. For all three records set each PCM byte to `80`.

The 5,120-byte result has SHA-256
`5b7458a41c639849cfedb7daec7f4c8e8ffa203e2603b9e754bdf780c5a99c25`.
`na_game_tool -ifmt imv input.imv -ofmt imgseq output-%02d.ppm`
recovered all three expected images. Use `-ofmt wav output.wav` for audio.
The reader returned exactly 4,410 PCM samples, all `80`.

| Output | SHA-256 |
| --- | --- |
| Initial raw picture RGB24 | `e2fc651f557cd792d920712d5dad270e8a806cf28c1e96c468db68e378730e7c` |
| Second raw picture with embedded palette RGB24 | `8e0920f8fcface781ad2ff1db7eda1b92ef459038807ca204aacacea99b43806` |
| Masked delta RGB24 | `0e1b63b4f8396a2d5d56d1e7d0ed9fd8e284732e39d236bd99a0da5d757acddb` |
| Unsigned 8-bit PCM | `39d66e01b177bd853bbd148d863aa1d96ed996fc585469528cadaec042777d89` |

This establishes the synthetic profile through an independent reader.
Original VIS/DOS playback, other audio layouts and control fields in the
type-200 global block still need real sample or native producer evidence.

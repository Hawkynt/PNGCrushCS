# Intelligent Games MOV (Azrael's Tear)

## Wire format and evidence

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Intelligent_Games_MOV),
[reverse-engineering notes](https://codecs.multimedia.cx/2024/03/a-look-at-compressed-game-video-formats/).
The [dexvert sample directory](https://sembiance.com/fileFormatSamples/video/intelligentGamesVideoCutscene/)
lists seven files; binary retrieval was unavailable. [NihAV Game Tool](https://nihav.org/game_tool.html)
0.6.0 (GPL-3.0, issue #1290) is an intended independent oracle, not a code source.
No compatible implementation was located. The following is an independently expressed
container contract from the public description; length conventions and timing require
confirmation on real files before claiming conformance.

All integers are little endian. Offsets are relative to the structure.

| File header (30 bytes) | Offset | Size |
| --- | ---: | ---: |
| Signature 0xAB12EF90 | 0 | 4 |
| Frame group count | 4 | 2 |
| Nominal frame rate | 6 | 2 |
| Width, height | 8 | 2 each |
| Uninterpreted bytes | 12 | 18 |

| Frame group header (16 bytes) | Offset | Size |
| --- | ---: | ---: |
| Signature 0xEE9901CF | 0 | 4 |
| Group type | 4 | 2 |
| Expanded payload length | 6 | 4 |
| Stored compressed payload length (zero for raw) | 10 | 4 |
| Uninterpreted bytes | 14 | 2 |

The group payload consists of consecutive chunks. The working interpretation is that
the lengths exclude their corresponding headers; the public description does not
explicitly settle that detail. Raw group payloads are copied as-is. Compressed groups
start with an expanded length (u32), a root node (u32), 1024 u16 child entries and a
least-significant-bit-first bitstream. Internal node n selects child 2*n+bit;
0–255 are byte leaves. Expanded length must match the group header.

| Chunk header (16 bytes) | Offset | Size |
| --- | ---: | ---: |
| Signature 0x0123FEDC | 0 | 4 |
| Type | 4 | 2 |
| Payload length | 6 | 4 |
| Uninterpreted bytes | 10 | 6 |

Types 1 (intra pixels), 2 and 3 (skip), 4 (VGA palette) and 5 (inter pixels)
belong to video; type 6 carries mono 8-bit PCM at 22050 Hz. The video codec ID
is azmov (synthetic four-byte tag AZMV). The demuxer retains the complete ordered
non-audio chunks in each video packet; the palette therefore stays attached to
the group that changes it. Audio is exposed separately as PCM, with its group and
original chunk position retained for packet-copy remuxing. Unknown chunk types
are refused by number rather than lost. There is no documented random access index.
Only groups containing both a full raw frame and a palette can be marked independently
decodable without assuming a previous palette. Use the nominal header frame rate,
or unknown when zero; the actual playback cadence is not yet established.

## Behaviour and limits

- Given the format magic, detection identifies AzMov regardless of extension; a
  QuickTime atom header or damaged magic does not match.
- Given complete groups, packet enumeration yields one video packet per group
  and PCM packets with cumulative sample timestamps; video timestamps count groups.
- Given a compressed group, the tree is applied before splitting the chunks.
- Given a malformed group, invalid tree, truncated payload or unknown chunk,
  enumeration stops with a descriptive data/unsupported-format error. Earlier complete
  groups remain available. Expansion and the combined raw chunk payload are capped
  at 64 MiB per group. Chunk walking does not allocate a table proportional to
  the number of chunks. Groups are presented in storage order, with independently
  monotonic per-stream timestamps; cross-stream chronological order is not asserted.
- Given packets from this demuxer, a fixture/packet-copy writer reconstructs groups
  using raw container storage, preserving chunk order and opaque header fields.
  It does not encode new video or claim game playback compatibility. Refuse
  inconsistent time bases or packet durations, oversized groups, and a declared
  audio stream with no audio chunks instead of silently changing the stream list.
- The actual frame cadence, signedness of PCM samples, real file compatibility and
  viewer playback remain unverified. No independent oracle results have been captured.

## Pixel decoding

The publicly described video modes are decoded independently of Huffman group
compression. Type 4 updates all 256 RGB entries of a VGA palette (six bits per
channel, widened using the shared VGA channel scaling). Type 1 supplies width ×
height indices in raster order. Types 2 and 3 repeat the previous image. Type 5
operates on raster-ordered 4×4 blocks, with four low-to-high two-bit commands per
control byte and operands following the control byte in command order:

| Mode | Operands | Result |
| --- | --- | --- |
| 0 | x byte, y/source byte | copy a block displaced by x−127 and (y & 127)−63 pixels; bit 7 selects current instead of previous frame |
| 1 | count byte | keep count blocks from the previous frame; zero means 256 |
| 2 | one byte | copy from previous frame, displacement high nibble−7, low nibble−7 |
| 3 | sixteen indices | literal 4×4 block |

The working interpretation of the packed controls is that a skip run consumes one
command while advancing by its stated number of blocks. This and the ordering of
operands require real-sample confirmation. Refuse non-multiple-of-four inter
geometry, out-of-bounds motion, missing reference frames, incomplete commands,
invalid palettes and extra bytes. A palette-only or empty group may repeat a
previous image but must not manufacture a first frame. Palette changes apply to
the group in which they occur and cannot mutate earlier returned frames.
The constructed tests exercise these interpretations; they do not establish
external conformance.

For conformance, run `na_game_tool -f azmov input.mov output.avi` and compare
frame dimensions/count, every RGB pixel, audio bytes and timing. Repeat on a
remuxed file. Constructed tests are not a substitute for this check.

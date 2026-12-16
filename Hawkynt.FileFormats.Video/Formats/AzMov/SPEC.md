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
  groups remain available. Expansion is capped at 64 MiB per group.
- Given packets from this demuxer, a fixture/packet-copy writer reconstructs groups
  using raw container storage, preserving chunk order and opaque header fields.
  It does not encode new video or claim game playback compatibility.
- The pixel decoder (including inter prediction and palette expansion), actual
  frame cadence, signedness of PCM samples, real file compatibility and viewer
  playback are not established by this container-only contract. No independent
  oracle results have been captured.

For conformance, run `na_game_tool -f azmov input.mov output.avi` and compare
frame dimensions/count, every RGB pixel, audio bytes and timing. Repeat on a
remuxed file. Constructed tests are not a substitute for this check.

# Interplay M95 container specification

Scope: Cyberia 2: Resurrection (.m95), issue #1294. This is a reverse-engineered
playback format, not a general-purpose authoring format. The following is the
documented container subset; no picture decoder is implied.

## Source and confidence

- [M95 layout](https://wiki.multimedia.cx/index.php/M95) and
  [C93 layout](https://wiki.multimedia.cx/index.php/C93): public format facts.
- [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html): independent GPL-3.0
  playback oracle; do not reuse its implementation. The archive could not be
  retrieved in this environment, so its interpretation has not been checked.
- [Sample corpus](https://samples.ffmpeg.org/game-formats/cyberia2-m95/):
  gameover, trade, tunnel2, virgin, xatrix. Listing accessible; binaries not
  retrieved here. No captured oracle output is claimed.
- Sourcing rung 4: the named reverse-engineering documentation, since no
  compatible M95 implementation was found and the rung-2 archive was inaccessible.

## Container layout

Little-endian integers. The initial 4096 bytes are 1024 four-byte entries:
unsigned 16-bit sector number, unsigned 8-bit sector count, unsigned 8-bit
picture count. Sector size is 2048 bytes. A zero sector count terminates the
index (or all 1024 entries may be used). Nonempty records have 1–14 pictures.
Blocks must not overlap the index or each other. Gaps are permitted.

The first 92 bytes of each block are the descriptor:

| Byte offset | Meaning |
| --- | --- |
| 0–55 | Fourteen unsigned 32-bit block-relative picture offsets; only the declared picture count is used |
| 56 | Auxiliary offset |
| 60 | Undocumented word |
| 64 | Sound offset (zero if absent) |
| 68–79 | Undocumented words |
| 80 | Palette offset (zero if absent) |
| 84, 88 | Auxiliary offsets |

Picture offsets are strictly increasing. Nonzero region offsets must be within
the declared block, past the descriptor. A coded picture starts at its offset
and extends to the next distinct region offset, or to the sector boundary;
the specification does not identify a separate coded byte count, so final
padding may be included. Picture data, including the dictionary prefix, is
opaque. The C93-derived modes and additional M95 dictionary/motion modes are
codec responsibilities. The coded geometry inherited from C93 is 320×192,
8-bit indexed; the 320×200 VGA display has unused bottom rows. M95 frame
rate is not stated by the consulted documentation: use unknown time base
and ordered frame ordinals, not an invented FPS. No keyframe flag is inferred.

Palette region: one zero-based in-block picture number followed by 768 BGR
bytes. Expose the palette change on that picture, not on all pictures in the
block. Sound region: one complete RIFF/WAVE object; use its declared RIFF size,
format and data chunks rather than sector padding. Audio packets carry the
WAVE data payload; WAVE format tag and format bytes describe the stream.
PCM timestamps/durations count sample frames using block alignment. A change
of WAVE format between blocks is refused by name.

No signature exists. A conservative probe recognizes a complete plausible
index beginning at sector 2, with zero unused entries; explicitly opening an
M95 file is not limited to this probe. A one-byte change that still leaves a
plausible index cannot in general be distinguished from an authentic file.

## Packet copy and refusal policy

The reader walks blocks lazily and returns windows onto the input for coded
pictures, palette data and audio. For lossless preservation of undocumented
descriptor words, auxiliary regions and padding, the first picture packet of
each complete block carries that block as container-private data (sector-sized
memory, not a copy). Later picture packets carry the 768-byte palette only
when a change applies. A helper exposes the palette on the first picture as
well. No auxiliary stream semantics are invented.

The remuxer accepts complete original block packet sequences only. It validates
the supplied picture/audio payloads and private palette data against the block
template, preserves the template bytes and rebuilds the sector index. It does
not silently ignore changed or missing packets, arbitrary streams, or missing
templates. Source gaps and unused index bytes need not be reproduced.
Independent keyframe seeking, newly authored M95 blocks, picture encoding and
decoding, and viewer playback/convert are not supported by this subset.
Malformed offsets or truncated regions report InvalidDataException; complete
earlier pictures can be enumerated before an incomplete region fails.

## Observable behavior

- Given a handcrafted index and two picture offsets, when opened and walked,
  then the picture packets have the exact bytes delimited by the offsets and
  sequential ordinals; palette updates apply to the stated picture only.
- Given a block with RIFF PCM, when demuxed, then the audio stream declares its
  WAVE geometry and its packet excludes the RIFF header and padding.
- Given complete demuxed block packets, when remuxed and opened, then the same
  picture, palette, audio and opaque block bytes are available; a modified or
  incomplete sequence is refused.
- Given a damaged index or overlapping offset, when parsed, then it is refused
  without allocating from untrusted lengths. Given a cut after a complete
  picture, when enumerated, then that picture precedes the truncation error.
- Given a plausible index and a broken first sector field, when probed, then
  the first is accepted and the second is not.

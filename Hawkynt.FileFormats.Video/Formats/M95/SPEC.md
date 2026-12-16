# Interplay M95 container specification

Scope: Cyberia 2: Resurrection (.m95), issue #1294. This is a reverse-engineered
playback format, not a general-purpose authoring format. The following is the
documented container and picture coding subset; real-file conformance remains unverified.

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

The reader walks blocks lazily and returns windows onto the input for audio.
A picture packet is a flags byte, the coded picture region and, when flag bit 0
is set, the 768-byte BGR palette that becomes active with that picture; the
other flag bits are zero. This mirrors the C93 packet layout. Because the
palette lives inside the payload, any container that copies packets keeps it
with its picture, and nothing outside the M95 pair has to know about it. For
lossless preservation of undocumented descriptor words, auxiliary regions and
padding, the first picture packet of each complete block carries that block as
container-private data (sector-sized memory, not a copy). No auxiliary stream
semantics are invented.

The remuxer accepts complete original block packet sequences only. It validates
the supplied picture (including palette) and audio payloads against the block
template, preserves the template bytes and rebuilds the sector index. It does
not silently ignore changed or missing packets, arbitrary streams, or missing
templates. Source gaps and unused index bytes need not be reproduced.
Independent keyframe seeking, newly authored M95 blocks and picture encoding
are not supported. Viewer playback, original-block remux and conversion to other
codecs are supported through the registered decoder, subject to conformance checks.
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

## Picture decoding

The coded picture (the packet after its flags byte, without any palette tail) starts
with a little-endian 16-bit dictionary offset relative to its beginning (zero means no
dictionary). Picture commands occupy the bytes after this
word and before the dictionary, if present. Decode the 320×192 indexed image in
8×8 tiles, in raster order; each command byte supplies two tiles, low nibble first.
Two picture buffers are alternated, initially zeroed. Leaving a tile unchanged
therefore retains the picture from two frames earlier. A palette change carries 768
BGR bytes at the end of the packet and is applied to that picture and subsequent
pictures; return independent RGB palette snapshots. Eight-bit palette components
are interpreted literally as documented triplets (not assumed to be six-bit VGA).

| Mode | Payload and result |
| --- | --- |
| 1 | Eight colors followed by 24 bytes of little-endian packed 3-bit indices, raster order |
| 2 | One LE16 absolute pixel offset in previous picture, copy 8×8 |
| 3 | Same-position 8×8 from previous picture |
| 4 | Next 64 bytes of decompressed dictionary, row-major |
| 6, 7 | Four LE16 offsets for 4×4 tiles in raster order, from previous or current picture respectively |
| 8 | Two colors and eight row masks, least significant bit first |
| 9, C | Sixteen 2×2 or four 4×4 tiles, one signed-nibble (low x, high y) displacement byte each, from previous picture |
| A | Four 4×4 tiles, each with two colors and LE16 one-bit mask |
| B | Four 4×4 tiles, each with four colors and LE16 mask; bit zero chooses color 0/3 by upper/lower half, bit one chooses color 1/2 by left/right half |
| D | Four 4×4 tiles, each with four colors and LE32 two-bit mask |
| E | Keep the old contents of the destination buffer |
| F | 64 literal indices, raster order |

Modes 0 and 5 are undocumented and refused. The inherited modes are cross-checked
against the behavior of [FFmpeg C93](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/c93.c)
(LGPL-2.1-or-later); no implementation text is copied. Absolute copies wrap within
each source row as in C93; source rows and relative motion references must be in bounds.
Dictionary tags are LE16, read low bit first; one bit selects a literal byte, zero
selects a LE16 match with low ten bits distance and upper six bits length minus three.
A zero distance terminates the dictionary. Overlap is permitted; output is bounded
by the number of pixels in a picture. Missing terminators, overreads, invalid references,
and dictionary underflow are errors. State is committed only after a complete picture.
The bit packing, palette precision, dictionary offset origin and motion edge behavior
remain hypotheses until checked against NihAV or real files.

Given a sequence of synthetic pictures exercising each documented mode, decoding
must reproduce the expected indices and palette, retain the previous and two-back
pictures separately, and refuse truncated or invalid commands without changing state.
Given a synthetic M95 movie, the viewer can step through its pictures, remux the
original blocks, and transcode to a supported lossless video codec.

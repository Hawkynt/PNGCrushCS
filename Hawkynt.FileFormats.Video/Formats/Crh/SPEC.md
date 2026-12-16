# Kalisto CRH container

Sources: [MultimediaWiki CRH](https://wiki.multimedia.cx/index.php/CRH),
[NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only),
[author's variant note](https://codecs.multimedia.cx/2023/08/),
[public sample directory](https://sembiance.com/fileFormatSamples/video/crhVideo/).
No compatible implementation was found. No upstream implementation code is reused. The reverse-engineering author's
write-up establishes the codec concept (rung 3); MultimediaWiki supplies the
field layout (rung 4).

## Framing contract

All integer fields are little endian. Version 1 occupies bytes 0–1, followed by
48 audio-header bytes and a four-byte video header. Absolute offsets:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 2 | Version (1) |
| 2 | 4 | Audio sample rate |
| 6 | 4 | Audio size (tentative meaning; preserve verbatim) |
| 16 | 2 | Channels (1 or 2) |
| 22 | 4 | Audio byte rate (tentative) |
| 26 | 2 | Audio bits per sample (16) |
| 50 | 2 | Number of video frames |
| 52 | 2 | Frames per second (15) |

Each record has an audio block of floor(sample rate * channels / 15) + 2
bytes, then a size-prefixed video frame. The audio block contains signed DPCM
deltas and initial 16-bit samples. Its size minus the channel count gives the
number of coded samples across channels. The video frame has a total length,
three component lengths, component data, then a length-prefixed tile map.
The documentation does not explicitly state whether length fields include
their own prefixes. Accept only a layout whose component and tile extents
agree with the frame extent. If two extents agree, prefer the unique one with
the documented tile geometry and exact map length; otherwise refuse ambiguity.

Dark Earth (crh-de) has 320x200 pixels and 16-bit LZ offsets; Nightmare
Creatures (crh-nc) has 320x240 pixels and 17-bit offsets. No header field
distinguishes them. The 20x20 tile map has a 16-bit geometry prefix and 18
bits per tile: 362 bytes for 200 lines, 434 for 240. This is a structural
inference for byte-packed unpadded maps, not an observed oracle result.
Expose an explicit height override for files that cannot be distinguished.
No unconditional magic-byte claim: version 1 is not a unique signature.

Demux retains the entire coded video frame, including its length, and the
entire audio block. Both the audio and video headers are retained verbatim. Stream time bases
are 1/15 and 1/sample rate; timestamps are implicit. Audio sample count is
derived from the block geometry; no index or palette exists in the documented
layout. Video key flags are set only if all three component command streams can be
walked to their declared plane size without a previous-frame reference.
Unknown or malformed plane coding remains opaque and is not marked as a key. Truncation is reported during enumeration, after
complete preceding records, with InvalidDataException.

## Observable behavior

- Given a valid header and an explicitly chosen game, when opened, then the
  streams expose the game's geometry, codec identity, audio geometry and timing.
- Given a complete record followed by a truncated one, when enumerated, then
  the first record is emitted and the truncated record is refused.
- Given a tile map with a uniquely matching documented size, when opened
  without an override, then the corresponding game is identified.
- Given a demuxed clip with its original header and complete packet sequence,
  when remuxed, then the original bytes are reproduced. Missing header data,
  mismatched geometry, out-of-order packets and a changed frame count are refused.
- Given a non-CRH version or unsupported audio geometry, when opened, then
  it is refused rather than allocating according to an unchecked length.

## Limitations

Video decoding reconstructs three 5-bit planes independently. An LSB-first command starts with 0 for a literal run (5-bit value and 8-bit count), or 1 for a copy (one reference selector, 16/17-bit absolute offset, 8-bit count). Copies from the current plane may overlap already produced data; previous-plane copies require a preceding frame. Reject zero-length runs, out-of-range references and incomplete planes. Decode into fresh planes and publish them as reference state only after the entire picture succeeds.

Each pair of rows is interleaved at pixel granularity. For output coordinate (x,y), the stored plane offset is (y/2)*640+2*x+(y%2). Tile fields are read in transmitted bit order with the first bit the most significant of each field. Each 20x20 tile has a two-bit mode, two four-bit steps multiplied by four, and two four-bit offsets multiplied by two. Compute the two corrections as floor(c2*step/32)+offset-16. Add them to c1 and c0, clip to five bits and permute the components according to modes 0, 1, 2 (mode 3 is undocumented and refused). Expand five-bit channels to RGB24 by bit replication. A key frame is one that never refers to a previous plane; no index exists.

Given independently generated literal and copy commands, when decoded, then the expected RGB pixels result; a bad command or tile mode must not replace the previous reference. Audio is preserved in its original DPCM form by the container; a separate
sample decoder accepts one complete block. Each channel starts from a signed
little-endian 16-bit seed, followed by alternating signed 8-bit differences.
An even difference is multiplied by 16, an odd difference by 512, and the
result added to that channel's previous sample. The published description
leaves overflow behavior unspecified; refuse a sum outside the signed 16-bit
range rather than silently choose saturation or wrapping. Given mono or stereo
seeds and positive/negative deltas, the PCM result is interleaved in storage
order. Audio decode is not part of the repository's video decoder interface.
The issue explicitly describes writing as read-only; no new-game-file encoder
is promised. A restricted packet-copy writer accepts only the original retained 48-byte
audio header and four-byte video header, the original declared frame count, matching stream geometry and
one complete audio/video pair per frame in original storage order. It preserves
all unknown header fields and coded bytes; it does not synthesize headers,
change the frame count, or encode new frames. No external acceptance is claimed. Real samples were located but
could not be retrieved here, and na_game_tool was not executed. RGB555 has no
palette chunks. Real-file Viewer decode/convert and oracle comparisons remain unverified. Synthetic Viewer tests exercise load, step, remux and conversion.

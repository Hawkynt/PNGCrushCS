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
- https://nihav.org/game_tool.html (GPL-3.0 oracle, archive retrieval failed).
- https://samples.ffmpeg.org/game-formats/sherlockholmes/readme.txt describes
  SCENES.MC as a multi-scene DOS file, not a standalone IMV clip.

No real IMV bytes or oracle output have been checked here. Synthetic tests
exercise only the documented container layout. Full picture decoding, comparison
of PCM and frames with NihAV, alternate audio layouts, fixture writing and
viewer playback/conversion remain unverified or unimplemented.

# Return to Zork PMV container

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Zork_PMV),
[ScummVM MADE playback](https://github.com/scummvm/scummvm/blob/master/engines/made/pmvplayer.cpp)
(GPL-3.0-or-later; behavioral reference only), and
[rtztool format notes](https://github.com/dbrant/rtztool#pmv--cutscenes)
(no license identified; facts only). No implementation code is reused.
The [NihAV game tool](https://nihav.org/game_tool.html) is the intended independent oracle.
[Publicly accessible sample index](https://sembiance.com/fileFormatSamples/video/zorkPMVVideo/)
contains nine PMV files; their redistribution rights and decoded output are not verified.

## Wire format

Four ASCII tag bytes followed by a little-endian unsigned 32-bit payload length.
MOVE encloses MHED and successive MFRM chunks. MHED has at least 826 payload
bytes. At payload offset 6 is the little-endian 32-bit frame count (ScummVM);
at 12 the sample rate; at 14 the FPS (ScummVM reads this rather than the
first word described as milliseconds by the wiki). At 58 is the initial
256-entry RGB24 palette. The entire MHED payload is preserved, including
unknown stream descriptors. Zero FPS is refused.

MFRM has at least 20 payload bytes. The little-endian 32-bit offsets at
payload offsets 8, 12 and 16 locate audio, image and palette respectively,
relative to the MFRM tag; zero means absent. Nonzero offsets must be distinct,
within the frame, and past the mandatory header. A part ends at the next
nonzero offset or the end of the chunk. The image begins with a 32-bit size
(excluding that word), followed by an unknown word and 16-bit width and
height at offsets 8 and 10; its header is 26 bytes. Audio begins with four
unknown bytes followed by samples per chunk and chunk count (16-bit each).
The palette part starts with PALT (or a zero reserved word, as written by rtztool), its length, and palette update records.
Unknown bytes are preserved in packet-copy mode, never interpreted.

## Observable behavior

- Given MOVE/MHED and valid MFRM chunks, opening reports the first image's
  dimensions, declared frame count, FPS and initial palette; detection requires
  both signatures. Extensions are .pmv, .mmv, .lmv.
- Given a frame with audio, image or palette parts, the video packet preserves
  the whole MFRM (including palette and audio for lossless packet copy), and
  an audio packet separately exposes its coded audio part with cumulative
  sample timestamps. Video timestamps count MFRM chunks. Keyframe status is
  conservative: no random-access points asserted without codec analysis.
- Given a truncated final chunk, complete earlier packets are still returned;
  enumeration then raises InvalidDataException. Invalid sizes and offsets
  are rejected without allocation based on those sizes.
- Given demuxed streams and their ordered packets, packet-copy mux preserves
  the original header and frames, recomputes MOVE length and frame count, and
  verifies the derived audio packets match the embedded audio. Arbitrary
  re-encoding and independently supplied audio are refused.
- No separate index is defined. Palette-aware seeking requires decoding from
  the beginning. Frame coding (4x4 fill, two/four-color masks, skip blocks,
  optional RLE) and differential audio decoding are separate codec concerns.
  Audio packets retain their coded bytes; PmvAudioDecoder expands them separately. Picture coding is specified below.

The original game format is playback-oriented; the writer is a packet-copy
fixture/remux writer, not a general-purpose encoder. Independent oracle and
viewer playback are outstanding until measured. 

## Picture decoding

The image's three segment offsets (u16 at 12, 16, 20) must ascend
from the 26-byte header. Their flags (u16 at 14, 18, 22) are 0 for
literal bytes or 1 for RLE; other flags are refused. Each packed segment
uses controls 0..127 followed by control+1 literal bytes, or 128..255
followed by one byte repeated 257-control times. RLE expansion is bounded
by the maximum bytes the picture can consume. Command rows are padded
to the declared byte stride at offset 24. Within each row, each block
uses two command bits, least-significant first. A 4x4 block consumes
one, two, four or zero colors for commands 0, 1, 2, 3 respectively.
Commands 1/2 additionally consume a little-endian 16/32-bit mask,
one/two bits per pixel in row-major order. Command 3 preserves the
previous indices. Edge blocks are clipped to image dimensions.
Palette updates apply before returning the picture; count minus one,
start index and RGB triples repeat until FF FF or end of PALT payload.
Each returned picture has its own palette snapshot. A palette-only
frame redisplays the prior picture; a frame with no prior picture yields
no image. Dimensions may change; a changed-size picture starts blank.
The managed decoder refuses pictures above 16 million pixels as a
resource bound. These rules are derived from the wiki and ScummVM
graphics.cpp (GPL-3.0-or-later); no source code is reused.

## Audio decoding

The audio part begins with an eight-byte header. Its two unsigned 16-bit
counts (offsets 4 and 6) describe the number of output samples per block
and number of blocks. PCM is unsigned, mono, eight bits per sample.
One decoder instance is used across the film. Initial predictor is zero
(signed domain) and initial history is silence (128).

Each block starts with a control byte: low nibble selects the coding,
upper two bits select sample spacing 1, 2 or 4 (3 is reserved).
The intervening two bits are unused. The block sample count must be
divisible by the spacing. For the reduced number of samples:
- 0: silence, predictor reset to zero.
- 1: retain the previous block's samples and predictor.
- 2, 3, 4: read a table of 2, 4 or 16 unsigned bytes. A table entry
  represents a signed increment of 2 * entry - 128. Packed codes use
  1, 2 or 4 bits, low bits first, advancing the predictor with saturation
  to [-127,127]; output is predictor + 128. Unused bits in the last byte
  are ignored.
- 5: raw unsigned samples; predictor becomes the last sample minus 128.
- Other values: refuse by name.

For spacing 2, insert the floor average of each adjacent pair; for 4,
insert the midpoint and the two floor averages with that midpoint.
The final interval repeats its final coded sample. The expanded block
becomes the history for the next block (including across packets).
Changing block size preserves the overlapping history and fills newly
needed bytes with silence. Reject truncated payloads and reserved modes;
bound output to 16 million samples per packet. Do not commit history
on failure. Trailing alignment bytes are ignored.

Sources: [MultimediaWiki audio description](https://wiki.multimedia.cx/index.php/Zork_PMV#Audio_compression),
[ScummVM sound.cpp](https://github.com/scummvm/scummvm/blob/master/engines/made/sound.cpp)
(GPL-3.0-or-later; behavioral facts only) and rtztool format notes.
No shared audio decoder contract exists in this video package; expose a
format-specific decoder rather than changing the packet layout.

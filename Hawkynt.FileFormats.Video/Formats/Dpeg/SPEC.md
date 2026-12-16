# DPEG (.dpg) container

Scope: packet-level handling of the Escal Software game video format, including the documented version 3 picture coding, not the Nintendo DS Moonshell DPG format.

## Evidence

- https://wiki.multimedia.cx/index.php/DPEG (revision 15639)
- https://codecs.multimedia.cx/2022/09/german-pegs/ (reverse engineer's description)
- https://codecs.multimedia.cx/2025/07/ (July 24, 2025 follow-up identifying a distinct version 2)
- https://nihav.org/game_tool.html (GPL-3.0 reference/oracle; source archive not
  retrieved; no executable comparison performed)

The later reverse-engineering report identifies version 2 as a separate square-based
picture codec. It does not publish its binary layout or a reliable version discriminator;
version 2 is outside this implementation and cannot be identified reliably from the
available header description. No compatibility claim is made for it.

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

Real-sample and NihAV comparisons, DPEG audio decoding, ambiguous picture modes,
footer/index interpretation, actual time base, and viewer conversion remain unverified.

## Picture decoding (documented subset)

- An intra packet (key-frame flag) holds 256 RGB palette triples with six-bit VGA components, followed by raw palette indices, either full width or half width (each index repeated horizontally). The packet length distinguishes these two layouts. Expand a six-bit component to eight bits by repeating its top two bits. A later intra packet replaces the palette and reference picture atomically.
- Inter pictures require an earlier intra picture and dimensions divisible by eight. Tiles are 8x8, visited left-to-right, top-to-bottom. Prediction reads the previous complete picture, never the partly decoded current one. The first three opcode classes use a signed 14-bit linear pixel displacement (big-endian two-byte word, low 14 bits).
- Class 0 copies all 64 predicted pixels. Class 1 starts with a count of predicted pixels; each exhausted run is followed by one literal pixel and a new predicted run count. Class 2 alternates runs of predicted and literal pixels: at a transition read the next run count and emit the first pixel of the new kind immediately, then that many additional pixels. Follow the published run-count semantics, not an ordinary run-length convention.
- Opcode FF reads 64 literal indices; CF reads 16 indices for a 4x4 tile, expanding each to a 2x2 square. C1 reads a signed 14-bit displacement and signed 16-bit big-endian delta, applies the delta to each predicted index and clamps to 0..255. C0 is a fill tile with one literal index (the source describes a fill; the operand width follows from the one-byte index).
- C3 is refused: the source describes scaling a 4x4 tile by four, inconsistent with the 8x8 tile size. Other class-3 opcodes lack a sufficiently defined behavior and are refused. Out-of-range prediction, short data, trailing bytes, bad palette components, or inter before intra are errors. Failed packets must not change the previous picture or palette.
- Output RGB24 in raster order; packet-copy data are not altered. No audio decoder is introduced.

Given an intra palette and indices, decoding yields the corresponding RGB values. Given a later palette, it takes effect on that exact frame. Given motion, mixed literal runs, scaled tiles or clamped deltas, the result must match independently constructed indices. Given an ambiguous or truncated operation, reject without advancing the reference. These are synthetic expectations, not oracle-captured output.

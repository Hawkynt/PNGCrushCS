# DPEG (.dpg) container

Scope: packet-level handling of the Escal Software game video format, not a
tile decoder or the Nintendo DS Moonshell DPG format.

## Evidence

- https://wiki.multimedia.cx/index.php/DPEG (revision 15639)
- https://codecs.multimedia.cx/2022/09/ (reverse engineer's description)
- https://nihav.org/game_tool.html (GPL-3.0 reference/oracle; source archive not
  retrieved; no executable comparison performed)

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
unknown flags or incompatible stream descriptions. No codec or viewer
playback support is implied by demuxing.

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

Real-sample and NihAV comparisons, audio/video decoding, footer/index
interpretation, actual time base, and viewer conversion remain unverified.

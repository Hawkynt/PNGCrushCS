# FLK (Selen) — structural specification

Issue [#1265](https://github.com/Hawkynt/PNGCrushCS/issues/1265).

Sources: [MultimediaWiki FLK](https://wiki.multimedia.cx/index.php/FLK),
[reverse-engineer's notes](https://codecs.multimedia.cx/2025/12/these-weeks-in-na_game_tool/),
[na_game_tool](https://nihav.org/game_tool.html) (GPL-3.0 according to issue).
No compatible implementation found. The reference archive could not be retrieved
for inspection; this is a specification of the documented subset, not an
oracle-confirmed implementation. No external implementation code is reused.

## Block envelope

All integer fields below are little-endian. A block starts with a 52-byte
header. The five 32-bit words at offsets 0, 4, 8, 12, 16 are respectively
frame count, video size (meaning not fully established), width, height,
and frame table byte count. The word at 32 is a suggested decompression
buffer size, not a trusted allocation length. Other words are unidentified.

The header is followed by 64 bytes per frame, then a 512-byte RGB555
palette (256 entries). The frame record has these 32-bit offset/size pairs:
opcode stream (8/12), pixel stream (24/28), audio stream (32/36).
The word at 40 is of uncertain meaning; four 16-bit rectangle fields
start at 44. Remaining bytes have unknown meaning.

The issue's probe constrains count, width and height to 1..1000.
A structural probe additionally checks the frame table length equals
64 times the count. These probe limits are not documented format limits.
Parsing an explicitly supplied block requires positive dimensions and count
representable as signed 32-bit integers, an exactly matching table length,
and a complete envelope within the supplied memory; it does not apply the
probe's 1000 limit. Compute envelope length in 64-bit arithmetic before
slicing. It is not a unique magic number and is not sufficient
to establish a decodable file. Do not register this structural subset as a
complete container.

## Observable behaviour

- Given a documented header and complete table and palette, when parsed,
  expose the dimensions, count, suggested buffer size and raw frame records
  without interpreting the unresolved offset base or allocating from hints.
- Given a short envelope, inconsistent count/table size, or zero dimensions,
  when parsed, report invalid data; a probe must not read beyond its input.
- Given a complete block outside the heuristic probe range, explicit parsing
  succeeds if dimensions, count and table length are representable; probing
  still rejects it. A count whose table cannot fit is rejected without allocation.
- Given multiple frame records, when indexed, return the documented
  offset/size pairs and palette unchanged; invalid indices are rejected.

## Remaining evidence

Pixel bytes use LZW; opcode commands support literal copy, repeat, restore
initial background, pixel skips and line skips. The exact LZW bit packing,
dictionary reset/growth, raw/intra meaning, rectangle coordinate semantics,
offset base, next block position, audio representation and timing need
confirmation from reference code or actual files. Do not infer these from
the structural description. No public sample corpus was identified.

Implement packet walking, decoding, packet-copy writing and viewer integration
only once those fields are resolved. Validate with na_game_tool 0.6.0 and
record real or independently produced expected results. The constructed
structural tests are not external oracle vectors.

## Command stream syntax

After any required decompression, commands consist of a three-bit operation
class (high bits of the first byte) and a count. Classes 0, 2, 4 and 6
normally use the low five bits as count; classes 1, 3, 5 and 7 append
a second byte as the low eight bits of a 13-bit count. The class pairs
0/1, 2/3, 4/5 and 6/7 select literal, repeat, restore and skip respectively.

The exact byte 0xC0 is exceptional: its following byte selects end of line
(0), end of frame (255), or a line skip (1 through 254). This gives priority
to the explicit end-of-frame code over the overlapping range in the wiki.

Given a complete command, the command reader returns its operation and count,
consuming exactly one or two bytes. Given a missing required second byte,
it reports invalid data without advancing the caller's cursor. Given an empty
span it reports no command. End-of-frame is returned explicitly; the caller
decides whether any subsequent bytes are valid. No rectangle positioning,
background lifetime or LZW assumptions are made by this component.

The grammar is derived from the MultimediaWiki opcode listing and confirmed
at the operation level by the December 2025 author's notes. Constructed
vectors check byte interpretation, not actual decoded game frames.

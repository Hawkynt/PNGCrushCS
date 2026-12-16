# Chewy: Esc from F5 — CFO wire contract

CFO is extracted from the game's cut.tap archive. This is a read-only video
container as specified by issue #1212; the archive itself is not a CFO file.
No engine execution, sound mixing or game-compatible writer is provided.

## Binary layout

All integer fields below are unsigned little-endian. The 22-byte header is:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII CFO followed by zero (signature) |
| 4 | 4 | Reserved zero |
| 8 | 2 | Number of top-level frame slots |
| 10 | 2 | Width |
| 12 | 2 | Height |
| 14 | 4 | Delay in milliseconds per slot |
| 18 | 4 | Absolute offset of first slot |

A slot starts with a 32-bit size, 16-bit type and 16-bit subchunk count.
Unlike standard FLC, there are no eight extra frame-header bytes.
ScummVM walks the stated subchunk count rather than relying on the outer size;
this reader does likewise because the outer size convention is not established
by a real sample. Video slots (0xF1FA) contain normal FLIC subchunks with
a 32-bit total size (including the six-byte subchunk header) and 16-bit type.
Known video types are 4 (palette), 7 (delta), 15 (byte run), 16 (copy)
and 18 (postage stamp). The packet contains these subchunks verbatim,
allowing the existing 8-bit FLIC decoder to preserve palette and delta state.

Command slots (0xFAF1) use a 32-bit payload size excluding the six-byte
command header and a 16-bit command type. Commands are skipped, not executed;
this includes screen effects, music and sound. Each top-level slot consumes
one delay according to ScummVM, including command slots; only video slots
emit packets. Header count is not exposed as a picture count because it
includes commands. The stream uses a millisecond time base. A zero delay
means timing is unknown. A packet is marked independently decodable only
when it contains a full image and full palette replacement.

## Observable behavior

- Given a valid signature and header, when opened, then one paletted FLIC
  video stream with the declared dimensions and delay is reported.
- Given video and engine command slots, when packets are walked, then only
  complete video subchunks are returned, preserving their bytes and slot times.
- Given palette and delta updates, when decoded, then they use the preceding
  FLIC state and appear on the corresponding video frame.
- Given a truncated header, slot or subchunk, when reached, then an
  InvalidDataException reports the damaged structure; earlier complete
  packets remain available. No allocation uses an untrusted chunk size.
- Given a changed signature, when probed, then CFO is not recognized.
- Given a request to mux CFO, then no writer is advertised. No index is defined.

## Provenance and verification

Rung 2: independent implementation from factual format layout, not a port.
ScummVM's GPL-3.0-or-later decoder corroborates the layout and timing:
https://github.com/scummvm/scummvm/blob/master/engines/chewy/video/cfo_decoder.cpp
and https://wiki.multimedia.cx/index.php/CFO. No compatible CFO demuxer was
located in FFmpeg. NihAV's GPL game tool is the intended video-only oracle:
https://nihav.org/game_tool.html (na_game_tool -f cfo infile out.avi).
No real CFO corpus or oracle output was available; constructed fixtures are
not external conformance evidence. Command playback, exact oracle frame count,
outer size convention and viewer playback on game samples remain unverified.

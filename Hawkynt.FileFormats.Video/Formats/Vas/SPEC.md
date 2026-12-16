# Lords of the Realm VAS

## Evidence and scope

[MultimediaWiki VAS](https://wiki.multimedia.cx/index.php/VAS) describes the header and the two plane coding methods. [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) identifies VAS support; its GPL-3.0 implementation is an oracle candidate, not reusable code. Its archive could not be retrieved during this work. The [game depot listing](https://steamdb.info/depot/254921/) identifies retail VAS files but is not a downloadable test corpus. No compatible implementation was located.

This is a read-only game format (#1310); no public muxer or encoder is promised. The demuxer preserves the compressed frame bytes without interpreting the pictures. No signature exists, so use the extension or the typed reader, not a byte-only magic match.

## Container layout

The documented header has 16 bytes, followed by one 32-bit frame offset per frame and, for palette mode 1, 768 bytes of palette data. The reader interprets the integer fields as little-endian and the offsets as absolute byte positions (these interpretations need real-file confirmation).

| Offset | Field |
| --- | --- |
| 0 | uint16 palette mode: 0 external, 1 embedded |
| 2 | uint16 frame count |
| 4 | Four undocumented bytes |
| 8 | uint16 width |
| 10 | uint16 height |
| 12 | Four undocumented bytes |
| 16 | Frame offset table, 4 bytes per entry |
| 16 + 4 × frame count | Embedded palette, if mode 1 |

A frame consists of four VGA plane records. Each record starts with an eight-byte header: two bytes coded size, two bytes decoded size, two one-byte fill indices, two bytes compression method. The documentation does not resolve whether coded size includes the header, or whether the offset table has padding. Packet windows therefore use the index rather than interpreting the plane size. The final window extends to EOF. A minimum of 32 bytes per indexed frame is required for the four headers.

The single stream has codec id `vas` (library tag `VAS `), 8-bit indexed pictures and the declared dimensions/count. Embedded palette bytes are kept unchanged as codec private data; mode 0 leaves this empty. The fixed header is preserved as container private data. No time base, frame rate or keyframe status is asserted: the unknown header fields and compressed contents must not be interpreted without evidence. Packet timestamps remain unset; index order is playback order.

The documented coding modes are byte-coded runs/literals (method 0, upper two bits select operation, remaining bits encode count minus one) and 16-bit skip/XOR deltas (method 1, one operation bit and fifteen count bits). Method 0 operation values 0 through 3 denote explicit repeat, first fill, second fill and literal respectively. A separate plane-code primitive accepts an exact coded payload and caller-sized destination, independent of the container header and palette. Method 0 writes the destination completely; method 1 uses the previous plane already held in the destination (bit 15 clear skips, set XORs; little-endian opcodes and this polarity are the documented operation order interpreted as 0/1, not independently verified). Each operation must fit its input and output and the payload must cover the destination exactly. Invalid lengths are refused; unknown method numbers are refused by name. Callers must discard a destination after an error.

The size convention, exact plane placement, palette component interpretation, external palette naming and delta details still require independent confirmation before registering a picture decoder. No mid-stream palette or audio layout is documented; neither is invented.

## Observable behavior

- Given a VAS with a mode-1 palette and ordered offsets, when opened, then its single stream retains the palette, geometry and frame count, and lazy packet enumeration returns the exact indexed windows in order.
- Given a mode-0 VAS, when opened, then no synthetic palette is supplied and the compressed frames remain accessible.
- Given an unknown palette mode, zero geometry, incomplete header/index/palette, overlapping or backwards offsets, or an indexed frame shorter than the four plane headers, when the relevant structure is read, then a named exception is raised. Complete prior packets remain accessible if a later indexed frame is truncated. Truncation inside a final frame that still has at least 32 bytes cannot be detected by the index alone.
- Given an exact method-0 payload, when the plane primitive is called, then explicit runs, both fill runs and literals reconstruct the expected indices. Given a previous plane and a method-1 payload, then skips preserve bytes and XOR operations update them. Missing operands, overruns, incomplete output and unknown methods are refused.
- Given arbitrary bytes, when probed without an extension, then the reader does not claim a magic signature. Given a valid file named .vas, the extension-based registry route can read its stream.

## Verification

Constructed fixtures test the structural contract only, not retail compatibility. Run `na_game_tool -f vas infile out.avi` with genuine game assets and associated .256 palettes to establish pixel, frame timing, packet bounds and palette behavior before adding picture decoding. No oracle output has been captured. Viewer playback, saving and conversion are not verified; muxing is intentionally unsupported.

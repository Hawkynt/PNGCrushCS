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

The single stream has codec id `vas` (library tag `VAS `), 8-bit indexed pictures and the declared dimensions/count. Embedded palette bytes are kept unchanged as codec private data; mode 0 leaves this empty. The fixed header is preserved as container private data. No time base or frame rate is asserted: the unknown header fields must not be interpreted without evidence. A structurally complete packet with all four methods equal to 0 can be flagged as an intra frame. Packet timestamps remain unset; index order is playback order.

The documented coding modes are byte-coded runs/literals (method 0, upper two bits select operation, remaining bits encode count minus one) and 16-bit skip/XOR deltas (method 1, one operation bit and fifteen count bits). Method 0 operation values 0 through 3 denote explicit repeat, first fill, second fill and literal respectively. A separate plane-code primitive accepts an exact coded payload and caller-sized destination, independent of the container header and palette. Method 0 writes the destination completely; method 1 uses the previous plane already held in the destination (bit 15 clear skips, set XORs; little-endian opcodes and this polarity are the documented operation order interpreted as 0/1, not independently verified). Each operation must fit its input and output and the payload must cover the destination exactly. Invalid lengths are refused; unknown method numbers are refused by name. Callers must discard a destination after an error.

## Supported picture subset

The decoder implements the documented plane records as four consecutive eight-byte headers each followed by exactly the stated data size in bytes. Width must be divisible by four; each decoded size must equal width / 4 × height and fit in uint16. Standard VGA byte-plane addressing places byte i of plane p at linear pixel 4 × i + p. The decoder requires an all-intra initial picture, maintains four previous planes, and returns independent indexed8 pictures. It refuses trailing bytes, unknown methods, inconsistent decoded lengths and missing reference pictures. A failed frame does not change the previous picture.

The palette interpretation is the standard VGA six-bit RGB DAC (see [VGA addressing](https://en.wikipedia.org/wiki/Mode_13h) and [VGA palette layout](https://moddingwiki.shikadi.net/wiki/Westwood_WSA_Format) for analogous hardware palette storage); channels above 63 are refused rather than silently interpreted as another variant. Exact VAS palette scaling, plane size convention, placement and delta details have not been independently confirmed. This is a conservative supported subset, not a claim of full retail compatibility.

The [retail file listing](https://steamdb.info/depot/254921/) contains CAST.VAS/CAST.256, PORT.VAS/PORT.256 and other same-stem pairs, with 768-byte palette files. For mode 0, the file reader accepts an exact same-stem .256 companion when present; a caller can explicitly supply other palette bytes. The self-contained representation inserts the palette after the index, changes the mode to 1 and increases all absolute offsets by 768. Missing companions leave demux available but decoding refuses the missing palette. Mode 1 never looks for a companion. No automatic mapping to differently named game palettes is inferred.

No mid-stream palette or audio layout is documented; neither is invented. Because the stream states no clock, the viewer plays and exports it at its general 25 fps default for unclocked streams; that is a viewer setting, not a rate claimed by the file. The viewer opens a VAS through `VideoFormatRegistry.ReadFile`, which calls `VasContainer.ReadSelfContained`, so a same-stem .256 companion is applied there as well.

## Observable behavior

- Given a VAS with a mode-1 palette and ordered offsets, when opened, then its single stream retains the palette, geometry and frame count, and lazy packet enumeration returns the exact indexed windows in order.
- Given a mode-0 VAS, when opened, then no synthetic palette is supplied and the compressed frames remain accessible.
- Given an unknown palette mode, zero geometry, incomplete header/index/palette, overlapping or backwards offsets, or an indexed frame shorter than the four plane headers, when the relevant structure is read, then a named exception is raised. Complete prior packets remain accessible if a later indexed frame is truncated. Truncation inside a final frame that still has at least 32 bytes cannot be detected by the index alone.
- Given an exact method-0 payload, when the plane primitive is called, then explicit runs, both fill runs and literals reconstruct the expected indices. Given a previous plane and a method-1 payload, then skips preserve bytes and XOR operations update them. Missing operands, overruns, incomplete output and unknown methods are refused.
- Given arbitrary bytes, when probed without an extension, then the reader does not claim a magic signature. Given a valid file named .vas, the extension-based registry route can read its stream and the viewer can select the reader without relying on a byte-only magic.

## Verification

Constructed fixtures test the structural and supported picture contracts only, not retail compatibility. Run `na_game_tool -f vas infile out.avi` with genuine game assets and associated .256 palettes to establish pixel, frame timing, packet bounds and palette behavior before claiming full picture compatibility. No oracle output has been captured. The opt-in conformance fixture uses VAS_SAMPLES (directory of accessible game files with required palettes), NA_GAME_TOOL (path to the 0.6.0 executable) and the existing FFMPEG setting or PATH lookup. It compares AVI stream geometry, frame count and RGB24 pixels for all samples. It reports inconclusive when the tools or corpus are absent. Constructed viewer opening and conversion are covered by tests, but real-file playback and conversion are not yet verified; muxing is intentionally unsupported.

# Zpng (`.zpng`)

Christopher A. Taylor's "better than PNG" experiment: a per-row delta filter, a colour split
borrowed from BCIF, then Zstandard.

## Sources

- **Rung 1**: `zpng.cpp`/`zpng.h` of catid/Zpng (BSD-3-Clause), commit `ead281b`, converted. No
  written specification exists; the reference code is the format. See `THIRD-PARTY-NOTICE.Zpng.txt`.
- Oracle: a 24-line harness around `ZPNG_Compress`/`ZPNG_Decompress` (`enc W H C BPC in out`,
  `dec in out` printing `W H C BPC`), built against the repository's vendored zstd.

## Layout

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 2 | magic `F8 FB` (little-endian `0xFBF8`) |
| 2 | 2 | width, little-endian |
| 4 | 2 | height, little-endian |
| 6 | 1 | channels, 1..4 |
| 7 | 1 | bytes per channel, 1..2 |
| 8 | … | one Zstandard frame of `width × height × channels × bytesPerChannel` bytes |

Filter, applied before compression and undone after it:

- Every row is delta-coded against the pixel to its left (the first pixel of a row against zero).
- For 3 or 4 **bytes** per pixel (8-bit RGB / RGBA) the deltas are split into planes with BCIF's
  GB-RG transform: `Y = B`, `U = G − B`, `V = G − R`, then alpha; all Y bytes come first, then U,
  then V, then A.
- Any other pixel size stays interleaved, delta-coded per byte.
- 16-bit samples are stored in the machine's order of the encoder; the reference only runs on
  little-endian machines, so they are read as little-endian and exposed big-endian
  (`Gray16`, `GrayAlpha32`, `Rgb48`, `Rgba64`).

## Detection and refusals

Detected by the magic **and** a valid header **and** the Zstandard frame magic at offset 8.
Refused: channels outside 1..4, bytes per channel outside 1..2, zero width or height, a
decompressed size the payload could not reach (> 32768 × payload, checked before allocating),
a frame that inflates to more or fewer bytes than the header states. The reference decoder
zero-fills a short frame; this reader refuses it instead.

## Writing

8-bit gray / gray+alpha / RGB / RGBA and their 16-bit forms are written as they are; any other
pixel format is converted to RGBA 8. Zstandard level 1, as the reference.

## Verified

Ten synthetic pictures (all 8 channel × depth combinations, and two 64×48 gradients) encoded by
the reference decode identically here, and the reference decodes this writer's output to the
same samples (test with `ZPNG_TOOL`). No real-world `.zpng` files exist outside the project's
own tests.

## Not verified

- Files written on a big-endian machine (the reference has never been built for one).

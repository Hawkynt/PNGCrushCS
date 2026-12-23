# Naive Image Format (NIE, `.nie`)

## Sources

- **Rung 3**: Wuffs' `doc/spec/nie-spec.md` (Nigel Tao), version 1 — the normative text. No
  licence-compatible implementation is simpler to take than the 16-byte header itself.
- Oracles: Wuffs' `test/data` files (`crude-flag.nie`, `49.{bn4,bn8,bp4,bp8}.nie`)
  and Deark 1.7.3's `nie` module.

## Layout

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | magic `6E C3 AF 45` ("nïE") |
| 4 | 1 | version, `FF` |
| 5 | 1 | `'b'` (BGRA order) |
| 6 | 1 | `'n'` non-premultiplied or `'p'` premultiplied |
| 7 | 1 | `'4'` 8-bit or `'8'` 16-bit (little-endian) samples |
| 8 | 4 | width, little-endian, high bit clear |
| 12 | 4 | height, little-endian, high bit clear |
| 16 | … | `width × height` pixels, B, G, R, A |

Bytes 4..15 are shared with NIA (`Formats/Nia`).

## History

Until this change the reader took byte 4 as a configuration letter (`'b'`, `'p'`, `'B'`, `'P'`)
and ignored bytes 5..7, so it refused every real NIE file and wrote files no other reader
accepts. The four configurations are now named by `NiePixelConfig` (values 0..3) and the 12
bytes are parsed by `NieConfiguration`, which NIA shares.

## Refusals

Version other than `FF`; second byte other than `'b'` (or the draft `'r'`, see below); third or
fourth byte outside the lists above; a width or height with the high bit set; a payload shorter
than the header promises (checked before allocating).

The draft specification Deark and abydos follow allowed `'r'` (RGBA order); such files are read
with red and blue swapped back and are always rewritten as `'b'`.

## Verified

The specification's example file decodes as it describes and rewrites byte for byte. Wuffs'
`49.bn4.nie` equals Deark's conversion of it, and is exactly the high bytes of `49.bn8.nie` (tests
with `NIA_CORPUS`, Deark on PATH). Wuffs' `49.png` is not a pixel-exact copy of those files
(channels differ by up to 78 and five alpha values by 255), so it is not used as an oracle.

## Not verified

Premultiplied files are un-premultiplied with truncation; Deark rounds, so results may differ
from Deark's by one step in translucent pixels.

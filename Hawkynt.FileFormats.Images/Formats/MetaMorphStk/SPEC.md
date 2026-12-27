# MetaMorph stack (`.stk`)

Universal Imaging's (now Molecular Devices') MetaMorph keeps a stack of planes in one TIFF directory. A plain TIFF
reader sees the first plane only. Issue #730.

## Sources

* Rung 1: tifffile 2026.12.12 (BSD-3-Clause): `UIC_TAGS`, `read_uic1tag` … `read_uic4tag`, `read_uic_tag`,
  `read_uic_property`, `julian_datetime`, `series_stk`. Notice in `THIRD-PARTY-NOTICE.tifffile.txt`.
* Rung 2, description only: Bio-Formats `MetamorphReader` (GPL) for where the planes lie when StripOffsets lists the
  strips of every plane.
* MetaMorph's own STK description (2005/2006) exists but is not distributable; it was not used.

## Layout

A little-endian classic TIFF (`II*\0`). The first directory carries the usual tags of one uncompressed plane and four
private tags. Their field is always an offset, whatever type and count would make of it:

| Tag | Type | Count | Points at |
|-----|------|-------|-----------|
| 33628 UIC1 | LONG | tags | pairs of (32-bit tag number, 32-bit value or offset) |
| 33629 UIC2 | RATIONAL | planes | 6 × 32-bit a plane: Z distance numerator, denominator, Julian day created, ms created, day modified, ms modified |
| 33630 UIC3 | RATIONAL | planes | 2 × 32-bit a plane: wavelength numerator, denominator (optional) |
| 33631 UIC4 | LONG | planes | (16-bit tag number, value in place) … until tag number 0 (optional) |

The count of UIC2 is the number of planes (1 without UIC2). The image description holds the description of each plane,
separated by zero bytes.

### Planes

Plane `p` follows plane 0: each strip of plane 0 at its offset plus `p` times the size of a plane. Where StripOffsets
lists `strips per plane × planes` offsets, plane `p` takes its own. The planes are uncompressed; a compressed stack is
refused.

### MetaMorph tags

The tag numbers 0 to 65 and their layouts are tifffile's table (`MetaMorphStkTag`). A UIC1 value is the value itself
for whole numbers and an offset to it for everything else; in UIC4 every value stands in place. Layouts:

* integer: 4 bytes; fraction: 2 × 32-bit; date: Julian day and ms after midnight.
* text: 32-bit length, then that many bytes, the last not part of the text.
* property (`ImageProperty`): length byte and name, 32-bit flags, a type byte, then a fraction (type 1) or a length
  byte and text.
* per plane: 16 bytes of x and y fractions (`StagePosition`, `CameraChipOffset`), 8 bytes of a fraction
  (`AbsoluteZ`), 4 bytes (`AbsoluteZValid`), a text each (`StageLabel`).
* `Gamma`, `GammaRed`, `GammaGreen`, `GammaBlue`: 4 bytes elsewhere; `CameraBin`: 8 bytes elsewhere;
  `UserLutTable`: 768 bytes.

As in tifffile, in a stack of more than one plane the UIC1 tags 28, 29, 37, 40 and 41 are passed over (MetaMorph puts
them in UIC4), and a UIC1 value whose offset lies below 8 is not read. A UIC4 tag overrides the UIC1 tag of the same
number. Julian days convert as MetaMorph counts them: tifffile's Meeus conversion of the day after.

## Picture

Every plane is an image. 8 and 16 bits are shown as they are (signed samples moved up by half the range, white-is-zero
inverted), floating-point samples as they are; 32-bit whole numbers are spread over 16 bits between the lowest and the
highest of the stack.

## Writer

One directory: width, length, bits, no compression, photometric, the plane descriptions, one strip for plane 0, samples
per pixel, rows per strip, byte count, planar configuration, sample format (when not unsigned), then UIC1, UIC2, UIC3
and UIC4. UIC3 and UIC4 are always written: Bio-Formats takes a TIFF for a MetaMorph stack only when it has UIC1, UIC3
and UIC4, and takes the count of UIC4 as the number of planes. A plane without a wavelength gets 0/1. The planes follow one another after the tags. `PlaneProperty` (49), an offset into data this model
does not hold, is not written.

From pictures: 8-bit grey stays 8-bit, deeper grey 16-bit; colour becomes RGB of 8 or 16 bits; floating-point
becomes 32-bit floating-point. UIC2 gets a Z distance of 0/1 and 1 January 1970 for each plane.

# Husqvarna Viking SHV embroidery

Issue #1098. Read only.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `ShvReader.py` and `EmbThreadShv.py` (43 threads,
  copied exactly). See `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 on the EmbroidePy SHV samples and Embroidermodder's test file.

## Layout (big-endian)

An 86-byte ASCII banner (one of "Embroidery disk created using software licensed from Viking",
"This Design was created with the Wings" or "This is an SHV format embroidery file"), a name of a
length byte plus that many characters, the preview width and height bytes, four bytes and a
monochrome preview of `(height + 1) / 2 × width` bytes, the colour count, 18 bytes, and per colour
14 bytes: a 32-bit stitch count and a chart index (taken modulo the 43-thread chart, as pyembroidery
does) among padding. The records start two bytes before the table's end: two-byte records, a signed
X and Y step. `80 01` starts jumping with a 16-bit X and Y move, `80 02` stops jumping, `80 03` does
nothing. Colour changes are not stored: a thread changes when its stitch count is used up.

## Behaviour

- The stitch list is pyembroidery's, Y as stored. Detected by the banner (priority 190).
- Refused: no banner, an empty colour table, a name, colour table or jump cut short by the end of the
  file.
- No writer: pyembroidery and libembroidery write no SHV, and the stitch-count bookkeeping and
  preview have no checked description.

## Verification

- Stitch lists and threads of three samples equal pyembroidery's (captured fixtures), and live.

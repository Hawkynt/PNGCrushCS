# Sprite Master (DOS, Frederick P. Sexton Jr., 1991)

## Evidence

Rung 3, from the [original distribution](http://cd.textfiles.com/psl/pslmonthly25/words/dos/gr_draw/spr_mast.zip)
(shareware, all rights reserved; nothing from it is in this repository). Its README.DOC says drawings are VGA
320 × 200 × 256 and that sprites are saved "in compressed format" with "compression used when possible"; SPR-MSTR.DOC
says loading a sprite first looks for an `.ARY` palette of the same name. The coding below was recovered from the five
sample sprites: it decodes GIRLPIC (stored), CLOWN, DRAGON and 3DFRED to exactly the array size their header states and
to the intended drawings, and re-encoding the decoded arrays gives back all four compressed files byte for byte. No
compatible source or specification exists; the [format catalogue](http://fileformats.archiveteam.org/wiki/Sprite_Master)
only names the program.

## Sprite (.SPR)

All integers are unsigned little-endian. A sprite is a QuickBASIC `GET` array for SCREEN 13, behind one word:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 2 | 0 for a stored sprite; otherwise the array size in words, (4 + width × height + 2) / 2 |
| 2 | 2 | Width in bits, eight per pixel |
| 4 | 2 | Height in pixels |
| 6 | width × height | Palette indices, rows top to bottom |
| … | 2 | A zero word ending the array |

A stored sprite is exactly those bytes (GIRLPIC: 320 × 200, 64,008 bytes). A compressed sprite keeps the first word and
encodes everything after it, header included, as one run-length stream: every byte is copied; when a byte equals the
byte before it, the next byte is a count and the pair stands for that many copies in total (2–255), and the byte after
a count is never taken as the second of a pair. The writer emits runs greedily, longest first and at most 255, which is
how every sample was written.

Width is 1–320 pixels and height 1–200 (the SCREEN 13 raster). An odd pixel count would leave half a word; no sample
has one, so the writer pads the array with one zero byte before the closing word and the word count includes it — a
hypothesis until the program confirms it.

3D45S's stream ends 153 bytes before the array size its header states, at a packet boundary, and the program's own
encoder gives exactly that stream from the shorter array, so the file is as Sprite Master wrote it. The reader fills
what is missing with zeros, as the program's zero-filled array would show, and keeps the count so the file writes back
identically. A stream that ends inside a packet, decodes past the stated size, or leaves bytes over is refused.

## Palette (.ARY)

Not an image: exactly 768 bytes, 256 RGB triples of six-bit VGA DAC values (0–63). Display expands them by bit
replication; writing keeps the top six bits of each 8-bit channel. Reading a sprite by name takes the same-stem `.ARY`,
else `SHADE.ARY` in the same folder (DOS spelling is case-insensitive); a present but malformed palette is an error.
Without one the indices show as a grey ramp, which is not a claim about Sprite Master's own default. Writing by name
puts the `.ARY` beside the `.SPR`.

## Observable behaviour

- Given each original sample, when decoded, then it has the header's size and the indices the recovered coding gives
  (`SpriteMasterSampleTests`, from `SPRITEMASTER_SAMPLES`), and writes back byte for byte.
- Given a picture of at most 256 colours, when written, then the smaller of stored and compressed is chosen and reading
  it back gives every index and colour; full-colour pictures are reduced to 256 colours and six bits a channel.
- Given an invalid geometry, a broken stored length or trailer, a truncated or overrunning stream, or a malformed
  palette, when read, then an InvalidDataException is raised.
- Given other `.spr` formats or a PNG, JPEG or BMP renamed to `.spr`, when detected, then Sprite Master does not claim it.

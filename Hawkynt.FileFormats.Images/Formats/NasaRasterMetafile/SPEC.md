# NASA Raster Metafile (`.rm`)

The raster format of NASA Langley's Raster Metafile Translator (RMT), later written by Tecplot as animation frames.
Issue #732.

## Sources

* Rung 3: NASA-TM-102588, "Raster Metafile and Raster Metafile Translator", September 1989 (NTRS 19900008850):
  Appendix A.1 (header), A.2 (opcodes), A.3 (colour table maps), Appendix B (skeleton writer), section 12.2.3 (byte
  order). No implementation, no open reader and no sample file were found, so everything here is derived from that
  document and checked only against files laid out from it.

## Layout

The file is a sequence of 512-byte (256-word) records holding 16-bit opcodes: the top four bits are the opcode, the low
twelve its data.

### Header record

Each image starts with a record of 128 32-bit words:

| Word | Meaning |
|------|---------|
| 1 | header opcode (HDR, a 32-bit opcode) |
| 2 | X resolution |
| 3 | Y resolution |
| 4 | 1 colour table, 0 intensity |
| 5 | 1 colour, 0 black and white |
| 6 | bits per colour table entry (8, 10 or 12) |
| 7 | channels, at most 16 (3 for an RGB intensity image) |
| 8 | intensity: bits per pixel; colour table: length of the table as a power of two (Appendix B: 3 means 8 entries) |
| 9–24 | background colour number or intensity of each channel |
| 25–128 | reserved |

### Opcodes

| Tag | Name | Data |
|-----|------|------|
| 0 | RL | run length 1–4095; an I or COL follows |
| 1 | PD | one pixel: an intensity or a colour number |
| 2 | I | intensity of the run |
| 3 | COL | colour number of the run |
| 4 | SF | start of a channel; first opcode of a record |
| 5 | LDY | that many lines of background |
| 6 | EL | end of line |
| 7 | EF | end of the channel; the rest of the record is ignored |
| 8, 9 | reserved | |
| A | AD | application data; first opcode of a record, the whole record is ignored |
| B | MAP | next colour table value |
| C | CON | high twelve bits of a 24-bit value; the next opcode carries the low twelve |
| D | LDX | run of that many background pixels |
| E000 | HDR | start of an image |
| FFFF | NOP | ignored; filler |

A colour table image has one channel of colour numbers. Its table is a run of MAP values: all red entries, then all
green, then all blue (A.3); a black-and-white table has one run. A map value fills the low 8, 10 or 12 bits of the MAP
data. An intensity image has one channel per separation, each its own SF … EF; an RGB image has three.

## Hypotheses (marked in the code)

The TM does not settle these; they are the reading taken here.

* Byte order: the RMT was defined on a VAX and swaps on every other host (12.2.3), so files are little-endian: 16-bit
  opcodes and 32-bit header words. The HDR opcode's 32 bits are read as the 16-bit word `E000` followed by a zero word.
  A file that starts with `E0 00` instead is read as big-endian throughout.
* The colour table follows the header in its own record(s), before the first SF.
* The first line of a channel is the top one. A line that ends early is filled with background, so are lines missing
  before EF.
* Run lengths and LDX/LDY counts may carry a CON prefix like any other data.

## Limits

Lines and channels that are missing are background, so a header alone could state any size. The samples of all images
together (width x height x channels) may be at most 1024 for each byte of the file, the yield of a full run, or 2^24
if that is more; beyond that the file is refused.

## Picture

Every image is a frame. Colour table images are drawn through their table, intensity images as grey (one channel) or
RGB (three; with other counts the first channel is shown as grey). Values up to 8 bits are shown at 8 bits, deeper
ones at 16; a colour table entry of 10 or 12 bits is scaled to 16.

## Writer

An intensity image of 8 bits per pixel, grey (one channel) or RGB (three), or, from an indexed picture of up to 256
colours, a colour table image with an 8-bit table. The header record, then for a colour table its MAP values padded
with NOP to the end of the record, then each channel from SF in a record of its own: per line, runs as RL + I (or
COL), single pixels as PD, then EL; finally EF and NOP to the end of the record. Several frames follow one another.

# WinMiPS / IRIS PIC (`.pic`)

The picture format of Christian Buil's astronomy programs WinMiPS and its successor IRIS: a header of 290 bytes, then
16-bit samples. Issue #742.

## Sources

* No published specification. IRIS and WinMiPS are freeware without source.
* Rung 2, description only: Siril (GPL-3.0-or-later) `src/io/image_formats_internal.c`, `_pic_read_header` and
  `readpic`. Siril reads PIC but does not write it.
* Oracle: XnView's NConvert (proprietary freeware, format `winm`) reads PIC and writes 8-bit pictures.
* Sample: `m51.pic` as found among dexvert's samples (from the IRIS distribution); its licence is not stated, so it is
  not committed. Set `WINMIPS_CORPUS` to a folder holding it as `m51 (1).pic` to run the check against it.

## Header (little-endian)

| Offset | Size | Field |
|--------|------|-------|
| 0 | 4 | magic `0x012231FC` (`FC 31 22 01`) |
| 68 | 2 | width |
| 70 | 2 | height |
| 80 | 12 | six 16-bit words: a window (x1, y1, x2, y2), then x and y binning |
| 92 | 2 | planes: 1 grey, 3 RGB |
| 94 | 10 | date of the observation, text |
| 104 | 12 | time of the observation, text |
| 118 | 2 | high display threshold |
| 120 | 2 | low display threshold |

Nothing else is known. The IRIS sample holds `.` at 4–35 and 58–67, the words 16, 3, 1, 1 at 72–79, and blanks at
131–289 with a zero byte at 210; the writer puts the same there in new files and keeps what a read file holds.

## Samples

From offset 290: `width × height` 16-bit little-endian samples per plane, plane after plane (all red, then all green,
then all blue). IRIS is said to keep values from 0 to 32767 as signed numbers, but Siril reads samples and thresholds as
unsigned, and NConvert shows a sample of -300 as white above a threshold of 3000, so they are read as unsigned here.
Every word of the header is unsigned in Siril's `pic_struct`.

Rows: Siril takes the first row of the file as the bottom one, as in FITS, and so does this reader. NConvert shows it at
the top. The IRIS sample of M51 is north-up (NGC 5195 above M51) only with the first row at the bottom.

## Picture

16-bit grey or RGB. Where the high threshold is above the low one, the samples between them are spread over 0 to 65535
and clamped, as NConvert spreads them over 0 to 255 (`(v - low) * 255 / (high - low)`, truncated, clamped). Otherwise
the samples are shown as they are. `Samples` holds the numbers.

## Writer

Writes the header and the samples. A file that was read is written back byte for byte. From a picture: grey stays one
plane, colour becomes three; samples are written as they are, with thresholds 0 and 255 for 8-bit pictures and 0 and
65535 for deeper ones, so pictures come back unchanged.

NConvert reads grey pictures only: it refuses three planes and fails on equal thresholds. So the RGB layout rests on
Siril's reader alone.

# Princeton Instruments SPE

Teledyne Princeton Instruments' WinView/WinSpec (SPE 2.x) and LightField (SPE 3.0) files of CCD frames.
Source: *SPE 3.0 File Format Specification*, 4411-0140 Issue 4 (2019), with its Appendix A for the
SPE 2.x header. All numbers are little-endian.

## Layout

| Part | Offset | Size |
|---|---|---|
| Header | 0 | 4100 bytes |
| Frames | 4100 | `count` × frame `stride` |
| XML footer (3.0) | `xml_footer_offset` | to the end of the file |

## Header fields used

| Field | Offset | Type | Use |
|---|---|---|---|
| `xDimDet` | 6 | 16u | = xdim (legacy) |
| `yDimDet` | 18 | 16u | = ydim (legacy) |
| `date` | 20 | 10 chars | `ddMmmyyyy` |
| `noscan` | 34 | 16s | -1 (legacy) |
| `xdim` | 42 | 16u | frame width |
| `datatype` | 108 | 16s | see below |
| `ExperimentTimeLocal` / `UTC` | 172 / 179 | 7 chars | `hhmmss` |
| `Comments` | 200 | 5 × 80 chars | |
| `ydim` | 656 | 16u | frame height |
| `scramble` | 658 | 16s | 1 (legacy) |
| `lnoscan` | 664 | 32s | -1 (legacy) |
| `xml_footer_offset` | 678 | 64u | 3.0 only |
| `NumFrames` | 1446 | 32s | frame count |
| `file_header_ver` | 1992 | 32f | ≥ 3 means a footer |
| `WinView_id` | 2996 | 32s | 0x01234567 (legacy) |
| `lastvalue` | 4098 | 16s | 0x5555 (legacy) |

## Datatypes (Table 4, Table 6)

| Value | Type | `pixelFormat` |
|---|---|---|
| 0 | 32f | MonochromeFloating32 |
| 1 | 32s | (2.x only) |
| 2 | 16s | (2.x only) |
| 3 | 16u | MonochromeUnsigned16 |
| 5 | 64f | (2.x only) |
| 6 | 8u | (2.x only); spexread reads it as 8s, Appendix A does not list it |
| 8 | 32u | MonochromeUnsigned32 |

## SPE 2.x

One region per frame: `xdim` × `ydim` pixels, raster order, frames one after the other from 4100.
`NumFrames` is sometimes wrong; the frames that fit in the file count (imageio does the same).

## SPE 3.0 footer

UTF-8 XML, root `SpeFormat version="3.0"` in namespace `http://www.princetoninstruments.com/spe/2009`.
`DataFormat/DataBlock[@type="Frame"]` has `count`, `pixelFormat`, `size`, `stride`; its
`DataBlock[@type="Region"]` children have `count` (1), `width`, `height`, `size`, `stride`.
Region `size` = width × height × pixel size; region sizes add up to the frame `size`; the frame
`stride` adds 8 bytes per piece of frame metadata (time stamps, frame tracking number, gate and
modulation tracking, Int64 or Double) after the regions. Region *r* of frame *f* starts at
4100 + *f* × frame stride + the strides of the regions before *r*.

## What this package does

- Reads both versions; every region of every frame is a page. Metadata after frames is kept in
  `Data`, the footer verbatim, the header verbatim.
- Writes SPE 3.0 with the legacy fields of Table 3 for 16u, 32u and 32f, and SPE 2.x (version 2.5)
  for the types only 2.x has. A kept footer is written back as it is while it still describes the
  frames; otherwise its `DataFormat` is replaced. A new footer carries `Calibrations` with a
  `SensorInformation` and a `SensorMapping` per region, as LightField writes them.
- No signature: detected by the legacy fields (`WinView_id` and a known datatype with sizes) or by a
  3.0 footer, else by the `.spe` extension.

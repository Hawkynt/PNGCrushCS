# Minolta RD-175 raw (MDC)

Issue #614. The managed registration reads captures. Authoring takes the three original CCD planes and a capture header as explicit inputs.

## Sources

- Rung 1: LibRaw `minolta_rd175_load_raw` (`src/decoders/decoders_dcraw.cpp`) and the size-table entry
  `{1138688, 1534, 986, 0, 0, 0, 0, 0, 0x61, 0, 0, "Minolta", "RD175", 513}` (`src/metadata/identify.cpp`),
  LGPL-2.1 or CDDL-1.0 (LGPL taken). Converted; see THIRD-PARTY-NOTICE.MinoltaRd175.txt.
- No Minolta documentation exists; nothing on Just Solve.

## LibRaw mosaic projection

- LibRaw and the managed reader identify the camera by the 1,138,688-byte file length.
  The managed reader excludes JPEG, PNG and BMP signatures at that length.
- The current mosaic projection starts at byte 513 and reads 1481 windows of 768 bytes.
  It reports the first 513 bytes via `MinoltaRd175File.Header`. The physical row layout
  below places byte 512 in the first CCD row and uses all 1482 rows.
- Rows come in boxes of 82 (`box = row / 82`). Each stored row lands on mosaic row
  `row % 82 * 12 + (box < 12 ? box | 1 : (box - 12) * 2)`, except stored rows 1476 (mosaic row 984),
  1478 and 1480 (both 985; 1478 is treated as a red/blue row), and 1477 and 1479, which are skipped.
- Odd boxes below 12 come from the red/blue CCD: the samples go to alternate mosaic rows column by column,
  the columns between them are the sum of their two neighbours, and columns 1 and 1533 are filled from
  samples 1 and 765. All other rows are green and fill every second column.
- Every value is doubled (the sum of two 8-bit samples and a doubled sample share a 9-bit scale): the
  result is a 1534x986 mosaic with filter pattern GRBG (LibRaw `0x61616161`), white level 510, black 0.

## Refused

- Any other length (truncated, padded or foreign data) — checked before allocating.

## Verification

- The public sample `Minolta/RD 175/M001.MDC` from raw.pixls.us (not committed; licence unclear) was
  compared locally with LibRaw 0.22.3 `unprocessed_raw -T`: all 1,512,524 samples equal. The SHA-256 of
  LibRaw's samples is committed in the test, which runs when `MDC_SAMPLES` names a folder holding the file.
- Synthetic files check the row placement, the red/blue interpolation and the special rows.

## Physical MDC authoring

A complete file is 1,138,688 bytes. A 512-byte header is followed immediately
by 1,482 physical rows of 768 unsigned 8-bit samples each, with no row padding
or separate trailing record. Keep the whole header when rewriting captured
data. Minolta's Windows list viewer classifies an MDC buffer when the first two
bytes are zero. This marker is weak on its own. Use it with the exact native
file length for the authoring profile.

Require three 768 × 494 sample planes in Minolta's row-selector order,
numbered 0, 1 and 2 below. Coordinates start at zero. For source row
`y < 492`, set `q = floor(y/6)` and `r = y mod 6`. Each box contains
82 physical rows. The packed row index is `82*box + q`.

| Selector plane | Box for rows 0–491 | Packed indices for rows 492, 493 | Projected channels in the regular boxes |
| --- | --- | --- | --- |
| 0 | `2*r` | 1476, 1477 | Green |
| 1 | `12+r` | 1480, 1481 | Green |
| 2 | `2*r+1` | 1478, 1479 | Red and blue |

Write column `x` at file byte `512 + 768*packedRow + x`, for
`0 <= x < 768`. This permutation uses every packed row once, including
the final physical green row at byte `0x115d00`. LibRaw's first-column
shift and final-row selection belong to its mosaic projection. A writer
requires the complete source planes, including samples that are lost
in that projection or in the developed RGB image.

The same Minolta software identifies a full capture as the source for a
1528 × 1146 developed image. The low-resolution card read takes the first
126,464 bytes of that capture (512 bytes and two 82-row boxes) and reports
324 × 247 in its corresponding buffer mode. This is a prefix requested
by the vendor, with the same starting header; no separate compressed or
short MDC file dialect was established.

The [Minolta TWAIN manual](https://www.konicaminoltasupport.com/fileadmin/camera_minolta/manuals/cam_software/os2753e.pdf#page=19)
documents native copying of MDC files from the camera card and the display
of shutter speed, aperture and date. The [public reference card image](https://archive.org/details/rd175_202211)
has a separate 32 KiB `MDC.CTL` file in the FAT16 root. The relationship
of these settings to MDC header bytes remains open. Preserve the full header
as opaque bytes. A blank header passed the isolated classification and
row routines, so it is useful for synthetic tests. It has no demonstrated
camera identity, exposure values or full Grabber application acceptance.
Rendering also needs separate verification of model-specific tone and
color correction.

## Independent authoring checks

Rung 2 for the native physical layout. Use the archived
[Minolta RD-175 Windows 2.0 distribution](https://archive.org/details/rd-17520-e).
The selected `RD17520E.EXE` has SHA-256
`db4ee5c091908306011bf278f71e8a0b3e0d4c5251f3bfff7ce2ead7bbce8641`.
Extract the self-extracting ZIP, the InstallShield setup cabinet and the
inner InstallShield data cabinet. `RD175ListView.exe` has SHA-256
`226c18ca40746a6f020e43a6537212616e4b43b4aca9d6f4b6d6280f880390e2`.
Headless Ghidra locates the classifier at image address `0x0042da90`.
REA with Ghidra 12.1.4 independently identifies the physical row selector at
`0x0043f290`.
The original classifier and row selector were run on an isolated
32-bit harness. The card interface in `RD175Usd.dll` at `0x10007240`
independently corroborates the full and prefix read lengths.

For the original
[`RAW_MINOLTA_RD175.MDC`](https://www.rawsamples.ch/raws/minolta/RAW_MINOLTA_RD175.MDC),
the native routines located all 1,482 rows. Serializing them with the
original header reproduced SHA-256
`b8ccf94644cb19964bde089fb373c2fde2519ebaaef22f5d03324083ca13e8a7`.
The original header SHA-256 is
`30cd96d25f12e8ea04ed29d3592297dbf75f979284b642b4c36fd1553c6fac85`.

For fresh test planes use `(37*p + 23*y + 19*x + (x*y) mod 91) mod 256`,
where `p` is the selector plane. With either the original 512-byte header
or a zero-filled header the original code recognizes the expected dimensions
and gives back all three source planes exactly. LibRaw 0.22.3 recognizes both
as Minolta RD175 and produces the same 1534 × 986 mosaic. Compare its
little-endian unsigned 16-bit samples with the mosaic hash below.

| Fixture | SHA-256 |
| --- | --- |
| Original header, fresh planes | `788e868242de677a0a2f3a0e724f1a2d95b0737e94e433cc2416e31e2d6de01d` |
| Zero-filled header, fresh planes | `01a1919ff1574cd499f1cd3e0db8776343f41f8b8417ece1610d3e608d196060` |
| LibRaw mosaic, either header | `4e8d17fded89b6e1addd969a53af0d2e5a77a10a411eee4acb3e15b7537484fc` |

Given a native header and all three source planes, writing and reading via
the native row selector must recover all 1,138,176 sample bytes. Given a
captured file with valid geometry, separating header and planes and packing
them must reproduce every byte, including the final physical row. Given
a missing plane, a short header or any row other than 768 bytes, reject
the write before emitting an MDC.

# Minolta RD-175 raw (MDC)

Issue #614. Read-only: the issue puts the writer out of scope, and a three-CCD capture cannot be
made from an RGB picture without inventing the interpolated red/blue columns.

## Sources

- Rung 1: LibRaw `minolta_rd175_load_raw` (`src/decoders/decoders_dcraw.cpp`) and the size-table entry
  `{1138688, 1534, 986, 0, 0, 0, 0, 0, 0x61, 0, 0, "Minolta", "RD175", 513}` (`src/metadata/identify.cpp`),
  LGPL-2.1 or CDDL-1.0 (LGPL taken). Converted; see THIRD-PARTY-NOTICE.MinoltaRd175.txt.
- No Minolta documentation exists; nothing on Just Solve.

## Layout

- No signature. LibRaw identifies the camera by the file length, 1,138,688 bytes, and so does this reader.
  A JPEG, PNG or BMP of that length is not claimed.
- Bytes 0–512: unknown (kept verbatim on `MinoltaRd175File.Header`).
- From byte 513: 1481 rows of 768 unsigned 8-bit samples. The 767 bytes after them are ignored.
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

## Not verified

- The meaning of the 513-byte header and of the trailing 767 bytes.
- Rendering uses the shared demosaic without a camera colour matrix (LibRaw has none for the RD-175 either).

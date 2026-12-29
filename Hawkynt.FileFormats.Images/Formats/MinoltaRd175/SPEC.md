# Minolta RD-175 raw (MDC)

Issue #614 tracks the reader. A lossless structured writer uses the three original CCD sample streams and the original metadata regions.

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


## Structured writing profile

The file contains 513 header bytes, 1,481 stored rows of 768 bytes each,
and 767 tail bytes in that order. The sensor payload is 1,137,408 bytes
and the whole file is 1,138,688 bytes. Each sample is unsigned and one
byte wide. No alignment, TIFF header, checksum, offset table or separate
row prefix occurs between these three regions. Preserve the bytes of
all rows, including rows 1,477 and 1,479 that do not contribute to
LibRaw's displayed mosaic. The structured input retains the entire
header and tail as opaque fields until their meanings are established.
A writer receiving separate CCD arrays needs the original storage order
and the two unused rows as part of that input. The mosaic is a derived
view with interpolation and cannot cover those original fields.

Given a file split into these fixed regions, when serialized without edits,
then every original byte is reproduced. Given CCD rows authored directly,
when serialized with exactly 513 header and 767 tail bytes, then LibRaw
recognizes and unpacks the complete sensor geometry. Reject wrong region
lengths before emitting any bytes. Use the same metadata regions when
editing only the raw sensor payload. Editing individual metadata fields,
or generating camera-specific calibration from scratch, requires the
original application or original reference files describing those bytes.

### Authored sensor vectors

For row `r` and column `c`, write
`(7*c + 13*r + 11*floor(r/82)) mod 256`. For the first vector, header
byte `i` is `(17 + 3*i) mod 256` and tail byte `i` is
`(254 - 3*i) mod 256`. For the second vector, XOR every header byte by
`55` and every tail byte by `aa`, using hexadecimal masks. The two file
SHA-256 values are
`c83c0454ccd3506514482ebf204ce0e63cfd332b80ec3e432e80a2fa3c157f6a` and
`5e6c78a753b5226d7465f3b44ba084f4783610dc6f00e35fc26aedc3b047fa73`.

LibRaw 0.22.3 `unprocessed_raw -T` opens both as 1534 × 986 and emits
identical 3,026,424-byte TIFF files with SHA-256
`143433f91e6bbaac4912bab904a2771859a02953b591fe541a01119e65a3a18c`.
This verifies the structured sensor layout and shows that these opaque
regions do not change this oracle's reconstructed samples. It does not
assign semantics to the opaque bytes.

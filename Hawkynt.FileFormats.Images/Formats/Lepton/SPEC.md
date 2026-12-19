# Dropbox Lepton (`.lep`)

Issue #564. Read and write. Lepton recompresses a baseline or progressive JPEG losslessly: it keeps
the JPEG's headers in a zlib stream and codes the DCT coefficients with an adaptive binary
arithmetic coder, about 22 % smaller. Decompressing gives back the original JPEG **byte for byte**.

Reading restores that JPEG (`LeptonFile.JpegBytes`, or `LeptonReader.ToJpegBytes` without
decoding the picture) and decodes the picture with this package's JPEG reader. Writing compresses
`JpegBytes`; a `LeptonFile` made from pixels first becomes a baseline JPEG through the JPEG writer.
`LeptonWriter.FromJpegBytes` compresses any JPEG file directly.

## Provenance

- **Rung 1, converted:** [lepton_jpeg_rust](https://github.com/microsoft/lepton_jpeg_rust)
  (Microsoft, Apache-2.0), commit `ce95840`. Container, multiplexer, model, predictors, IDCT,
  tables, JPEG scan parser and byte-exact scan writer. See `THIRD-PARTY-NOTICE.Lepton.txt`.
- **Rung 1, second reference:** [dropbox/lepton](https://github.com/dropbox/lepton) (Apache-2.0),
  commit `f34c7f4`, the original C++ encoder whose files the Rust port reads.
- **Oracle:** `lepton_jpeg_util` built from the same lepton_jpeg_rust commit. Its `images` folder
  (Apache-2.0) is the corpus; `tiny` and `colorswap` are embedded in the tests.

## Layout

```
offset  size
0       2     CF 84                     magic
2       1     01                        version
3       1     'Z' baseline | 'X' progressive
4       1     partition count (informational; the HH record is authoritative)
5       3     reserved
8       12    'M' 'S' u32 uncompressed header size, flags, encoder version, u32 git revision
              (otherwise u32 git revision and 8 reserved bytes: Dropbox C++ encoder)
20      4     u32 LE size of the original JPEG
24      4     u32 LE size of the zlib header that follows
28      n     zlib stream of records
28+n    3     'CMP'
        ...   packets: byte m, partition = m & 15; m < 16: u16 LE (length - 1) follows;
              otherwise length = 1024 << 2 * ((m >> 4) & 3)
end-4   4     u32 LE size of the whole .lep file
```

Flags (only when bit 7 is set): bit 0 the DC estimate uses 16-bit arithmetic, bit 1 the
advanced edge prediction does. A file without the `MS` block is read with both on, as
lepton_jpeg_rust does.

Records of the zlib header, in any order after the first:

| Record | Content |
|--------|---------|
| `HDR` u32 n, n bytes | the JPEG's marker segments after SOI: everything but the entropy-coded scans and the trailing data |
| `P0D` u8 | the bit value the JPEG pads its scans with |
| `HH` u8 k, k x 16 bytes | per partition: u16 first luma block row, u32 output bytes, overhang byte, overhang bit count, 3 x i16 last DC, 2 unused |
| `CRS` u32 n, n x u32 | restart markers per scan |
| `FRS` u32 n, n bytes | restart markers the C++ encoder found after the last interval |
| `GRB` u32 n, n bytes | trailing data after the scans (EOI and anything behind it) |
| `EEE` 7 x u32 | where a truncated JPEG ends: component, band, successive approximation, block position per component |

Coefficients are coded per 8x8 block in luma row order: the count of non-zero coefficients
in the 7x7 interior, the interior (exponent, sign, residual), the first row and column with an
IDCT-based edge prediction, then DC against a prediction from the neighbours' edge pixels.
Every context is a two-count `Branch` driving a VP8 boolean coder.

## Verification

- Decoding: all 44 `.lep` files in lepton_jpeg_rust's `images` folder that have a matching JPEG
  restore it byte for byte (baseline, progressive, 1-8 partitions, restart markers, trailing
  data and garbage, truncated files, `FRS`, encoder-55 truncation, 16- and 32-bit arithmetic).
  `t.lep`, whose JPEG is not in the folder, restores the same 5,661,632 bytes lepton_jpeg_util does.
- Encoding: the 27 JPEGs lepton_jpeg_rust's own tests compress all compress here, and
  lepton_jpeg_util restores every one of the resulting files to the original byte for byte.
  The coded stream after the zlib header is identical to lepton_jpeg_util's with `--threads 1`.
- The JPEGs its tests refuse to compress (`half_scan`, `narrowrst`, `nofsync`,
  `nonoptimalprogressive`, `zeros_in_dqt_tables`) and `arithmetic`/`fourcolorchannels` are refused.
- The corpus check is `LeptonCorpusTests`, run with `LEPTON_CORPUS` pointing at the folder.
  The unit tests embed `tiny` and `colorswap` and the hashes of lepton_jpeg_util's coded streams.

## What this implementation does

- Reads every partition count (1 to 16), baseline and progressive files, restart markers,
  trailing data, truncated JPEGs (`EEE`), `FRS` restart errors, and the 0.5.5 encoder's
  truncation quirk (encoder version 55).
- Writes one partition, the `MS` block with flags `0x83` (16-bit arithmetic, as lepton_jpeg_rust
  writes), encoder version 0 and revision 0. The writer decodes its own output and refuses
  the JPEG if it does not come back byte for byte. The zlib stream is .NET's, so the bytes
  differ from lepton_jpeg_util's, but each decoder restores the other's files.
- Partitions are decoded one after another; the reference uses threads. The output is the same.

## Refused

By name, with `NotSupportedException`:

- Lepton versions other than 1, the `PGR` record (data before SOI).
- JPEGs that are arithmetic-coded (SOF9-11, SOF13-15), lossless (SOF3), hierarchical (SOF5-7),
  not 8-bit, CMYK or other 4-component, sampling factors above 2.
- Writing: quantisation tables containing zero, progressive scans whose EOB runs are not
  optimal, JPEGs that do not restore exactly (for example `half_scan`, `narrowrst`,
  `nofsync` in the corpus).
Not refused, but not detectable: files that do not record their predictor arithmetic (no
flagged `MS` block). Dropbox's SSE build and current lepton_jpeg_rust use 16-bit arithmetic,
which is the default. Dropbox's **scalar** build used 32-bit, and early lepton_jpeg_rust
releases a 32-bit DC estimate only; their files decode wrongly (or fail) unless the caller
passes `LeptonArithmetic.ThirtyTwoBit` or `ThirtyTwoBitDcEstimate` to
`LeptonReader.ToJpegBytes`. lepton_jpeg_util has the same switches (`--useleptonscalar`,
`--use32bitdc`).

Limits, checked before allocating: original JPEG at most 128 MiB, zlib header at most twice
that plus 1 MiB, coefficient storage at most 256 MiB, at most 4096 scans, and no more coded
blocks than the JPEG's size could hold.

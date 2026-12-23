# BTPC, Binary Tree Predictive Coding (`.btpc`, `.btp`)

Issue #543 (with APT, which is a separate format and not covered here). Read and write. BTPC 5
is John A. Robinson's 2003 lossless/lossy codec for photos and graphics.

## Provenance

- **Rung 1, converted:** BTPC 5 (`btpc5.tar.gz`, J. A. Robinson, IJG-style licence: free use,
  keep the "Patents and Copyright" section, state changes). Converted: `compact.cpp/.h`,
  `decode.cpp`, `encode.cpp`, `macro.cpp`, `order.h`, `btpc.h` and `pca_rgb` of `colmap.cpp`.
  `THIRD-PARTY-NOTICE.Btpc.txt` carries that section unaltered and lists the changes.
- **Oracle:** the package's `cbtpc` and `dbtpc`, built locally with its makefile.

## Layout

```
"btpc 5.a" <type> "\n" <rows> "\n" <cols> "\n"      type: components (1|3), levels (6), coders (8),
                                                    colour M|G|Y|B|C, then "0" for grey
comment, NUL-terminated (at most 255 bytes read)
['Y' only: nine integers, the 15-bit fixed-point inverse colour matrix, then "\n"]
2*levels bytes: quantizer spacing per band (square, diamond) from coarsest to finest
per component: min, max bytes; then overall min, max of the coded (transformed) values
one MSB-first bit stream:
  per component: Huffman table, DPCM of the low-pass pels (every 2^levels pels)
  per level, coarsest first: 8 flagword Huffman tables (square band 0-3, diamond band 4-7),
  then per pair of square pels and their diamonds: top codes saying which children carry
  non-zero errors, the quantized errors, sign bits for values within two of the range ends,
  and ridge bits choosing a diagonal predictor
```

Colour types: `M` grey, `G` components G, R, B, `Y` principal components (lossy colour from the
reference encoder), `B`/`C` two-level grey/colour (only two values in the picture, coded as 0/1
and mapped back to each component's min/max). The picture is padded to a multiple of 64 rows
and 128 columns by repeating the last column and row.

Huffman tables: a flag (Huffman or literals), the longest code length (4 bits, at most 12), the
literal width (4 bits), the count of codes per length (8 bits each), then the symbols in
canonical order. A flagword coder may first name a frequent symbol (8 bits): then every four
symbols are announced by a 4-bit word of which are the frequent one (16 meaning two
all-frequent words), and only the others are Huffman coded.

## Writer

Lossless at quality 100 (the default for pictures from `RawImage`), quantized below. Grey and
lossless colour come out byte-identical with `cbtpc` for the tested pictures. Lossy colour is
coded as `G` with quantized G, R, B rather than the reference's `Y`; `dbtpc` decodes both.

## Deviations from the reference coder

`cbtpc`'s bit writer repeats the previous byte when asked to write zero bits on a byte
boundary (a coder whose only symbol is 0 written as 0-bit literals); `dbtpc` then misreads the
file. This writer writes nothing for zero bits, so it differs from `cbtpc` exactly where `cbtpc`
writes a broken file.

## Refused

Other versions than "btpc 5.a", component counts other than 1 and 3, level counts outside
1-9, coder counts other than 8, unknown colour types, zero quantizer spacings, Huffman tables
longer than 12 bits or with more than 256 symbols, pictures above 2^26 padded pels (checked
before allocating), and data that ends long before the picture (more than 2^20 missing bits).

## Unverified

The reader handles level counts other than 6, which the reference encoder never writes.

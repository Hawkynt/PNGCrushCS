# Brunsli (lossless JPEG repacking)

Issue #542. Brunsli (Google, 2019) repacks a JPEG file without loss: it keeps the
quantized DCT coefficients and every byte of the JPEG's framing, and replaces the
Huffman coding with context-modelled ANS and binary arithmetic coding. Unpacking
gives back the original file byte for byte. Files are about a fifth smaller.
Brunsli was the JPEG recompression in early JPEG XL drafts; the extension is `.brn`.

## Provenance

Rung 1: a C# conversion of [google/brunsli](https://github.com/google/brunsli)
(MIT), commit `c18b9625ef045b0b89ebb4439ae2339e2160df71`. The constant and context
tables are copied exactly; see THIRD-PARTY-NOTICE.Brunsli.txt for the file map.
The reference tools `cbrunsli` and `dbrunsli` built from that commit are the oracle.
Brotli is `System.IO.Compression`.

## Container

A sequence of sections in protobuf wire format. A tag byte is `tag << 3 | wiring`:
wiring 0 is a value (base-128 number), wiring 2 a section (base-128 length, then
that many bytes). Numbers take at most 9 bytes; overlong encodings are allowed,
and the reference encoder writes them to fill length fields it reserved in advance.

| Tag | Content |
|-----|---------|
| 1 | Signature `42 D2 D5 4E`, so every file starts `0A 04 42 D2 D5 4E` |
| 2 | Header: values 1 width, 2 height, 3 `version << 2 \| components - 1`, 4 sampling factors (a byte per component, `h-1` high nibble, `v-1` low) |
| 3 | Metadata: empty, one raw byte, or base-128 size and a Brotli stream (APPn, COM, tail data) |
| 4 | JPEG internals: marker order, restart interval, Huffman tables, scan headers, quant table headers, component ids, padding bits; then inter-marker bytes |
| 5 | Quantization tables, as stock indices or as a scaled IJG table plus corrections |
| 6 | Context schemes, context map, ANS histograms |
| 7 | DC coefficients |
| 8 | AC coefficients, preceded by each component's coefficient order |
| 9 | Fallback only: the original file, stored whole |

Version 1 marks a fallback file: the header is followed by section 9 only and the
original file is returned as is. Otherwise version bit 0 must be clear, bit 1
selects the newer (JPEG XL) context assignment, and only three bits are defined.
A tag may occur once; unknown sections are skipped, unknown values ignored.
Sections 7 and 8 interleave three coders in one stream of little-endian 16-bit
words: ANS (state in the first two words, must end at `0x130000`), raw bits and an
adaptive binary arithmetic coder.

Metadata shortcuts: a byte below `0x40` is a whole JFIF APP0 segment (version,
units and one of eight densities); `0x80`, `0x81`, `0x82` followed by one byte are
a stock ICC APP2, Ducky APP12 or Adobe APP14 segment differing only in that byte;
`0xD9` starts the data after EOI.

## Reading and writing

Reading decodes the sections into a model of the JPEG and serializes it again
(`BrunsliJpegSerializer`, the entropy coding half of a JPEG encoder that replays
the recorded choices). `BrunsliFile.JpegBytes` holds the result;
`BrunsliFile.ToRawImage` decodes it with the package's JPEG reader, so no DCT code
is duplicated.

Writing parses the JPEG at the entropy level (`BrunsliJpegParser`), recording what
a plain decoder throws away: padding bits, end-of-band resets, surplus zero runs
and bytes between markers. The stream is then decoded again; if it does not give
back the same bytes, or the JPEG cannot be modelled, the file is stored as a
fallback stream instead. `FromRawImage` encodes the pixels with the package's
JPEG writer first.

## Refused

- Arithmetic-coded, lossless, hierarchical and 12-bit JPEGs, more than four
  components, more than four quantization tables, sampling ratios that are not
  integral: not modelled, stored as fallback on write.
- Streams that end early, repeat a tag, have sections out of order (quantization
  and histograms need the internals, DC needs both, AC needs DC), odd-length
  coefficient sections, data after the AC section, a bad ANS end state or
  non-zero padding: `InvalidDataException`.
- Sizes: width and height must be 1..65535 and each component at most 2^21
  blocks, as in the reference. Before the coefficient planes are allocated, the
  block count must also be codable in the DC section: each block costs at least
  one arithmetic-coded bit at the most skewed probability (255/256), so more than
  2048 blocks per byte is impossible. Metadata may declare at most 256 MiB and is
  decompressed incrementally, refusing any byte beyond the declared size.

## Verification

- `testorig.jpg`, `testimgint.jpg` (restart markers) from libjpeg-turbo and
  `testimgp.jpg` (progressive) from IJG jpeg-8c, all under the IJG licence: the
  reader rebuilds exactly what `dbrunsli` rebuilds from `cbrunsli`'s files, and
  the writer produces `cbrunsli`'s files byte for byte.
- `testimgari.jpg` (arithmetic coding): the writer's fallback stream equals the
  output of the library's `BrunsliEncodeJpegBypass`, and `dbrunsli` restores it.
- A JPEG from the package's own writer: `cbrunsli` and our writer produce files
  with the same SHA-256, recorded in the tests because the tools cannot run in CI.

## Not verified

- Metadata of more than one byte is Brotli compressed at quality 6, window 18,
  as in the reference. Whether .NET's Brotli produces the same bytes as the
  brotli library `cbrunsli` links depends on the bundled library version; the
  stream is valid either way, but files with such metadata may differ from
  `cbrunsli`'s in that section.
- The experimental "groups" encoder and the streaming decoder of the reference
  are not converted; whole files are read and written at once.

# XISF, Extensible Image Serialization Format (`.xisf`)

Issue #710. Read and write. XISF is PixInsight's native format: an XML header describing one or
more images, followed by their data blocks. This package reads and writes **monolithic** XISF 1.0
units (one file). Distributed units (`.xish` headers with external blocks) are refused by name.

## Provenance

- **Rung 4, public specification:** *XISF Version 1.0 Specification*, Pleiades Astrophoto,
  revision 2 (https://pixinsight.com/doc/docs/XISF-1.0-spec/XISF-1.0-spec.html). Everything here
  follows it: the preamble, the header elements and attributes, data block locations, compression
  codecs and byte shuffling, sub-blocks, checksums, geometry, sample formats, bounds, colour spaces,
  pixel storage, properties, FITS keywords, ICC profiles, thumbnails and references.
- **Rung 2, oracle only:** libXISF (GPL-3.0) and the `xisf` Python package (sergio-dr, GPL-3.0).
  No code was taken from either. The Python package wrote five of the test files (see Verification);
  libXISF's own test files were read as samples.

No code was converted, so there is no third-party notice.

## Layout

```
"XISF0100"  uint32 LE header length  uint32 reserved      16-byte preamble
<?xml version="1.0" encoding="UTF-8"?>                    UTF-8 header, header length bytes
<xisf version="1.0" xmlns="http://www.pixinsight.com/xisf" ...>
  <Image geometry="w:h[:d...]:channels" sampleFormat="UInt16" colorSpace="Gray|RGB|CIELab"
         [bounds="lo:hi"] [pixelStorage="Planar|Normal"] [byteOrder="little|big"]
         location="attachment:pos:size | inline:base64|hex | embedded"
         [compression="codec[+sh]:uncompressed[:itemSize]"] [subblocks="c1,u1:c2,u2..."]
         [checksum="sha1|sha256|sha512|sha3-256|sha3-512:hex"]>
    <FITSKeyword name= value= comment=/>  <Property id= type= value=|location=/>
    <ICCProfile location=.../>  <Thumbnail .../>  <Reference ref="uid"/>
  </Image>
  <Metadata> <Property id="XISF:CreationTime" .../> ... </Metadata>
</xisf>
(zero padding)  attachment data blocks at their absolute positions
```

- Codecs: `zlib`, `lz4`, `lz4hc` (LZ4 block format, decoded the same), `zstd`; `+sh` asks for byte
  shuffling by the item size, applied to the whole block, the trailing partial item left as is.
  Sub-blocks are compressed separately; a sub-block whose compressed and uncompressed sizes are
  equal is stored (revision 2 lets a decoder try decoding it first, which this reader does).
- Checksums cover the block as stored (compressed). sha1, sha256 and sha512 are always checked;
  sha3-256/sha3-512 when the platform has them, otherwise refused by name.
- Samples: `UInt8/16/32/64`, `Float32/64`, `Complex32/64`, little-endian unless `byteOrder="big"`.
  Planar (the default) stores channel after channel; Normal interleaves them.
- Channels beyond the colour space's nominal count (1 for Gray, 3 for RGB) are alpha.

## Mapping to pictures

Every plane of every image (a 3-D image has one plane per index of the third axis) is one page.
UInt8 and UInt16 images without `bounds` keep their values: Gray8/Gray16, GrayAlpha16/32,
Rgb24/48, Rgba32/64. Everything else becomes GrayF32 / GrayAlphaF32 / RgbF32 / RgbaF32 normalised
by the bounds (`(v - lower) / (upper - lower)`); integer images without bounds use 0 and the type's
maximum, float images without bounds the spec's default 0:1. Complex images give the magnitude,
unscaled. The ICC profile goes to `Metadata.IccProfile`. A thumbnail that cannot be read is
dropped, not fatal: libXISF's `test.xisf` carries one whose attachment lies past the end of the file.

## Writer

One `Image` element per image (the picture plus any images already in the file), planar,
little-endian, as attachments aligned to 16 bytes after a header reserved in 4 KiB steps. The
default is `zlib+sh` with a SHA-1 checksum; `Compression` selects none, zlib, zlib+sh, zstd or
zstd+sh, and a block that does not shrink is stored raw. Float images get `bounds="0:1"`. FITS
keywords, properties (scalars as `value`, strings as text, vectors and matrices as inline Base64),
the ICC profile and the thumbnail are written back. `XISF:CreationTime` and
`XISF:CreatorApplication` are added when the unit lacks them, as the spec requires.

`FromRawImage` keeps Gray8, Gray16, GrayAlpha16/32, Rgb48, Rgba64 and the float formats; every other
format is written as Rgb24, or Rgba32 when it has alpha.

## Refused, by name

- Distributed units: `url(...)` and `path(...)` block locations.
- `CIELab` images: the spec defines the conversion only in images inside its Annex B, so it is
  not implemented.
- Compression codecs other than zlib, lz4, lz4hc and zstd; checksum algorithms other than SHA-1,
  SHA-2 and SHA-3.
- XISF versions other than 1.0; a header with a DTD (`DtdProcessing.Prohibit`).

Every size is checked before allocating: geometry products against the block length limit, an
attachment against the file, and a compressed block against the codec's best ratio (zlib 1032:1,
LZ4 255:1, zstd 32768:1) before it is inflated.

## Verification

- **xisf (Python, 1.0.1)** wrote five 7x5 test files, embedded in `XisfSamples.cs`: float32 RGB
  with zlib+sh, float64 grey uncompressed, uint16 grey with lz4 (stored raw because it did not
  shrink), uint16 grey with lz4hc+sh, uint8 RGB with zstd and Normal storage. The tests check every
  sample against the generator formula.
- **Real files:** the ten NGC3372 files of the `nebulosa` sample set (8-, 16-bit and float,
  mono and RGB, zlib/lz4/zstd with and without shuffling) and libXISF's five test files. xisf decoded
  all the NGC3372 files, `subblock-lz4hc-sh.xisf`, `test.xisf` and `test_lz4.xisf`; their sample
  SHA-256 matches this reader. libXISF's `bigendian.xisf` and `littleendian.xisf` fail in the Python
  package (a TypeError), so those two are checked only for agreement with each other.
- **Writer output:** 7x5 pictures in Gray8, Gray16, GrayF32, Rgb24, Rgb48 and Rgba32 written by this writer were read back by xisf 1.0.1: every sample matches, uncompressed and with zlib,
  zlib+sh, zstd and zstd+sh (Rgba32 as RGB with an alpha channel).

## Unverified

- PixInsight itself was not run, neither on this writer's files nor as a reader oracle.
- sha3 checksums: no sample carries one.

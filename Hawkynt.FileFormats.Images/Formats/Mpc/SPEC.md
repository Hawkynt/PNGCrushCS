# Magick Persistent Cache (`.mpc` + `.cache`)

Issue #568. Read and write. MPC is ImageMagick's own on-disk image: a text header (`.mpc`) and,
beside it, the raw pixel cache (`.cache`) exactly as that ImageMagick build holds it in memory.
ImageMagick reads the pair back without decoding anything. For the same reason it refuses a pair
written by a build with a different quantum depth, HDRI setting or interface version.

## Provenance

- **Rung 1, converted:** ImageMagick 7 (ImageMagick License, Apache-2.0 style). From
  `coders/mpc.c`: the header keys and their order, the `{...}` quoting, the `\f\n:\x1A` terminator,
  profiles, the colour map and the multi-image page alignment. From `MagickCore/version.c`:
  `GetMagickSignature`, a CRC-32 over the build's quantum depth, HDRI flag, interface version, and
  `MagickPixelCache`. From `MagickCore/pixel.c`: `ResetPixelChannelMap`, the channel order. From
  `MagickCore/cache.c`: the cache file layout. See `THIRD-PARTY-NOTICE.Mpc.txt`.
- **Oracle:** ImageMagick 7.1.2-38 Q16 HDRI (`magick`). The committed fixtures (RGBA, grey,
  PseudoClass grey, an 8-bit-depth image, a two-image list) were written by it. Their
  expected values are what it returns as 16-bit RGBA. The Integration test asks the installed
  `magick` to write a cache of its own, takes the build from that file's `magick-signature`, and
  has it read a pair written here for that build; it is inconclusive on a build not written
  here. Because a cache is only readable by the build that wrote it, the format makes no
  `[VerifiedBy]` claim: no single ImageMagick reads every file this writes.

## Layout

Header (Latin-1 text, `key=value` pairs separated by whitespace, values with spaces in `{}`):

```
id=MagickPixelCache magick-signature=<crc> class=DirectClass|PseudoClass colors=<n>
alpha-trait=Undefined|Blend|... number-channels=<n> number-meta-channels=<n> ...
columns=<w> rows=<h> depth=<d> colorspace=<cs> ... <properties>
\f\n:\x1A
[profiles: big-endian length + bytes, one per profile= key]
[PseudoClass: colour map, colors x RGB at 1, 2 or 4 bytes big-endian]
```

A second image's header follows directly after the first image's colour map.

Cache: for each image, width x height pixels, each pixel `number-channels` samples interleaved,
in the build's quantum type, little-endian (HDRI: float32; Q16: uint16; Q8: byte). Channel order:
colour (1 for Gray/LinearGray, 3 otherwise), black (CMYK), alpha (when alpha-trait is not
Undefined), index (PseudoClass), then meta channels. Each image after the first starts at
`offset + length + 4096 - length % 4096`. The last image is not padded.

## Builds

The signature identifies the build. The reader tries Q8 and Q16, HDRI on and off, interface
versions 6 to 10, and the optional `sizeof(ChannelType)` word. It decodes whatever matches. The writer always
writes the default build of current ImageMagick: Q16 HDRI, interface 10 (`762599890`).

## Mapping to pictures

- sRGB, RGB, Gray, LinearGray and CMYK images. CMYK is turned into RGB.
- HDRI builds give `GrayF32`, `GrayAlphaF32`, `RgbF32` or `RgbaF32`, normalised by the quantum
  range and not clamped. Q16 builds give 16-bit formats. Q8 builds give 8-bit formats.
- RGB and LinearGray are marked linear. The others are marked sRGB.
- Writer: grey or sRGB DirectClass, with alpha when the picture has it. Depth 8 for 8-bit
  pictures, otherwise 16.

## Detection and companions

The signature is `id=MagickPixelCache` at offset 0. The cache is a companion file: `FromFile` reads
`<name>.cache` next to `<name>.mpc`, and `WriteCompanions` writes it. `FromSpan` on the header alone
parses it and then refuses, because there are no pixels without the cache.

## Refused

- Other colour spaces (Lab, YCbCr, XYZ and others), with their name in the message.
- A signature no known build produces.
- A channel count that does not match the header's own traits.
- A cache shorter than the header states.

## Unverified

- Q8, non-HDRI Q16 and interface versions other than 10. The reader handles them from the sources,
  but only Q16 HDRI interface 10 was available to produce files.

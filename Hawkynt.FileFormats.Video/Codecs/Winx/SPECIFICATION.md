# Winnov WINX — recovered bitstream subset (#1506)

## Identity and provenance

- `WINX` (Winnov Video 2) is distinct from `WNV1`. Its coded picture is YUY2 (8-bit 4:2:2), arranged in 8×8 tiles, with a skip flag whose reference semantics still need to be established.
- [Konstantin Shishkov, November 2023, A look at Winnov WINX](https://codecs.multimedia.cx/2023/11/a-look-at-winnov-winx/) is a reverse-engineering report; [MultimediaWiki, Winnow Video, WINX section](https://wiki.multimedia.cx/index.php/Winnow_Video#Winnov_Video_2_(FOURCC:_WINX)) supplies the detailed symbol grammar. These are related sources, not two independent oracles.
- [Sample directory](https://samples.ffmpeg.org/V-codecs/WINX/) lists `winx-codec.avi`, a checksum and a note identifying `wnvwinx.dll`. [MPlayer's codec configuration](https://fossies.org/linux/MPlayer/etc/codecs.conf) identifies the VfW extended driver and BGR32/BGR24/BGR15 output. It does not specify their conversion arithmetic.
- Sourcing rung 4: the published reverse-engineering description is used for factual syntax only; no compatible decoder or vendor bitstream specification was located. The proprietary binary (rung 2) has not been executed or disassembled, and no vendor code or binary is redistributed. FFmpeg's WNV1 decoder is not a WINX implementation.

## Known wire syntax

Bits are consumed low bit first within each byte. There is no separate frame header in the published description. At a tile boundary read one bit:

| Flag | Following bits | Meaning |
| --- | --- | --- |
| 0 | none | skipped tile |
| 1 | unsigned four-bit mode 1 | coded tile: codebook delta scale 16, escape payload 5 bits |
| 1 | unsigned four-bit mode 3 | coded tile: codebook delta scale 32, escape payload 6 bits |
| 1 | unsigned four-bit mode 15 | end of stream |

No other mode is documented. Refuse it rather than assign it an interpretation.

The delta prefix grammar in **consumption order** (not integer display order):

- A zero bit represents zero.
- For magnitude n = 1..7, read n one bits, one zero bit, then a sign bit (0 positive, 1 negative).
- Eight consecutive ones represent the escape. Consume the mode-specific raw field; retain its bits without assigning signedness or scaling.
- A non-escape value is the signed magnitude multiplied by the mode's scale. It is to be applied to a previous value of the same component, whose initial value and reset rules are not described.

The syntax helper reads and emits only individual tile headers and delta tokens. A raw escape field is represented as an unsigned wire value, not as a reconstructed numerical delta. It is **not** a frame parser or a registered encoder/decoder. Callers must supply the current tile mode and know where the next header begins.

## Observable behavior / test plan

- Given a byte whose low five bits encode a documented tile header, when reading it, then report skip, mode 1, mode 3 or end, and consume exactly one or five bits.
- Given every codebook symbol in either coded mode, when reading it, then return its signed scaled delta and consume its exact prefix length.
- Given an escape followed by a mode-width raw field, when reading it, then preserve all raw bits; when emitting it, then reproduce the exact bytes and allow a following token to start mid-byte.
- Given an unsupported mode, a non-representable scaled delta, a raw field outside its mode's range or a truncated token, then refuse explicitly; never read/write beyond the supplied span.
- Given a bitstream token writer and the independent literal vectors in the tests, when writing a header or delta, then match the stated low-bit-first bytes, rather than relying solely on a writer/reader round trip.

Synthetic vectors test the published syntax, not the vendor's picture reconstruction.

## Reproducing the external oracle

The archive provides [one AVI](https://samples.ffmpeg.org/V-codecs/WINX/winx-codec.avi) with published [MD5](https://samples.ffmpeg.org/V-codecs/WINX/md5sum) `6cbab3e7e435800927b1a2dd85385b28`. The [sample note](https://samples.ffmpeg.org/V-codecs/WINX/winx.txt) names the decoder. The binary is listed in the [historical driver archive](https://samples.ffmpeg.org/drivers32/newcodecpack/). It is proprietary; obtain it separately, record its SHA-256, and operate it in an isolated 32-bit test environment. Do not add it to the managed library or redistribute it in fixtures.

MPlayer 1.5's [codec configuration](https://fossies.org/linux/MPlayer/etc/codecs.conf) identifies decoder `winx` (driver `vfwex`, FourCC `WINX`, output BGR32/BGR24/BGR15). Use `-vc winx` to select this decoder explicitly, rather than allowing a fallback. For exact reference bytes, prefer a VfW capture harness that requests BGR24 and records the decoder's output before any player conversion, scaling, filtering or frame dropping.

Capture these facts before attempting frame reconstruction:

1. Verify the AVI checksum; preserve the video stream's complete format block, packet bytes, sequence, flags and timestamps. Do not synthesize private data.
2. Record the negotiated output format, dimensions, stride, orientation, codec version and return status for each decode. Normalize BGR24 to tightly packed top-down rows without modifying color values. Retain the original metadata and per-frame SHA-256.
3. Decode the sample sequentially, then restart independently at each advertised keyframe. Compare against the sequential output at the same packet position; record empty/repeat packets separately.
4. Starting from a known-good coded frame, vary one token, tile flag or mode at a time; compare the changed output pixels with the unchanged reference. Probe the raw fields at zero, sign boundary and maximum; examine predictor resets across rows, components, tiles and frames. Establish overflow and clipping from measured results rather than assuming byte wrapping.
5. Keep original packet bytes and expected decoded bytes for minimized legal examples. Only after these comparisons establish the picture grammar should tests require exact frame output or writer interoperability.

The archive listing, sample note and published checksum were inspected; the AVI download and vendor execution were unavailable. No checksum of a locally acquired AVI or DLL and no frame comparison is claimed.

## Not established; required before frame support

The description does not settle tile scan order and partial-edge handling; component interleave within the tile; predictor initialization, lifetime and reset; escape arithmetic; overflow/clipping; skip references and keyframe rules; packet padding/termination and empty packet semantics; AVI private header/bit depth conventions and any MOV sample entry; vendor YUY2-to-BGR rounding. Do not infer these from the different WNV1 format or advertise frame support using synthetic round trips.

Recover these facts against the actual WINX corpus and an independently operated vendor VfW decoder. Preserve captured expected YUY2 or BGR output, packet/frame metadata and provenance (DLL version/hash, output layout). Compare every frame and keyframe restart, exercise corrupt/truncated packets and construct independently decoded encoded streams before adding registry entries, container mappings, encoder verification or viewer integration. Keep issue #1506 in the missing-format ledger until those gates are met.

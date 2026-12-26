# REDCODE RAW decoding (#1554)

## Scope

`RedcodeVideoDecoder` decodes the RED ONE generation of REDCODE, the one R3D files with a RED1 header carry. Later generations are refused by name: RED2 files (DRAGON, EPIC, WEAPON and later) carry frames that are not JPEG 2000 and whose syntax is not public, and the DCT generation from KOMODO on is described only by RED's marketing paper. There is no encoder: what a RED decoder (the R3D SDK) expects beyond a JPEG 2000 codestream, such as the content of RED's `uuid` box and the component semantics, is not established, and no RED tool was available to read a written frame.

## Sources

* Rung 4/5 measurement on samples.ffmpeg.org `r3d/build#12_4k-ColorDots-T8-1-21-1.R3D`: every REDV packet after the 12-byte atom prefix is a complete JP2 file (`jP  `, `ftyp jp2 `, `jp2h` with `ihdr` and an enumerated `colr`, a RED `uuid` box, `jp2c` of length zero, zero padding after EOC up to the atom's 512-byte alignment). `ihdr` states height before width. The codestream: four unsigned twelve-bit components at half the sensor resolution (2048x1152 for the 4K sensor), irreversible 9/7, no multiple-component transform, CPRL, two layers, five decomposition levels, two tiles of 2048x576 and 128x32 code-blocks, as SIZ and COD state them; the decoder does not depend on those choices.
* Rung 1: ISO/IEC 15444-1 through this repository's JPEG 2000 decoder (`Hawkynt.FileFormats.Images`, `Jp2CodestreamDecoder`).
* Rung 2, description only: libredcode by Peter Schlaile (Blender 2.49 `extern/libredcode`, GPL-2.0, written "solely by looking at some R3D files"). Its `debayer.c` reads the four components as Y1, Cb, Cr, Y2 with Cb and Cr centred on 2048 and full scale ±2048 standing for ±4096 against the twelve-bit greens, and places Y1 and Y2 on the main diagonal of each 2x2 cell. No code was taken.
* Rung 3 context: RED's "Benefits & Evolution of REDCODE RAW" (wavelet before KOMODO, DCT after) and patent application US20190124302A1 (green-average subtraction). The patent model does not fit the RED ONE data and is not used.

## Behaviour

* Given a REDV packet that is a JP2 file with four unsigned twelve-bit components, `TryDecodeComponents` returns the four planes as coded, the DC level shift undone and clamped to 0..4095. Boxes may have length 0 (to the end) or 64-bit lengths; trailing zero bytes after EOC are ignored. The image header must agree with SIZ; origins must be zero; planes are limited to 4096 on each axis and 4 Mi samples, checked before anything is allocated.
* `TryDecode` builds a twelve-bit GRBG `Cfa16` mosaic of twice the plane size: the first component at the top-left site, the fourth at the bottom-right, red at the top-right as the cell's mean green (rounded half up) plus twice (third component - 2048), blue at the bottom-left likewise from the second component, each clamped to 0..4095. Its metadata says the reconstruction is experimental. Which off-diagonal site is red, the black level and the transfer curve (the samples are coded values, not linear light) are not established.
* Given a packet that is not a JP2 file, refuse with `NotSupportedException` naming the later generations. Given a malformed box, image header, SIZ or codestream, refuse with `InvalidDataException`; given other component counts, precisions or subsampling, refuse with `NotSupportedException`. An empty packet yields no picture.

## Verification

* Synthetic fixture (`Tests/.../Formats/R3d/Fixtures/redcode-synthetic.jp2`): four 64x32 twelve-bit planes coded by OpenJPEG 2.5.4 `opj_compress -F 64,32,4,12,u -I -mct 0 -p CPRL -r 16,8 -t 32,32 -n 4 -b 16,16`, with the planes `opj_decompress` 2.5.4 returns for the bare codestream committed beside it; this decoder agrees within one level (9/7 is evaluated in floating point), and with the original planes within seven. Given the JP2 file rather than the codestream, `opj_decompress` alters three of the four planes (a colour conversion prompted by the sRGB `colr` box); FFmpeg 9.1's native `yuva444p16le` output agrees with the codestream decode. This decoder ignores `colr`.
* Camera clip (local, not committed; `R3D_ORACLE_SAMPLE`): the first frame of `build#12_4k-ColorDots-T8-1-21-1.R3D` against FFmpeg 9.1's r3d demuxer and jpeg2000 decoder (`rgba64le`, samples shifted left four), maximum difference stated in the test.
* Not verified: anything after the planes. No RED SDK or REDline output was available to compare a developed picture with.

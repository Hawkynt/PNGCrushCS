# Sinar raw (STI)

Issue #616. Sinar's CaptureShop writes `.sti` files for its digital backs: a TIFF with an RGB preview and
a CFA directory holding one exposure (one-shot) or four (four-shot, the sensor moved by one photosite
between shots). The managed registration reads this image. The authoring profile below covers one-shot and four-shot STI.

## Sources

- Rung 1: LibRaw 0.22 (LGPL-2.1 / CDDL-1.0): `src/decoders/load_mfbacks.cpp`
  (`sinar_4shot_load_raw`: shot order, shifts and colour slots) and `src/metadata/tiff.cpp` (tags
  50454/50455: the last `Neutral r g b` line gives the camera multipliers). Converted; see
  THIRD-PARTY-NOTICE.SinarSti.txt.

## Layout

TIFF in either byte order. IFD0: preview, Make `Sinar…`, Model. The CFA directory (IFD1 in the sample):

| Tag | Value |
| --- | --- |
| PhotometricInterpretation | 32803 (CFA) |
| BitsPerSample | 16 (14 used; white 0x3FFF) |
| Compression | 1 |
| TileWidth / TileLength | the whole frame |
| TileOffsets | 1 (one-shot) or 4 (four-shot) frames |
| CFARepeatPatternDim / CFAPattern | 2x2; GRBG in the sample (fallback when absent) |
| Orientation | applied to the developed picture (3, 6, 8) |

Private ASCII tags 50454/50455 hold CaptureShop settings, one per line; `Neutral r g b …` gives the
white balance, normalised to green.

## Four-shot merge

Shot s (0–3) is offset by (s & 1) columns and (s >> 1 & 1) rows; the sample at sensor (row, col) goes
to pixel (row − rowshift, col − colshift), slot `(row & 1) * 3 ^ (~col & 1)` of four (R, G, B, G2), as
LibRaw does. Pages: the merged picture (greens averaged), then each shot's mosaic.

## Detection

Content: a non-DNG TIFF with Make starting `Sinar` and a CFA directory as above, at priority 20.

## Refused

- Other makes, DNGs, CFA directories that are compressed, not 16-bit, or stored in other than 1 or 4
  frame-sized tiles.
- A frame running past the end of the file (checked before allocating).

## Unverified

- Native CaptureShop four-shot specimens remain to be checked. Fresh four-shot files were tested against the independent LibRaw decoder.
- `.cs1` (CaptureShop 1.x, PSD-based multi-shot) — neither a sample nor an open implementation found.
- Black level: none is stored; 0 is used, as LibRaw does for this sample.

## Verification

`Tomatio_03.sti` (public sample; read locally from `STI_SAMPLES`, not committed): one-shot 4992x6668,
big-endian, orientation 3; its mosaic's SHA-256 equals LibRaw 0.22.3's `raw_image`, and the white
balance equals LibRaw's as-shot multipliers (1.354516, 1, 1.242928).

## Structured authoring

Use a classic TIFF header with the chosen file byte order. Add an RGB preview as IFD0 and one full-sensor CFA directory as IFD1. Store the TIFF Make, Model and capture time as ASCII, and orientation as the CFA directory's TIFF SHORT. The preview can use an ordinary RGB strip and its own dimensions. Give each exposure one full-image tile with row-major unsigned words, using the TIFF file byte order. Set TileWidth and TileLength to the unrotated sensor width and height. Set TileOffsets to the absolute byte positions in exposure order and TileByteCounts to the complete byte size of each exposure. A single LONG fits in the IFD entry, while four LONGs require an offset to a vector. Set Compression=1, photometric CFA=32803, SamplesPerPixel=1 and BitsPerSample=16. Pass through the four CFA pattern bytes and the 2 × 2 dimension tag. The verified GRBG profile uses 14 significant bits in each word. Check all tile lengths and rebuild their offsets when metadata or previews change.

For a genuine four-shot file require all four original exposures. Map them in phase order `(0,0), (1,0), (0,1), (1,1)`. The first through fourth physical mosaics and the four-slot composite are five distinct decoding outputs. The RGB rendering combines the two green slots. The composite is missing shifted samples at the bottom and right edges, so its rendering cannot be used to reconstruct four original planes. Keep these raw photosite origins independent of TIFF orientation.

Preserve unrelated TIFF tags, optional metadata directories, preview encoding and the entire native private-text blocks in a structural rewrite. In the verified independent reader the last correctly formatted `Neutral` line in a block supplies the three raw channel multipliers. With 50454 in IFD0 and 50455 in IFD1, the later block supplied the final values. The test replacing the final line in IFD1 with `Neutral 2.5 1.25 0.5 0 0 0 0` yielded raw multipliers `2.5, 1.25, 0.5` and the same sensor data. The normalized values are `2, 1, 0.4`. Keep unrelated settings lines, original separators and trailing NUL bytes when editing that line. Exposure calibration, color profiles and other private fields remain opaque unless a specific field's meaning is established.

## Independently decoded fixtures

The test files use a 96 × 80 mosaic with exposure s starting at zero. At coordinate (x,y) write `(100+(s+1)*731+13*x+29*y+(x*y)%57) & 0x3FFF`. Set Make to `Sinar AG`, Model to `Sinarback eVolution 75`, preview size to 2 × 2 with twelve channel bytes 0 through 11, and TIFF DateTime to `2026:12:30 10:34:12`. The one-shot files have orientation 3 and the four-shot files orientation 6. Write private text with final `Neutral 1.5 1.25 1.0 0 0 0 0` in both directories. LibRaw reported the correct orientations and multipliers in both TIFF byte orders.

| Fixture | Bytes | File SHA-256 |
| --- | ---: | --- |
| Little-endian one-shot | 15930 | `c2e3e041a0c891b0dc3314d7ca254659ce6b8291f904dabbaddeb07530b2b101` |
| Big-endian one-shot | 15930 | `20c71f6e46d7b2b988d8631a8ffcaf6fe14d08f12b40279eb226fbb03a837df3` |
| Little-endian four-shot | 62042 | `77706526228acfffbce7809b0a2215390c35760366257f5a10002a239e480014` |
| Big-endian four-shot | 62042 | `e78f88ee64976c6037adfbf859c7c97fb4ae2f19b3906de680e726da022a459c` |

LibRaw 0.22.3 decoded the four-shot files with `shot_select=0` to the expected 96 × 80 four-slot composite. The SHA-256 of little-endian words in R, G, B, G2 order is `0d82bcd4f98de940dcb50f080883a73bcc845d85da31eb02cd611f60cf33978f`. With `shot_select=1..4` it recovered each exposure sample for sample, with these hashes in order.

- `9837eb0f7474011e124c39bb27862f374aee928f997875dfcbae6c1756b19dca`
- `b3ecb0fc326d1205caeec01690040e1156140fa032cc9262fd66e741f25b01e3`
- `670fa297284dc59f95132c4718303612f7ec5dc6c83f532b664522fa79bea106`
- `e8e6e96052e0970ede35e8bac1df76fde5836bd3ddb326cf40170efb2e6b21cf`

The first exposure hash is also the one-shot hash. Verify with `LibRaw.unpack()`, comparing `raw_image` for one exposure or `color4_image` for the composite. Extending the same TIFF tile vector to sixteen produced a LibRaw corruption diagnostic and incorrect samples in both byte orders. A native sixteen-shot STI specimen and original CaptureShop are needed to define that profile. [LibRaw multi-shot loader](https://github.com/LibRaw/LibRaw/blob/0.22.3/src/decoders/load_mfbacks.cpp) [Sinar multi-shot support report](https://www.libraw.org/node/2296).

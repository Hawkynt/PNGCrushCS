# Samsung SRW sensor decoding

SRW is TIFF with Make SAMSUNG and a single sensor strip. The sensor is a Bayer mosaic, not the embedded JPEG. Do not claim ordinary TIFFs, DNGs or foreign pictures as SRW. Use the existing CameraRaw registry, sensor model and renderer; SRW encoding is explicitly out of scope in #603 (the generic CameraRaw writer is not a Samsung sensor encoder).

## Compression and limits

| TIFF Compression | Payload | Sample depth |
| --- | --- | --- |
| 32769 | Uncompressed LSB packed or little-endian 16-bit words, according to strip size | 12/14 |
| 32770, no tag 40976 | Uncompressed, MSB for 12-bit except NX20/NX200/NX210/NX1000/NX1100 (LSB); LSB for 14-bit | 12/14 |
| 32770, tag 40976 | V0; tag is one LONG pointing to height little-endian row offsets relative to the strip | 12/14 |
| 32772 | V1 prefix-coded differences, MSB byte order | 12 |
| 32773 | V2 adaptive block differences, MSB within little-endian 32-bit words | 12/14 |

V0 permits widths 16–5546 and heights up to 3714; V1 widths divisible by 32 up to 5664 and even heights up to 3714; V2 widths divisible by 16 up to 6496 and heights up to 4336. Uncompressed dimensions are limited to 5632 × 3720. V0 and V2 use MSB within little-endian words. V0 resets four differential lengths per row (7 for first two, 4 otherwise); each 16-sample block signals vertical or horizontal prediction and four two-bit length updates (unchanged, +1, -1, absolute four-bit length). Signed two's-complement differences arrive even samples then odd; horizontal baseline is 128 or preceding block's respective parity; vertical even samples predict row-1 and odd row-2. Swap the off-diagonal samples in every 2×2 cell after decoding. V1 uses the RawSpeed ordered prefix lengths and differential categories; JPEG-style sign extension, with separate running parity predictors seeded from the first two samples two rows above (zero in first two rows).

V2 begins with a 16-byte header: version 16, image format 4, depth minus one 4, coding unit 4, ratio 4, width 16, height 16, tile width 16, reserved 4, flags 4, overlap 8, reserved 8, increment 8, reserved 2, initial value 14. The header dimensions/depth must match TIFF. Flags 1/2/4 select skip-bit omission, simplified motion and scale omission respectively. Rows start at 16-byte boundaries. Each block of 16 uses the previous parity samples (or initial value) for motion 7, or the prescribed one/two-row prior same-colour references and optional rounded averaging for motion modes 0–6. Four length updates refer to a two-deep per-colour history initialized to 7 for the first two rows and 4 otherwise. Differences are signed two's-complement, ordered by colour and reshuffled to raster order. Every fourth block can update quantization scale by 0/-2/+2 or an absolute 12-bit value; reconstructed differences are d*(2*scale+1)+scale and samples are clamped to stated depth.

## Observable behaviour

- Given a valid Samsung TIFF sensor IFD for any supported layout, when ReadSensor is called, then it returns the exact unscaled CFA raster, dimensions, bit depth and codec, not the preview.
- Given the header, when ReadImageInfo is called, then it reports the developed dimensions and codec used by full decoding without decoding the strip.
- Given a Samsung TIFF with impossible geometry, missing/truncated strip, invalid row table, invalid prefix, invalid V2 header, motion or differential lengths, then decoding refuses it with InvalidDataException.
- Given JPEG, PNG or BMP data renamed .srw, then signature detection does not claim CameraRaw and sensor decoding refuses it.
- Given a sensor fixture or real file in CAMERA_RAW_CORPUS, compare undemosaiced samples with known expected values or LibRaw unprocessed_raw -T, respectively.

## Provenance

No public normative Samsung bitstream standard was located. Sourcing rung 1: RawSpeed's LGPL-2.1-or-later [SrwDecoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decoders/SrwDecoder.cpp), [V0](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/SamsungV0Decompressor.cpp), [V1](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/SamsungV1Decompressor.cpp), [V2](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/SamsungV2Decompressor.cpp) and camera database. See attribution beside the implementation. Real corpus: https://raw.pixls.us/; independent oracle: LibRaw unprocessed_raw -T (not dcraw_emu -D).

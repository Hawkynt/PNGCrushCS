# ZXPaintyONE RAW

ZXPaintyONE v2 RAW stores 24 rows of 32 ZX81 character codes, each followed by 0x76 (HALT). The complete file is 792 bytes, not the 768 bytes of visible character memory stated in the issue. No headers or other metadata. The 256×192 rendered picture uses the existing ZX81 glyph renderer and matcher. A raster is approximated cell-by-cell; glyph-representable inputs are lossless in rendered pixels. Structural validation requires all 24 row delimiters.

Reference: [RECOIL source](https://github.com/pfusik/recoil/blob/master/recoil.fu), MIT, rung 1. No new dependencies. The optional conformance test compares rendered RGB to recoil2png. Set ZXPAINTYONERAW_CORPUS to a sample directory to run the archived-file test. External verification is pending.

# ZX-Uno Radastan

Radastan stores 128×96 pixels, packed two high-nibble-first indices per byte (6144 bytes), followed by 16 G3R3B2 palette bytes. The rendered image is 256×192, doubling each native pixel horizontally and vertically to match RECOIL. Writer inputs are resampled to native geometry and mapped to at most 16 hardware colours; palette bytes and pixel indices survive direct rewrites exactly. Arbitrary colours are quantized. No other metadata. This headerless layout cannot distinguish all unrelated 6160-byte payloads; signature priority is deliberately low and known PNG, JPEG, BMP and Radiance signatures are rejected.

Reference: [RECOIL source](https://github.com/pfusik/recoil/blob/master/recoil.fu), MIT, rung 1. No new dependencies. The optional conformance test compares rendered RGB to recoil2png. Set ZXUNORADASTAN_CORPUS to a sample directory to run the archived-file test. External verification is pending.

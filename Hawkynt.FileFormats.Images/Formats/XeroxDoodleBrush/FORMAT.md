# Xerox Doodle Brush

Sourcing rung 1: [reference source](https://github.com/jwilk-mirrors/netpbm/blob/trunk/converter/pbm/brushtopbm.c) (permissive Netpbm notice) and [additional reference](https://github.com/jwilk-mirrors/netpbm/blob/trunk/converter/pbm/pbmtobrush.c).

The Netpbm reader identifies magic 01 00, BE16 dimensions, a 16-byte header and MSB-first rows padded to a 16-bit boundary. Stored bits are the inverse of PBM's ink convention. Unknown header bytes and row padding survive file-level rewrites. The implementation refuses trailing bytes (Netpbm only warns) and caps decompressed images at 100 million pixels to bound memory. No historic sample corpus is known; use pbmtobrush (Netpbm 11.15 or later) to generate independent fixtures and brushtopbm for the readback oracle.

Netpbm 10.86 `brushtopbm` reads the writer's output back pixel for pixel (odd width 17, so row padding is exercised); `XeroxDoodleBrushOracleTests` automates that comparison when the tool is on PATH. No `[VerifiedBy]` claim yet because `WriterOracleTests` has no Netpbm runner. No external runtime dependencies.

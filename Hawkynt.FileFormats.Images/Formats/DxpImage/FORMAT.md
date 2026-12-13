# DXP bitmap

Sourcing rung 1: [Deark dxp_image module](https://github.com/jsummers/deark/blob/master/modules/misc2.c) (MIT, notice included). [Sample corpus](https://sembiance.com/fileFormatSamples/image/dxpCompressedBitmap/).

The DXP1 image (not the disk-image format of the same extension) uses a 16-byte header, BE dimensions and payload length, raw or zlib encoding, and RGB24 or LE RGB565. All four combinations can be authored through the file object; the generic writer defaults to zlib and retains a native RGB565 input. Deark rounds RGB565 components to nearest, so rendering uses that rule rather than the core truncation helper. Uninterpreted sixth header byte survives file-level rewrite. Trailing bytes and raster sizes over 192 MB are refused. All thirteen corpus files (zlib RGB24, 13×15 up to 1358×1444) decode pixel-identically to Deark 1.7.3, and Deark reads the writer's output back pixel for pixel in all four depth/compression combinations, which is what covers the RGB565 rounding the corpus does not exercise.

No `[VerifiedBy]` claim yet because `WriterOracleTests` has no Deark runner. No new runtime dependencies. To run independent comparisons, install deark and set DXPIMAGE_CORPUS to the downloaded sample directory, then run `dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~DxpImageOracleTests`.

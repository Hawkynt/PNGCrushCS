# Young Picasso

Sourcing rung 1: [Deark young_picasso module](https://github.com/jsummers/deark/blob/master/modules/misc2.c) (MIT, notice included). [Sample corpus](https://sembiance.com/fileFormatSamples/image/youngPicasso/).

Signed Young Picasso files have a 24-byte PPR header with triplet-spaced width and height bytes; compressed data uses paired nibble colours and byte counts, bottom row first. Runs can span rows. The palette uses the repository's existing standard EGA palette. Header fields outside the known dimensions are preserved; fresh files set byte 21 to 4, the value every archived file carries there (most likely the bit depth). The forced headerless 320x200 fallback in Deark is not auto-claimed here because no independent Young Picasso file establishing that variant was available. Maximum 100 million pixels. Both `.yp` corpus files (320×200) decode pixel-identically to Deark 1.7.3, and Deark reads the writer's output back pixel for pixel. The corpus's `.ppr` and `.bdw` files share the signed header but are not claimed by extension here.

No `[VerifiedBy]` claim yet because `WriterOracleTests` has no Deark runner. No new runtime dependencies. To run independent comparisons, install deark and set YOUNGPICASSO_CORPUS to the downloaded sample directory, then run `dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~YoungPicassoOracleTests`.

# Young Picasso

Sourcing rung 1: [Deark young_picasso module](https://github.com/jsummers/deark/blob/master/modules/misc2.c) (MIT, notice included). [Sample corpus](https://sembiance.com/fileFormatSamples/image/youngPicasso/).

Signed Young Picasso files have a 24-byte PPR header with triplet-spaced width and height bytes; compressed data uses paired nibble colours and byte counts, bottom row first. Runs can span rows. The palette uses the repository's existing standard EGA palette. Header fields outside the known dimensions are preserved. The forced headerless 320x200 fallback in Deark is not auto-claimed here because no independent Young Picasso file establishing that variant was available. Maximum 100 million pixels. A sample corpus exists; compare each file against Deark before closing.

No VerifiedBy claim is made until the independent tool has actually read the writer's output. No new runtime dependencies. To run independent comparisons, install deark and set YOUNGPICASSO_CORPUS to the downloaded sample directory, then run `dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~YoungPicassoOracleTests`.

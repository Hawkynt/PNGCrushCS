# DeskMate Paint

Sourcing rung 1: [Deark deskmate_pnt module](https://github.com/jsummers/deark/blob/master/modules/misc2.c) (MIT, notice included). [Sample corpus](https://sembiance.com/fileFormatSamples/image/deskMatePaint/).

DeskMate PNT begins 13 50 4E 54 and has a 22-byte header. Exactly 27456 body bytes denote the raw MSB-first nibble raster; otherwise byte/count pairs expand to that length. The writer emits compressed data only when smaller, avoiding the ambiguous equal-length case. Unknown header bytes survive rewriting, standard DOS EGA palette reused. Fresh files use the known signature with zeroed unspecified header bytes; acceptance by original software remains unverified. Sample corpus comparisons are outstanding.

No VerifiedBy claim is made until the independent tool has actually read the writer's output. No new runtime dependencies. To run independent comparisons, install deark and set DESKMATEPAINT_CORPUS to the downloaded sample directory, then run `dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~DeskMatePaintOracleTests`.

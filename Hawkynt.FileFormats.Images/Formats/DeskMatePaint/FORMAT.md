# DeskMate Paint

Sourcing rung 1: [Deark deskmate_pnt module](https://github.com/jsummers/deark/blob/master/modules/misc2.c) (MIT, notice included). [Sample corpus](https://sembiance.com/fileFormatSamples/image/deskMatePaint/).

DeskMate PNT begins 13 50 4E 54 and has a 22-byte header; the magic alone identifies it. Exactly 27456 body bytes denote the raw MSB-first nibble raster; otherwise byte/count pairs expand to that length. As in Deark, a stream that ends early leaves the rest at colour 0 (SHIP3.PNT in the corpus is 407 bytes short), an overlong run is cut off, and a lone trailing byte is ignored. The writer emits compressed data only when smaller, avoiding the ambiguous equal-length case. Unknown header bytes survive rewriting, standard DOS EGA palette reused. Fresh files use the known signature with zeroed unspecified header bytes; acceptance by original software remains unverified. All ten DeskMate files in the corpus decode pixel-identically to Deark 1.7.3 (its `set_mask.pnt` is a Prism Paint picture), and Deark reads the writer's output back pixel for pixel.

MacPaint also claims `.pnt` and has no signature, and DeskMatePaint now sorts ahead of it in the registry, so the optimizer's extension fallback maps `.pnt` to MacPaint explicitly; DeskMate files are recognised by their magic before that fallback is consulted.

No `[VerifiedBy]` claim yet because `WriterOracleTests` has no Deark runner. No new runtime dependencies. To run independent comparisons, install deark and set DESKMATEPAINT_CORPUS to the downloaded sample directory, then run `dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~DeskMatePaintOracleTests`.

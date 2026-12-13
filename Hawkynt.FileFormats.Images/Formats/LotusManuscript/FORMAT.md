# Lotus Manuscript graphics

Sourcing rung 1: [Deark lotus_mscr module](https://github.com/jsummers/deark/blob/master/modules/misc2.c) (MIT, notice included). [Sample corpus](https://sembiance.com/fileFormatSamples/image/lotusManuscriptGraphic/).

Nine-byte header: B or R, two LE16 densities, height and byte stride. BIT is MSB-first; RLE uses a color bit and seven-bit count, zero denotes 128. Both can be explicitly authored by choosing Compressed. Generic conversion uses the primary .bit extension and raw encoding; caller must select RLE via the file object for .rle output. Widths are multiples of eight, and other source widths are resampled upward. Unequal DPI fields survive file-level rewriting; their axis order is undocumented and is intentionally not guessed. Equal DPI is exposed via RawImage metadata. Max 100 million pixels. Corpus still needs verification.

No VerifiedBy claim is made until the independent tool has actually read the writer's output. No new runtime dependencies. To run independent comparisons, install deark and set LOTUSMANUSCRIPT_CORPUS to the downloaded sample directory, then run `dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~LotusManuscriptOracleTests`.

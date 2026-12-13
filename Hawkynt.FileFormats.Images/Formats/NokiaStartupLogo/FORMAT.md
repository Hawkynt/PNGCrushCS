# Nokia Startup Logo (.nsl)

Rung 1: [Deark nsl module](https://github.com/jsummers/deark/blob/master/modules/nokia.c) (MIT; accompanying notice). No official specification was located. [LogoManager documentation](https://www.logomanager.co.uk/help/Edit/Files.html) identifies the extension.

- FORM header: four ASCII bytes, then a big-endian unsigned 16-bit payload length.
- Child chunks: four-byte ID, big-endian unsigned 16-bit data length, payload and a padding byte if odd.
- NSLD: exactly 504 bytes, six bands of 84 columns, least significant bit first vertically. Clear = white, set = black.
- Read/write of decoded file objects preserves unknown chunks and their padding verbatim. Conversion through RawImage preserves the picture only. Fresh files contain just FORM and NSLD.
- Writer samples to the fixed 84 × 48 geometry and thresholds grayscale at 128. Other bitmap sizes are rejected on input, as are duplicate NSLD chunks, truncation and inconsistent lengths.
- Verified against Deark 1.7.3 (built from source): all eleven files of the [sample corpus](https://sembiance.com/fileFormatSamples/image/nokiaStartupLogo/) (580 bytes each, `VERS`, `NSLD` and an empty `COMM` chunk) decode pixel-identically, rewrite byte-identically, and Deark reads the minimal writer output back pixel for pixel. Acceptance by LogoManager or a handset is still unverified, so the Oracle column stays `none`.

To validate with Deark: `deark -m nsl logo.nsl -od out/`; compare decoded PNG pixels against the original monochrome image. Validate the entire corpus before claiming conformance.

Run the automated comparisons with `deark` on PATH and `NOKIA_NSL_CORPUS` pointing at the directory containing all eleven archive files:

```sh
dotnet test Tests/Hawkynt.FileFormats.Images.Tests --filter FullyQualifiedName~NokiaStartupLogoOracleTests
```

The writer comparison runs without the corpus. Missing tools or an unset corpus variable skip their respective cases, not count as evidence.

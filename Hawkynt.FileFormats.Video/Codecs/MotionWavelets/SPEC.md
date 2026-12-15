# Aware Motion Wavelets (MWV1)

Issue [#1427](https://github.com/Hawkynt/PNGCrushCS/issues/1427). This is a recovered, partial bitstream specification, not a vendor standard. Only claims supported by the evidence below are made.

## Sources and limits

- [MultimediaWiki: Motion Wavelets](https://wiki.multimedia.cx/index.php/Motion_Wavelets) — field layout, tags, entropy symbol meanings and wavelet scaling.
- [Kostya's reverse-engineering notes](https://codecs.multimedia.cx/2021/12/looking-at-aware-motionwavelets/) — interleaved bands, scan order and vertical scale.
- [NihAV decoder, snapshot fd9b8b44f7fff6b492b682850e291f82ba77968c](https://github.com/Pheo/nihav/blob/main/nihav-misc/src/codecs/mwv1.rs) — rung 2, AGPL-3.0 ([AGPL-3.0 license text](https://github.com/Pheo/nihav/blob/main/COPYING)). The fixed entropy codewords and lengths are format constants. No implementation code is licensed for reuse here. Its tests publish three frame digests for test.avi; these are a prospective independent oracle, not measurements of this implementation.
- [Corpus and vendor DLL](https://samples.ffmpeg.org/V-codecs/MWV1/) — test.avi, crash-wavelets.avi, icmw_32.dll. No DLL execution or sample decode has been performed here.

## Configuration

The FourCC is MWV1. AVI carries the codec configuration after its 40-byte BITMAPINFOHEADER. The raw configuration is at least 64 bytes, big endian, and starts with its total byte count. Offsets: 4 marker (observed 7), 8 version, 12 width, 16 height, 20 unknown 16-bit field, 22 source bits per pixel (16-bit), 24 source format (four raw bytes, e.g. I420 or zero), 28 raw byte count, 32–47 four reserved words, 48 flags, 52–63 six 16-bit transform depths (vertical and horizontal for Y, Cb, Cr).

Initial decode scope: versions 3–5; ordinary three-plane, even frame dimensions, symmetric nonzero transform depths below 8, zero flags, source layout I420 or RGB (zero). The reconstruction produces tightly packed Y, Cb, Cr, 8-bit 4:2:0 samples. The initial implementation bounds geometry to 4096x4096 and refuses dimensions whose decomposition would require a synthesis length below three. The latter is a conservative implementation restriction, not a claimed format restriction. Unknown source layouts, flags, versions and asymmetric depths are refused explicitly. The source depth is descriptive of the source layout, not the decoded sample precision.

## Packets

A packet consists of byte-aligned tags with four FF bytes and an identifier. The AA frame header has a 32-bit big-endian size inclusive of that size field, then three 16-bit fields of incompletely understood meaning, one byte for versions above 1 and a 32-bit packed-size field above version 4. The known decoder does not use these fields in reconstruction. They are parsed within the declared tag bounds. D1 bands follow, one per expected band, in order; mode byte 0 is an uncoded zero band, otherwise a big-endian unsigned 32-bit quantizer (fixed point with 15 fractional bits) and MSB-first entropy bits padded to a byte. A complete packet must provide every expected band. Empty packets are not assumed to be coded pictures. D2/DA/DD/AB and other alternate or unknown tags are refused pending evidence of their semantics; D7 is a length-13 auxiliary tag whose nine bytes have no reconstructed sample effect in the reference decoder.

For each plane, split each dimension into low ceil(n/2) and high floor(n/2), recursively splitting only the low-low region. The stream order starts with the three terminal LL regions in Y, Cb, Cr order. Then, from each plane's coarsest detail scale upward, emit horizontal high, vertical high, both high, each interleaving Y, Cb, Cr for planes with a band at that scale. The quantization multiplier is 2 to the power of the detail scale index (coarsest = 0).

## Entropy and synthesis

Each band is visited left to right on even rows, right to left on odd rows. Mode 5 accumulates differences; runs repeat the accumulator. Modes 1 and 9 use ordinary absolute coefficients and zero runs. Modes 2 and 10 use the alternate codebook. Modes 9 and 10 offset non-run coefficients by half a quantization step away from zero (the reference treats a coded zero as negative for this bias). An escape maps an unsigned payload's lower and upper halves to successive negative and positive magnitudes, respectively. For the ordinary book: symbols 0,1,128 consume 8,12,16 bits with positive bases 124,252,2300; 252–255 repeat 1–4 times; 2–4 consume 4,8,12 bits and add 5,21,277; remaining symbols mean symbol minus 128. For the alternate book: 0–64 mean symbol minus 32, 65–123 are runs of symbol minus 64; 239–250 use the published variable run lengths; 254/255 consume 14/10 bits with positive bases 545/33. Unassigned symbols are invalid. Runs cannot exceed the remaining coefficient count.

Synthesize from the coarsest level, horizontal before vertical. For each low/high pair, the two outputs are (low +/- high)/16 +/- (previous low minus next low)/128, using the nearest available low at each boundary. An unpaired final low contributes low/16. Multiply the vertical result by 128 after each level. After the final level add 128, saturate to [0,255] and truncate toward zero.

## Observable behaviour (given / when / then)

- Given a valid ordinary configuration and a complete intra packet of empty bands, when decoded, then every Y, Cb and Cr sample is 128.
- Given a mode-5 constant LL band encoded using a difference followed by a repeat, when synthesized, then its samples reflect the decoded constant without carrying state into the next packet.
- Given an unknown FourCC, when asking the registry, then MWV1 does not claim it.
- Given a truncated header, missing band, overlong coefficient run or invalid tag, when decoded, then a named exception is raised rather than reading beyond the packet.
- Given an unknown version, layout, flag or transform geometry, when opening the stream, then it is refused rather than silently interpreted.
- Given the two real AVI files, when an independent decoder and this decoder run, then compare every frame in the same pixel layout; the result remains unverified until the comparison is actually run.

## Encoding

The vendor writer's supported versions, header field semantics, and acceptance of independently written packets are not established. Do not register an encoder merely because a self-round-trip succeeds. The documented coefficient syntax can nevertheless be written independently of those fields. The internal intra writer accepts an already supplied, complete AA tag (marker, identifier, length and payload) and a version 3 or 4 stream configuration. It preserves those bytes exactly rather than assigning unverified meaning to them. It refuses version 5, whose packed-size field would have to be updated, and any invalid tag or mismatched geometry. It is not registered as a generic encoder, since the ordinary encoder factory cannot supply a known AA header. No vendor binary is shipped.

### Forward analysis and quantization

Invert synthesis in the reverse order: on each level, vertical first (divide the input by 128), then horizontal; recursively analyze only the low-low region. For a paired input a,b the low sample is 8(a+b), and the high sample is 8(a-b) minus (previous low minus next low)/8, with the same replicated boundaries as synthesis. An odd last sample has low = 16a. This is the algebraic inverse, not a separately invented wavelet. Center each input sample by subtracting 128 before analysis.

Quantize each band to nearest integer using a power-of-two step, starting with 1/64 effective coefficient units and doubling until all absolute quantized coefficients are within 16000. The written fixed-point quantizer compensates for the band scale multiplier. This keeps both absolute and successive differential values within the non-overflowing ordinary escape range. Emit mode 0 for an entirely zero quantized band; otherwise use mode 5 for terminal LL and mode 1 for detail. Encode zero differences or zero coefficients by the ordinary run symbols (maximum 4372 per run), split longer runs, and byte-align with zero padding. Encode nonzero values directly for magnitudes 1–123 or use the 8-, 12- or 16-bit escape as appropriate. These are choices made by this writer, not requirements of the original encoder.

Given a valid version 3/4 configuration and a supplied AA header, when a neutral or varied 8-bit 4:2:0 picture is written and decoded, then the original header is unchanged and the reconstructed samples differ by at most one for the constructed tests. Given missing or incompatible header bytes, when creating the writer, then it refuses. This demonstrates the coefficient syntax only; vendor acceptance, general error bounds, and interpretation of the supplied header remain unverified.

### Available independent evidence

The sample directory lists test.avi and crash-wavelets.avi; its [checksums](https://samples.ffmpeg.org/V-codecs/MWV1/md5sum) identify the files. The [historical crash report](https://samples.ffmpeg.org/V-codecs/MWV1/crash-wavelets.txt) documents instability and orientation problems in an old MPlayer build, so that report is not a successful oracle capture. The NihAV test records first-three-frame MD5 values 9f2e0e5ba767c1ae8c009dca7159d0cd, fc00be21899736d06b18dd405261af2c and f113305dffac919f0b64890e18c60420, over its allocated YUV buffer (dimensions aligned to four before chroma subsampling). For an aligned source, this is the same byte layout as the tight YUV output; for other geometry, a tight-plane dump is needed instead. The public sample binaries could not be retrieved in this environment.

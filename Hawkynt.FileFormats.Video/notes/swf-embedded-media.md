# SWF embedded media

FFmpeg swfdec.c/swfenc.c (LGPL-2.1-or-later, Fabrice Bellard and Tinic Uro) and Adobe SWF v19 guided tag handling. Constructed FWS/CWS, multiple-character, truncation and remux tests are in Formats/Swf. No external sample measurements have been captured yet; ZWS and JPEG muxing have constructed packet tests; full oracle comparisons remain open. ZWS uses a bounded managed LZMA1 decoder adapted from Igor Pavlov's public-domain SDK.

The SWF regression fixture accepts `SWF_SAMPLE_DIR` (the extracted [FFmpeg sample corpus](https://samples.ffmpeg.org/SWF/)); the viewer test opens, steps, saves and converts a constructed Screen Video clip. The sample oracle is opt-in and its results have not yet been measured. The writer defaults to FWS; CWS uses the BCL and ZWS uses a bounded greedy LZMA1 encoder. Its external encoder conformance remains to be verified.

JPEG3 alpha decoding follows Adobe SWF v19 (zlib opacity plane) and the observed premultiplied-color semantics described in Ruffle's render/src/utils.rs (MIT/Apache-2.0; independently implemented here, no source copied). The constructed JPEG3 test checks straight RGBA and exact alpha length; no external alpha sample has been compared yet.

The ZWS writer's range coding follows the public-domain LZMA SDK, with a fixed 64 KiB dictionary and one candidate per hash. CompressionWorkbench's published package targets net10.0, unlike this net8.0 package; no new dependency is introduced. The 100 KB repeated-packet test exercises matches beyond the dictionary size.

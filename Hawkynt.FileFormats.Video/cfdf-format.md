# CyberFlix DreamFactory (CFDF) demultiplexing

Issue #1228. This specification describes the supported subset of the resource-based movie format, not a new file format.

## Provenance

Rung 2: Librempeg's [CFDF](https://github.com/librempeg/librempeg/blob/master/libavformat/cfdf.c) and [CFDF D5](https://github.com/librempeg/librempeg/blob/master/libavformat/cfdf_d5.c) demuxers and [audio bitstream description](https://github.com/librempeg/librempeg/blob/master/libavcodec/cfdf_audio.h) currently have GPL-3.0-or-later headers (not GPL-2.0 as originally recorded in the issue). No implementation code is reused. Independent factual cross-checks: [DFile](https://www.danielhobi.ch/dreamrefactory/docs/engine/formats/), [MOV](https://www.danielhobi.ch/dreamrefactory/docs/engine/formats/mov.html), [DF5](https://www.danielhobi.ch/dreamrefactory/docs/engine/formats/dreamfactory-5.html). The older audio-bank helper in Librempeg is LGPL-2.1-or-later; its field layout is evidence only. No compatible complete movie demuxer was found.

## Envelope

* Native-endian unsigned 32-bit header marker 0x10000 at 0, file size at 4, resource count at 0x14, and identity at 0x20. Older identities are LPPALPPA, MOVEDFME, SONGDFST. D5 has reversed tags EVOMEM5D, EVOMEMFD and KARTTS5D and is little-endian. Older numeric fields follow the header byte order; MOVEDFME and SONGDFST indicate big-endian.
* At 0x400 there are count unsigned 32-bit absolute resource positions. Zero means absent. Each present resource begins with its index and payload size (two u32), then its payload. Reject out-of-range references, payloads, and counts exceeding 32767 before slicing; check all size arithmetic in wide integers. A probe requires the marker, a known tag and a plausible index; it must not claim ordinary QuickTime MOV files or generic untagged DFiles.
* All resource offsets below are payload-relative. No compressed picture is decoded in the demuxer.

## Movie packet timeline

Time base 1/60 s. Frame 0 is the conservative keyframe; subsequent frames may depend on previous frames. For linear v4 movies, resource zero begins with u32 0x00040000. Default duration at 0x1c, dimensions (height, width) at 0x870, frame count at 0x878, frame table at 0x87c, 42 bytes per entry. The rectangle (top,left,bottom,right) begins at +4, image and descriptor resource indices at +12/+16, relative to the segment index. The descriptor's u32 at +2 overrides duration if greater; zero/invalid duration falls back to one tick. A zero rectangle is a marker, extending the preceding picture. Palette at 0x6c contains 256 records of four u16 (index,R,G,B); high bytes of RGB are significant. The v4 packet payload is the original STEP data; packet container-private data preserves the rectangle, canvas size and placement as eight little-endian u16, plus the raw segment palette on its first packet. The stream codec-private data preserves the initial raw palette. This is not Librempeg's synthetic prepended 16-byte packet layout. Big-endian STEP payloads remain unmodified. Next segment index at 0x2c.

For D5, resource payloads start with u32 0x00050000 followed by reversed ASCII kind. MHED uses frame count at 0x78, records at 0x7c with stride 46, image and descriptor references at +0x10/+0x14 relative to MHED. Descriptor MFRM duration override at 0x1a, default duration at MHED +0x1c (fallback 4). STEP payload dimensions at +0x20/+0x22, minimum size 0x428; the entire payload including its palette and depth data is delivered unchanged. Frames are walked in authored table order, not file offset order. A zero descriptor reference uses the default duration. A cue resource MTRG with a 24-byte prefix and exclusively zero trailing bytes is accepted as empty; nonzero cue data is refused. Named events and nonzero action regions are refused. V4 segments must retain the same canvas size and origin.

## Sound resources

D5 SOUN: sample rate u32 at 0x1c, codec selector u16 at 0x1a, alternate selector u16 at 0x18. Codec 1 is V40 ADPCM; 2 with alternate 0 is V41 DPCM, otherwise IMA CFDF ADPCM. Block count u32 at 0x28 and count+1 u32 offsets starting at 0x2c, relative to SOUN payload. Block endpoints are exclusive. V41 produces one sample per byte. IMA blocks have a 3-byte predictor/index header and two samples per remaining byte; index must be <=88. V40 begins with a seed not emitted in D5; subsequent controls 0..127 produce one sample, 128..191 consume (low six bits + 1) following bytes yielding twice that many samples, 192..255 repeat (low six bits + 1) samples. All sound blocks reset state. Audio uses mono and time base 1/sample rate. Untimed sound resources are independent streams starting at zero. Legacy v4 movie sound records use the same rate/selector fields, data offset at 0x2c, but the V40 seed is emitted.

The stream CodecId identifies the actual codec by name rather than inventing a registered decoder. Mux is deliberately unsupported per the issue's explicit read-only policy.

## Behaviour and verification boundary

Given a tagged valid linear movie, when demuxed, then stream geometry, authored order, packet payload, cumulative timestamps and key flags are available without decoding. Given an indexed D5 SOUN, when demuxed, then its independent blocks have exact sample durations and offsets. Given a damaged index or truncated record, opening fails with InvalidDataException. Given an unsupported interactive timeline, revision, or audio-bank layout, opening fails by name rather than silently omitting its streams.

Linear packet extraction is not equivalent to executing the DreamFactory engine: script branches, cue/input gates, audio playlist stitching, named sound triggers, hold/loop scheduling, legacy banks and early revision layouts require further work and real-file comparisons. No sample corpus or Librempeg executable was available for independent execution; synthetic vectors exercise the documented layouts but are not an oracle. No registered video/audio decoder, writer or viewer playback claim is made.

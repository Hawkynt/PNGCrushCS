# Magic Lantern Video (MLV), version 2.0

## Sources and evidence

- [FFmpeg MLV demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mlvdec.c), Peter Ross, LGPL-2.1-or-later (sourcing rung 1).
- [Magic Lantern block definitions](https://github.com/ilia3101/MLV-App/blob/master/src/mlv/mlv.h), GPL-2.0-or-later: factual wire layouts and constants only.
- [FFmpeg FATE MLV fixture](https://fate-suite.ffmpeg.org/mlv/M19-0333-cut.MLV), used by `fate-mlv-demux` (1.5 MiB).
- [LJ92 demux discussion](https://ffmpeg.org/pipermail/ffmpeg-devel/2024-October/335379.html): sample URL was not independently retrievable during research.

## Wire layout

All numeric fields are little-endian. Every block begins with a four-byte type and a 32-bit total size including its header. MLVI has a distinct 52-byte minimum header: 8-byte version field at 8 (v2.0 followed by NUL), 64-bit GUID at 16, 16-bit file number/count at 24/26, 32-bit file flags at 28, 16-bit video/audio classes at 32/34, 32-bit video/audio block counts at 36/40, 32-bit FPS numerator/denominator at 44/48. Ordinary blocks have a 64-bit hardware timestamp (microseconds) at 8.

RAWI is at least 180 bytes: width/height at 16/18, raw API version at 20, raw buffer height/width/pitch/frame size at 28/32/36/40, depth at 44, black/white at 48/52, CFA at 96 (RGGB = 0x02010100). Preserve raw calibration data. WAVI is at least 32 bytes, with a 16-byte WAVEFORMAT at 16.

VIDF is at least 32 bytes: frame number at 16, crop X/Y and pan X/Y at 20/22/24/26, alignment-space length at 28; the coded bytes start at 32 + space. AUDF is at least 24 bytes: frame number at 16, space length at 20, coded bytes at 24 + space. Bounds must be checked before slicing or allocating. Independent RAW, LJ92 and JPEG frames are key frames; do not assume predicted H.264/delta frames are key frames.

Video class 1 = packed RAW, 2 = YUV, 3 = JPEG, 4 = H.264. Flags 0x20 = LJ92, 0x40 = delta, 0x80 = LZMA; further flags are retained as opaque classes. Audio class 1 = WAVE, 0x80 = LZMA. No class means no stream. Container demux does not decompress. Preserve unknown coded classes by numeric identity and refuse unsupported decoding by name.

## Observable behaviour

- Given a valid MLVI/RAWI and VIDF blocks, when demuxed, then the stream has dimensions, declared frame count, depth and exact FPS; packet payloads exclude header/alignment bytes. Video PTS/DTS are frame numbers in inverse-FPS units (FFmpeg convention); original hardware timestamps are retained with packet framing.
- Given out-of-order blocks or an MLV with numbered M00–M99 siblings, when read, then packets are indexed by hardware time, with frame number as tie breaker; sibling headers must match the recording GUID/classes. Missing declared parts are reported rather than silently accepted. The registry's self-contained read concatenates complete blocks; an isolated byte buffer cannot discover external files.
- Given WAVI/AUDF, when demuxed, then audio stream parameters and payload bytes are exposed separately from video.
- Given EXPO, LENS, RTCI, IDNT, WBAL, DARK or other auxiliary blocks, when remuxed, then raw blocks (including their timestamps) survive, and exposure/lens/white balance/camera metadata is visible. NULL padding and obsolete XREF indices may be discarded, since physical offsets change. DARK is calibration data, not a displayed video frame.
- Given an MLV-derived stream and packets, when muxed, then a single MLVI with corrected counts and complete metadata is written; compressed packet data is copied, not re-encoded. Given a new uncompressed RAW stream, synthesize valid RAWI and MLVI headers; the caller must supply packed RAW samples in Canon word order.
- Given a truncated header, impossible block length, or alignment space beyond a block, when parsed, then refuse with InvalidDataException; never allocate using unchecked file lengths. Rebuild the packet index from the block walk rather than trusting XREF.
- Given an independently produced clip, compare stream geometry, timing, packet boundaries and payloads against FFmpeg; given a written clip, require FFmpeg to decode it. FATE's sample and the LJ92 fixture are separate evidence; self-round-trips are not independent validation.

## Limits to verify

The single-array registry cannot represent an arbitrarily large (>2 GiB) concatenation; splitting output and streaming large recordings require a different API. FFmpeg synthesizes TIFF packets for LJ92, so compare JPEG strips rather than wrapper bytes. FFmpeg ignores the hardware timestamp for packet PTS; preserve it separately. Spanned (.M00...) camera recordings and viewer conversion remain to be checked against real files.

### Camera recordings checked

Opt-in (`MLV_SAMPLES`), files kept local: FFmpeg FATE `M19-0333-cut.MLV` (stream copy matches the published FATE CRC and ffprobe's packets), `M16-1626.MLV` from FFmpeg trac #7367 (EOS 700D, 1280x720, 28 packed 14-bit frames, every sample equal to FFmpeg's unscaled Bayer decode), and `ElgersburgBHF.MLV` from trac #10674 (5D Mark III, 1920x2340 LJ92 14-bit, five frames plus DARK, DISO, RAWC, WAVI/AUDF). FFmpeg cannot judge the LJ92 clip: it decodes LJ92 through its DNG path, which processes the samples, and returns two of the five frames. Magic Lantern's own liblj92 (MIT) is the oracle instead, run through `Tools/parity/mlv-lj92-decode` (`MLV_LJ92_DECODER`); all five frames match it sample for sample, and its SHA-256 digests are kept in `MlvRealSampleTests` for runs without the harness. The truncated recording from trac #4296 (a VIDF block running past the end of the file) is refused with InvalidDataException, by design.

### Implemented codec representation

The decoder returns `Cfa16` with right-justified 10/12/14/16-bit samples and the RAWI CFA phase, preserving sensor values. Packed rows use MSB-first samples within little-endian words. The packed encoder accepts RGGB CFA16 of matching depth or creates a synthetic RGGB mosaic from RGB24 (default 14 bits); it does not reconstruct camera calibration. The LJ92 decoder reuses the shared lossless JPEG decoder; the JPEG raster may be reshaped to match the sample count. Delta, LZMA and JPEG2K payloads can be remuxed but not decoded. No independent execution result is claimed until CI or real-file validation succeeds.

The checked packet index supports `ReadPacketsFrom` at the closest preceding key frame in a stream's time base; no physical XREF offsets are trusted. A renamed standalone primary is recognised from its MLVI signature. Signed white-balance shifts and the declared video duration are exposed as metadata.

LJ92 preflight verifies all marker lengths, the single SOF3 geometry, Huffman tables, component order and complete entropy scan before allocating. The Magic Lantern reference [liblj92](https://github.com/ilia3101/MLV-App/blob/master/src/mlv/liblj92/lj92.c) (Andrew Baldwin, MIT) writes a single interleaved scan; restart intervals, subsampling, reordered/multiple scans and point transforms are explicitly refused, not silently approximated. The final EOI is checked and excluded from the input to the shared decoder to prevent its marker padding from inventing samples on truncation.

## FATE fixture verification

FFmpeg's independent [fate-mlv-demux reference](https://github.com/FFmpeg/FFmpeg/blob/master/tests/ref/fate/mlv-demux) records `CRC=0x937f8af3` for `M19-0333-cut.MLV`, using stream copy and the [CRC muxer's Adler-32](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/crcenc.c). Given that exact fixture, compare each packet's size and SHA-256 against ffprobe, together with stream geometry, time base, frame-number timestamps and key flags. Audio's public timestamps use the hardware sample clock; ffprobe's audio PTS instead identifies the original block number retained in packet-private data. Then calculate the Adler-32 in oracle packet order and compare to the published FATE result. The sample is fetched only in the MLV conformance job, not in ordinary unit tests or the library.

The RAWI `raw_info.width`, `height`, `pitch` and `frame_size` describe the original camera buffer. The VIDF raster is tightly packed at the recorded `xRes` × `yRes`, with consecutive MSB-first samples in little-endian 16-bit words; it is not padded to the camera-buffer pitch. This distinction was exposed by the real FATE recording and cross-checked against the MLV App `getMlvRawFrameUint16` implementation and FFmpeg's raw decoder. Viewer display and display-format exports explicitly develop CFA via the existing neutral full-range DNG sensor renderer; packet remuxing and DNG sensor export keep the mosaic.

For LJ92, the pinned MIT reference encoder from MLV App produces a deterministic 10-, 12- and 14-bit mosaic in its customary reshaped JPEG raster (recorded width × 2, recorded height ÷ 2). The NUnit oracle test wraps the independent stream in MLV, compares the packet bytes, and verifies all decoded samples. The reference is only built in the test job, never linked or distributed with the managed library.

# Iterated Systems ClearVideo

Rung 1: the integer intra transform, DC predictors, recursive tile prediction and the VLC codebooks
are converted from Konstantin Shishkov's LGPL-2.1-or-later FFmpeg decoder
([clearvideo.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/clearvideo.c),
[clearvideodata.h](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/clearvideodata.h)).
The adjacent notice preserves the upstream copyright and terms. The decoder uses the existing MPEG
zigzag and returns the native planar 4:2:0 samples without a colour conversion.

The tests construct neutral intra and predictive packets, an AC coefficient, a three-level tile tree
with a signed bias escape, and an AVI stream. The opt-in ClearVideoRealSampleOracleTests fixture uses
FFmpeg's yuv420p output with no numerical tolerance; set CLEARVIDEO_SAMPLES to a directory of
[UCOD samples](https://samples.ffmpeg.org/V-codecs/UCOD/), then run again for the noextradata directory.
No external sample comparison has yet been executed. Odd dimensions, unknown private headers and
picture sizes above the managed allocation limit are refused. No writer is provided (optional in
[#1448](https://github.com/Hawkynt/PNGCrushCS/issues/1448)).

- **MotionCam RAW (`MCRW`, `.mcraw`)**: rung 1, Apache-2.0 MotionCam [RawData.cpp](https://github.com/mirsadm/motioncam-decoder/blob/main/lib/RawData.cpp), [RawData_Legacy.cpp](https://github.com/mirsadm/motioncam-decoder/blob/main/lib/RawData_Legacy.cpp), and [DecoderTest.cpp](https://github.com/mirsadm/motioncam-decoder/blob/main/tests/DecoderTest.cpp). The original test vectors specify a 32x1 alternating mosaic (100/200) and a 64x4 constant mosaic (321). These are published expectations, not new measured results. The managed codec preserves the right-justified sensor samples; the type-7 writer chooses the smallest compatible packing code per plane. Librempeg is GPL-3.0-or-later and used only as comparison material; its Bayer phase/scaling and mode-1 bit order differ from MotionCam's implementation. The pinned upstream decoder at `b931ec0e2466c8217c49f13df925531b78f76e33` read back generated type-7 frames (packing depths 0–6, 8, 10 and 16), camera/frame JSON and PCM exactly. [CI evidence](https://github.com/Hawkynt/PNGCrushCS/actions/runs/49164267704/job/151240032455) reports eight passing focused tests and an inconclusive real-sample test. The additional legacy writer modes and real-camera cut have separate pending checks.

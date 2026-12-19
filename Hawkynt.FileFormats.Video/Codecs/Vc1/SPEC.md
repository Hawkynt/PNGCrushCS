# VC-1 / Windows Media Video 9 (WMV3, WMVA, WVC1, VC-1)

## Status

`Vc1VideoDecoder` decodes every profile FFmpeg decodes, frame for frame and sample for sample:
Simple, Main and Complex profile (`WMV3`, with STRUCT_C in the container), and Advanced profile
(`WVC1`, `WMVA`, `VC-1`, Matroska `V_VC1`) in progressive, interlaced-frame and interlaced-field
coding, with I, P, B, BI, skipped and X8 intra pictures. Output is 8-bit YUV 4:2:0 at the coded size
(Advanced profile) or the container's size (Simple and Main).

`Vc1VideoEncoder` writes progressive I, P and direct-B pictures: Main profile under `WMV3`, and Advanced
profile under `WVC1` (sequence header, entry point and frame start codes with emulation prevention; the
key packet repeats the headers so a raw `.vc1` file can be cut there). Its reference pictures are the
decoder's own reconstruction of each packet.

## Sources (sourcing rung 1)

FFmpeg libavcodec (LGPL-2.1-or-later), converted to C#; see `THIRD-PARTY-NOTICE.FFmpeg-VC1.txt` for the
file list. The tables in `Vc1Data.cs` and `Vc1Vlcs.cs` were produced by compiling FFmpeg's own table
sources and printing them. SMPTE ST 421:2013 was used for the syntax FFmpeg skips (below) and for naming.

Layout of the conversion: `Vc1DecoderContext` is FFmpeg's `VC1Context` plus the parts of
`MpegEncContext` it uses, as one partial class split by FFmpeg source file (`.Headers` = vc1.c,
`.Frame` = vc1dec.c, `.Blocks`/`.Macroblocks` = vc1_block.c, `.Prediction` = vc1_pred.c,
`.MotionCompensation` = vc1_mc.c, `.LoopFilter` = vc1_loopfilter.c); `Vc1Dsp` is vc1dsp.c plus the
h264chroma, hpeldsp, idctdsp, simple_idct and videodsp kernels it calls. C pointers are (array, offset)
pairs; FFmpeg's table origins (`mb_stride + 1`, `b8_stride + 1`, `2 * mb_stride + 1`) are kept so every
index expression reads as in FFmpeg. The X8 intra picture reuses the WMV2 `IntraX8Decoder` (intrax8.c)
with VC-1's quantiser arguments.

## Where this decoder departs from FFmpeg

- Pan-scan (PANSCAN_FLAG in the entry point) is read: the picture header's PS_PRESENT bit and the
  windows behind it, their count per ST 421 Figure 93. FFmpeg reports the feature as missing and reads
  neither, so its picture header is misread from there on; streams with pan-scan therefore have no
  FFmpeg oracle and were not compared.
- RANGE_MAPY / RANGE_MAPUV of the entry point are applied to the output picture (ST 421 6.2.15.1 and
  6.2.16.1); FFmpeg parses and ignores them. References stay unmapped, as the standard requires.
- A sequence header or entry point inside a packet is parsed by the decoder itself; FFmpeg relies on its
  parser for that.
- Corrupt data is refused with `InvalidDataException` where FFmpeg logs, conceals the rest of the
  picture and goes on. FFmpeg's error concealment is not converted.
- Absurd sizes: a coded size above 8192 in either direction is refused before any table or picture is
  allocated (the most the Advanced profile's 12-bit size fields can state).

## Refused by name

- MULTIRES pictures actually coded at reduced resolution (RESPIC != 0): FFmpeg does not upsample them
  either.
- RES_SPRITE (WMV Image / WMVP sprite streams) and RES_Y411.
- PSF (progressive segmented frame) and chroma formats other than 4:2:0.

## Verification

Each sample below was decoded here and by FFmpeg n9.1 (`-fps_mode passthrough -pix_fmt yuv420p`) and
compared plane by plane, every frame:

| Sample | Profile / coding | Frames | Result |
|---|---|---|---|
| SMM0005.rcv, SMM0015.rcv | Main, conformance | 24, 25 | identical |
| sb-main-q60.avi, sb-spl-q60.avi | Main, Simple | 178, 178 | identical |
| sample-wmv9-main-MP@LL.wmv, sample-wmv9-simple-SP@ML.wmv | Main, Simple | 595, 595 | identical |
| sample-wmv9-complex-CP.wmv | Complex, X8 intra pictures | 595 | identical |
| sb-adv-q60.avi | Complex (WMV3 "advanced" encoder setting) | 175 | identical |
| SA00040, SA00050, SA10091, SA20021 (.vc1) | Advanced progressive, conformance | 15, 30, 30, 60 | identical |
| wmva-smpl-bdsm.wmv | WMVA (pre-standard Advanced) | 1003 of 1004 | identical; the last packet is truncated in the file and refused, FFmpeg conceals it |
| SA10143.vc1 | Advanced interlaced | 30 | identical |
| ilaced_twomv.vc1 | Advanced interlaced frame, 2-MV, 1080i | 13 | identical |
| 480i WVC1 .wmv | Advanced interlaced field pairs in ASF | 66 | identical |
| vc1-interlaced-bframes.m2ts | Advanced interlaced fields with B, 1080i | first 120 | identical |

The DSP kernels were compared with FFmpeg's C functions on 10 000 random cases each (127 entries);
`Vc1DspTests` holds captured vectors. The decoder was fuzzed (bit flips, truncation, byte
replacement, insertion) on Simple, Main, Complex, X8, Advanced progressive and interlaced samples:
only `InvalidDataException` and `NotSupportedException` escape, and no case hangs.

The encoder is held by `EncoderOracleTests`: its Main (`.avi`, `.rcv`) and Advanced (`.vc1`, `.avi`)
clips are decoded by FFmpeg to the same samples this decoder produces.

## Encoder scope

Progressive only; quantiser index 3, no overlap, loop filter, DQUANT or variable-size transforms; zero
motion vectors (P) and direct mode (B); one B picture between anchors. Advanced profile needs an even
width and height, because the sequence header states the coded size in units of two samples.

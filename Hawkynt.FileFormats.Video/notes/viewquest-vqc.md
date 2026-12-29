# ViewQuest VQC

Sourcing rung 1: the decoder is converted from Peter Ross's 2022 LGPL-2.1-or-later
`libavcodec/vqcdec.c`. See [packet contract](../Codecs/Vqc/SPEC.md) and the attribution alongside it.
The writer independently inverts the lifting steps approximately with unit quantisation and emits the
same entropy codes. The last coefficient is omitted to match the reference decoder's early
termination. Both FourCCs are exposed in AVI through its generic FourCC path. Native output is
`Yuv420P8`.

Measured against FFmpeg n9.1's `yuv420p` output: the one picture of FATE's `vqc/samp1.avi` (320x240,
`VQC1`) is identical, and its frame checksum matches the one FATE publishes. FFmpeg has no VQC
encoder; that picture re-encoded into AVI decodes in FFmpeg identically to this decoder, at 68.6 dB
PSNR (largest error 5) against the source, and the constructed `VQC1` and `VQC2` clips of the AVI
oracle test decode to the same planes in both. 300 rounds of byte corruption over each of the two
files gave only clean refusals.

Narrower than FFmpeg: widths must divide by 32 (FFmpeg accepts 16), and nonzero gamma or contrast
fields, which FFmpeg logs and ignores, are refused because nothing states how they reconstruct. Other
subversions and the VQS tags are refused as in FFmpeg.

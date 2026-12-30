# Intel H.263 (I263)

Rung 1: the Intel header is adapted from FFmpeg's LGPL-2.1-or-later
`libavcodec/intelh263dec.c`, cross-checked against the MultimediaWiki I263 description.
The macroblock decoder and encoder are the existing H.263 engines, including their vector
prediction and transform. Extended dimensions and PAR fields are consumed before quantisation;
the native cropped 4:2:0 planes are returned. The writer emits ordinary I/P macroblocks and
the Intel extension for custom dimensions. AVI and Matroska already carry arbitrary VFW tags.
The detailed contract and refusals are in [I263.md](../Codecs/H263/I263.md).

No corpus measurement or performance measurement has been completed. The constructed fixtures
exercise the registered codec; the AVI oracle test checks all three frames for each size
with an eight-level bound for quantised flat residuals. The real-film oracle test is opt-in via
`I263_SAMPLES`, and uses a two-level tolerance for the H.263 inverse transform.
Combined and extended PB payloads reconstruct B using the Annex G temporal scaling, Table 6 quantiser and intra-macroblock backward prediction bounds, or the older Intel Annex M forward-only mode. Native display yields B then P at the eight-byte display packet (or flush). A reference-only decoder is used for FFmpeg's P-only output. B reconstruction has constructed tests but no independent sample oracle. Annex J uses the existing WMV2 filter with per-macroblock quantisers. The older Intel Annex J description differs from FFmpeg's filter, so the selected behaviour is explicitly FFmpeg's; real files remain unmeasured.

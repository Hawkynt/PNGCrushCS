# Miro VideoXL (VIXL)

See [the bitstream specification](../Codecs/VideoXL.md). Rung 1: FFmpeg xl.c (Konstantin Shishkov, LGPL-2.1-or-later); the writer independently inverts the decoder's differential coding. The native sample error bound of 35 was derived by exhaustive enumeration of all predictor and target values. Constructed packet tests and an AVI/FFmpeg yuv411p comparison are included; no real corpus or external writer verification has yet been run.

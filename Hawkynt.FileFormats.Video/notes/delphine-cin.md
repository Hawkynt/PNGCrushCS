# Delphine CIN (#1236)

Container framing adapted from FFmpeg `libavformat/dsicin.c` (LGPL-2.1-or-later, rung 1). Synthetic sequential/indexed palette and DPCM packet vectors cover demux and packet-copy mux; an FFmpeg RGB24 fixture test is provided but no oracle result is claimed yet. Native DSIV/DSIA decoding, sample-corpus comparisons and viewer playback are unverified. Stereo is refused because FFmpeg rejects it. No external runtime dependency was added.

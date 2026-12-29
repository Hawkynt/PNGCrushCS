# Digital Pictures SGA Video

Rung 1: decoder adapted from FFmpeg `libavcodec/sga.c`, copyright 2021 Paul B Mahol (LGPL-2.1-or-later); see the codec specification. C6 LZSS, raw C1 and deduplicated C1 map encoder are original, with no external encoder reference. Mixed-width tile attributes follow the MultimediaWiki SGA description (rung 4; absent in FFmpeg). Synthetic tests and opt-in native PAL8 Double Switch comparison added; real corpus, FFmpeg writer interoperability and performance not yet measured.

# Gremlin Digital Video (GDV) container

Rung 1: FFmpeg libavformat/gdv.c (LGPL-2.1-or-later, copyright 2017 Paul B Mahol) and MultimediaWiki GDV framing. Packet-copy only; the original header and palette are preserved. Constructed packet round-trip and truncation tests are provided; real-sample and FFmpeg comparisons have not yet been run. Video coding and DPCM decoding remain separate work.

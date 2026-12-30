# Cinepak for Sega (early Sega CD, #1215)

The early `sega` / `SEGA` codec remains unsupported. FFmpeg's LGPL-2.1-or-later
FILM demuxer recognises `cvid`, and its decoder's 2/6-byte framing correction is
for modified CVID. The six-byte Lemmings 3DO prefix is now covered by a
constructed packet-demux test alongside the existing two-byte and plain
variants. FILM refuses the early Sega CD tags explicitly rather than losing
video or misinterpreting their audio metadata. No external code was copied;
no early-codec RGB output, palette update or encoder interoperability has been
measured. See [the format boundary](../Codecs/Cinepak/SEGA-SPEC.md).

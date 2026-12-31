# AV1

Every sample of every stream below equals the reference decoders', film grain included. The decoder is
the one the AVIF reader uses; how it is built, what it covers and what it leaves out is in its
[SPEC](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Avif/SPEC.md).

| Streams | Result |
| --- | --- |
| AOM test vectors, 8 and 10 bits | 242 of 242 |
| [Argon](https://www.argondesign.com/products/argon-av1/) conformance streams, core sets of profiles 0, 1 and 2 | 2389 of 2389 |
| Argon, special, non Annex B and profile switching sets | 374 of 374 |
| Argon, error sets (deliberately invalid) | 335 streams refused or decoded, none fails otherwise |
| ten coding tool sets of libaom and one of SVT-AV1, in the tests | 11 of 11 |

The Argon stress sets were not run in full, the large scale tile sets not at all.

What the comparison turned up:

- The published MD5 sums of the two monochrome test vectors cover luma only.
- In a scalable stream each temporal unit shows one frame per spatial layer. `aomdec` puts out the last
  one unless `--all-layers` is given; so does this decoder.

Carriage: MP4 hands over the whole `av01` sample entry, Matroska the bare content of `av1C`. The
configuration OBUs in it are decoded first, so a stream that states its sequence header only there plays.
An AVIF-style RGB stream (identity matrix) comes out as RGB, not as YUV planes.

Speed: 24 pictures of 1280x720 take about 2.7 s on one busy core, dav1d 0.2 s.

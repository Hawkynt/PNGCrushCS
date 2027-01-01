# H.266 / VVC

Every sample of every stream below equals the reference decoder's. How the decoder is built, what it covers and what
it leaves out is in its
[SPEC](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Codecs/H266/SPEC.md).

| Streams | Result |
| --- | --- |
| [JVET conformance streams](https://www.itu.int/wftp3/av-arch/jvet-site/bitstream_exchange/VVC/) of the FDIS, 8 to 16 bits, 4:0:0 to 4:4:4, with several layers | 283 of 283 |
| nine streams of VTM 24.0, VVenC 1.15 and the JVET, in the tests | 9 of 9 |
| losslessly coded RGB | equals its source |
| damaged copies of small streams | about 34000 refused or decoded, none fails otherwise |

What the comparison turned up:

- `STILL_B_1` and `STILL444_B_1` publish the MD5 of their first picture alone, all a still picture decoder has to
  show. The other four pictures equal VTM's and FFmpeg's.
- `FIELD_A_4` and `FIELD_B_2` publish the MD5 of their frames; the decoder puts out the fields as they are coded.
- FFmpeg 9.1 gives up on `ILRPL_A_2` (two layers) after one picture; the MD5 published for both layers agree here.
- The palette is covered by the conformance streams only: VTM 24.0 stops in its own encoder when it is switched on.

Carriage: MP4 hands over the whole `vvc1` or `vvi1` sample entry, in which `vvcC` opens with version and flags;
Matroska the bare record. The parameter sets in it are decoded first. Transport and program streams (stream type
0x33) and `.vvc` files carry the byte stream of Annex B.

`VVC_CONFORMANCE` names a folder with the unpacked conformance streams, one folder each, for the test that runs them all.

There is no encoder: a licensing pool claims patents on H.266.

Speed: slow. One core decodes about two 1080p pictures a second (`CIIP_A_4`), FFmpeg 9.1 with its assembler about 13.

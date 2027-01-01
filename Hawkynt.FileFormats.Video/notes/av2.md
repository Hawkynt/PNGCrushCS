# AV2

Every sample of every stream below equals the reference decoder's (`avmdec` of AVM 1.0.0), film grain included. How
the decoder is built, what it covers and what it leaves out is in its
[SPEC](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Codecs/Av2/SPEC.md).

| Streams | Result |
| --- | --- |
| `avmenc` 1.0.0 with 130 sets of options, 8 and 10 bits, 4:0:0 to 4:4:4, up to 1280x720 | 130 of 130 |
| `scalable_encoder` of AVM, temporal and embedded layers | 6 of 6, the highest layer compared |
| thirteen small streams, in the tests | 13 of 13 |
| losslessly coded RGB | equals its source |
| damaged copies of small streams | about 5000 refused or decoded, none fails otherwise |

No conformance streams are published, and no other encoder exists. 3630 of 3865 branches of the decoder were reached.
Checked against nothing are above all:

- segment numbers predicted from the picture before, segments that force skipping or global motion, lossless segments
  beside lossy ones;
- tiles of unequal size, and multi-frame headers with tiles, filter or segment settings of their own;
- pictures of which no part is updated (BRU);
- several extended layers, atlases, operating points.

Global motion, inter-intra blocks, quantiser offsets, matrices of the stream, whole-sample motion and motion sampled
at every second place came from an encoder changed to choose them
([`force.patch`](https://github.com/Hawkynt/PNGCrushCS/blob/main/Tests/Hawkynt.FileFormats.Video.Tests/Fixtures/Av2/force.patch)).

`avmdec` puts out every embedded layer, pictures of different sizes one after the other. The film here shows the
highest one of each temporal unit.

Carriage: IVF (`AV02`), Matroska and WebM (`V_AV2`), MP4 (`av02`) and bare streams (`.av2`, `.obu`) all hold units
with their lengths. MP4 was not checked against a file, for lack of one.

There is no encoder: licensing pools form around patents on AV2.

Speed: slow. Five pictures of 1280x720 take about 2.8 s with the start of the program, `avmdec` 0.15 s.

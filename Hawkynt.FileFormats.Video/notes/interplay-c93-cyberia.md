# Interplay C93 (Cyberia)

Rung 1: decoder after FFmpeg `libavcodec/c93.c` (Anssi Hannula, 2007, LGPL-2.1-or-later). The encoder is new; no other exists. See the [packet specification](../Codecs/C93.md).

All pictures of 12 real films agree with FFmpeg n9.1, except that FFmpeg takes three palettes of `finmus.c93` from left-over bytes (see the [container note](interplay-c93-container.md)). Ten films (without the two variants of `finmus`) encoded again show the same pictures in FFmpeg:

| Film | Pictures | Original | From indices | From RGB |
| --- | ---: | ---: | ---: | ---: |
| `finmus` | 1,870 | 12,028,794 | 11,676,088 | 12,549,856 |
| `mutagen` | 903 | 3,891,743 | 2,752,643 | 3,214,211 |
| `logo` | 491 | 3,035,621 | 2,747,223 | 2,949,725 |
| `tun` | 412 | 3,425,282 | 3,318,658 | 3,500,720 |
| `map5` | 216 | 808,642 | 345,498 | 400,936 |
| `map7d` | 208 | 776,664 | 272,716 | 317,848 |
| `intro1` | 205 | 1,635,951 | 1,525,515 | 1,652,749 |
| `map3` | 187 | 648,703 | 261,639 | 305,053 |
| `rig_toff` | 185 | 638,283 | 349,687 | 429,825 |
| `6hy0wov` | 157 | 593,967 | 237,181 | 284,309 |

Sizes are bytes of coded pictures with their palettes. The tile codings shared with M95 are in `CyberiaTiles`.

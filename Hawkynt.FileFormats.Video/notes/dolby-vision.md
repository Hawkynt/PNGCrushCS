# Dolby Vision

Composed pictures agree with libplacebo within the rounding of its 32-bit arithmetic, and the metadata with FFmpeg field by
field. The format and its composition are in the
[SPEC](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/DolbyVision/SPEC.md).

| Film | Against | Mean difference, of 65535 | Largest |
| --- | --- | --- | --- |
| profile 8.4, 1920x1080, a phone's | libplacebo | 0.5 | 2 |
| profile 7 with a full enhancement layer, 3840x2160 | libplacebo | 2.1 | 54 |
| profiles 5, 7, 8.1 and 8.4, made for the test | libplacebo | up to 1.1 | 366, in dark colours |
| profile 10.4, AV1 | libplacebo | 0.3 | 6 |
| metadata of 1223 pictures | FFmpeg | equal but for the cases below | |

Where the metadata readers differ:

- Level 11: the order of white point and reference mode, see the SPEC.
- Level 3 in metadata of version 1 and level 253: FFmpeg does not read them.

Which decoder a stream gets:

| Stream | From the registry |
| --- | --- |
| tagged `dvh1`, `dvhe` or `dav1`; profile 5; profiles 8 and 10 with compatibility 0 | `DolbyVisionVideoDecoder` |
| everything else, profile 7 included | the decoder of the base layer, as a plain player shows it |

`DolbyVisionVideoDecoder.Create` composes the second kind as well, `CreateDualTrack` a film whose layers are two tracks.

Not done: a bare `.hevc` file and a transport stream do not say that they are Dolby Vision, so the registry shows the base layer; no
adaptation to a display.

Speed: a 1920x1080 picture takes about 0.4 s on two busy cores, decoding included, one of 3840x2160 with both layers about 3 s.

# AVIF and its AV1 decoder

## The AV1 decoder

Source: AV1 Bitstream & Decoding Process Specification (version 1.0.0 with errata 1); clause numbers
below are its own. `Codec/Av1Decoder` decodes stills and image sequences here and films in
`Hawkynt.FileFormats.Video` (`Av1VideoDecoder`). It takes whole OBUs in the low-overhead format.

```mermaid
flowchart LR
  obu[OBUs] --> hdr[sequence and frame headers]
  hdr --> mfmv[motion field, 7.9]
  slots[(8 reference slots)] --> mfmv
  mfmv --> tiles[tiles: modes, vectors, coefficients]
  slots --> pred[prediction, 7.11]
  tiles --> pred --> rec[residual added, 7.12 and 7.13]
  rec --> dbk[deblocking, 7.14] --> cdef[CDEF, 7.15] --> sr[super-resolution, 7.16] --> lr[loop restoration, 7.17]
  lr --> slots
  lr --> grain[film grain, 7.18.3] --> out[picture]
```

| Part | Covered |
| --- | --- |
| Profiles | 0, 1 and 2: 8, 10 and 12 bits; monochrome, 4:2:0, 4:2:2, 4:4:4; identity matrix |
| Frames | key, intra-only, inter and switch frames; `show_existing_frame`; error-resilient mode; sizes that change from frame to frame, with scaled references |
| Inter prediction | one or two of seven references, motion field projection, all interpolation filters, overlapped, warped and global motion, inter-intra, wedge, difference-weighted and distance-weighted compound |
| Intra prediction | every mode, palettes, chroma from luma, intra block copy |
| Residual | every transform, quantiser matrices, segmentation, quantiser and loop filter changes per superblock, lossless |
| Filters | deblocking, CDEF, super-resolution, Wiener and self-guided restoration, film grain |
| Tiles | uniform and stated spacing, any number of tile groups |
| Layers | operating point 0; of the frames of one temporal unit the one of the highest spatial layer is put out |

Rules a reader of the clauses may miss:

* A picture stored for reference has no film grain; grain is added to the copy put out only.
* The relative distance of two order hints (`get_relative_dist`) does not change its sign exactly when
  its arguments are swapped, if the distance is half the range. The order of the arguments matters.
* Film grain clips chroma that is scaled from luma even when luma has no scaling points.
* A frame that refers to a slot whose order hint differs from the one it announces gets a grey picture
  in that slot, as in libaom (`ref_order_hint`, 5.9.2).

Not decoded: tile lists (large scale tile decoding, clause 7.3). Such a stream needs its anchor
frames and the camera's choice of tiles from outside; `OBU_TILE_LIST` is skipped. Reserved profiles
are refused by name. Pictures above 2^28 luma samples are refused.

Damaged streams end in an `InvalidDataException`; the decoder goes on at the next key frame.

### Verification

Compared sample for sample with the MD5 sums published beside the streams, or with `aomdec` 3.15.3
and `dav1d` 1.6.0 where there are none.

| Streams | Result |
| --- | --- |
| AOM test vectors (8 and 10 bits, sizes 16 to 66 and 196 to 226, `cdfupdate`, `mv`, `mfmv`, SVC, film grain, monochrome, intra block copy, size changes) | 242 of 242 |
| [Argon](https://www.argondesign.com/products/argon-av1/) conformance streams, core sets of profiles 0, 1 and 2 | 2389 of 2389 |
| Argon, special, non Annex B and profile switching sets | 374 of 374 |
| Argon, error sets (deliberately invalid) | 335 streams refused or decoded, none fails otherwise |
| `Fixtures/av1`: ten coding tool sets of libaom and one of SVT-AV1, written by `make.sh` | 11 of 11 |
| Damaged copies of the fixtures | refused or decoded, never another exception |

`AV1_VECTORS` names a folder of `.ivf` streams with their `.md5` beside them; the test then
decodes all of them.

## The container

Sources: AV1 Image File Format 1.2, ISO/IEC 14496-12 clause 8 and ISO/IEC 23008-12; where they leave a
choice, libavif 1.4.2 `src/read.c` and `src/write.c` (behaviour only, nothing converted). The track
tables, the track writer and the transformations are `FileFormat.Heif.IsoBmffTracks`,
`IsoBmffTrackWriter` and `IsoBmffTransforms`, shared with HEIF.

```mermaid
flowchart LR
  item[primary item: still] --> dec[AV1 decoder]
  track[pict track: frames] --> dec
  aux[alpha item or auxv track] --> dec
  dec --> rgb[RGB by colr nclx, else by the stream] --> join[alpha joined, prem undone] --> clap --> irot --> imir --> out[RGB24 or RGBA32]
```

| Box | Read | Written |
| --- | --- | --- |
| `auxC`, `auxi` | only the alpha types count; depth maps and others are left alone; a track without `auxi` is alpha | `urn:mpeg:mpegB:cicp:systems:auxiliary:alpha` |
| `prem` reference | colours are divided by their alpha again | never: colours are stored unmultiplied |
| `colr` | `nclx` wins over the stream's matrix and range; ignored on alpha; `prof` and `rICC` are the ICC profile | `nclx`, and `prof` where there is a profile |
| `clap`, `irot`, `imir` | applied in this order, of items and of sample entries | never |
| `tkhd`, `elst` | `PlayCount`: flag "repeat" and duration / segment, 0 for an indefinite duration, `null` without an edit list | the same; no edit list where all durations are 0 |
| `stts`, `stss` | durations in milliseconds, sync samples | durations in milliseconds; every sample is a sync sample |
| `ccst` | ignored | intra pictures only |
| `Exif`, XMP (`mime`) | of the primary item, else of the track's own `meta` | in both |

* Alpha has full range by the standard. FFmpeg and GPAC write it in limited range and say so in the
  stream; it is spread to full range then.
* Exif's orientation is not applied, since HEIF leaves rotation to `irot` and `imir`. The `Exif` block
  stays whole; the metadata handed to other formats goes without the orientation.
* One decoder runs over each track from its first sample to its last, since a sample may refer to the
  ones before it. When a sequence is damaged but the file also has a still primary item, the still is
  kept and `SequenceRefusal` carries the reason.
* Decoded frames are budgeted at 384 MiB, checked from the sample entry before decoding.
* Other tracks, such as sound, are ignored. Pictures are handed out with 8 bits.
* Writing: every picture is a lossless key frame, 4:4:4 with the identity matrix, alpha a lossless
  monochrome one (profile 0, full range). The first frame is the primary item too. One frame with alpha
  gives the sequence an alpha track, in which frames without are opaque.

Not read: grids and other derived items, gain maps.

### Verification

| What | Against | Result |
| --- | --- | --- |
| 10 real sequences with 183 frames (libavif's test data, Link-U, Netflix; 8 to 12 bits, 4:2:0 to 4:4:4, alpha, depth, sound) | `avifdec` 1.4.2 at 16 bits | 8-bit alpha and colour equal; 10 and 12 bits within one step, the narrowing to 8 |
| 3 Link-U sequences with alpha, whose still names a missing item 0 as its alpha, which `avifdec` refuses; 15 frames, 8 to 12 bits | FFmpeg 9.1, limited range expanded | alpha of the frames equal, the still is opaque |
| `animated_alpha_sample_without_shown_frame.avif` | `avifdec` | both refuse the second frame; the still is kept |
| sequences of `avifenc` and FFmpeg 9.1: premultiplied, limited-range alpha, ICC | `avifdec` | alpha equal, colour within one step |
| 8 stills with `clap`, `irot`, `imir` | libheif 1.23.7 | equal |
| 18 written files, stills and sequences, 1x1 to 200x130, alpha, metadata, play counts | `avifdec`; libheif (the still) | equal to the source, metadata and play count present |
| 36564 damaged files | | refused or decoded |

`avifenc` 1.4.2 crashes when it writes a sequence with `irot`, `imir` or `clap`, so no such file was at
hand; the test turns a box of a written file into an `irot`.

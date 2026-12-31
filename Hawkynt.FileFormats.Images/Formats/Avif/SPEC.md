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

## Image sequences (`avis`)

Sources: AV1 Image File Format 1.1 clause 7 (image sequences) and ISO/IEC 14496-12 clause 8, as
described in libavif's `src/read.c` (structure only, nothing converted). The track tables are read
by `FileFormat.Heif.IsoBmffTracks`, shared with HEIF sequences.

* The first non-auxiliary `pict`/`vide` track whose sample entry is `av01` becomes
  `AvifFile.Frames` (RGB24, or RGBA32 when a track references it through `auxl` as its alpha), with
  durations from `stts` and the sync flag from `stss`. The configuration OBUs of
  `av1C` are decoded before the first sample.
* Each track has one decoder from its first sample to its last, since a sample may refer to the ones
  before it. When a sequence is damaged but the file also has a still primary item, the still is kept
  and `SequenceRefusal` carries the reason.
* Decoded frames are budgeted at 384 MiB, checked from the sample entry before decoding.
* Writing: every frame is a lossless 4:4:4 AV1 key frame (the only AV1 coding this library
  produces), in one `av01` track with `av1C` and `colr`; the first sample doubles as the primary
  still item. Brands `avis avif msf1 iso8 mif1 miaf`. Alpha tracks are not written.

### Verification of sequences

`avifenc` 1.4.2 (libaom 3.15.3), eight predicted frames with an alpha track: alpha equals `avifdec`'s
exactly, colour within one step, which is the rounding of its conversion to RGB. libheif 1.23.7 `heif-enc -S -A -L
--gop-structure intra-only` (libaom 3.15) decodes to the source exactly, as FFmpeg 9.1 (libdav1d) does. The writer's sequences are read by
`avifdec` 1.4.2 (all frames, durations kept) and by FFmpeg 9.1 (the track is its second stream)
to exactly the source.

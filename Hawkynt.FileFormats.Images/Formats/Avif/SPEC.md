# AVIF image sequences (`avis`)

Sources: AV1 Image File Format 1.1 clause 7 (image sequences) and ISO/IEC 14496-12 clause 8, as
described in libavif's `src/read.c` (structure only, nothing converted). The track tables are read
by `FileFormat.Heif.IsoBmffTracks`, shared with HEIF sequences.

* The first non-auxiliary `pict`/`vide` track whose sample entry is `av01` becomes
  `AvifFile.Frames` (RGB24, or RGBA32 when a track references it through `auxl` as its alpha), with
  durations from `stts` and the sync flag from `stss`. Each sample is decoded after the `av1C`
  configuration OBUs; when neither carries a sequence header, the last one seen is used.
* The AV1 decoder reconstructs intra frames only: a sequence decodes when every sample is a key or
  intra-only frame (`avifenc --keyframe 1`, libheif `--gop-structure intra-only`). A sample using
  inter prediction or `show_existing_frame` is refused by name; when the file also has a still
  primary item, the still is kept and `SequenceRefusal` carries that reason.
* Decoded frames are budgeted at 384 MiB, checked from the sample entry before decoding.
* Writing: every frame is a lossless 4:4:4 AV1 key frame (the only AV1 coding this library
  produces), in one `av01` track with `av1C` and `colr`; the first sample doubles as the primary
  still item. Brands `avis avif msf1 iso8 mif1 miaf`. Alpha tracks are not written.

Verification: libheif 1.23.7 `heif-enc -S -A -L --gop-structure intra-only` (libaom 3.15) decodes
to the source exactly, as FFmpeg 9.1 (libdav1d) does. The writer's sequences are read by
`avifdec` 1.4.2 (all frames, durations kept) and by FFmpeg 9.1 (the track is its second stream)
to exactly the source.

Not implemented: AV1 inter prediction (motion vectors, reference frames, OBMC, warped and global
motion, compound prediction) — this is what most `.avifs` files in the wild need.

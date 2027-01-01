# Interoperable Master Format composition (IMF, SMPTE ST 2067)

Sources: SMPTE ST 2067-2:2020 (core constraints), ST 2067-3 (playlist), ST 2067-5 (essence component), ST 2067-8 and ST 428-12 (sound labels), ST 2067-21:2023 (Application 2E), ST 377-1 and ST 377-4 (MXF, multichannel labels), ST 382 (PCM in MXF), ST 422 (JPEG 2000 in MXF), ST 429-8/-9 (packing list, asset map), ST 2001-1 (descriptors as XML), ITU-T T.800 Tables A.10, A.52 and A.53 (JPEG 2000 profiles), T.814 Annex D with H.273 (colour code points) (rung 3); FFmpeg `libavformat/imfdec.c`, `imf_cpl.c`, `imf.h` (LGPL-2.1-or-later, rung 1, converted; see `THIRD-PARTY-NOTICE.FFmpeg-IMF.txt`).

The file opened is the Composition Playlist (root `CompositionPlaylist` in a `http://www.smpte-ra.org/schemas/2067-3/…` namespace). It needs `Id`, `ContentTitle`, `EditRate` ("numerator denominator") and a `SegmentList`. Each `Segment` holds a `SequenceList`; `MainImageSequence` and `MainAudioSequence` elements (any namespace) are read, sequences with the same `TrackId` forming one virtual track across segments. Each `Resource` names a `TrackFileId`, `IntrinsicDuration`, optional `EntryPoint` (default 0), `SourceDuration` (default intrinsic − entry), `RepeatCount` (default 1) and an optional `EditRate` overriding the CPL's. Marker sequences, essence descriptors and other sequence kinds are ignored.

Track files are found through the asset map `ASSETMAP.xml` (ST 429-9) beside the CPL: asset `Id` → first chunk `Path`. A supplemental package plays track files of the package it adds to: those its own asset map lacks are looked up in the asset maps the caller names, then in the folders next to the package. Since bytes carry no folder, `ReadSelfContained` embeds the asset maps in the CPL with absolute paths. Each track file is an MXF with one stream, read by the MXF demuxer.

Packets follow FFmpeg's IMF demuxer. Every repetition of a resource is placed on the track's timeline; the track file is entered at the entry point and its packets are shifted by (resource start − entry point). A packet crossing the resource's end has its duration clamped; 24-bit PCM packets are also shortened to the samples that remain. A sound resource entered mid-edit-unit starts at the entry sample and continues in packets as large as the track file's own, which is how FFmpeg's MXF demuxer cuts after seeking. Tracks are interleaved by reading the track whose playback time is least, the lowest index on a tie. The image track is stream 0, then the audio tracks.

## Writing

One image track and any number of sound tracks, each in an MXF file of its own, become one segment.

```mermaid
flowchart LR
  P[JPEG 2000 pictures] -->|"in an IMF or broadcast profile: kept"| I["&lt;name&gt;-image.mxf"]
  P -->|"others: recoded without loss"| I
  Q["other codecs of the MXF writer"] -->|"no application named"| I
  S[PCM sound] -->|"24 bit, labelled"| A["&lt;name&gt;-audio.mxf"]
  I --> C["CPL, repeats the descriptors"]
  A --> C
  C --> K[PKL_*.xml] --> M[ASSETMAP.xml]
```

The packing list states the SHA-1 hash and size of each asset. All UUIDs derive from the content, so the same input gives the same package. `Finish` returns the CPL alone, with the asset map embedded and the track files as `data:` URIs.

### Track files

| Part | Rule |
| --- | --- |
| Pattern | OP1a, one track; the UUID ending the file package's UMID is the `TrackFileId` |
| Header partition | header metadata, then at least 8 KiB of fill up to a multiple of 16 KiB |
| Body partitions | essence, then the index table for it; a new pair every 60 seconds of pictures |
| Footer partition | empty, followed by the random index pack |
| Pictures | one KLV triplet each (ST 422, progressive) |
| Sound | one clip, edit rate = sample rate (ST 382) |

### Pictures

| Part | Rule |
| --- | --- |
| Codestream kept | `Rsiz` names a broadcast contribution profile (0x01, 0x03) or an IMF profile (0x04 to 0x09) that has a picture coding label, the same in every picture |
| Codestream recoded | reversible profile 0x07 (to 2048x1556), 0x08 (to 4096x3112) or 0x09 (to 8192x6224), the lowest mainlevel the sample rate fits, sublevel 0 |
| Its structure | one tile, 5/3 wavelet, 32x32 code-blocks, precincts of 128 in the lowest resolution and 256 above, order CPRL, one tile-part for each component, `TLM`; 4 decomposition levels, 5 from 2048 columns, 6 from 4096 |
| Opacity | a fourth component that is opaque everywhere is left out |
| RGB | RGBA descriptor, full range, or limited where stated |
| YCbCr | CDCI descriptor, limited range, 4:2:2 or 4:4:4 |

| Colour | Transfer | Primaries |
| --- | --- | --- |
| COLOR.1, COLOR.2 | BT.709 | BT.601, 625 and 525 lines |
| COLOR.3 | BT.709 | BT.709; also pictures that state nothing, and sRGB |
| COLOR.5 | BT.2020 | BT.2020 |
| COLOR.6 | PQ | P3 D65 |
| COLOR.7 | PQ | BT.2020 |
| COLOR.8 | HLG | BT.2020 |

The CPL names Application 2E (`http://www.smpte-ra.org/ns/2067-21/2021`) only where size, rate, sampling, depth and colour are a combination of its Table 3. Another rate or depth still makes a package, without that claim.

### Sound

Little-endian PCM of 16 or 24 bits at 48 or 96 kHz with 1 to 16 channels. 16-bit samples get a zero low byte. Sound shorter than the picture ends in silence; of longer sound the CPL plays the part under the picture. Channels are in the order of WAVE files and labelled so: 1 mono, 2 stereo, 5 is 5.0, 6 is 5.1, 8 is 7.1DS; any other number becomes numbered sources, because the number does not tell the layout. ISO 639-2 languages are written as RFC 5646 tags.

### Limits

Refused by name: more or fewer than one video stream, subtitle and data streams, 4:2:0, grey, transparent and field-coded pictures, full-range YCbCr, fewer than 8 bits, colour outside the table, more than 8192x6224, other sound rates and codecs. ProRes and the other codecs the MXF writer wraps make a package that plays, but not one of Application ProRes (RDD 45) or Application 4.

The transfer label for sRGB pictures is that of BT.709: Application 2E has none for sRGB.

## Verification

Checked with FFmpeg n9.1 and Netflix Photon 5.0.1.

`PhotonFindsNoError` (opt-in, `PHOTON_LIB` = folder of its jar files): no error and no warning. The same holds for eleven packages up to 3840x2160 in RGB 8 and 16 bit, 4:2:2 in 8, 10 and 12 bit, 4:4:4 in 10 bit, BT.601, BT.709, BT.2020 and P3 with PQ or HLG, one of them 1000 pictures long, with 1 to 16 sound channels. `FFmpegPlaysTheSamePicturesAndSound`: FFmpeg demuxes the same packets and decodes the same samples of picture and sound.

`RealPackagesPlayLikeFFmpeg` (opt-in, `IMF_SAMPLES`): FFmpeg's FATE packages `imf/countdown` (JPEG 2000 image with entry points and a 24-fold repeat, 41 packets) and `imf/countdown-audio` (image plus 24-bit stereo audio with shortened and entry-shifted sound packets, 197 packets; not redistributed) play here to ffprobe `-f imf`'s (stream, pts, dts, size) exactly. `FFmpegPlaysTheWrittenPackageToTheSamePackets`: a package written here, its CPL edited to play resources with repeats, plays identically in ffprobe and FFmpeg decodes it. Entry points other than 0 are not used there because FFmpeg cannot seek in the MXF writer's long-GOP MPEG-2 track files; they are covered by the real packages.

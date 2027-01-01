# JPEG XS video (`jxsm`)

ISO/IEC 21122 pictures as films. The codestream, with temporal coding, is described in
[the image format's specification](../../../Hawkynt.FileFormats.Images/Formats/JpegXs/SPEC.md); this is how containers carry it.
There is a decoder and no encoder: coding JPEG XS is covered by patents of a licensing pool. Codestreams that exist already can be
copied from one container into another.

## Sources

| Subject | Rung | Source |
| --- | --- | --- |
| transport stream | 1 | FFmpeg `mpegts.c` (LGPL-2.1-or-later) for the header of access units, GStreamer `tsmux`, `tsdemux` (LGPL-2.0-or-later) for the descriptor; see `THIRD-PARTY-NOTICE.JpegXs.txt` |
| sampling structure numbers | 1 | oxideav-jpegxs (MIT) |
| MXF | 3 | SMPTE ST 2124:2020; no compatible source writes or reads all of it |
| MP4 | 4 | the boxes `jpvi`, `jxpl` of the picture file, in which their layout was checked; ISO/IEC 21122-3 is not free |

## Packet

One picture: a codestream, or for an interlaced picture two of the same layout, first field first. They are cut by the lengths the
precincts state, for a marker may occur inside entropy-coded data. Zero bytes may follow.

## Description of the pictures

Every container states the same fields.

| Field | Bits | Meaning |
| --- | ---: | --- |
| `brat` | 32 | highest rate in Mbit/s |
| `frat` | 32 | 2 bits 0 progressive, 1 top field first, 2 bottom field first; 6 bits 1 whole rate, 2 divided by 1.001; 8 bits 0; 16 bits rate |
| `schar` | 16 | 1 bit "stated"; 7 bits 0; 4 bits depth - 1; 4 bits sampling |
| `Ppih`, `Plev` | 16 + 16 | profile and level as in the codestream |
| colour | 8 + 8 + 8 + 1 | primaries, transfer, matrix (ITU-T H.273), full range |

Sampling: 0 4:2:2, 1 4:4:4, 2 RGB, 3 4:2:0, 4 4:2:2 with alpha, 5 4:4:4 with alpha, 6 RGB with alpha.

RGB is what sampling 2 or 6, matrix 0, or the codestream's own colour transform says. Nothing said means YCbCr of BT.709 in limited range.

## Containers

```mermaid
flowchart TB
  subgraph TS[Transport stream]
    direction LR
    P["PMT: stream type 0x32,<br>descriptor 0x3F / 0x14"] --> U["PES, stream id 0xBD"] --> J["jxes header, 30 bytes"] --> C1[codestream or two]
  end
  subgraph MXF
    direction LR
    D["CDCI or RGBA descriptor<br>+ JPEG XS sub-descriptor"] --> E["element 15 01 1A 01,<br>per picture or one clip"] --> C2[codestream or two]
  end
  subgraph MP4
    direction LR
    S["sample entry jxsm:<br>jpvi, jxpl, colr"] --> M[sample] --> C3[codestream or two]
  end
  subgraph RAW[".jxs, .jxsc"]
    C4[codestream] --> C5[codestream] --> C6[...]
  end
```

- **Transport stream**: the descriptor holds a version (0), width and rows of a codestream (16 bits each), the fields above up to
  `Plev`, the largest buffer (32 bits, `brat` / 160), a buffer model (2), colour, and flags. The access unit begins with its length
  (32 bits), `jxes`, the fields above and a time code (hours, minutes, seconds, frames). The PES length is 0 above 65535 bytes.
- **MXF**: container label `060E2B34 0401010D 0D010301 0221ww00`, `ww` 1 pictures, 2 interlaced pictures, 3 a clip; coding label
  `060E2B34 0401010D 04010202 0308pp00`, `pp` 1 or by profile. Interlaced pictures have the frame layout "separate fields", the
  rows of one field, and the field dominance. Items of the sub-descriptor: `0401060B 01` to `08`: profile, level, width, rows,
  components, component table, precinct width, slice height. Its key ends in `01 81 02`.
- **Raw**: one codestream is a picture and belongs to the image format; two and more are a film, without rate, colours or fields.

## Refused

| What | Where | Why |
| --- | --- | --- |
| encoding | everywhere | patents of a licensing pool |
| fields with temporal coding | decoder | nothing states what a field refers to |
| more than two codestreams, or two of different layout | decoder | not a picture |
| temporal coding, grey pictures, sensor mosaics | MXF writer | no label or descriptor for them |
| progressive and interlaced pictures in one stream | TS and MXF writer | stated once for all |
| fields, a single picture | raw writer | would come back as something else |
| a sample entry that has to be made up | MP4 writer | its layout is not confirmed |

## Verified

- Decoder: six raw films, 4:2:2 at 10 bits, 4:2:0, 4:4:4 and RGB at 8 and 10 bits, three with temporal coding, equal the reference
  decoder of ISO/IEC 21122-5 picture for picture.
- Reading: a transport stream of GStreamer 1.28 and an MXF file of bmx 1.6 give the same pictures, with rate, size and colours.
- Writing: FFmpeg n9.1 takes the unchanged codestreams out of transport streams written here, bmx `mxf2raw` out of MXF files,
  GStreamer's `tsdemux` out of transport streams to which clock references were added (this package writes none, and `tsdemux`
  hands out nothing without them).
- Not verified for want of files: interlaced films of other programs, clip-wrapped MXF, MP4.

## Hypotheses

- The MP4 sample entry holds `jpvi`, `jxpl` and `colr` as a picture file does, directly or inside `jpvs`.
- Sampling 3 is 4:2:0; GStreamer knows no name for it.

# Motion JPEG 2000 (MJ2)

Sources: ISO/IEC 15444-3 as described by the Library of Congress FDD (fdd000127) and ISO/IEC 15444-1 Annex A (SIZ) and Annex I (JP2 boxes) (rung 3); FFmpeg `libavformat/mov.c` (LGPL-2.1-or-later, rung 1; see `THIRD-PARTY-NOTICE.FFmpeg-MJ2.txt`).

An MJ2 file is an ISO base media file that opens with the JPEG 2000 signature box (`0000000C 6A502020 0D0A870A`) followed by a file type box listing `mjp2` (or `mj2s`, simple profile) as major or compatible brand. Real files may use another major brand (`jpm `) and list `mjp2` only as compatible, so all brands are checked. A still JP2 or JPX image has the same signature box but no motion brand and is not claimed.

The boxes and sample tables are those of every ISO base media file and are read by the MP4 demuxer. A video track's sample entry is `mjp2`: a visual sample entry followed by a JP2 header box (`jp2h` with `ihdr`, `colr`, optionally `bpcc`, `pclr`, `cmap`) and optional `fiel`, `jp2p`, `jsub`, `orfo` boxes. Each sample is one JPEG 2000 codestream (two for field-coded pictures). The reader reports the codec as `jpeg2000` and takes the width, height and bit depth from `ihdr` when the visual entry omits them.

The writer emits the signature box, `ftyp` with major brand `mjp2` and compatible `mjp2 mj2s`, then the MP4 writer's media data and movie box. A stream that already brings a whole `mjp2` sample entry keeps it; otherwise one is built from the first codestream's SIZ marker: `ihdr` (bits per component 255 and a `bpcc` box when the components differ), an enumerated `colr` (greyscale for one or two components, sYCC when chroma is subsampled, sRGB otherwise) and a progressive `fiel` box. Every sample is a key frame. Streams tagged `mjp2`, `IPJ2` (this package's JPEG 2000 video encoder) or named `jpeg2000` are accepted; other video codecs are refused. JPEG 2000 coding itself belongs to the image package's codec.

## Verification

Checked with FFmpeg n9.1. `FFmpegDemuxesTheWriterOutputToTheSamePackets`: twelve lossless codestreams from the image package's JPEG 2000 writer, written here, demux in ffprobe (mov demuxer) to the same (stream, pts, dts, size, key) list, with codec `jpeg2000`, and FFmpeg decodes the first picture. `RealFilesDemuxLikeFFmpegAndSurviveAPacketCopy` (opt-in, `MJ2_SAMPLES`): `spot-day.mj2` (1280x1110, major brand `jpm `; not redistributed) demuxes to ffprobe's packets, and its packet copy re-reads with the same timestamps and sizes. `DetectionTellsMotionFromStillsAndFromPlainIsoMedia` keeps JP2 stills and plain MP4 files away from this entry.

# Motion JPEG 2000 (MJ2)

Sources: ISO/IEC 15444-3 as described by the Library of Congress FDD (fdd000127), ISO/IEC 15444-1 Annex A (SIZ) and Annex I (JP2 boxes), ITU-T T.801 Table M.25 (colour spaces) (rung 3); FFmpeg `libavformat/mov.c` (LGPL-2.1-or-later, rung 1; see `THIRD-PARTY-NOTICE.FFmpeg-MJ2.txt`).

An MJ2 file is an ISO base media file that opens with the JPEG 2000 signature box (`0000000C 6A502020 0D0A870A`) followed by a file type box listing `mjp2` (or `mj2s`, simple profile) as major or compatible brand. Real files may use another major brand (`jpm `) and list `mjp2` only as compatible, so all brands are checked. A still JP2 or JPX image has the same signature box but no motion brand and is not claimed.

The boxes and sample tables are those of every ISO base media file and are read by the MP4 demuxer. A video track's sample entry is `mjp2`: a visual sample entry followed by a JP2 header box (`jp2h` with `ihdr`, `colr`, optionally `bpcc`, `pclr`, `cmap`) and optional `fiel`, `jp2p`, `jsub`, `orfo` boxes. Each sample is one JPEG 2000 codestream (two for field-coded pictures). The reader reports the codec as `jpeg2000` and takes the width, height and bit depth from `ihdr` when the visual entry omits them.

The writer emits the signature box, `ftyp` with major brand `mjp2` and compatible `mjp2 mj2s`, then the MP4 writer's media data and movie box. A stream that already brings a whole `mjp2` sample entry keeps it; otherwise one is built from the first codestream's SIZ marker: `ihdr` (bits per component 255 and a `bpcc` box when the components differ), an enumerated `colr` (greyscale for one or two components, sYCC when chroma is subsampled, sRGB otherwise) and a progressive `fiel` box. Every sample is a key frame. A packet that is a whole JP2 file gives its own `jp2h`, and only its codestreams are stored. Streams tagged `mjp2` or `IPJ2`, or named `jpeg2000`, are accepted; other video codecs are refused.

## Pictures

`Jpeg2000VideoDecoder` and `Jpeg2000VideoEncoder` code the pictures with the image package's JPEG 2000 coder, for this container and any other that names the codec `mjp2`, `MJ2C` or `jpeg2000`.

| Part | Rule |
| --- | --- |
| Sample | a bare codestream, `jp2c` boxes, or a whole JP2 file, whose `jp2h` goes before the one of the sample entry; bytes behind EOC are ignored |
| `fiel` | count 1 or 2, then the order: 1 and 9 store the field with the top row first, 6 and 14 second; 0 is read as 1. `ihdr` describes one field, the visual sample entry the whole picture |
| `colr` | the enumerated space with the highest precedence, the first of equals |
| 16, 17 | sRGB, grey |
| 18, 3 | YCbCr, BT.601 matrix, full range |
| 4 | YCbCr, BT.601 matrix, limited range |
| 1, 22 | YCbCr, BT.709 matrix, limited range |
| method 5 | H.273 code points for primaries, transfer and matrix, and a full-range bit; they go before every enumerated space |
| none | sub-sampled chroma means YCbCr, three full-size components RGB |
| `pclr`, `cmap` | palette columns of up to 16 bits |
| `cdef` | opacity as the last of two or four channels |

Depths that have no pixel format go to the next one: YCbCr by a shift, grey and RGB scaled so that white stays white. YCbCr with opacity is handed out as RGBA. The encoder is lossless (5/3 wavelet, five levels, one tile), uses the colour transform for RGB only, and states limited range as spaces 18, 1 or 4, and 18 again, the middle one at a higher precedence: OpenJPEG takes the first specification, FFmpeg the last, and both know 18 alone. BT.2020 and P3 primaries and the PQ and HLG transfers have no enumerated space here and are stated with method 5.

Refused by name: more than four components, CMYK, Lab and other spaces, colour channels in another order, code-block modes bypass, reset, termination and predictable termination, regions of interest, progression changes, packed packet headers. Refused as damaged: a codestream without EOC, cut off or lacking a tile.

Not verified: the numbers of `fiel` are those of QuickTime, and no public film with two fields was found; the normative text of ISO/IEC 15444-3 was not available.

## Verification

Checked with FFmpeg n9.1. `FFmpegDemuxesTheWriterOutputToTheSamePackets`: twelve lossless codestreams from the image package's JPEG 2000 writer, written here, demux in ffprobe (mov demuxer) to the same (stream, pts, dts, size, key) list, with codec `jpeg2000`, and FFmpeg decodes the first picture. `RealFilesDemuxLikeFFmpegAndSurviveAPacketCopy` (opt-in, `MJ2_SAMPLES`): `spot-day.mj2` (1280x1110, major brand `jpm `; not redistributed) demuxes to ffprobe's packets, and its packet copy re-reads with the same timestamps and sizes. `DetectionTellsMotionFromStillsAndFromPlainIsoMedia` keeps JP2 stills and plain MP4 files away from this entry.

`Jpeg2000VideoCodecTests`: FFmpeg decodes films of 27 pixel formats written here to the same samples, and each field to its rows; 17 films by FFmpeg's encoder decode as FFmpeg decodes them, exactly with the 5/3 wavelet and within one step with the 9/7. Films by OpenJPEG 2.4.0 (`opj_mj2_compress`: 4:2:0, 4:2:2, 4:4:4, odd sizes, layers, precincts, 9/7) agree the same way. Opt-in with `MJ2_SAMPLES`: `spot-day.mj2` (4:2:2, 12 bits, 9/7) and `mj2c.avi` (Morgan, 4:2:2) are within one step of FFmpeg. FFmpeg takes no colour space from the sample entry, so it shows 4:4:4 YCbCr of any `.mj2` as RGB, and it decodes the first field only.

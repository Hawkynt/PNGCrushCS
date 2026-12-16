# Disney Animation Studio CFAST (.cft)

Container contract for [#1244](https://github.com/Hawkynt/PNGCrushCS/issues/1244).
This is a read-only container; the issue's explicit writing policy takes precedence
over its generic muxing checklist. CFAST picture decoding is separate from demuxing.

## Evidence and provenance

- [ArchiveTeam's CFAST layout](https://fileformats.archiveteam.org/wiki/CFAST_Disney_Animation_Studio)
  (CC0) describes the header, independently compressed bitplanes, palette and colour
  cycling records, including the LOCK signature.
- [Librempeg demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/cfast.c)
  and [decoder](https://github.com/librempeg/librempeg/blob/master/libavcodec/cfast.c)
  (actual file headers: GPL-3.0-or-later, incompatible for copying into LGPL).
  Sourcing rung 2: derive byte layout and expected behavior, no source conversion.
  The demuxer supports GUCF/STDY and supplies one video stream at 15 fps.
- [Public sample index](https://sembiance.com/fileFormatSamples/video/disneyCFAST/)
  lists CFT files including MICKEY.CFT, PLUTO.CFT and 2LEGRUN.CFT. The binary
  corpus and its redistribution terms have not been verified. Tests use original
  constructed bytes, not copyrighted animation samples.

## Wire layout

All multi-byte numbers are big endian. Offsets below are relative to the start
of their structure.

| File prefix | Meaning |
| --- | --- |
| 4 bytes | ASCII GUCF, STDY or LOCK |
| STDY/LOCK only: u16 + that many bytes | Copyright/description text; encoding unspecified |

The bitmap header follows immediately:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | Raster width (positive, representable as Int32) |
| 4 | 4 | Raster height (positive, representable as Int32) |
| 8 | 4 | Amiga screen width |
| 12 | 4 | Amiga screen height |
| 16 | 1 | Bitplane count, 1–5 |
| 17 | 6 | Two RGB triples for palette indices 0 and 1 |
| 23 | 1 | Length N of opaque extension |
| 24 | N | Extension bytes |
| 24 + N | 4 | Declared frame count |

The bytes from offset 16 through the end of the extension are codec private
data, in their original order. The file prefix and the first 16 bitmap-header
bytes are container private data (including original signature, description
and screen geometry). One video stream is exposed with canonical tag GUCF,
codec ID cfast, and original signature as handler; bit depth is the plane
count. Frame rate 15/1 and time base 1/15 are the reference player's default,
not a measured field in the header.

For each declared frame, in order:

* For each bitplane: u32 compressed byte length and exactly that many bytes.
* u8 count P, then P RGB triples (3 × P bytes).
* u8 count C, then C colour cycling records of 44 bytes each (indices,
  control fields, rate and a 32-byte index list).

The entire contiguous frame, including the length and count fields, is the
coded packet. The demuxer does not decompress RLE or interpret palette cycling.
A frame has ordinal PTS/DTS (starting at zero), duration 1 and is independently
coded. No stored seek index or additional media stream is documented.
The frame count delimits the packet walk; any remaining bytes are possible
exposure-sheet metadata of unspecified structure, not another frame. They
remain in the original file buffer and are not interpreted.

## Observable behavior

- Given a valid GUCF, STDY or LOCK header and complete frames, when detected
  and demuxed, then exactly the declared stream and frame packets are returned
  with byte-exact palette and cycling data, configuration and ordinal timing.
- Given a damaged signature, when probed, then CFAST does not claim it.
- Given incomplete header fields or out-of-range dimensions/planes, when
  opened, then an InvalidDataException is raised.
- Given a truncated plane, palette or cycle block, when enumerated, then all
  earlier complete frames are delivered and the incomplete frame raises
  InvalidDataException; lengths never cause allocation or out-of-bounds reads.
- Given a request to read an absent stream, then no packets are returned.
- Given CFAST as a mux destination, then the registry does not advertise a
  writer; generating new files, packet-copy remux to CFAST, SEC files,
  exposure-sheet interpretation, and frame/cel decoding are not supported here.

## Oracle validation

Compare GUCF and STDY with a Librempeg build using
`ffprobe -f cfast -show_streams -show_packets -show_data input.cft`.
For picture decoding use
`ffmpeg -f cfast -i input.cft -f framemd5 -pix_fmt rgb24 out.framemd5`
once a decoder is available. LOCK is documented by ArchiveTeam but not accepted
by Librempeg's probe; its behavior needs verification with a real LOCK file.
The NUnit ExternalTool tests compare stream metadata, timestamps, key flags and
SHA-256 packet hashes with that command when LIBREMPEG_FFPROBE names a
Librempeg ffprobe executable. Set CFAST_SAMPLES to a local CFT corpus to enable
real-file comparisons. A viewer test verifies recognition and the absence of a
write target; playback requires a decoder. Oracle execution, corpus-wide
comparison and viewer playback are not yet verified.
No writer exists, so writer-oracle and mux round-trip tests are inapplicable.

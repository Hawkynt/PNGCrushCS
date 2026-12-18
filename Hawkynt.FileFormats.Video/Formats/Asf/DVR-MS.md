# DVR-MS (Stream Buffer Engine)

DVR-MS uses the ASF Header and Data Object GUIDs, not a unique file signature.
Reuse the existing ASF object scanner, stream declarations, packet walk and writer.
The `.dvr-ms` target is registered separately as `VideoFormat.DvrMs`. An ASF
signature alone cannot identify a recording as native SBE. Prefer DVR-MS only
when a bounded header scan finds a declared native `DVR ` video tag, embedded
SBE audio or caption media type, or native SBE timing/frame extension. Otherwise the
shared signature identifies ordinary ASF; a marker beyond the registry's
probe window does not prevent the shared ASF reader from opening the file.
Selecting the DVR-MS writer explicitly converts ordinary MPEG-2 video stream
descriptions to the `DVR ` tag and emits native timing/frame extensions. MP2
and AC-3 with existing WAVEFORMATEX descriptions are carried without rewriting
coded audio. New audio-only recordings without an existing SBE audio declaration
are refused rather than inventing the undocumented embedded media type wrapper.
Unrelated video/audio codecs are refused by name on the DVR-MS writer only.

## Observable behaviour

- Given a Binary Media stream whose type data begins with the DVR-MS audio
  GUID 31178C9D-03E1-4528-B582-3DF9DB22F503, when opening its stream
  declaration (including inside Extended Stream Properties), interpret the
  WAVEFORMATEX at byte 64 of its type data as audio. Preserve that header
  as codec private data and the full embedded media type as container private
  data. On ASF remux, restore the Binary Media stream declaration inside an
  Extended Stream Properties object; retain declaration order. Reject a wrapper
  whose WAVEFORMATEX does not match the supplied codec private data.
  Ordinary Binary Media must remain data. A truncated embedded audio declaration
  is refused rather than silently classified as data. Since the embedded audio
  tag may be wrong, inspect at most the first 2 MiB of the Data Object and
  64 KiB of each embedded audio stream. Two consecutive valid MP2 or AC-3
  frame headers override the declared tag; otherwise keep the declaration.
  Correct only the WAVEFORMATEX tag on remux if probing disproved it.
- Given an ASF Extended Content Description or file-level Metadata / Metadata
  Library record (stream number zero), read the title and preserve named
  SBE annotations such as WM/MediaStationName, WM/MediaOriginalChannel and
  WM/MediaOriginalBroadcastDateTime. Write these names and values back through
  the ASF extended descriptor mechanism; recording creation time remains in File
  Properties. For native recordings retain the original ASF descriptor type,
  raw value, file/stream association and language in container metadata entries.
  Preserve both extended content descriptors and Metadata/Metadata Library
  records on remux; an original raw record takes precedence over its display
  text. A recording attribute supplied only as text uses a Unicode descriptor.
- Given the native video FourCC `DVR `, preserve the tag and route it to the
  existing MPEG-2 video decoder. Header dimensions are not independently validated.
- Given a DVR-MS audio or video declaration and an encrypted-stream flag, or an ASF
  content-encryption object or affirmative SBE protection attribute, refuse
  playback/remux with a DRM-specific diagnostic. No decryption is attempted.
- Given MPEG-2 video and MP2/AC-3 audio with valid ASF stream descriptions,
  mux their coded packets via the ASF writer without re-encoding. For native
  `DVR ` video or an embedded audio declaration, write the declared SBE timing
  payload extension (48 bytes) and preserve signed/unknown presentation times.
  Preserve native video frame key flags with the four-byte video extension.
  An ASF round-trip does not establish native Windows Media Center authoring
  compatibility, and ordinary MPEG-2 streams without native declarations
  continue to use ordinary ASF headers.
- Walk complete ASF media objects lazily, as for ASF. Native SBE media objects
  may not align with MPEG picture/audio access units; packet key-frame flags
  may be inaccurate. Parse per-stream payload extension declarations in order,
  including variable-length extensions (length word precedes their data). The
  native timing GUID FD3CC02A-06DB-4CFA-801C-7212D38745E4 carries a signed
  100 ns presentation time at offset 8, converted to milliseconds less preroll;
  -1 means unknown. A truncated timing extension leaves the ordinary timestamp intact.
  The video frame GUID DD6432CC-E229-40DB-80F6-D26328D2761F carries a DWORD;
  only a new frame (bit 3) of type I (low three bits = 1) is a key frame.
  These flags describe media objects. For `DVR ` video, assemble MPEG-2 pictures
  across media-object boundaries using the MPEG picture, sequence and GOP start
  codes, including prefixes divided across consecutive media objects. A new
  picture, sequence or GOP after a picture starts the next unit. Preserve all
  bytes including initial and final bytes; a media-object timestamp is claimed
  at most once, by the first access unit starting in that object. The picture
  coding type supplies the key flag when a complete picture header is available;
  otherwise preserve the originating object's flag. Never accumulate more than
  32 MiB for one unfinished unit. Audio and opaque data remain media objects.
  Skip native MPEG video media objects longer than 100 bytes containing only
  zeroes (the radio-recording placeholder identified by FFmpeg). Preserve
  command and binary media as opaque data with their original stream type GUID;
  unknown stream types are refused by GUID on mux, never silently dropped.
  Recognize the embedded NTSC caption GUID 670AEA80-3A82-11D0-B79B-00AA003767A7
  and ATSC caption GUID B88B8A89-B049-4C80-ADCF-5898985E22C1 as subtitle
  streams. Preserve the complete binary declaration and packet bytes with
  native timing extensions. Rendering or transcoding these captions is not
  implemented; their MPEG user-data counterparts remain in the video bytes.
  `DvrMsContainer.ReadPacketsFrom` starts a selected video stream at a restartable
  key picture (sequence header before the I picture), at or before the requested
  millisecond timestamp. Use a valid ASF Simple Index when packet sizes are fixed,
  verifying the File ID, interval, entry count and packet range; confirm the
  indexed candidate by scanning actual video packets. Missing, unsupported or
  damaged indexes and unsuitable candidates fall back to a scan from the start.
  The writer uses explicitly-sized packets and does not emit a fixed-packet
  Simple Index. Packet-for-packet ffprobe parity is not yet measured.

## Sources and validation

- Microsoft, [About the dvr-ms File Format](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/mstv/about-the-dvr-ms-file-format).
- Microsoft, [Detecting Content Protection in Recorded TV Files](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/mstv/detecting-content-protection-in-recorded-tv-files).
- [FFmpeg ASF demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/asfdec_f.c)
  and [GUID definitions](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/asf_tags.c)
  (LGPL-2.1-or-later, sourcing rung 1). The wire identifiers and offsets
  are factual interoperability constants; no external implementation code is copied.
- [FFmpeg RIFF codec mapping](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/riff.c), native `DVR ` MPEG-2 tag.
- VLC `modules/demux/asf/libasf_guid.h` and `asfpacket.c`: factual extension GUIDs and flag masks only; no implementation code copied.
- Microsoft, [Editing and Authoring dvr-ms Files](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/mstv/editing-and-authoring-dvr-ms-files): native time scale and non-GOP-aligned samples.
- [CCExtractor ASF constants](https://github.com/CCExtractor/ccextractor/blob/master/src/lib_ccx/asf_constants.h): factual NTSC/ATSC media type GUIDs; no source code reused.
- Microsoft, [Attribute List](https://learn.microsoft.com/en-us/windows/win32/wmformat/attribute-list): ASF descriptor data types.
- [MultimediaWiki DVR-MS](https://wiki.multimedia.cx/index.php/DVR-MS).
- [Sample corpus](https://samples.ffmpeg.org/dvr_ms/) (not redistributed). With
  FFmpeg n9.1, all 12 recordings were compared (`DvrMsRealSampleOracleTests`, opt-in
  via DVR_MS_SAMPLES): every MPEG-1/2 video, MP2 and AC-3 stream (24 streams) is byte
  for byte FFmpeg's `-c copy -copyinkf` elementary stream, and the native remux keeps
  every packet's bytes, timestamp and key flag. In the three cut-short recordings
  (`microsoft-new-way-to-shove-mpeg2-in-asf`, the MPEG-1 Channel 4 cut and the
  Survivor cut, whose Data object states 6.8 GB) this reader stops after the last
  complete media object, where FFmpeg also hands out the incomplete one; up to that
  point the bytes are identical. FFmpeg pairs streams by codec, since it also numbers
  attached cover pictures. The FFmpeg writer tests (`DvrMsExtension_AsfMpeg2OutputIsReadableByFFmpeg`
  and the container oracle check) pass: FFmpeg decodes what the writer emits. Viewer tests
  generate a native-tagged MPEG-2 clip.

# Windows Television (WTV) container specification

Reference: FFmpeg [demuxer](https://ffmpeg.org/doxygen/trunk/wtvdec_8c_source.html), [muxer](https://ffmpeg.org/doxygen/trunk/wtvenc_8c_source.html), [common GUIDs](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/wtv_common.c), LGPL-2.1-or-later, sourcing rung 1. The [sample corpus](https://samples.ffmpeg.org/wtv/) contains two recordings. The MultimediaWiki link was unavailable during research.

## Virtual filesystem

All integers are little-endian. The file starts with GUID 2000d8b7-4937-11da-a64e-0007e95ead8d (Windows GUID byte order). The root directory byte length is at 0x30, root physical sector at 0x38. Physical sectors are 4096 bytes. Root entries begin with GUID 9174b792-7059-4470-88df-063b82cc213d, entry size at +16 (u16), flagged file length at +24 (u64), name length in UTF-16 code units at +32 (u32), name at +40, first sector and allocation depth as u32 immediately after the name. A terminal NUL in a name is optional. File length uses low 48 bits; bit 63 selects 4096-byte logical sectors, otherwise 262144-byte logical sectors. Physical pointers are always in 4096-byte units. Depth zero points directly to data; depth one points to a 4096-byte table of 1024 u32 physical pointers; depth two points to a table of tables. Zero entries are unused. Reject out-of-range, overlapping or repeated extents, unsupported depths, inconsistent lengths and malformed directory records without allocating from unchecked declared lengths. Read logical ranges across extent boundaries, using the original memory where contiguous.

## Timeline and streams

The virtual file named timeline contains chunks aligned to eight bytes. Each header contains a 16-byte GUID, u32 length including the 32-byte header, u32 stream id (low 15 bits), and u64 serial. Stream description event 2313a4ed-bf2d-454f-ad8a-d95ba7f91fee has 28 bytes before its media type; stream update c2d2c3a2-9a7e-11da-8bf7-0007e95ead8d has 12. The AM_MEDIA_TYPE representation contains major and subtype GUIDs, 12 bytes of flags/sample size, format GUID, u32 format size and format bytes. CPFilters wrappers append the actual subtype and format GUIDs to the format bytes. VIDEOINFOHEADER2 contains average frame period at +40 and BITMAPINFOHEADER at +72. WAVEFORMATEX contains sample rate, channels and bit depth. Retain opaque payloads and identify unsupported GUIDs by name.

Timestamp event 1be6055b-a997-4349-8817-1a655a298a97 stores PTS at payload +8 (signed 64-bit, -1 absent), in 100 ns units; writer stores the video key indication at +40. Data chunk c2d2c395-9a7e-11da-8bf7-0007e95ead8d stores the coded packet immediately after the header. No independent DTS is declared. DRM event 40749583-6b9d-4eec-b43c-67a1801e1a9b and nonzero DVB scrambling indication must be reported, not decoded as clear packets.

Metadata lives in table.0.entries.legacy_attrib; time and event index files pair timestamps/serials and serials/timeline offsets. Missing index permits scanning; malformed indexes must not produce out-of-bounds accesses. The clear writer targets MPEG-2 video and MP2/AC-3 audio, preserving packet bytes and rescaling timestamps to 100 ns. The complete writer must provide root allocation, stream descriptions, timeline, metadata and time/event indexes. Unsupported stream types must be named, not dropped.

## Observable behavior

- Given a valid root and a fragmented virtual file, when reading a logical range, then its bytes are returned in logical allocation order.
- Given an invalid extent, duplicate extent or bad root, when opening it, then reject with a bounded format error. Given a file cut short (allocation tables, data extents or the last timeline chunk past the physical end), read as far as the bytes go, as FFmpeg's wtvdec.c does; a chunk the cut leaves incomplete is not returned. Legacy attributes stop at a zero length or a foreign GUID, as in FFmpeg's parse_legacy_attrib.
- Given interleaved stream declarations and packets, when demuxing, then stream identities, timestamps and opaque payloads are preserved.
- Given clear MPEG-2 and MP2/AC-3 packets, when muxed, then an independent reader must recover the same streams and packet content.
- Given protected input, when opening or walking it, then report the protection explicitly.
- Given metadata and valid indexes, when reading, then the title, channel, broadcast time, thumbnail and seek information are available.

## Verification

Construct filesystem fixtures independently of the writer, covering direct, single and double allocation tables, fragmentation, malformed pointers and range boundaries. Compare packet lists, stream geometry and metadata with ffprobe on the public corpus; validate generated output with FFmpeg, not only a same-library round trip.

## Current recovery and interoperability boundary

The reader derives seek points from marked video timestamp events during its header walk. ReadPacketsFromKeyFrame starts the selected stream at the latest marked key frame at or before the requested time; without a marker it starts at the beginning. Malformed advisory time/event tables are ignored; malformed timeline chunks still fail explicitly. ReadPacketsFromIndex provides coarse native seeking through validated event positions mapped by serial from the time table. Actual preceding timeline timestamps are used to avoid ambiguity between absolute and epoch-relative index times. Invalid tables or missing seek points fall back to the beginning; ReadPacketsFromKeyFrame selects an exact marked picture independently. WTV muxing requires an unambiguous supported codec, picture dimensions and audio geometry. MPEG-TS descriptions with missing geometry or ambiguous MPEG audio stream types 3/4 are resolved from in-band headers before emitting stream descriptions, with a bounded 16 MiB/4096 packet lookahead. MPEG audio must be Layer II, and AC-3 must be legacy AC-3, not E-AC-3. Missing/invalid headers or unsupported layers are explicitly refused. The WTV_SAMPLES opt-in test compares `law-and-order-partial.wtv` at raw container packet boundaries using ffprobe with its codec parser disabled. A generated FFmpeg MPEG-2/MP2 WTV fixture also exercises remux and independent decoding.

Legacy scalar attributes (DWORD, Boolean, QWORD, WORD, GUID and special date/bitrate forms) are exposed through text metadata. Broadcast and encoding dates are written as FILETIME; other scalar attributes may be normalized to text by the interchange model. MPEG1WAVEFORMATEX payload layer and mode identify MPEG-1 audio layers I–III; only Layer II can be muxed.

## Measurements

FFmpeg n9.1, the two public recordings ([samples.ffmpeg.org](https://samples.ffmpeg.org/)):

- `law-and-order-partial.wtv` (1 MiB, cut inside its last video chunk): DVB subtitle, two MP2 and the MPEG-2 video stream agree with `ffprobe -fflags +noparse+nofillin` packet for packet in size and MD5 (5, 16, 95 and 16 packets); FFmpeg's one further video packet is the cut chunk, which it flags corrupt. FFmpeg's extra attached-picture stream is the thumbnail from the metadata.
- `Test1.wtv` (FFmpeg trac #1065, 62 MB, also cut): FFmpeg's demuxer fails on it with its parser disabled, so the concatenated payloads were compared instead: AC-3 (2,721,792 bytes) and MP2 (1,812,480 bytes) are identical; H.264 is identical from FFmpeg's first byte on, ours additionally carrying the 218,927 bytes FFmpeg's stream copy drops before the first parameter sets, and FFmpeg the 120 bytes of the cut final chunk.
- FFmpeg's own WTV muxer output of the first recording's audio and video reads packet for packet as ffprobe reads it, and this writer's remux of that file has the same FFmpeg `framemd5` for all three streams. The writer carries the FFmpeg conformance mark: the container claim test has FFmpeg decode a clip it wrote.

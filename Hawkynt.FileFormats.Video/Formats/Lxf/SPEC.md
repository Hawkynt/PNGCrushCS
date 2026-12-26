# Leitch/Harris VR native stream (LXF)

Sources: FFmpeg `libavformat/lxfdec.c` (LGPL-2.1-or-later, rung 1, converted; see `THIRD-PARTY-NOTICE.FFmpeg-LXF.txt`), the vendor's LXF file format description and MediaInfoLib `File_Lxf.cpp` (BSD-2-Clause, cross-checked only).

Every packet starts with a header: the identifier `LEITCH\0\0`, a 32-bit version (0 or 1), the header size (60 for version 0, 72 for version 1; at most 256 and a multiple of 4), the packet type (0 video, 1 audio, 2 segment), the payload size, then type-specific fields. All little endian. The header's 32-bit words sum to zero; the checksum word sits at 64 (version 1) or 56 (version 0). A wrong checksum is not fatal: FFmpeg only logs it, and so does this reader.

Version 1 stores the start and duration as 64-bit counts of 1/720,000 s (a PAL frame is 28,800, an NTSC frame 24,024, one 48 kHz sample 15). Version 0 stores fields. Video packets carry a 32-bit format word (format:4, N:7, M:3, bit rate:8, picture type:2 — 0 closed I, 1 open I, 2 P, 3 B; types 0 and 1 are key frames), then the sizes of the video, VBI and metadata parts; the payload is metadata, VBI, then the picture. Audio packets carry the sample size and precision, a track mask, the per-track size and planar samples, one track after another.

The first packet is a segment packet whose 120-byte disk segment gives the duration, the video parameters, the time code type (0/1 NTSC, 2 PAL) and the disk parameters (audio track count). Video formats: 0 MJPEG, 1 MPEG-1, 2–4 MPEG-2, 5–9 DV variants, 10–13 AVC (MediaInfo). Video decode times count frames; audio presentation times count samples.

Differences from FFmpeg: an audio stream is declared only when the disk segment states channels (FFmpeg always declares one). The writer has no FFmpeg counterpart. It writes version 1 headers with valid checksums, a segment packet with its disk segment, video packets (picture type from the MPEG GOP and picture headers, I for intra-only codecs) and planar audio packets re-cut to 1920 (PAL) or 8008 (NTSC) samples, interleaved by start time. It accepts 25 or 30000/1001 frames per second, MJPEG, MPEG-1, MPEG-2 or DV video, and 48 kHz PCM with 1 to 8 channels at 16, 24 or 32 bits (interleaved input is made planar).

## Verification

Checked with FFmpeg n9.1. `FFmpegDemuxesTheWriterOutputToTheSamePackets`: a written MPEG-2 + stereo PCM file demuxes in ffprobe to the same (stream, size, key) list, video decode times 0, 1, 2, …, and FFmpeg decodes it. `RealFilesDemuxLikeFFmpegAndSurviveAPacketCopy` (opt-in, `LXF_SAMPLES`): the public `cut.lxf` (not redistributed) demuxes to ffprobe's packets, audio presentation times included; its last packet is cut short by the end of the file and is dropped, as FFmpeg drops it. Its packet copy through the writer re-reads in ffprobe. A hand-built version-0 file covers the 60-byte header.

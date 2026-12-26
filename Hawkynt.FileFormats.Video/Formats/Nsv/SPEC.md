# Nullsoft Streaming Video (NSV)

Sources: Nullsoft's *NSV Format Specification* 2.1 (NSVFormat.rtf, 2003) for the layout, and FFmpeg's `libavformat/nsvdec.c` (LGPL-2.1-or-later, rung 1, see THIRD-PARTY-NOTICE.FFmpeg-NSV.txt) for what readers actually do with it. All numbers are little endian.

## Layout

An optional file header, then a bitstream of frames.

**File header** `NSVf`, u32 header size, u32 file size (0xFFFFFFFF unknown), u32 length in ms (0xFFFFFFFF unknown), u32 metadata length, u32 TOC allocation, u32 TOC entries used, metadata (`NAME=value` pairs, the value quoted by any one character that does not occur in it), then the TOC: `used` u32 offsets relative to the end of the header. When `alloc > used` and the word after the offsets is `TOC2`, `used` u32 frame numbers follow (TOC version 2). The bitstream starts at `header size`.

**Sync frame** `NSVs`, video type (4CC), audio type (4CC), u16 width, u16 height, u8 frame-rate code (appendix B: below 0x80 an integer rate; otherwise `T = (code & 0x7F) >> 2`, `S = 1/(T+1)` for T < 16 else `T-15`, times 1000/1001 when bit 0 is set, times 24, 25 or 30 by the low two bits 3, 2, other), s16 sync offset in ms (audio ahead of video). **Non-sync frame** `EF BE`. Both are followed by the payload header: 4 bits aux chunk count, 20 bits video length (including the aux chunks), u16 audio length; then each aux chunk (u16 length, 4CC type, data), the video data, the audio data. PCM audio (`PCM `) starts each frame's audio with bits, channels, u16 rate.

`NONE` names an absent stream. Type codes are four characters of `A-Z a-z 0-9`, padded with trailing spaces (appendix C).

## Reading

The frame list is built at open time. Resynchronisation follows FFmpeg: search up to 500 KiB for `EF BE` or `NSVs`, skip anything before the first `NSVs`. The frame counter advances only on frames with video or audio data (FFmpeg skips null frames). Streams: the video, the audio, then one per auxiliary type (`SUBT` as subtitles, others as data).

Packets: video PTS = DTS = frame number, key on sync frames, with the frame's 2-byte sync offset as container data; audio with the PCM header stripped into container data, PTS = frame × 1000 × den + sync offset × num in a 1/(num × 1000) time base (FFmpeg's audio clock, carried over to non-sync frames with the last sync offset); aux packets at the frame number. A cut-off last frame ends the walk with an `InvalidDataException` after every complete frame.

Detection: `NSVf` or `NSVs` at offset 0, or (for a capture picked up mid-stream) an `NSVs` header with valid type codes whose payload ends at another frame header, searched in the first 64 KiB.

## Writing

One video, one audio and any number of subtitle/data streams with NSV type codes. The frame rate must be one the frame-rate code can state. Frames must be numbered without gaps; frame 0 and every key picture are sync frames. The writer emits an `NSVf` header with a TOC version 2 entry (offset and frame number) for each sync frame, and the metadata given in `NSV`/`metadata` container data or as `NAME=value` pairs from the text entries. Limits: 524288 bytes of video, 32768 of audio and of each aux chunk, 15 aux chunks per frame.

## Verification

FFmpeg has a demuxer but no muxer. `NsvContainerTests.VerifyWriterWithFFmpeg` writes VP3 pictures and PCM, and checks that FFmpeg demuxes the same video packets (pts, size, key) and audio packet sizes, and decodes all pictures. Locally (`NSV_SAMPLES`), the real files of samples.mplayerhq.hu `nsv/` (VP3, VP5, VP6, VLB, MP3, AAC, streamed captures) were compared with `ffprobe -fflags +noparse`; RGB3 files are skipped because FFmpeg cannot open them.

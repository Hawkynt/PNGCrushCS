# LVF (LVFF) container

## Evidence and scope

The wire layout below is derived from [FFmpeg's LVF demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/lvfdec.c) (LGPL-2.1-or-later, copyright 2012 Paul B Mahol; source blob daa9bd03226a3ed8c55d86d4547f408e2ad666a4). The public corpus contains [test.lvf](https://samples.ffmpeg.org/camera-dvr/test.lvf), described as an H.264 DVR recording. No published vendor specification, index layout or independently supported recorder writer was found. Issue #1453 explicitly limits writing to read-only: no LVF writer is registered.

## Wire layout

All integers are unsigned little-endian. FourCCs are stored in byte order.

- File signature: LVFF at byte 0; stream count (u32) at byte 16. Probe requires 1–256; only one video or one video and one audio stream are documented (counts above two are refused by name).
- Stream descriptors start at byte 1032. Each has a four-byte ID and u32 body size, followed immediately by that many bytes (no alignment). They must fit before the packet area at byte 2056. ID zero terminates descriptors.
- 00fm (video, minimum 20 bytes): width and height u32 at body offsets 4 and 8; AVI/BMP codec FourCC at 16. 01fm (audio, minimum 15 bytes): WAVE codec tag u16 at 0, channels u16 at 2, sample rate u16 at 4, bits per coded sample u8 at 14. Reserved bytes and descriptor extensions have no known meaning. The declared descriptors must be unique, in video then optional audio order; unknown descriptors are refused.
- Packets start at byte 2056 (2048 + 8). Chunk prefix: ID (4 bytes), body size (u32). IDs 00dc and 01wb address video and audio respectively. Body begins with u32 timestamp in milliseconds, u32 flags (bit 12 = key frame), then the opaque coded payload; body size includes these eight bytes. No separate DTS, duration or frame rate is stated by the known layout. Raw timestamps are exposed without guessing decode order or wrap epochs. Size 0xffffffff is end of stream.
- Known stream and packet fields are promoted into the shared video model; raw codec tags remain unchanged (including numeric WAVE tags and unknown FourCCs). No decoding, packet rewriting or implied frame timing in the demuxer.
- No on-disk index is documented; sequential packet walking and the common viewer's keyframe-based seeking are available. At a valid boundary, skip bounded printable non-packet chunks by their size; when a header is malformed or zeroed, search bytewise for the next complete known packet with a declared stream and in-bounds size. Recovery is best effort: payload may contain a false marker and a plausible corrupted size cannot always be detected. Do not recover across the explicit end marker. A truncated final packet is not emitted; malformed file/descriptor headers are rejected before enumeration. No packet-sized allocation from untrusted sizes.

## Observable behaviour

- Given a valid video-only or video/audio LVFF recording, when opened, then the registry detects LVF, returns declared geometry and tags, and enumerates opaque payloads in storage order with exact PTS and key flags. Filtering one stream preserves order.
- Given an unknown codec, when demuxed, then the raw tag and bytes survive; only decoding may refuse it.
- Given malformed magic/count/descriptor length or an unsupported stream layout, when opened, then it is rejected explicitly. Renaming arbitrary bytes to .lvf does not establish a signature.
- Given a damaged recording with a zeroed block between intact packets, when walked, then the next bounded complete known packet is recovered; an incomplete tail is never delivered as a full packet.
- Given a request to write LVF, when querying writable formats, then LVF is absent. Conversion out is available when the destination understands the carried codecs.

## Validation

Synthetic wire-level tests cover framing, timestamps, flags, descriptors and damage. An opt-in real corpus comparison uses ffprobe with generic parsing/fill-in disabled to compare demuxer packets, not codec-level inferred timing. Set LVF_SAMPLES to a directory of .lvf recordings. Real-sample and CI outcomes must be recorded only after execution; vendor compatibility and proprietary index/metadata variants remain unverified.

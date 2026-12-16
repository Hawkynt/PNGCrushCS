# Hudson HVQM container contract (#1280)

Read-only per the issue's explicit writing policy. Container parsing is separate from picture and sound reconstruction.

## Layout

All numeric fields are big-endian. Recognize HVQM2 1.0, HVQM4 1.3 and 1.5; identify HVQM3 and other HVQM versions but refuse by name until their layout is established.

* HVQM2: 60-byte header; dimensions at 20/22, chroma and coding parameters at 24–27, video count at 28, frame interval (microseconds) at 32, audio format/channels/bits at 44–46, audio count and rate at 48/52. Records follow directly; record bodies are aligned to four bytes. Video record formats 0/1/2 are key/predicted/hold; hold may be empty. Audio formats 0/1 in the file header mean PCM/ADPCM.
* HVQM4: minimum 68-byte header; first GOP offset at 16, body size at 20, GOP count at 24, video/audio record counts at 28/32, microseconds per frame at 36, dimensions at 52/54, chroma and mode at 56–59, audio profile/bits/flags/track count minus one at 60–63, sample rate at 64. GOP header is 20 bytes, with body length at +4, video/audio record counts at +8/+12. Video record formats 0x10/0x20/0x30 denote I/P/B. For stereo profile 2, flags 0/1/4 identify IMA ADPCM/PCM/DPCM. Profiles 4 and 5 are Nintendo AFC and AFC 4X, respectively. Unknown combinations are named and kept opaque.
* Both record headers are 8 bytes: media kind (0 audio, 1 video), record format (16 bits each), then body length (32 bits). Single-track packet data is a window onto the body; record format remains in packet container-private data. No synthetic bytes replace a zero-length hold. The reference demuxers prepend the record format for certain codecs; comparison must account for that convention.
* Video time base is frame interval / 1,000,000. HVQM2 has sequential PTS/DTS; HVQM4 retains the display index from the leading video body word relative to GOP start, with sequential decode index. HVQM2 ADPCM has a 16-bit sample count at body offset 2; HVQM4 standard stereo IMA/PCM/DPCM audio has a 32-bit sample count at body offset 0. Audio clocks are measured in samples. No timestamps are invented for undocumented audio framing.
* The HVQM2 declared total file size and HVQM4 declared body size bound the record walk; trailing bytes outside the declared size are not packets. In HVQM4, padding after the last declared GOP is not interpreted as another GOP.
* Unknown record media kinds, out-of-range lengths, invalid stream geometry/timing, inconsistent counts and truncated headers/bodies fail with InvalidDataException. The walk is lazy, does not allocate according to untrusted record counts or lengths, and ignores backward GOP links rather than following them. No separate index is exposed.
* AOT/VQ reconstruction, audio decoding, HVQM3 layout, non-IMA multitrack routing and playback remain unverified/unsupported. No muxer is registered.

## Stereo IMA audio tracks

For HVQM4 profile 2, 16 bits, flags 0, byte 63 plus one gives the number of independent stereo streams. Each audio record starts with one shared big-endian sample count; the rest consists of equal consecutive track segments. Mode 3 initializes predictors and has six additional bytes per track relative to the sample count; mode 2 continues predictors and has exactly one byte per sample per track. Each logical packet consists of the common four-byte sample count followed by only its track segment, with the original two-byte mode preserved as private data. The per-track clock advances once per physical record. Reject a partition whose byte count is inconsistent with the mode and declared sample count. Multi-track profiles or modes without established framing are refused by name. Other single-track audio remains opaque; mode 0xFF00 has no inferred sample count. The stereo IMA continuation is not independently seekable, unlike an initialization packet; key flags are conservative for the documented modes.

## Observable behavior

Given either supported HVQM4 version and interleaved records, when enumerated, then stream descriptors, I/P/B key flags, display/decode order, audio sample clock and exact bodies are retained. Given a flat HVQM2 stream, key/predicted/hold records retain their format and frame index. Given two stereo IMA tracks, when walking initialization and continuation records, then each track receives its own bytes and identical sample clocks, without cross-track mixing. Given an inconsistent track partition, enumeration fails. Given a truncated record or GOP, enumeration fails without reading across its bounds. Given HVQM3, opening refuses by name. Given a request to mux, the registry has no writer.

## Provenance and measurement

* [Hudson HVQM2 tool documentation](https://github.com/theogbob/ffmpeg-hvqm2/blob/master/spec.md) and [LGPL-2.1-or-later HVQM2 demuxer](https://github.com/theogbob/ffmpeg-hvqm2/blob/master/ffmpeg/libavformat/hvqmdec.c): format facts; independently implemented managed parser.
* [H4M layout](https://wiki.multimedia.cx/index.php/H4M), [librempeg HVQM4 demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/hvqm4dec.c) (current header GPL-3.0-or-later), [Kaitai layout and reported retail-file validation](https://github.com/quatric/Wii-Kaitai/blob/main/media/hvqm4.ksy): facts only, no copied implementation.
* [FFmpeg HVQM4 demux proposal](https://ffmpeg.org/pipermail/ffmpeg-devel/2022-February/292966.html) is another reference; no current upstream demuxer was found at the expected source path.
* Constructed fixtures test packet framing, not decoded pixels or audio. No real sample or independently executed oracle is claimed.

Additional evidence: [vgmstream HVQM4 metadata](https://github.com/vgmstream/vgmstream/blob/master/src/meta/hvqm4.c) and [block layout](https://github.com/vgmstream/vgmstream/blob/master/src/layout/blocked_hvqm4.c) establish the IMA sample-count field and identify Nintendo AFC records (format 0xFF00); those are preserved opaque, without inferred sample timing. No AFC decoder is claimed.

[H4M Rust 0.4.0 audio contract](https://docs.rs/crate/h4m/0.4.0) and [implementation](https://github.com/rowanG077/h4m-rs/blob/main/src/audio.rs) (LGPL-2.0-or-later) establish the stereo IMA multitrack packet framing and report validation against vgmstream. These facts are used independently; the oracle was not run here.

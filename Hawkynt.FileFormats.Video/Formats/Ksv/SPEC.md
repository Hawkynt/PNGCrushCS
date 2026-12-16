# KSV1 read-only container

Source: [dexvert KSV1 binary-layout specification, 2026-10-26](https://github.com/Sembiance/dexvert/blob/a9fe8564c2e0b1aae1631529debc871bd0f6c6e9/bin/vibe2avi/kheopsStudioVideo/kheopsStudioVideo.txt) and [MultimediaWiki](https://wiki.multimedia.cx/index.php/Kheops_Studio_Video). The upstream repository uses the Unlicense; this reader independently implements the documented layout. No executable source is copied. The issue's explicit read-only scope takes precedence over its generic mux checklist.

All integers are little-endian. The 64-byte header has signature KSV1; u16 size mode at 4 (0 or 256); audio descriptor at 6 (0 or 176); display depth at 7 (16); u16 width/height at 8/10; u32 declared size/count at 12/16; zero or V200 revision at 20; u16 cadence T at 24 (T/200 seconds per video frame); u16 legacy value 2 at 26; u32 display bytes at 28 (width * height * 2); 32 bytes producer text. Original-player interpretation of timing and reserved fields remains unverified. Require positive geometry and cadence.

Blocks start at 64; u32 inclusive block size, or zero (mandatory terminal word). Each child has u32 inclusive chunk size (minimum 8), two ASCII type bytes, zero flag, and descriptor 0..3. Advance to next four-byte boundary within the enclosing block. Size mode 0 excludes external padding from declared file size; mode 256 includes it. Do not scan for chunk tags. Reject bounds violations, trailing bytes, unknown profiles/types, mismatched sizes/counts, missing end marker and duplicate video chunks per block.

XV carries MPEG-4 Part 2 bytes (mp4v). Preserve all declared bytes, excluding external alignment only. One VOP per packet; its top two coding bits identify I/P/B/S. Refuse B/S or multiple VOPs rather than assigning false presentation timestamps. Use sequential video timestamps in T/200 units; no index exists. Geometry comes from the container header, not the codec. The first video packet must be intra.

AA carries continuous Cryo APC ADPCM. Its descriptor is the count of included trailing fill bytes to remove, separately from external alignment. First AA starts with 32 bytes: CRYO_APC, 1.20, u32 sample count, u32 sample rate, signed initial predictors at 20/24, u32 stereo flag at 28 (0/1). Keep that header as codec-private data and label packets adpcm_ima_apc; this is opaque coded audio, not PCM. Subsequent AA does not reset state. Audio timestamps count cumulative samples per channel, starting at zero regardless of preload. Cap packet duration at the declared count, preserve the last coded byte when mono count is odd, and discard final capacity fill. Refuse insufficient audio capacity. No native APC decoder is supplied by this video reader.

## Observable behaviour

- Given a valid KSV1 header and bounded XV chunks, when opened through the registry, then video geometry, exact cadence, packet bytes and I/P flags match the declared layout.
- Given either size mode and unaligned chunks, when demuxing, then external padding is excluded from packet bytes without deleting included XV bytes.
- Given AA preload and continuation, when demuxing, then the APC header is codec-private, alignment is excluded, timestamps start at zero and audio duration is capped independently of video.
- Given zeroed magic, truncated, oversized or unknown chunks, when probing/opening, then no false KSV identification or out-of-bounds allocation occurs.
- Given the read-only scope, when querying the registry, then no KSV writer is offered.

Independent real-file/oracle and viewer checks remain outstanding. No undocumented variant or original-player compatibility is claimed.

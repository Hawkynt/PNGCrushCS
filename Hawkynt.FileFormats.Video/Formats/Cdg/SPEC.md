# CD+Graphics (.cdg) wire contract

Sources: [CD+G Revealed](https://jbum.com/cdg_revealed.html) (Jim Bumgardner), [FFmpeg demuxer](https://ffmpeg.org/doxygen/trunk/cdg_8c_source.html) (Michael Tison, LGPL-2.1-or-later, sourcing rung 1), and [sample corpus](https://samples.ffmpeg.org/karaoke/). The packet reader follows the compatible demuxer's framing and key flag convention; no decoder code is needed for packet copy.

A standalone CD+G file consists of consecutive 24-byte R-W subchannel packets, with no file header, index or trailer. Each sector represents four packets; 75 sectors/s gives 300 packets/s. Each byte carries six significant bits. Bytes 0 and 1 are command and instruction; bytes 2–3 are Q parity, bytes 4–19 operands, bytes 20–23 P parity. Command 9 is CD+G, command zero is idle. Instructions 1, 2, 6, 20, 24, 28, 30, 31 and 38 are memory preset, border preset, tile, scroll preset, scroll copy, transparency, low/high palette and XOR tile respectively. Preserve all bytes including parity, idle packets, high bits and unknown instructions; this is not a graphics interpreter.

One stream, index 0, codec tag CDG (space padded), codec ID cdgraphics (FFmpeg's codec name; cdg is the demuxer name), 300×216 canvas, 4-bit colour indices, time base 1/300, nominal packet rate 300/1. Each complete packet has PTS and DTS equal to its zero-based index, duration one tick, and a key flag on packet zero or a memory-preset packet with repeat nibble zero (FFmpeg convention, not a guarantee of independent palette state). Duration is the number of complete packets divided by 300. There is no stored seek index or embedded audio; playback may require replay from the beginning.

Probe: check every available complete packet's masked command is zero or nine, with at least one nine; all-idle streams are ambiguous and may be explicitly opened by extension. The probe has low priority because there is no unique magic. The registry checks complete byte arrays after stronger signatures; file detection checks all packets for .cdg files or a matching prefix, so long idle lead-ins do not hide graphics. Explicit reading accepts complete packets even with unrecognised commands to preserve opaque subcode; trailing fragments report InvalidDataException during the lazy walk after all complete packets.

Mux: one CD+G video stream only, same fixed geometry and timing. Each packet must be exactly 24 bytes and belong to stream zero. Explicit timestamps must match the next packet index; omitted timestamps mean the next slot. Explicit duration must be one tick. No silent insertion, removal, or reordering of packets. Copy all bytes verbatim. Reject other streams/codecs, unrepresentable private data, incompatible timing/geometry and textual/cover metadata. The duration is derived, not stored. Empty output is refused.

## Observable behaviour

- Given graphics and idle packets, when demuxed, then all packet bytes, order, timing and FFmpeg key flags survive; remuxing reproduces the input byte for byte.
- Given a trailing incomplete packet, when enumerated, then complete packets remain available and the next move reports truncation.
- Given a changed command or all-idle probe, when detected, then the weak signature does not claim it.
- Given invalid stream, packet size, timing or metadata, when muxed, then it is refused rather than silently altered.
- Given constructed graphics packets written by the muxer, when FFmpeg reads them, then it can render the expected canvas.

## Graphics codec

The managed codec uses the separate decoder/encoder contracts, with FFmpeg's LGPL-2.1-or-later cdgraphics.c (Michael Tison) as the decoding reference. State consists of 300×216 indices, sixteen RGB444 palette entries, alpha values and scroll offsets. Memory/border preset ignore repeats; tile blocks use two indices and 6×12 MSB-first rows, with optional XOR. Fine scroll offsets are clamped to 5/11; coarse scroll shifts by one tile and fills or wraps exposed pixels. Transparency supplies sixteen six-bit alpha attenuation values applied on subsequent palette loads (FFmpeg convention). Non-graphics commands yield no picture; graphics commands, even unknown instructions, yield the updated canvas. Invalid tile bounds and incomplete packets fail explicitly. Frames own their expanded RGBA bytes. A memory preset alone is not a self-contained decode restart, so viewer stepping must replay from the beginning. Viewer playback fills each idle packet slot with the previous image (black before the first command), preserving the 300 Hz clock while the codec itself emits only graphics command frames. Transcoding to CD+G uses video stream zero and explicitly leaves other streams out.

The encoder emits RGB444 palette loads, a memory preset for the most common index, then tile updates for the rest. It selects the sixteen most frequent RGB444 colours (ties by numeric value), maps samples to the closest palette colour, and reconstructs arbitrary indexed tiles using XOR bit planes over the preset when needed. This is exact for RGB444 colours when the picture has at most sixteen colours; other pictures are quantised. Alpha is not encoded. Each command occupies one slot at 300 packets/s. Input timestamps are rescaled from the source time base, with no-op graphics packets between updates; if a picture requires more slots than available, subsequent updates are delayed rather than dropping commands or pretending CD+G is a full-frame codec. The first available packet can be returned from TryEncode and outstanding packets returned by Flush; the viewer uses the per-picture batch path to avoid retaining an additional queue for the entire film.

- Given normal/XOR tiles, scroll-copy, scroll-preset, palette and transparency commands, when decoded, then the state and expanded colours change as specified.
- Given a source image, when encoded and muxed, then each command has a consecutive timestamp and the last picture of the update reconstructs its quantised target.
- Given a later memory preset after an earlier palette, when stepping backwards in the viewer, then the palette is recovered by replay instead of restarting at the preset.

## Boundary

Standalone .cdg has no audio or other multiplexed stream; accompanying audio files, physical-disc parity generation/correction, CD+EG and alpha encoding are not provided. Arbitrary full-frame video cannot be reproduced at arbitrary frame rates because there are only 300 command slots per second. Real-sample frame hash comparison is available through CDG_SAMPLES and remains unexecuted.

## Captured independent oracle

The original synthetic packet vectors in CdgCapturedOracleTests.cs were supplied to FFmpeg 7.1.5 (Debian 7.1.5-0+deb13u1) and ffprobe 7.1.5. The 17-packet command vector yields 15 RGB24 frames at PTS 1–15; packet 0 and packet 3 are marked key. A separately constructed five-packet stream for the three-primary tile over black yields five RGB24 frames. Both streams were decoded by FFmpeg without diagnostics. The tests bind the actual muxed byte streams by SHA256 and compare each frame by MD5, including coarse/fine scroll, repeat, XOR, palette reload, border, unknown and idle commands, and a truncated prefix. These tests run without an external executable; the captured vectors are not real karaoke recordings.

Reproduce by concatenating the packet hex from the fixture, and for the encoded vector use the following five 24-byte packets:

```text
091E00000000000F03303C00000000000000000000000000
091F00000000000000000000000000000000000000000000
090100000000000000000000000000000000000000000000
09260000000101012D2D2D2D2D2D2D2D2D2D2D2D00000000
092600000002010136363636363636363636363600000000
```

```sh
ffmpeg -hide_banner -loglevel error -f cdg -i input.cdg -map 0:v:0 -fps_mode passthrough -pix_fmt rgb24 -f framemd5 -
ffprobe -v error -f cdg -show_streams -show_packets -show_data_hash sha256 -of json input.cdg
```

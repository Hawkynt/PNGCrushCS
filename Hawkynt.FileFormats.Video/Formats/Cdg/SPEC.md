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

## Boundary

Graphics rendering (including XOR, scroll, transparency and palette changes) and frame-to-command quantisation are codec work tracked by [#1163](https://github.com/Hawkynt/PNGCrushCS/issues/1163). This container preserves those commands without interpretation. Standalone .cdg has no audio or other multiplexed stream; accompanying audio files, physical-disc parity generation/correction, CD+EG and pixel encoding are not provided by this packet-copy writer. Full viewer playback/conversion depends on the codec. Real-sample frame comparisons remain pending.

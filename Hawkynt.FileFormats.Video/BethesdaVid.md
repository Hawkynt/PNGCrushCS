# Bethesda VID video

## Packet contract

The native codec ID is `bethsoftvid`; `VID\0` is the internal four-byte registry tag, not a standardized AVI FourCC. The native VID container (#1200) recognizes VID followed by zero, not the shared .vid extension. It removes the two-byte frame delay from video blocks and carries it in packet timestamps/duration. Audio and file headers are outside the codec.

A packet contains an optional palette block (02, exactly 768 RGB component bytes in VGA six-bit precision), then a frame block, or just a palette block. A palette-only packet yields no image. Palette entries expand as (v << 2) | (v >> 4); the current palette persists. Frames are Indexed8 in display order, with independent RGB palette snapshots. The initial canvas and palette are zero.

Frame block 03 is intra; 01 is predicted; 04 is predicted with a little-endian 16-bit starting row. The cursor walks consecutive pixels, including across rows. A byte 01–7F copies that many literal indices. A byte 80–FF counts its low seven bits: intra consumes one index and repeats it, predicted skips unchanged pixels. Zero ends the frame. Full coverage may omit the terminator. A partial predicted frame leaves its tail unchanged. Intra frames must cover the entire image. Empty packets repeat the previous image only after a frame exists. Truncated operands, palette components above 63, out-of-bounds cursor/row and trailing data are rejected; failure does not alter prior state. Geometry is positive, each dimension fits an unsigned 16-bit field, and the picture is bounded to 16,777,216 pixels to prevent hostile allocation.

## Writing

The simple writer emits a full palette and full intra picture for every frame (independent seek points), using literal runs of at most 127 and repeated runs where useful. It accepts opaque Indexed8 with 1–256 entries, exact six-bit-expanded RGB palette components and valid indices. Other supported eight-bit RGB layouts are indexed without loss if all pixels are opaque, have exactly representable six-bit-expanded components and use at most 256 distinct colours. Other input must be explicitly quantized by the caller. It preserves timestamps in the described native clock (185/11111 seconds by default, or the supplied native audio-derived clock). Packet duration is the nearest positive integer number of native ticks to the requested frame rate, or one tick if unstated. Variable frame delays remain a container concern. A native intra packet without its own palette is not a self-contained seek point: a viewer must replay from an earlier palette-bearing intra packet (or from the start). Viewer transcodes into VID use the accumulated encoded packet durations, not frame ordinals, for native timestamps. The Viewer derives a nominal rate from the average nonnegative packet delay when the total delay is positive when the stream has no declared frame rate; this is used for fixed-rate transcoding out of VID. During native playback, each displayed picture uses its own packet delay in the stream time base, rounded to milliseconds (minimum one millisecond), and the timer restarts after the picture is displayed. Packet-copy remux preserves the original individual delays. No invented foreign-container mapping.

## Observable behavior

- Given a palette and intra frame, when decoded, then indices and expanded RGB entries match the packet.
- Given a preceding picture, when a skip or row-offset delta arrives, then untouched pixels persist.
- Given an independent encoded packet, when decoded by a fresh decoder, then the original indexed picture and colors return.
- Given a native intra packet without a palette, when seeking, then replay from an earlier independent packet so the palette survives.
- Given exact opaque RGB pictures, when converting into VID, then indices are assigned losslessly and native timestamps advance by each packet's delay.
- Given native packets with distinct delays, when played, then the frame timer uses each picture's own delay; remuxing preserves the original durations.
- Given a malformed packet, when decoding fails, then the last valid frame and palette remain intact.

## Provenance

Rung 1: [FFmpeg decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bethsoftvideo.c) and [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/bethsoftvid.c), Nicholas Tung (2007), LGPL-2.1-or-later; [MultimediaWiki](https://wiki.multimedia.cx/index.php/Bethsoft_VID). Sample corpus: https://samples.ffmpeg.org/game-formats/bethsoft-vid/. Constructed vectors are not independent oracle measurements. Native mux/demux and viewer integration require the separate container work; no real-file or external encoder verification is claimed yet.

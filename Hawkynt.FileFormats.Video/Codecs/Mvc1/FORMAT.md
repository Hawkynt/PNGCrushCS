# Silicon Graphics Motion Video Compressor 1 (mvc1)

Packet specification derived from FFmpeg's [MVC decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mvcdec.c), blob a438c8a2a2e3b6353325331699ab8e0f56db4cd2 (Peter Ross, 2012, LGPL-2.1-or-later). Its [MV demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mvdec.c) identifies MVC1 in SGI Movie v2/v3. The FATE sample is [posture.mv](https://fate-suite.ffmpeg.org/mv/posture.mv). No normative bitstream document was found.

## Frame contract

Each nonempty packet is one independent intra picture. Positive declared width and height round **up** to multiples of four; output includes the coded border. Blocks are in raster order, top to bottom, left to right. There is no frame header or inter-frame prediction. All words are big-endian.

* Each block begins with a 16-bit mask and two RGB555 words (R bits 14–10, G bits 9–5, B bits 4–0).
* If bit 15 of the first colour is clear, the same pair serves all 16 pixels (6 bytes).
* If set, six more colour words follow (18 bytes). The four successive pairs serve the top-left, top-right, bottom-left and bottom-right 2×2 quadrants.
* Mask bit `4*y+x` selects the first colour of its pair when set, the second otherwise. Bit 15 of every colour is ignored for reconstruction.
* Output is tightly packed BGR24, each five-bit channel expanded by `(v << 3) | (v >> 2)`. Packing the channels back to RGB555 recovers every coded sample exactly.
* No alpha, palette, other depth, delta or separate orientation mode exists in this bitstream. An empty packet yields no picture; a truncated block or frame is rejected rather than exposing undefined pixels (FFmpeg can return partially uninitialised pictures for short six-byte blocks). Trailing bytes are ignored as in FFmpeg.

## Encoder contract

The writer accepts pictures of the originally requested size, pads by repeating the rightmost/bottommost pixel, describes the rounded coded geometry, and emits all packets as key frames with unchanged timestamps. RGB input is converted to BGR24; alpha is discarded. Deterministic two-means clustering in RGB555 chooses a pair for the full block and for each quadrant, using the quadrant mode only when its squared RGB555 error is smaller. This is lossy; colours already on the RGB555 grid with no more than two colours per quadrant can be represented exactly. The squared error in five-bit channels does not exceed the error of the initial two-colour assignment. No claim is made about matching SGI's proprietary encoder byte-for-byte.

## Observable behaviour

* Given a six-byte block with mask zero or all ones, when decoded, then all pixels use the second or first colour respectively.
* Given an extended block with an asymmetric mask, when decoded, then each quadrant uses its own pair and the mask's low bit addresses the top-left pixel.
* Given odd geometry, when encoded and decoded, then the image rounds up, with replicated edges; each packet is independently decodable.
* Given a missing or truncated block, when decoded, then it emits no frame (empty packet) or rejects it (nonempty truncation).
* Given encoded packets wrapped in a minimal SGI Movie v2 fixture, when FFmpeg reads them as rgb555le, then the samples match the managed decoder's repacked output.

The actual SGI Movie container and viewer integration are tracked separately in #1489 and #512. FFmpeg has no MVC1 AVI/QuickTime tag mapping; no speculative cross-container mapping is introduced.

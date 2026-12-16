# Sunplus JPEG (SP5X)

Sources: [FFmpeg decoder](https://ffmpeg.org/doxygen/trunk/sp5xdec_8c_source.html), [tables](https://www.ffmpeg.org/doxygen/trunk/sp5x_8h_source.html), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Sunplus_JPEG).

## Reference-compatible profile

- AVI tags SP54 and SP5X (case-insensitive). The container supplies the coded width and height; the JPEG baseline size fields are unsigned 16-bit, with a 32-million-pixel allocation limit. No predictive state exists between nonempty packets.
- A packet consists of a 14-byte prefix followed by an unescaped baseline JPEG entropy scan. The reference decoder ignores the prefix; it does not interpret it as a quality index. Each FF byte in the scan is escaped with 00 when reconstructing JPEG.
- Reconstruct SOI, two fixed quantization tables (FFmpeg index 5, labelled Q60), the four standard JPEG Huffman tables, SOF0 (8-bit, Y 2x2, Cb/Cr 1x1), SOS (Y table 0, Cb/Cr table 1), escaped entropy, and EOI.
- Encoding uses the same fixed tables, sampling and standard Huffman codes in the existing JPEG writer; only the unescaped entropy is retained, preceded by 14 zero bytes (ignored by FFmpeg). All output packets are key frames. The AVI bitmap header declares 12 bits per pixel, matching the original SP54 sample. Decoded pictures retain their native full-range YUV 4:2:0 planes.
- Reject invalid geometry and packets without entropy; empty packets produce no new picture. Truncation inside entropy is handled by the shared JPEG decoder. The reader also accepts the text codec ID sp5x. No JPEG metadata is preserved by this transport.

## Observable behaviour

Given a valid 4:2:0 scan and container geometry, decoding produces the same native component samples as its reconstructed JPEG. Given a valid RGB or grayscale image, encoding and then decoding produces a lossy approximation at the declared dimensions. Given a subsequent independent frame, no earlier frame is required. Given invalid geometry or a nonempty prefix-only packet, reject it without indexing beyond the packet.

## Limits

FFmpeg currently unconditionally selects index 5 and 4:2:0; it provides no evidence for a per-packet quality index or 4:2:2 signalling. Those variants are not claimed. Other SP5n tags mentioned in MultimediaWiki are not claimed without format evidence. AMV uses a different framing and is not an alias. Original camera compatibility of the ignored prefix and full corpus validation remain to be established. The external decoder is the interoperability oracle, not the repository's own round-trip.

# Machine Hunter / Eurocom FMV (AFMV)

Sources: [Machine Hunter FMV](https://wiki.multimedia.cx/index.php/Machine_Hunter_FMV), [Eurocom FMV](https://wiki.multimedia.cx/index.php/Eurocom_FMV). Both describe the same little-endian layout. [Sample index](https://sembiance.com/fileFormatSamples/video/machineHunterFMVVideo/) lists ten files. [NihAV game tool](https://nihav.org/game_tool.html) is the intended independent GPL oracle; its source archive and sample bytes could not be retrieved for this change. No external implementation code is reused.

## Wire layout

Offset 0: ASCII AFMV; offset 4: unsigned 16-bit frame count; offset 6: initial palette index; offsets 7–774: 256 palette triples; offset 775: unknown/padding byte, preserved verbatim. Frames follow without an index. Each has a little-endian 32-bit payload length and 32-bit opcode-quad count followed by payload. A quad consists of four bytes: skip, copy, skip, copy, all measured in groups of four pixels. Literal pixels follow the quad in run order. Skips retain existing pixels, initially the background index. The payload-length interpretation (bytes after both words) follows the wiki wording; this has not been measured on the corpus. No dimensions, cadence, audio, palette changes or additional streams are described.

## Container contract

One video stream, synthetic tag AFMV and textual codec ID mh-fmv; private data is all 770 bytes after the frame count (background, palette, padding). Dimensions and rate are unknown, not invented. Packet data includes the two frame words and opcode payload. Frame ordinal is the timestamp (physical time base unknown); only the first packet is guaranteed independently decodable from the initial background. No index is available.

Given a matching header and complete frames, when enumerated, then packets expose each complete frame in order without copying. Given a truncated header, opening fails with InvalidDataException; given a truncated frame, earlier complete packets are returned before an InvalidDataException. A malformed opcode payload or trailing bytes after the declared count is refused. No allocation uses the untrusted frame size.

Given a single AFMV stream with the exact private header and complete valid frame packets, when muxed, then the original packet bytes and header fields are preserved and the count is recomputed. Other streams, codec IDs, physical timing, dimensions and additional metadata are not representable. Mux is for packet-copy/fixtures only, not a general video encoder.

## Frame coding independent of geometry

The documented skip/run operation also defines a pure indexed-pixel transformation without needing width, height, palette channel order or frame rate. A caller with a known pixel extent supplies its existing linear palette-index buffer; before the first frame it fills the buffer with the initial background index. Each quad advances the cursor by its first skip, replaces the first run with literal indices, advances by its second skip, then replaces the second run. Each skip or run unit represents four pixels. At the end, untouched pixels remain unchanged, including any suffix. The pixel cursor starts at zero for every frame.

Given a buffer with a known extent, when applying a valid packet, then exactly its literal runs replace previous indices in wire order. Given a second packet consisting only of skips, then those indices remain unchanged. Given a truncated packet, extra bytes, or any skip/run exceeding the supplied extent, then applying it throws InvalidDataException before modifying the caller's buffer. The buffer must not overlap the coded packet.

The operation does not infer a picture's dimensions, color channel order or playback rate and is not registered as a complete picture decoder. The demuxer continues to retain coded packets without applying them.

## Verification limits

Synthetic tests check the documented wire layout, signature, packet boundaries, malformed data, and byte-exact remux. Real corpus, frame-size convention, palette channel order, fixed picture geometry, playback cadence, independent decoded RGB, and game playback remain unverified. No decoder or encoder is registered until geometry and palette interpretation are established; the viewer can identify/remux but cannot play or transcode this codec. Audio and midstream palette changes are not documented features.

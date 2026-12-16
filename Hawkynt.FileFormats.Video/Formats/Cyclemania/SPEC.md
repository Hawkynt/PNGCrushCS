# Cyclemania video (#1229)

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Cyclemania_Video), [sample listing](https://samples.ffmpeg.org/game-formats/cyclemania/), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only). No compatible implementation was located. The NihAV archive and actual sample bytes could not be retrieved; the following is a conservative implementation of the documented indexed layout, not a measured format specification.

## Wire layout

Four files share a basename, with case-insensitive extensions:
- HED: 32-bit frame count, 16-bit width and height, 32-bit method, optional array of 32-bit subsequent frame sizes.
- COL: 776 bytes, two 32-bit fields followed by 256 RGB triples. Preserve the entire file.
- FRM: 32-bit size followed by first frame RLE payload.
- VID: subsequent frame payloads, with boundaries from HED.

Interpret DOS integers as little-endian (unverified). For the indexed subset, accept a table of N or N-1 entries for declared count N, retaining whether the first frame was counted. Accept FRM length if the size field equals the payload length or whole file length; preserve the convention. Refuse missing indexes for multi-frame films rather than invent boundaries. No frame rate, audio layout, changing palette layout, or method-ID meanings are established by the available documentation. Expose opaque cyclemania packets, preserve the method and COL data, and leave timing unknown. Mark only the initial frame as a key frame; later frames may depend on it. Do not claim a native magic signature.

The documented pixel coding is an indexed raster update: command high bits 00 copy low-six-bit count of following indices, 01 repeat the following index low-six-bit count times, 1 skip low-seven-bit count of positions in the previous raster. A separate bounded primitive applies these commands to a caller-supplied raster. Method IDs, palette component precision, raster order and full-frame termination need oracle evidence before registering a picture decoder.

## Behavioral requirements

- Given a same-stem indexed quartet, when opened from HED, then the stream dimensions, palette and method are preserved and packets appear in frame order without copying their payload.
- Given a truncated VID, when enumerated, then complete preceding frames are returned and the first incomplete frame raises InvalidDataException.
- Given a missing companion, when opened, then the exception names that companion.
- Given the indexed stream and unchanged packets, when remuxed to files, then the four files are recreated byte-for-byte; unknown streams or packet metadata are refused.
- Given a copy, repeat and skip command sequence, when applied to a raster, then copied and repeated indices change and skipped indices remain. Truncated or out-of-range commands are rejected.
- Given the registry's file-to-byte interface, when reading a quartet, then a private length-delimited envelope carries the four original files together. Its marker is internal, never emitted as HED and never claimed as a native signature. Byte mux returns this same envelope; file mux emits the native quartet.

## Verification limits

No real sample or independent oracle was executed; synthetic fixtures test the chosen indexed interpretation only. Non-indexed VID, timing, method mapping, palette changes and audio are not established. The game format is read-only for new encodes; packet-copy output is only a remux/fixture facility. Viewer playback and conversion require a verified decoder; native HED detection uses extension fallback because no signature exists.

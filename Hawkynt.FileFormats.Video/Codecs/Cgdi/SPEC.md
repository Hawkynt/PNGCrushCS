# Microsoft Office Camcorder Video (CGDI) — record inspection

Issue [#1521](https://github.com/Hawkynt/PNGCrushCS/issues/1521).

## Evidence and scope

CGDI is a stream of drawing operations, not a compressed raster. The available
[format description](https://wiki.multimedia.cx/index.php/Microsoft_Camcorder_Video)
identifies a length-prefixed command envelope and some operation meanings.
[The April 2025 reverse-engineering report](https://codecs.multimedia.cx/2025/04/a-tale-of-three-formats/)
explains that reconstructing the image requires a substantial GDI implementation.
No compatible implementation or complete public specification was found.
The proprietary reference decoder is GDICOD97.DRV; it has not been run here.
No source code from the vendor or other implementations is incorporated.

The [sample archive](https://samples.ffmpeg.org/V-codecs/CGDI/) lists Resistance.avi
and publishes MD5 b7ac0f7185f5ac815374966401ad787a. The downloaded file matches that
checksum; decoded pixels are not verified.

## Record envelope

The following is the documented envelope, interpreted as little-endian Windows
integers. The wiki does not state the byte order; little-endian framing was checked against
Resistance.avi: with ffprobe's packet offsets and sizes, all 484 nonempty video packets split into
exactly 17,495 complete records with no remainder.
A frame is treated as a concatenation of records without extra alignment:

| Offset | Size | Meaning |
| --- | ---: | --- |
| 0 | 4 | Unsigned record length, inclusive of the entire header |
| 4 | 2 | Unsigned drawing command identifier |
| 6 | 4 | Unresolved bytes, preserved verbatim |
| 10 | length - 10 | Command arguments, preserved verbatim |

The inspection reader exposes record slices without allocating from the declared
length or interpreting arguments. Unknown commands are inspectable, not executable.
No trailing bytes, short headers or lengths below ten are accepted.
An empty packet yields no records; this is a parser contract, not a claim that
the vendor treats an empty frame as a repeat.

## Observable behaviour

- Given two complete records, when inspected, then their identifiers and exact
  header/argument bytes are returned in order and the reader reaches the end.
- Given a length smaller than the header, larger than the remaining packet, or a
  truncated header, when reading, then InvalidDataException is raised without
  advancing past the malformed record.
- Given an unknown command identifier, when inspecting, then the original bytes
  are retained, not skipped or executed.
- Given an AVI with CGDI in biCompression, when demuxed, then the generic AVI
  path preserves the tag, BITMAPINFOHEADER and packet bytes. No special-case
  mapping is required. Asking the registry for pixels must still refuse CGDI.
- Given a raw image, there is no registered CGDI encoder. Serializing guessed
  drawing commands would not establish compatibility.

## Real-file framing gate

The opt-in NUnit test `CgdiRealSampleTests.EveryPacketHasCompleteCommandRecords`
takes `CGDI_SAMPLES` as a directory containing the original Resistance.avi.
Use the [FFmpeg archive](https://samples.ffmpeg.org/V-codecs/CGDI/) or
[its MPlayer mirror](https://samples.mplayerhq.hu/V-codecs/CGDI/).
The test checks the published MD5 before demuxing, requires a CGDI video
stream, reads every nonempty packet and reports the observed command counts.
A malformed envelope fails with the packet number and byte offset. The
test requires at least one record and does not silently skip failed packets.
This checks framing only, not rendering or the vendor's handling of empty
packets. It is explicitly opt-in because the source AVI is not redistributed.

The original Microsoft support article
[KB161093](https://legacyupdate.net/kb/article/161093/off97-error-opening-camcorder-.avi-file-in-media-player)
identifies the driver. Historical [MPlayer codec notes](https://wiki.multimedia.cx/index.php/User:Compn)
list BGR32, BGR24 and BGR15 as attempted output formats but report an image
loading failure; these are leads, not confirmed output capabilities.
[Compatibility notes](https://wiki.multimedia.cx/index.php/Category_talk:Video_FourCCs)
suggest using Windows 95/98 if a modern VfW harness fails. The oracle must
first be demonstrated to work on a legally obtained original installation.
Capture the stream format, packet order, frame sizes and top-down tightly
packed BGR24 output, recording the driver version and output hashes.
Do not infer command layouts solely from GDI function signatures: the
serialized argument order and graphics state may differ.

## Unresolved

The opaque header bytes, argument encodings, bitmap compression, object lifetime,
device context, clipping, raster operations, font selection, text rasterization,
mapping modes, keyframe/reset behaviour, repeat frames, valid dimensions and
output pixel depths require further binary investigation. MOV sample-description
semantics are not established. The inspection reader is not a video decoder or
encoder and must not enter the codec registry or its support counts.

Before registering a decoder, recover the argument schemas and state transitions
from GDICOD97.DRV and capture frame-by-frame BGR24 oracle vectors for the corpus.
Before registering an encoder, establish a command sequence accepted by that
decoder and verify its reconstructed pixels independently. Viewer playback,
saving and conversion remain unsupported.

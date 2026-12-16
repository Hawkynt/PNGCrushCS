# Adragon NXV watch video

Issue #1475. Read-only, per the issue's explicit writing policy.

## Wire layout

All offsets below are byte offsets. The initial 512 bytes contain the NUL-terminated
ASCII identifier NXV File (offset 0) and version (offset 12, eight-byte field).
Display width and height are unsigned bytes at offsets 20 and 21; byte 22 is
reserved. The rest of the header is poorly understood and retained in the original
file. Byte 23 has been reported to point at a byte specifying how many audio
blocks separate pictures; only intervals 1, 2 and 4 are documented.

Each subsequent audio block is 512 bytes: 500 audio bytes, four unknown bytes,
a big-endian unsigned 32-bit picture sequence, a little-endian unsigned 16-bit
picture byte count, and two unknown bytes. A picture immediately follows the
block only when the sequence equals the next expected sequence (starting at zero).
Otherwise the length and trailing fields have no known meaning. Advance by the
picture length without rounding to a sector. Preserve all 500 audio bytes in order
(including the embedded RIFF/WAVE header and any padding); these blocks are not
independent MPEG audio frames. Keep the 12-byte block trailer as packet-local
container data. No separate index or declared picture count is documented.

The documented picture coding is big-endian RGB565. Version 1.0.0 stores the
full raster; 3.0.1 stores half the display width and height, expanded by pixel
replication. A top-to-bottom, left-to-right raster is the display convention
used here, not a verified observation of the device. Version 3.0.2 is recognized
and demuxed without decoding: its exact layout is not established by the source.
Unknown versions are refused by name. Zero geometry and inconsistent known
raster lengths are invalid. For 3.0.2 retain the nonempty length-delimited
picture unchanged. Refuse truncated audio blocks and pictures during enumeration.

No explicit frame rate field is documented. When the initial audio block has a
RIFF/WAVE fmt chunk for MPEG Layer III with a nonzero average byte rate, report
its sample rate and channels and derive nominal picture rate as average bytes
per second divided by (500 times the documented interval). This is a byte-rate
estimate, not measured playback timing. Otherwise timing is unknown. Audio
blocks use a byte-clock where available; pictures are numbered by sequence.
No claim is made for exact A/V synchronization or RIFF headers spanning blocks.

## Observable behavior

- Given a valid header and alternating audio blocks with sequence markers,
  when enumerated, then the audio blocks and length-delimited pictures appear
  in file order, with intact payloads and independently filterable stream indices.
- Given a full or half-resolution RGB565 picture, when decoded, then primary
  colours and the documented 2x expansion are reproduced.
- Given version 3.0.2, when demuxed, then its opaque picture survives; when
  decoding is requested, then a named refusal replaces speculative pixels.
- Given an unknown version, a partial header, partial audio block or partial
  picture, when read, then the reader rejects it without unbounded allocation.
- Given a documented interval and a WAVE byte rate, when streams are queried,
  then the nominal rate is derived from these values, not a fabricated constant.
- Given NXV detection, when the registry is queried, then it advertises
  demux only, with no writer or external conformance claim.

## Provenance and limits

Rung 4: [MultimediaWiki NXV](https://wiki.multimedia.cx/index.php?title=NXV&oldid=11519)
and [MP4 Watch reverse engineering](https://www.improwis.com/projects/reveng_MP4_watch/).
No source code copied; no extra dependencies. The wiki's converter link was
unavailable. The [FFmpeg sample directory](https://samples.ffmpeg.org/internets/nxv/)
holds Bear.nxv (version 1.0.0, 128x128): all 201 pictures decode upright and in
natural colour by visual inspection, and its 402 audio blocks concatenate to an
MP3 stream FFmpeg reads as 16 kHz stereo; the opt-in `NXV_SAMPLES` test pins
this. Its first audio block has no RIFF/WAVE header, so its timing stays unknown.
Synthetic vectors establish the documented layout, not device interoperability.
No runnable external oracle was found. Muxing is deliberately not provided:
the issue designates NXV read-only and the playback-critical header bytes are
not fully documented. Exact timing and the 3.0.x variants remain unverified on real files.

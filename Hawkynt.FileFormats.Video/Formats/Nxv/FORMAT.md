# Adragon NXV watch video

Issue #1475.

## Wire layout

All offsets below are byte offsets. The initial 512 bytes contain the NUL-terminated
ASCII identifier NXV File (offset 0) and version (offset 12, eight-byte field).
Display width and height are unsigned bytes at offsets 20 and 21; byte 22 is
reserved. Byte 23 points at a byte specifying how many audio
blocks separate pictures; only intervals 1, 2 and 4 are documented.

Headless Ghidra on NxvConverter 4.10 (`0040fcd1`) and 4.20
(`004098b0`) shows the same 512-byte header routine. REA independently
located the 4.10 routine. Both binaries contain the version strings
`1.0.0`, `3.0.1`, `3.0.2`, and `4.0.0` in the routine's selection
table. The writer puts its two one-byte arguments at offsets selected
through header bytes 23 and 24, within a region initialized as filler.
In Bear.nxv the first pointer is `0xaf`, and its target holds 2.
The routine writes a constant `0x10` at offset 491, also present in Bear.nxv.
The second argument and the semantics of the remaining header fields
are unresolved. The header alone does not establish version 4.0.0 frame
boundaries or picture encoding.

Each subsequent audio block is 512 bytes: 500 audio bytes, four unknown bytes,
a big-endian unsigned 32-bit picture sequence, a little-endian unsigned 16-bit
picture byte count, and two unknown bytes. A picture immediately follows the
block only when the sequence equals the next expected sequence (starting at zero)
and the final eight bytes of the trailer are not all zero. NXVBuilder uses an
all-zero sequence, size and final word for audio-only blocks. Advance by the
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

## Writing from an NXV template

The demuxer provides the original 512-byte header as video-stream private
data, and the 12-byte trailer of each audio block as packet private data.
The muxer copies both verbatim. It requires the audio blocks in file order
with each marked picture immediately after its corresponding block, of
exactly the length recorded in the trailer. Picture sequence numbers start at
zero. An unchanged demux/mux cycle reproduces the complete file byte for byte.

The RGB565 encoder supports 1.0.0 and 3.0.1 with the same geometry rules as the
decoder. For version 3.0.1, sample the top-left pixel of each 2 × 2 cell
before packing. Use the high 5, 6, and 5 bits of 8-bit RGB channels, in that
order. Encoded pictures can replace the same-length pictures in the template's
packet sequence. Version 3.0.2 pictures may be copied as opaque packets.

## Authoring version 1.0.0

The independent [NXVBuilder 0.01](https://mobilehackerz.jp/archive/wearable/video.html)
from NXVTest-061130 has SHA-256
`7e43ed8dddb4c43b4a757bdcae1200820ebfdd472156dccffb725ee2ddc01144`.
It produces version 1.0.0 for the High and Middle modes described by its author.
In its 512-byte header, store the layout signature, version and dimensions.
Set byte 23 to 24 and byte 24 to the number of audio blocks per picture.
Set the other header bytes to zero.

Write 500 input audio bytes per block. Preserve any WAVE framing from the
source. Write the indexed character of the repeating ASCII sequence
`NEXIADEVICE` at byte 500, as also observed in Bear.nxv. The rest of the
trailer is zero for audio-only blocks. In the interval's last block, put
the big-endian picture sequence at byte 504, the little-endian picture size
at byte 508, and half the picture size as a little-endian word at byte 510.
Append the complete big-endian RGB565 picture after the block.

Use the smaller of the number of input pictures and the number of complete
or partial audio intervals. Pad the final emitted audio interval with zeroes
if it runs out of bytes. Discard audio after the last available picture.
`NxvWriter.WriteRgb565` takes already packed pictures and the original MP3 or
MP3-in-WAVE byte stream. It accepts intervals 1, 2 and 4.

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
- Given a supported NXV recording with complete packets, when demuxed and
  remuxed through the registry, then the original bytes are reproduced.
- Given raw RGB565 and audio buffers, when the fresh 1.0.0 recording is
  written with any of the three intervals, then its bytes match NXVBuilder.
- Given decoded version 1.0.0 or 3.0.1 pictures, when encoded using their
  original layout, then each packed RGB565 word is reproduced exactly.
- Given a marked block with a missing, out-of-order or wrong-size picture,
  when writing the recording, then the muxer rejects the inconsistent
  sequence.

## Provenance and limits

Rung 4: [MultimediaWiki NXV](https://wiki.multimedia.cx/index.php?title=NXV&oldid=11519)
and [MP4 Watch reverse engineering](https://www.improwis.com/projects/reveng_MP4_watch/).
No source code copied; no extra dependencies. Rung 2 for the header findings.
The original 4.10 and 4.20 Windows binaries have SHA-256 digests
`0819f267f99c7abac70c60f74bd6269023849efa6fb393360ace25434b267cb5` and
`96c53626359bc6531e91d5fb74e68426f5023c00183a35ff7e6f6cea88cb9cf4`.
The [FFmpeg sample directory](https://samples.ffmpeg.org/internets/nxv/)
holds Bear.nxv (version 1.0.0, 128x128): all 201 pictures decode upright and in
natural colour by visual inspection, and its 402 audio blocks concatenate to an
MP3 stream FFmpeg reads as 16 kHz stereo; the opt-in `NXV_SAMPLES` test pins
this. Its first audio block has no RIFF/WAVE header, so its timing stays unknown.
The original sample serves as a byte-exact remux and RGB565 packing vector.
Synthetic vectors cover the documented 3.0.1 raster and 3.0.2 packet preservation.
Exact timing, independent device playback and authoring new 3.0.x and 4.0.0
recordings remain open.

The original 4.10 program ran in Wine with its bundled DirectShow filters
and a private virtual audio endpoint. A synthetic 128 × 128 MPEG-1 input
with MP2 audio, converted at 128 × 128 with the Standard preset, produced
an intermediate containing 31 records. Each record was a little-endian
32-bit length followed by a 947-byte JFIF picture. DirectShow returned
`0x80004002` when stopping the graph, so no complete recording was
produced. The intermediate establishes an internal JPEG path in this build.
The relationship of that path to the four NXV versions remains unverified.

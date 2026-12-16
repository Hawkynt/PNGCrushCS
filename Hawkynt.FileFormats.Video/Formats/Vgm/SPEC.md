# VideoGram (VGM1 / VGM2) container

Scope: read-only, as specified by issue #1496's Writing section. The reader does not decode proprietary video or audio. Do not register a writer until the system packets and index can be produced interoperably.

## Sources and evidence

- [VGM layout](https://wiki.multimedia.cx/index.php?title=VGM&oldid=15527), documented from the vendor players/splitter by [Kostya Shishkov](https://codecs.multimedia.cx/2021/02/done-with-vgm-xvd/).
- [VGM Video codec identities](https://wiki.multimedia.cx/index.php/VGM_Video).
- [Native VGM/VG2 sample corpus](https://samples.ffmpeg.org/internets/bha-xvd-vg2/) (including cruise48.vgm and ss.vg2); the issue's VTLP-VGPX archive contains AVI, not a native VideoGram container.

Sourcing rung 4: independently implement the documented field layout; no compatible demuxer or normative vendor specification was identified. No vendor implementation code is reused. Sample downloads and vendor execution were unavailable; the byte fixtures are constructed from the description, not captured oracle output.

## Wire contract

VGM1: big-endian unsigned file size (zero permitted), duration in milliseconds, ASCII head, big-endian header length counting the stream count and stream records, byte stream count. Each record contains a byte name length, name bytes, byte stream ID, big-endian 32-bit codec ID, priority and four private bytes. ASCII data follows immediately at the declared header end. Packets contain stream ID, big-endian 32-bit millisecond timestamp and payload length, then payload. IDs are mapped to ordinal stream indices; duplicate or undeclared IDs are invalid. The documented four private bytes cannot contain the full audio configuration described elsewhere on the wiki; do not read beyond them. Video geometry uses little-endian 16-bit width and height.

VGM2: ASCII VGM2, little-endian 32-bit file size (zero permitted) and millisecond duration, byte stream count, byte comment length, comment bytes, one terminator byte. Each record contains a byte kind, little-endian 32-bit codec ID and private-data length, followed by that many bytes. Types 1 and 2 are audio/video, 5 and 6 are system/data, all others remain unknown. Packet stream numbers are zero-based ordinals. The next byte is flags: mask 0x04 selects a 32-bit timestamp instead of 16 bits, mask 0x02 selects a 32-bit total packet size instead of 16 bits. Video packets have one additional field of the size field's width. Total size includes every header byte. Other flag meanings, secondary video size semantics, padding and seek table interpretation are undocumented; retain the complete packet header as private data, expose the bounded payload without guessing at splitting or seeking. System/data packets are not dropped.

VGM2 audio/video configuration has an eight-byte prefix before little-endian codec fields. Read dimensions from the next two 16-bit values; read the extended 32-bit dimensions and integer frame rate only when the full extended header is present. Audio configuration contains a 16-bit marker, channel count and 32-bit sample rate. Retain all configuration bytes as supplied. Known tags VTLP (VT) and VGMV (V2K-II) use the documented FourCCs; remaining numeric codec IDs retain their value and descriptive CodecId, including unknown IDs. AC-3 uses its wave-format tag 0x2000. All stream time bases are 1/1000; no frame count, packet duration, decode reordering, or key-frame flag is asserted without evidence. PTS is the stored timestamp, DTS is unknown. The file duration is header metadata; VGM2 comment bytes are exposed via Latin-1 as a reversible byte-to-character mapping, not a claim about their encoding.

## Observable behavior

- Given a VGM1 or VGM2 header and multiple stream records, when opened, then streams appear in declaration order with bounded private data and the stated time base and geometry.
- Given mixed short and long VGM2 packets, when walked twice, then both walks return the same payload boundaries, stream indices and timestamps, including system streams.
- Given VGM1 nonconsecutive IDs, when walked, then packets resolve to the declared stream ordinal.
- Given a truncated header, invalid stream reference, or impossible packet size, when parsed or enumerated, then InvalidDataException is raised without allocation proportional to untrusted lengths.
- Given a zeroed first 16 bytes or an unrelated magic, when probed, then it is not claimed.
- Given no documented muxing contract, key-frame/index semantics or independently verified decoder, then no writer, key-frame seek or playback capability is claimed.

Unverified: native samples and vendor player output; VGM1 private configuration length discrepancy, VGM2 padding and terminator semantics, unknown flags/secondary video field, index interpretation, and proprietary decoder compatibility. No mux or viewer playback test is claimed.

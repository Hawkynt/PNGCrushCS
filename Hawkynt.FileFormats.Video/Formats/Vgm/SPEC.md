# VideoGram (VGM1 / VGM2) container

Scope: demux and packet-copy mux. Neither reader nor writer decodes the proprietary video or audio.

## Sources and evidence

- [VGM layout](https://wiki.multimedia.cx/index.php?title=VGM&oldid=15527), documented from the vendor players by [Kostya Shishkov](https://codecs.multimedia.cx/2021/02/done-with-vgm-xvd/); [VGM Video codec identities](https://wiki.multimedia.cx/index.php/VGM_Video).
- Rung 2, VGM1: the vendor's Java player applet (`jpl_dm2.zip`, classes `DMXDM2`, `StreamsHeadersDM2`, `StreamFrameDM2`), decompiled for reading only. Behaviour was written down here; no code was converted.
- Rung 2, VGM2: static analysis of the vendor DirectShow splitter `VgmSplt.ax` (header, stream records, packet flags, system stream types, seek index). Behaviour only, no code or identifiers.
- [Native VGM/VG2 corpus](https://samples.ffmpeg.org/internets/bha-xvd-vg2/): cruise48.vgm (VGM1) and ten .vg2 files, used locally only.

## Wire contract

VGM1 (big-endian): u32 file size (zero permitted), u32 duration in ms, ASCII `head`, u32 header length counting the stream count and the records, u8 stream count. Each record: u8 name length, name, u8 stream ID, u32 codec, u32 priority, u32 stream-header size and that many stream-header bytes. ASCII `data` follows at the declared header end. Packets: u8 stream ID, u32 timestamp in ms, u32 payload length, payload. IDs map to ordinal stream indices; duplicate or undeclared IDs are invalid. The stream header is little-endian codec configuration: video u16 width, u16 height; audio u16, u16 channels, u32 sample rate (cruise48: Muzip 2 audio, 36-byte header, mono 8000 Hz; Domen video, 7-byte header, 176x144). The earlier reading of four fixed private bytes was wrong.

VGM2 (little-endian): ASCII `VGM2`, u32 file size (zero permitted), u32 duration in ms, u8 stream count, u8 comment length, comment, one terminator byte (header length = comment length + 15). Each record: u8 type, u32 codec, u32 configuration size, configuration. Packets: u8 stream ordinal, u8 flags, timestamp (u32 when flag 0x04, else u16), total size including the header (u32 when flag 0x02, else u16), and for video one more size field of the same width (zero throughout the corpus; meaning unknown).

- Flag 0x01 marks a sync point: the splitter sets it as the sample's sync flag and enters video packets carrying it in its seek table. Exposed as `IsKeyFrame`. Flags 0x08 to 0x40 are tested per stream type; their meaning is not established and they are kept in the packet's private data.
- Stream types: 1 audio, 2 video; system types are exposed as data streams with a name: 0 seek index, 5 end marker (`\x01VG2-END`, found by the splitter scanning backwards), 6 data, 0xA5 ignored by the player, 0xE6 access control (the splitter compares its packet with stored bytes and refuses playback on mismatch). Any other type is unknown.
- Seek index (type 0): its configuration holds a u64 file offset at byte 4 pointing at the index packet; the payload is u16 count and 20-byte entries: u8 stream, u32 (frame number), u32 timestamp, u8 flags, u64 file offset of the packet, two bytes padding. Entries point at sync packets. The reader does not use the index; packets are walked in file order.
- Audio/video configuration: an eight-byte prefix, then video u16 width and height (with extended u32 dimensions and integer frame rate when 24 bytes follow), audio u16, u16 channels, u32 sample rate.

Codec IDs: VTLP (VT, 0x010001) and VGMV (V2K-II, 0x010007) use FourCCs, AC-3 (0xAC3) uses wave tag 0x2000, others keep their numeric value with a descriptive CodecId. Time base 1/1000, PTS is the stored timestamp, DTS unknown.

## Writer

Writes VGM1 when every stream carries the VGM1 record it was read with, VGM2 otherwise. Packet headers read from a file of the same version are copied unchanged when they still describe the packet, so a remux is byte-identical apart from the file size field, which is always written (several corpus files declare zero); new packets get the narrowest fields that fit and flag 0x01 from `IsKeyFrame`. VGM2 system streams are copied as they are; a copied seek index is accepted only if every entry still points at the packet it names in the written file and the type-0 configuration pointer is zero or points at the index packet, otherwise writing is refused; a type-0 stream with no packets keeps its pointer as read (ss.vg2, a cut file, points at its own end) (the selection rule for index entries is not known, so no index is generated). The access-control stream is only ever copied, never produced.

## Verification

- All eleven corpus files parse; remuxing each reproduces it byte for byte except bytes 4-7 where the source declared a zero file size.
- VGM1: the vendor's own Java demuxer, driven in a small harness, reads cruise48.vgm and our remux of it and returns the same 2 streams and 926 packets (stream, time, size, SHA-256) as this reader.
- VGM2: the vendor splitter is a DirectShow filter and was not run; its parsing rules come from static analysis only.

Unverified: meaning of VGM2 flags 0x08-0x40 and the secondary video size, the frame-number field of index entries, and playback by the original players of newly written (not remuxed) VGM2 files.

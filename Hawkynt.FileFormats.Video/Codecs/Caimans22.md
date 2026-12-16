# Caimans 2.2 GBA video packet contract (#1429)

This is the video elementary-packet contract recovered in [mobipeg's Caimans 2.2 decoder](https://github.com/quatric/mobipeg/blob/master/libavcodec/caimans22dec.c) and [encoder](https://github.com/quatric/mobipeg/blob/master/libavcodec/caimans22enc.c). See the [vendor's 2.x demos](https://www.caimans.net/gbavideo/demos2.shtml) and [MultimediaWiki](https://wiki.multimedia.cx/index.php/Caimans_Video_Codec_For_GBA). The fork's [license](https://github.com/quatric/mobipeg/blob/master/LICENSE.md) places default code under LGPL-2.1-or-later. The encoder has an explicit LGPL notice; the decoder names the FFmpeg developers. The Pro generation uses a different syntax; see [Caimans Pro](CaimansPro/SPEC.md).

## Stream and picture

Use the explicit internal textual codec identifier `caimans22`; no AVI/MOV FourCC is known or assigned. The GBA screen is 240 by 160, with the coded rectangle starting at row 28. Its width is 240 and its coded height is a multiple of four no greater than 132. The writer uses the demonstrated 104-row rectangle. The decoded GBA colour word has red in bits 0–4, green in 5–9 and blue in 10–14. Expose BGR24 by replicating the high five bits (v << 3 | v >> 2). There is no alpha.

## Packet

A packet is one record, excluding the ROM's eight-byte inter-record spacer. It begins with a 22-byte header. Bytes 1–3 are the big-endian total record length; byte 11 is 0x10 for intra or 0x11 for inter. The little-endian word at offset 12 gives the subrecord region length including 12 bytes before the first subrecord; offset 18 gives coded height, offset 20 coded width. Subrecords start at offset 22; each has a little-endian tag and total length (including its four-byte header). The region ends at 10 + the word at offset 12. Other header fields emitted by the reference writer: byte 0 is 0/1 for intra/inter, LE width and coded height at 4/6, byte 8 is 1, bytes 9–10 and 14–17 zero.

Two persistent 256-entry codebooks contain six-byte entries: four unsigned luminances and two signed chroma differences d1, d2. Red = Y + 2*d2; green = Y - d2 - ((d1+1)>>1); blue = Y + 2*d1. Round to five bits with thresholds 2 and 5 for the alternating dither: clamp to [0,31]; round up from the multiple of eight if its remainder exceeds the threshold.

- 0x2000/0x2200 replace consecutive complex/simple entries from slot zero. 0x2100/0x2300 use LE 32-bit masks, high bit first, followed by six-byte replacements for the set bits, across consecutive groups of 32 slots.
- 0x3200/0x8200: one simple index per 4x4 tile, raster order. Each luminance fills a 2x2 quadrant with alternating dither.
- 0x3000/0x8000: interleaved LE 32-bit flag words, MSB first. Zero selects one simple index; one selects four complex indices (one per 2x2 quadrant, each with four independent luminances).
- 0x3100/0x8100: a zero flag skips a tile, a one consumes another flag selecting simple (zero) or complex (one). A flag word is fetched only when the current 32 bits are exhausted, from the shared payload cursor.
- Intra clears codebooks and screen; inter preserves both. Empty packets repeat only an existing picture. Reject truncated fields, unsupported record types, unknown subrecords and invalid geometry; a failed packet must not change the previous picture or codebooks. An omitted trailing raster is permitted to leave tiles unchanged, as the reference reader does at a complete mask boundary.

## Initial encoder

Use the same packet contract, independently generated simple entries with a bounded 256-entry palette and a complete 0x3200 raster; write every picture as an intra record. Quantisation is lossy (4x4 shared chroma and 2x2 shared luminance, further reduced to 256 entries and five-bit channels). No general per-channel error bound smaller than 255 is claimed; solid neutral black and white are exact. Input is tightly packed BGR24 or RGB24 at 240x160; the letterbox rows are discarded. No invented AVI/MOV tags are included.

## Observable behaviour

- Given a dense simple codebook and raster, when decoding, then the four quadrants use their independent luminances, with alternating dither and black letterbox.
- Given a dense complex codebook and a mixed raster, then four independent complex cells paint the four quadrants.
- Given a sparse update and skip flags, then only selected cells and tiles change; a later intra resets state; empty repeats are independent snapshots.
- Given a corrupt record, then it throws without changing previous state; a delta without a prior intra is rejected.
- Given a 240x160 neutral black or white picture, when encoding and decoding, then the coded rectangle is exactly reproduced, the letterbox is black and the output is a self-contained key packet. Other geometry and pixel layouts are refused.

## Cartridge layout (one recovered 2.2 layout)

The mobipeg [ROM demuxer](https://github.com/quatric/mobipeg/blob/master/libavformat/caimans22.c) and [muxer](https://github.com/quatric/mobipeg/blob/master/libavformat/caimans22enc.c) describe the Bad Boys 2 demo's layout, not all vendor revisions. The byte at 0xb2 is 0x96, and little-endian addresses at 0x213c and 0x2154 are 0x08707720 and 0x08002710. The player prefix ends at 0x2710. Video records, each followed by an eight-byte spacer, fill the region up to 0x707720 exactly. The opening record must be intra. Video runs at 16 fps. Audio begins at 0x707720, mono modified IMA ADPCM, 10512 Hz; the recovered demuxer emits 657 samples per video record, low nibble first, with 32 samples per full audio packet. Any remaining ROM bytes are opaque tail, not additional audio.

The demuxer exposes video and compressed audio separately, retaining the player prefix in video ContainerPrivateData, each spacer in video packet ContainerPrivateData, and the unused ROM tail in audio ContainerPrivateData. No executable player bytes are distributed. A writer requires those template bytes and the original frame count, at 16 fps and 10512 Hz. It accepts precisely that many records and the exact audio byte count, preserving supplied spacers and tail. Exact-fit packet copy reproduces the input ROM. Smaller even-sized records may be padded at the end of their final complete simple raster chunk (0x3200 or 0x8200) to fill the fixed video region (the recovered player ignores raster padding); larger records or a missing template are refused. The shared ADPCM kernel below can encode/decode audio buffers separately. Container and viewer pipelines still copy compressed audio; changing duration is not provided. Other ROM layouts and Pro remain unsupported.

Given a synthetic template with a full video region and compressed audio, demux exposes both streams with exact timestamps and packet boundaries; mux of unchanged packets reproduces the original bytes. Given a replacement sequence with the same count and smaller records, mux pads the last raster chunks without changing decoded pixels. Given missing template data or truncated regions, fail by name.

The viewer offers an explicit lossy re-encode option for an existing 2.2 cartridge, distinct from raw video and packet-copy remux. It retains the source player template and frame count and copies the original compressed audio. The destination must be the same cartridge format; a template-free target or incompatible codec is refused. Given a supported cartridge with neutral alternating pictures, opening, re-encoding and reopening preserves all native pixels and compressed audio bytes.

## Shared Caimans modified IMA ADPCM

Both 2.2 and Pro use the same mono stateful audio kernel, with different clock rates. Source: mobipeg `caimans22dec.c`, `adpcm_data.c` and the hardware validation in `doc/caimans_handoff.md`. The 89 standard IMA step values are factual table data. Predictor starts at zero and is saturated to signed 16-bit. Clamp step index to 0..88 before each sample; the magnitude adjusts it by {-1,-1,-1,-1,2,4,7,12}. Process low nibble before high. The difference is step/8 plus step/4, step/2 and step for set magnitude bits (integer shifts), with an extra step/2 for magnitude 7; sign bit negates it. Expose unsigned 8-bit PCM as (predictor >> 8) + 128. State persists across packet calls; only an explicit reset starts a new stream. A final odd sample leaves the unused high nibble zero.

The encoder independently tries all 16 nibble values and picks the predictor nearest the requested unsigned PCM value's centred 16-bit representation; deterministic lowest-nibble tie break. This is lossy, with no error bound tighter than 255 for arbitrary input. Source and destination lengths must exactly correspond (ceil(sample count/2)); reject overlap and an undersized/oversized buffer before changing state. An odd sample count is a terminal buffer only. No audio registry or player integration is claimed.

Given a constructed high-magnitude nibble sequence, decode the modified steps and index changes exactly. Given an identical sequence split into even-length packets, match continuous decode. Given an odd final sample, leave the unused nibble out of the state transition. Given neutral silence, encode and decode it exactly; an invalid buffer must not change state.

## Evidence still required

The above packet syntax is supported by source, not a local oracle run. Vendor ROMs and the fork's decoder/encoder have not been executed here. Other ROM layouts, audio pipeline integration, real-ROM frame comparisons and viewer validation remain outstanding. Synthetic viewer and cartridge tests are present but unrun. The published hardware cell capture is covered by a known-answer test; independent full-ROM comparison is opt-in via CAIMANS22_SAMPLE, CAIMANS22_ORACLE and FFMPEG pointing at mobipeg. Do not mark the overall format complete until these are resolved; do not remove the missing-format entry.

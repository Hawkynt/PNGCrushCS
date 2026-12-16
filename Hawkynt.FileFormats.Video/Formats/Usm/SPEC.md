# CRI USM (Sofdec 2)

## Wire contract

A file begins with CRID. Chunks have a four-byte tag and big-endian uint32 size excluding the first eight bytes. The next 24 bytes include a payload offset (byte 9, relative to byte 8), big-endian uint16 trailing padding, channel byte 12, payload type byte 15, uint32 frame time and rate at 16 and 20. Payload types: 0 coded data, 1 stream header, 2 end marker, 3 metadata. Payload offsets and padding must fit the declared chunk. Walk complete chunks in file order; report a truncated chunk when reached, without copying preceding packets.

@UTF tables have an eight-byte prefix (signature and body length). The body contains offsets to rows (version:uint16, offset:uint16), strings and binary data, a table-name string offset, column count, row width and row count. Offsets are relative to the body start; string references are relative to the string pool. Column descriptors hold a flags/type byte and name offset; storage 0x10 has no value, 0x30 is constant, 0x50 is per row. Numeric types 0–7 are unsigned/signed 8/16/32/64 bits, 8/9 float/double, 10 string reference, 11 binary reference (offset and length). Reject invalid bounds and unknown storage/types; do not allocate according to unvalidated counts.

Each (tag, channel) identifies a separate stream: @SFV video, @ALP alpha video, @SFA audio, @SBT subtitle, @CUE cue data. Headers name the codec and geometry. Video mpeg_codec 1 MPEG-family (FFmpeg maps to MPEG-1; a sequence extension with identifier 1 identifies MPEG-2), 5 H.264, 9 VP9; audio_codec 2 ADX, 4 HCA. Unknown IDs remain named opaque data. Frame time/rate are the chunk clock; expose exact timing when the clock is stable. ADX first payload is codec configuration. No inferred key-frame flags without evidence. Index entries with a numeric frame number and an absolute chunk offset are validated against the actual packet walk. The reader exposes direct key-frame access by stream index and frame ordinal. Invalid offsets are ignored; scanning remains available.

## Observable behaviour

- Given a CRID file with a valid @UTF header and interleaved chunks, when demuxed, then each channel retains its codec, dimensions, timestamp and payload, excluding framing/padding.
- Given a malformed offset, size, table or incomplete chunk, when it is reached, then reject with InvalidDataException; preceding complete packets remain available.
- Given supported unmasked coded streams, when muxed then demuxed, preserve packet bytes and clock; refuse unsupported codec IDs, private data, or timestamps that cannot be represented rather than silently dropping them.
- Given an unknown stream tag, refuse it by name rather than silently discard coded data.

## Boundaries and verification

The initial writer is a packet-copy fixture writer, not a Sofdec encoder. Real CRID directory conventions, SEEKINFO, subtitle/cue interpretation, alpha composition, encrypted payload detection and key-based unmasking require separate verification; a mask need not be signalled by a reliable header flag. No claim of external writer compatibility without an oracle run.

References: [FFmpeg USM demuxer](https://ffmpeg.org/doxygen/trunk/usmdec_8c_source.html) (Paul B Mahol, LGPL-2.1-or-later, rung 1), [MultimediaWiki USM](https://wiki.multimedia.cx/index.php/USM), [CRI UTF layout](https://github.com/vgmstream/vgmstream/blob/master/src/util/cri_utf.c) (layout facts only). CRI's Unity manual mentions sample_256x256.usm but a redistributable corpus has not been established. FFmpeg development mail identifies [encrypted-hca_lowkey-3201512.usm](https://streams.videolan.org/ffmpeg/incoming/encrypted-hca_lowkey-3201512.usm) with one video and three HCA audio streams ([submission](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-June/345785.html)). Set USM_SAMPLES to a directory of independently obtained USM files to run opt-in metadata and packet-copy oracle tests. Redistribution rights and availability have not been established.

Given video packets marked as key frames, when muxed, then VIDEO_SEEKINFO rows before packet data preserve their frame numbers and absolute chunk offsets. A damaged seek table must not turn a missing frame number into a key-frame flag.

## Explicit mask key

Given a caller-supplied 56-bit key and masked video/alpha or ADX packets, expose unmasked elementary bytes. No key means opaque packet bytes, not proof of plaintext. HCA's own encryption is outside this layer. The two independent descriptions (WannaCRI and CriCodecs) agree on the key schedule and 32-byte feedback lanes for aligned packets larger than 0x240 bytes. They differ at the exact video threshold, on non-word-aligned tails and padding handling. The two-argument keyed reader retains the conservative common subset. The three-argument overload selects PayloadBytes (WannaCRI: unpadded payload, inclusive 576-byte threshold, byte tails) or PaddedWords (CriCodecs: payload plus actual stored padding, strictly greater than 576 bytes and at least one additional complete 8-byte word). Both strip padding after unmasking. Short packets below the selected threshold pass unchanged. A keyed fixture writer optionally masks video/alpha and ADX using PayloadBytes before adding padding. HCA is not changed. The unkeyed writer remains the default. No key recovery or automatic encryption detection is claimed.

Mask reference facts: https://github.com/donmai-me/WannaCRI and https://github.com/Youjose/CriCodecs (WannaCRI declares MIT in its README and package metadata; CriCodecs compatibility not established; independently derived lane equations and test vectors, no source conversion).

## Metadata inspection

Given a USM container, enumerate all non-media chunk payloads (including CRID directory, headers, end markers and non-media cue or other metadata) in file order as borrowed byte ranges with tag, channel and payload type. @UTF also accepts the documented name/default/row flag combination (default wins), and type 12 as a 16-byte GUID value. Generic muxing does not reconstruct arbitrary metadata; raw access allows inspection without silently hiding the information.

## Packet-copy directory and section framing

The fixture writer emits CRIUSF_DIR_STREAM with the documented nine columns (fmtver, filename, filesize, datasize, stmid, chno, minchk, minbuf, avbps). The root uses stmid 0 and chno 0xffff, records the complete file length, and has a generated name. Track rows record elementary payload lengths including separate codec configuration, generated names and the original tag/channel. Unverified version, bitrate and buffer hints are zero (not asserted as production playback parameters). CRID is padded to a multiple of 0x800 bytes. Header, metadata and content end markers use the observed ASCII section labels and a terminating NUL. Metadata indexes refer to the final file offsets including section markers. The writer is still a fixture writer: no claim of correct proprietary player buffer scheduling.

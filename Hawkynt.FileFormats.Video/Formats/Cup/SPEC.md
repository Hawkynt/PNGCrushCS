# Humongous Entertainment CUP (#1281)

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Humongous_CUP), [ScummVM CUP player](https://github.com/scummvm/scummvm/blob/master/engines/scumm/he/cup_player_he.cpp) (GPL-3.0-or-later, behaviour only), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, rung-2 oracle), [sample corpus](https://samples.ffmpeg.org/game-formats/cup/). No compatible implementation was located. No source code is reused.

## Container contract

- Chunk headers consist of four ASCII bytes and a big-endian unsigned 32-bit total length, including the eight-byte header. All child boundaries must fit their parent; there is no implicit alignment.
- BEAN wraps the file. HEAD is the first child, with six little-endian bytes: frame period in milliseconds, width and height (all unsigned 16-bit). The initial RGBS palette, when present, contains 768 RGB bytes. DATA holds BLOK records; BLOK payloads contain the ordered playback commands for one display interval. RATE changes the interval in milliseconds (signed 16-bit, clamped to 1–4000).
- Video stream 0 uses codec ID cup and tag CUP-space, with a millisecond time base and initial nominal frame rate. Each BLOK payload is an opaque coded packet retaining all its inner chunk headers, including RGBS, FRAM (TRLE), SRLE, WRLE, LZSS, RATE, SNDE and TOIL. Do not mark predictive blocks as independently seekable. No index is defined. The initial palette is codec private data.
- SFXB is a sound-effect bank (WRAP/OFFS and DATA, sometimes TALK/HSHD/SDAT). SNDE commands trigger effects by index, can stop/restart/loop them; this is not a continuous PCM track. Expose the intact bank as opaque audio stream 1 (SFXB), without fabricating a sample count or timestamps. Preserve header order and raw bytes in stream 0 container private data.
- The packet-copy writer accepts CUP stream descriptions from the reader and validates the bank against the original header; it reconstructs BEAN and DATA lengths without changing the block bytes. Reject other codecs, missing bank packets, and incompatible timestamps. No new frame encoding or game scripting is provided.
- Given complete HEAD and DATA headers but a truncated later BLOK, enumeration yields the earlier complete blocks and then reports InvalidDataException; malformed child lengths are rejected before slicing or allocating. Unknown block commands are retained verbatim, not interpreted.

## Behaviour and verification

Given a constructed BEAN with HEAD, RGBS, SFXB and DATA/BLOK records, when demuxed, then stream geometry, bank, palette commands, rate-dependent packet times and opaque bytes survive a packet-copy remux. Given a damaged signature, detection does not claim CUP. Given a truncated final block, preceding blocks remain available and the next read fails.

WRLE, explicit FRAM types, timing-affecting TOIL execution, device-exact audio mixing and newly encoded CUP remain unsupported by the managed writer. The fresh authoring profile below was verified against NihAV. Original player compatibility remains to be verified.


## Picture decoding contract

A decoder owns a zero-initialized indexed canvas and 256 RGB entries, initialized from the optional header palette. Every BLOK produces a snapshot; later palette changes affect the current snapshot and subsequent ones, never earlier snapshots.

- FRAM flag 0x80 enables drawing; bit 0 signals an explicit format byte (unsupported), bit 1 signals inclusive rectangle coordinates x0,y0,x1,y1 (four LE u16). Implicit-format TRLE requires a valid rectangle. Rows start with LE u16 encoded byte count; zero means unchanged. Odd control bytes skip control/2 pixels; even bytes draw (control/4)+1 pixels, repeating the next byte when bit 1 is set, otherwise copying literals. Reject non-progress and row overrun.
- SRLE starts with an inclusive rectangle, 32 palette-index lookup bytes and LE u32 decoded linear canvas extent. The extent starts at canvas origin, not rectangle origin; the rectangle describes the screen update. Odd codes skip code/2 positions, or 1+LE u16 if the shifted value is zero. Codes divisible by 4 skip 1+code/4. Codes ending in binary 010 place lookup[code/8]. Codes ending in binary 110 repeat the next color code/8 times, or 1+next byte if the shifted value is zero. Reject extent overruns.
- LZSS wraps LZHD (type 0x2000, LE u32 exact output size) and DATA (two LE u32 offsets relative to the DATA payload start). The flags stream begins at offset 8, literal and reference streams begin at the two offsets. Flags are consumed least-significant bit first; one copies a literal, zero reads LE u16: low 12 bits are an absolute offset into a zero-filled 4096-byte ring, high 4 bits plus two are the length. Initial write position is 1; wrap at 4096, including overlapping copies. Reference offset zero terminates. The result must exactly match the announced size and consist of one complete playback command. Nested LZSS is refused; RATE inside LZSS affects packet duration as direct RATE does. Bound output size to 64 MiB.
- Unknown rendering or game commands must be refused by name rather than silently yielding incorrect images; SNDE and RATE do not affect pixel values. TOIL with zero commands is a no-op. Offline picture extraction treats opcode 1 (stop) and opcode 7 (wait for sound channel, with LE u32 channel) as pixel-neutral, without executing the game or scheduling a wait. Each command has a byte length and byte opcode, both extended to LE u16 after a zero marker. Other TOIL actions are refused.

Given consecutive TRLE/SRLE blocks, when decoded, then untouched pixels persist and new palettes apply without modifying previous snapshots. Given a Tri-LZ wrapper around an RGBS or FRAM chunk, when decoded, then it behaves like its direct equivalent. Given invalid row or compressed lengths, then decoding fails with InvalidDataException.

## Sound bank access

Expose the sound-effect bank as a list of numbered source samples without flattening the file into a fictitious continuous audio track. The SFXB payload contains WRAP, whose first child is OFFS; the LE u32 entries are relative to the beginning of OFFS (including its header). Each points to a DATA chunk; offset duplicates are permitted. Plain DATA payloads are unsigned 8-bit mono PCM at 11025 Hz (ScummVM playback default). DATA beginning with TALK contains exactly one HSHD (16 payload bytes, rate at payload offset 6) and SDAT (unsigned 8-bit PCM); honor that rate. Validate offsets, lengths and positive rates. Preserve the bank and playback commands byte-for-byte on remux; this API does not mix voices or execute SNDE/TOIL. Given a bank containing both raw and TALK effects, when enumerated, then the original PCM bytes, rates and one-based numbers are returned; given an out-of-range offset, refuse without allocating a sample buffer.

## Offline audio rendering

The packet-copy audio bank remains unchanged. A separate lazy renderer exposes signed mono PCM blocks at a caller-selected rate (1–48000 Hz, default 11025). This is an offline interpretation of the sound commands, not a byte-identical model of the original audio device. Eight voices use lowest available channel order. SNDE contains LE u32 flags (bit 0 loop, bit 1 restart), signed LE i16 sound number, two reserved bytes and a final LE u16 field. Positive sound numbers start the bank effect; -1 stops the last channel from the preceding block; restart first stops the matching active effect. If all channels are occupied, the request is ignored. Zero/unknown sound numbers or unknown flags are refused. Compressed SNDE commands use the same Tri-LZ wrapper. All commands in a block are applied at its presentation time. Output block sample boundaries are floor(timestamp_ms * rate / 1000), so fractional sample counts carry across blocks. Convert each source sample from unsigned 8-bit to signed 16-bit, resample by nearest preceding source index with exact integer phase, add active voices and saturate to i16. Looping voices wrap their phase, non-looping voices end. Stop at the last declared block; game restart, sound waits and device-dependent mixing/tail playback are not modelled. Refuse timing-affecting TOIL opcodes other than final stop rather than invent timing. No claim is made that this resampling or mixing matches NihAV until independently measured.

## Viewer contract

An empty BLOK represents an unchanged picture with a positive display interval. The Viewer must keep that timed packet rather than drop it as an empty placeholder. A CUP with supported commands and no audio bank opens and steps backward through its indexed frames, saves by same-format packet copy and transcodes the pictures to an existing lossless encoder. Creating a CUP from a different video codec is refused. The existing Viewer uses the nominal HEAD frame rate for preview; variable RATE display and audio playback in the GUI are not verified.

## External verification and named refusals

Set CUP_SAMPLES to the sample corpus directory, NIHAV_GAME_TOOL to the built NihAV game-tool executable and FFMPEG to FFmpeg. The opt-in CupRealSampleOracleTests and EncoderOracleTests CUP case compare every real picture (RGB24), PCM at 11025 Hz, exact packet-copy output and the independently decoded remux. These tests are not evidence of success until executed. The PCM comparison may expose timing/resampling differences that need investigation. WRLE and explicit FRAM types are named refusals because MultimediaWiki lists them but provides no decoding rules, and the ScummVM CUP player does not implement those modes; no verified independent description has been retrieved. Game-specific TOIL actions and sound waits are deliberately refused outside supported offline picture extraction. No encoder of new CUP pictures is supplied because the issue explicitly defines CUP as a read-only playback format; existing packets can be saved without re-encoding.

## Fresh-file authoring profile

Emit HEAD, a full RGBS, the optional SFXB, and one DATA containing the BLOKs in playback order. The verified profile uses FRAM with flags `0x82` so rectangle and update presence are explicit. Encode each row with skip runs of 1–127 pixels, repeat runs of 1–64, or literal runs of 1–64. Use row length zero for unchanged rows. For a first independent picture, draw the entire canvas and include a palette. New files can use only this form for all pixel values and use the same commands with smaller rectangles for deltas. Treat palette replacement and draws in one BLOK as a single display update.

SRLE is useful when edits are sparse and the most frequent individual pixel values fit a 32-entry lookup. Process raster positions from the origin. Use short skip codes, the extended skip up to 65,536 positions, lookup singles, and repeat codes up to 256 pixels. Split longer operations. Write the full canvas extent and the actual inclusive update rectangle. Fill unused lookup slots with zero.

For a Tri-LZ wrapper, select literal or reference tokens over the complete command including its header. A repeated segment can read overlapping bytes from the same ring being filled. References hold 2–17 bytes. Select nonzero offsets for ordinary copies, then clear the terminal flag and write one zero reference word. Write both DATA offsets after laying out the bit flags, literals and reference words. Only wrap a command when required by the requested dialect or when it saves bytes.

A plain effect bank uses one LE u32 offset per sample, so the first contiguous DATA begins at offset `8 + 4*N` measured from the beginning of OFFS. The tested start command has flags zero, effect number one, reserved word zero and terminal word `0x8000`. Preserve the exact flags, reserved word, rate, bank organization, and unknown chunks in native remuxes. The verified fresh profile uses short unsigned 8-bit PCM effects. TALK banks, looping, restarts, TOIL and device mixing require separate oracle tests.

## Reproducible authoring fixture

Use an 8 × 3 canvas, 40 ms per tick, with palette entry i equal to `(i, 3*i mod 256, 255-i)`. Add one 441-byte plain PCM sample filled with 128. Build these three BLOKs. The FRAM rows below give the body bytes after each LE u16 byte count.

| Block | Commands in order |
| --- | --- |
| 0 | FRAM at (0,0,7,2) with rows `1c 01 02 03 04 05 06 07 08`, `1e 0d`, empty. SNDE `00 00 00 00 01 00 00 00 00 80`. |
| 1 | SRLE at (1,1,7,2), lookup 23 followed by 31 zeros, extent 24, operations `01 08 00 02 16 63 04 06 02 4d 0f`. RATE 80. |
| 2 | FRAM at (1,0,5,0) with row `05 04 5b 5c 03`. RGBS replaces entry 23 with (121,13,141), copying every other entry. RATE 40. |

The compressed variant replaces the third FRAM with an LZSS chunk whose body is `4c5a4844000000100020000018000000444154410000002a0b0000001a000000effa034652414d18820105050005045b5c030018001800180000`. This includes three length-three copies from the zero-initialized ring and a terminator.

| Fixture | Bytes | File SHA-256 |
| --- | ---: | --- |
| Direct | 2242 | `4317a777498636d42b0668ee501731aa6a5b2d8902739330cd769de2316f43f2` |
| Tri-LZ | 2284 | `fa00c757bebb147fe5a1af56492ddbe31a68a38acd4b8817e34aaa9d64575637` |

NihAV Game Tool 0.6.0 decoded both with `-ifmt cup input.cup -ofmt imgseq frame-%02d.ppm` and `-ifmt cup input.cup -ofmt wav audio.wav`. The middle display interval produced two identical 40 ms pictures. The expected raw RGB24 SHA-256 values in display order are:

- `a084d173fa88e207e50c299c0425e817b5a071f2edc0dfea81bf7e1578a84388`
- `ae0cc887f48ce8a6db5f6fe982f40cc6d84306f9881b76c6dc4edfe2d89853b4`, twice
- `4baf97d58a1b514013429fed2a45472ece28bb8385132ab7794f315ca65636aa`

The WAV contains 1764 mono 11025 Hz unsigned PCM samples, all 128. Its sample payload SHA-256 is `be376c0f4d00dc9a14a101666be4428636f2a78183303eaed536f9224a11a4dc`. Test nonzero samples separately before drawing conclusions about mixing or source-sample timing. ScummVM's parser uses a BLOK tag as an interval boundary and schedules it before parsing subsequent commands. This fixture establishes the NihAV timing profile.

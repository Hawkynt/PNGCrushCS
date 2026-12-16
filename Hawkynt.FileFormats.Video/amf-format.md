# Manic Karts AMF (#1319)

Sources: [format description](https://wiki.multimedia.cx/index.php/AMF), [sample directory](https://samples.mplayerhq.hu/game-formats/amf/), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0; oracle only). No compatible implementation located; independent implementation from the documented wire format, sourcing rung 4. No external code is reused.

## Wire contract

- Four unsigned LE16 fields: number of pictures, width, height, constant 2. No magic. For bounded decoding, dimensions 1–4096 and nonzero picture count are accepted. Probe requires the fixed word and an initial structurally valid palette (not merely the extension).
- Each record has an unsigned byte type, LE16 payload length, then that many bytes. 0x3E is palette (start index, then RGB triplets through index 255, each component 0–63); 0x3F is a picture; 0x3D is six opaque bytes followed by mono unsigned 8-bit PCM. The nominal timing is 10 pictures/s and 11025 samples/s (the documentation only says about 10 fps and 11 kHz; exact clocks remain unverified).
- Video stream 0 uses AMF (space-padded FourCC); complete palette and picture records are passed intact as codec packets. Palette packets have no picture timestamp; picture timestamps are consecutive integers, duration one. Conservatively no random-access flag is asserted: palette and skipped pixels depend on history.
- Audio, if present, is stream 1, with PCM bytes as payload and six header bytes as packet container-private data. Audio PTS/DTS count preceding samples, duration is sample count. Physical order is retained, with monotonic timestamps within each stream.
- Unknown framed records are preserved on an opaque data stream (AMFD); after the declared picture count, an appended BMP signature starts an opaque trailer, preserved in video stream container-private data. No seek index is defined. Truncated record or missing declared picture raises InvalidDataException during enumeration, after preceding complete records; malformed header is rejected on open.
- Picture commands, in raster order: 0–31 skip that many previous pixels; 32 skips an extended count; 33–62 repeat the next index 2–31 times; 63 repeats the next index an extended count; 64–255 writes the command byte as index. Extended count is 32 plus successive bytes, continuing while byte equals 255. Unwritten pixels retain prior values; initially zero. Palette starts black, expands six-bit values by bit replication; updates affect subsequent pictures. Any command exceeding the raster or requiring absent operands is invalid. The documented initial palette typically starts at index 64; later updates are supported defensively, not claimed to be found in real files.
- Mux accepts existing AMF coded records, optional PCM and opaque AMFD records, enforces stream order and shape, requires initial palette, writes actual picture count, and restores opaque trailer. No general picture encoder is provided; this is a legacy playback format, and fixture authoring uses literal/intra commands. Unsupported input codec/stream and incompatible timing are refused by name.

## Observable behaviour

Given a constructed palette and two pictures, when demuxed and decoded, then literal, repeat and skip commands retain expected indices and palette updates apply to the next picture. Given interleaved audio and unknown data, when remuxed, then packet bytes, PCM headers, timestamps and trailer are preserved. Given malformed header, truncated record, invalid palette or raster overflow, when reading or decoding, then rejection is bounded and prior complete packets remain available.

## Evidence still required

The sample index lists intro.amf (MD5 3deff41b6d1abc712703636841430c11) and manic.amf (3d042294783f82e9d659292e4d6f4010). Compare their decoded RGB24 frames with na_game_tool 0.6.0; compare C.I.T.Y. 2000 PCM with a real sample when located. Run the independent oracle on a written fixture. Do not mark the writer externally verified until that succeeds.

The opt-in `EncoderOracleTests` use `NIHAV_GAME_TOOL` (executable path) and `NIHAV_AMF_SAMPLES` (directory containing the two public samples) with the existing FFmpeg RGB24 reader. They report inconclusive when the executable or samples are not configured. No external verification is claimed until these tests actually pass.

Set `NIHAV_AMF_CITY_SAMPLE` to a C.I.T.Y. 2000 AMF with audio to compare PCM samples and sample rate against the oracle AVI; no such sample was located. Public sample index was reachable but the binary download was unavailable in this environment.

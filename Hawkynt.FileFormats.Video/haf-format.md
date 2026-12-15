# Death Rally HAF

Sources: [GreaseMonkey's format description](https://moddingwiki.shikadi.net/wiki/Death_Rally_HAF_Format), [Kostya's independent analysis](https://codecs.multimedia.cx/2024/09/a-quick-look-at-death-rally-haf/), [GIF89a](https://www.w3.org/Graphics/GIF/spec-gif89a.txt), and [na_game_tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only). The original game's player in dRally confirms the framing; no external implementation code is reused.

All integers are little endian. A nonzero unsigned 16-bit frame count N is followed by N sound-effect instrument identifiers (zero means no effect) and N unsigned byte durations in 1/70-second units (zero is retained). N frame records follow, each consisting of an unsigned 16-bit body length excluding the length word, followed by that many bytes: 768 bytes of RGB VGA palette, GIF LZW minimum code size (normally 8), GIF length-prefixed compressed-data subblocks terminated by zero, and GIF trailer 0x3B. Each frame is independent, 320 × 120, indexed 8-bit. The player supplies external music and sound instruments; there is no PCM track or audio sample data in HAF. No index or magic signature exists.

## Container contract

- Stream zero has codec tag `haf `, codec ID `haf`, 320 × 120 dimensions, 8 bits per pixel, time base 1/70, unknown constant frame rate, declared frame count N.
- Packet data is the complete frame body (palette and compressed picture); packet-private data is the single sound-trigger byte. PTS and DTS are the cumulative preceding durations, starting at zero; all frames are key frames.
- The reader validates the two tables at open and checks frame lengths, minimum code size and GIF block framing as each packet is reached. Incomplete frames and extra bytes after the declared count are invalid data; complete preceding frames remain enumerable.
- There is no reliable magic-byte probe; extension-based selection is supported. Packet-copy muxing is supported for this one stream only. The muxer requires contiguous timestamps and explicit byte durations, accepts an absent trigger as zero, and rejects unsupported stream geometry, time bases, foreign codecs, malformed frame bodies and unrepresentable counts. It does not generate new compressed pictures.
- Given two complete frames with differing palettes and trigger/duration entries, when demuxed and remuxed, then the original bytes, timing, metadata and frame order are preserved. Given a cut within the second body, the first packet is still returned and the second fails with InvalidDataException.
- External audio synthesis, arbitrary RGB encoding, game letterboxing and indexed seeking are not part of packet-copy muxing. Real-game frame decoding and palette interpretation require separate oracle verification: the wiki reports pixel rotation and an anomalous ending frame, while the game player exposes direct palette indices. Do not claim bit-exact decoded pictures without resolving that discrepancy.

## Evidence

Constructed byte fixtures exercise the container contract; they are not captured oracle output. The original game's SANIM.HAF and ENDANI.HAF are distributed with Death Rally but are not committed here. Run na_game_tool -f haf input.haf output.avi with legally obtained assets to verify decoded pictures. No oracle execution or real sample comparison has yet been performed.

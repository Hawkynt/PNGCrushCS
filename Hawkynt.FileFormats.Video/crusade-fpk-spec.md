# Crusade FPK V1.0 container contract

Scope: standalone FPK members extracted from Crusade VDF archives. This is a
packet-copy container, not a VDF extractor or a picture encoder.

## Layout and evidence

The [MultimediaWiki description](https://wiki.multimedia.cx/index.php/Crusade_FPK)
lists an eight-byte ASCII signature, followed by two 16-bit fields (frame count
and frames per second). Each frame record has six 16-bit fields: flags, update
start position, update width, update height, opcode byte count, colour byte count.

The following interpretation is provisional until compared with a real file or
na_game_tool 0.6.0: the words are little-endian; flag 0x04 introduces 255
three-byte VGA palette entries immediately after the frame header; flag 0x10
introduces the opcode stream followed by the colour stream, each sized by its
header word. Flags 0x02 and 0x01 identify LZSS-compressed opcode and colour
streams respectively. The container does not decompress or interpret them.
Unknown flag bits and nonzero data lengths without 0x10 are refused rather than
assuming a record boundary.

## Observable behaviour

- Given a valid signature and positive frame rate, opening exposes one video
  stream tagged `fpk ` (textual id `fpk`), time base 1/fps, declared frame
  count and first record's update dimensions (not a proven canvas size).
- Given complete frame records, enumerating packets yields the entire record
  including its header, palette and encoded streams, with zero-based PTS/DTS
  and duration one tick. Palette-only and repeat records are preserved.
  Independence is not established by the documented flags, so no record is
  marked as a key frame. There is no documented index or audio stream.
- Given a truncated record, enumerating yields earlier complete records and
  then throws InvalidDataException. Extra data after the declared frame count
  is refused. No allocation proportional to an untrusted dimension or payload
  count is required.
- Given one FPK stream with integral positive frame rate and consecutive
  packets, packet-copy mux writes the signature, derived frame count and rate,
  then the original records verbatim. It rejects foreign codecs, extra
  streams, inconsistent timing, and invalid record lengths. This does not
  produce new coded pictures or claim that a game consumes the output.

## Provenance and open verification

Sourcing ladder: no compatible implementation located; the named
[na_game_tool 0.6.0](https://nihav.org/game_tool.html) is GPL-3.0 according to
issue #1222 (rung 2, oracle only). Its source archive could not be retrieved
during this work. The public format description (rung 4) provides the fields
above, but does not settle word order, palette placement, canvas geometry,
bit/nibble packing, LZSS parameters or frame update semantics. Synthetic
fixtures test the stated container interpretation only; they are not oracle
outputs. Do not claim picture decoding, palette expansion, LZSS decoding,
audio, seeking, viewer playback or independent writer verification until
supported by evidence. No external implementation code was reused.

The [original programmer's account](https://www.tim-wellhausen.de/de/Projekte/Crusade.html) confirms a DOS VGA title using 256 colours at 320 by 200 pixels. This supports an 8-bit palette interpretation, but does not establish FPK canvas dimensions or palette placement. A [game demo listing](https://www.dosgamesarchive.com/download/crusade) is a possible source of legally obtained VDF members, not a verified FPK sample corpus.

To run the opt-in packet-copy oracle test, set `NIHAV_GAME_TOOL` to the built na_game_tool 0.6.0 executable and `CRUSADE_FPK_SAMPLES` to a directory of extracted `.fpk` files. The test asks the external tool to decode both the original and the remuxed file to AVI and compares the resulting coded frame bytes. It does not establish conformance of an FPK pixel decoder.

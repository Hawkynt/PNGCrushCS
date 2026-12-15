# Dark Moon UM (.um)

## Wire format

Source: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Dark_Moon_UM).
The [NihAV game tool](https://nihav.org/game_tool.html) supports `um` since 0.5.0;
its GPL-3.0 implementation is not reused. The source archive could not be retrieved
and no public sample corpus was located. This specification uses the documented
layout and standard VGA conventions; bank traversal and DAC expansion need oracle confirmation.

A file is a sequence of 33,536-byte records, without a header:
- 32,768 bytes of 8-bit palette indices for a 256×128 raster.
- 768 bytes of VGA palette: 256 RGB triplets, each component in 0..63.

Interpret VGA bank order as four consecutive 8,192-byte banks. Pixel (x,y) is
at (x mod 4)*8192 + y*64 + floor(x/4), in top-down display order.
The palette belongs to that same frame; expand six-bit components by bit replication.
Each record is independently decodable. No audio, index, timestamps, frame rate,
or other metadata is documented; expose unknown timing rather than invent a rate.
A partial final record is reported as invalid data after yielding complete records.
There is no magic signature: use the .um extension or explicit reader, not a byte
probe. A changed first pixel is not a changed signature.

## Contract

- Given two complete records with distinct palettes, when demuxed and decoded,
  then both packets retain their original bytes, are key frames, and use their
  own palettes.
- Given a partial final record, when enumerating, then complete records remain
  accessible and the incomplete record raises InvalidDataException.
- Given UM packets, when muxed, then the original bytes are reproduced in order.
  Reject other codecs, streams, and incorrectly sized packets. No general-purpose
  picture encoder is required for this game playback format; the packet-copy
  writer also serves to generate fixtures.
- Given a named .um file, when opened in the viewer, then the extension fallback
  can select the reader and the frame decoder can play it.
- External validation: run `na_game_tool -f um input.um output.avi`, compare
  frame count, dimensions and RGB24 pixels, and establish the tool's assumed
  frame rate. Constructed vectors are specification tests, not captured oracle output.

The opt-in `EncoderOracleTests.NihavReadsDarkMoonUmPacketCopy` test runs the
constructed clip through the oracle; set `NA_GAME_TOOL` to the executable and
provide FFmpeg on PATH (or set `FFMPEG`). No oracle run is claimed until it passes.

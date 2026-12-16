# Ikarion MVI container contract (#1284)

References: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Ikarion_MVI),
[reverse-engineering notes, November 2025](https://codecs.multimedia.cx/2025/11/),
[NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only).
No compatible implementation was located. Rung 4: independently implement the
published format facts; the rung-2 source archive could not be retrieved.
Battle Race demo is a candidate sample source, not a verified fixture.

All multibyte fields below are little endian.

* MVI1 starts with six ASCII bytes VR6MVI followed by version 0x0302 or
  0x0310. Each block contains a 16-bit frame count and 16-bit count of
  400-byte audio buffers per audio frame. Version 0x0310 adds two bytes
  specifying audio group and prebuffer counts. A 16-bit byte length then
  bounds a table of unsigned base-128 little-endian frame sizes. For the
  audio-free layout the frame records immediately follow the table; their
  first byte is the flags (audio, motion, LZ77, palette in bits 0–3).
  Preserve the flags and all coded data, including palette updates, verbatim.
  Refuse nonzero audio buffer/group/prebuffer counts or an audio flag:
  the available description does not establish exact interleave boundaries.
  Dimensions and time base remain unknown rather than inventing constants.
* MVI2 starts with MVI2, 16-bit version 0x0101, 16-bit frame count,
  16-bit frame interval in milliseconds, one byte each of width and height
  in 64-pixel macrotiles, then component depths 5/5/5, index depth 12,
  tile exponents 2/2. The fixed header is 18 bytes. A table of one 32-bit
  length per frame follows, then the frame records. Keep each complete
  record (flags, ADPCM, codebook updates and indices) intact under mvi2.
  Independent audio extraction is not supported: the audio prefix size and
  state are not documented. This is a combined coded record, not a decoded
  picture or a separated audio track. Frame timestamps are ordinal ticks
  with a time base of interval/1000 seconds.

Neither format signals independently decodable frames in the documented
container tables; do not claim keyframes. MVI1 and MVI2 compression and
palette/codebook state belong to codecs, which are not implemented here.
Writing is explicitly read-only in the issue; do not register a muxer.
There is no verified fixture writer or random access to a keyframe.

## Observable behaviour

* Given either valid signature, when probed, then select IkarionMvi; a
  modified signature or unsupported version/depth does not match.
* Given an audio-free MVI1 block for either version, when walking packets,
  then emit complete original frame records in order, preserving palette
  flags; reject malformed size tables or unsupported audio by name.
* Given MVI2 with a complete size table, when walking packets, then retain
  exact combined frame records and report header geometry and timing.
* Given a truncated record, when enumerating, then earlier complete
  records remain available and the incomplete record raises
  InvalidDataException; size-table reads are bounded independently.
* Given an MVI codec packet, when playback is requested, then the
  absent decoder must be reported, not silently treated as raw pixels.

Real sample, oracle, audio separation, decode/playback, fixture writing
and viewer conversion remain unverified or unimplemented. Constructed
vectors verify framing only, not bit-exact decoded output.

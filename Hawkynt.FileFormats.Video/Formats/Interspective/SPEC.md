# Interspective cutscenes

Innocent Until Caught and Guilty use the animation files named `IUC_F??.DAT` and `GBG_F??.DAT`. There is no magic signature. The documented picture is 320 × 200 with 256 palette entries.

## Wire layout

All multi-byte fields are unsigned little-endian. The file comprises successive blocks. Each starts with a 32-bit block size and a 16-bit picture count. Each picture has a 16-bit payload size followed by its payload. The first picture of each block is intra-coded; the remaining pictures are predicted from the preceding picture.

The intra payload begins with 16-bit width and height, then PCX-style byte runs (bytes below C0 are literals; C1–FF introduce a run of the low six bits of the marker, followed by its value). C0 terminates the picture; a 768-byte palette follows. A predicted picture begins with two distinct marker bytes, short-skip and long-skip respectively. Other bytes are literal indices. The short marker consumes one skip byte, the long marker consumes a little-endian 16-bit skip count; a zero skip writes the marker itself. A skip leaves existing indices unchanged.

The source does not specify whether the block size includes its prefix, nor the physical playback cadence or palette DAC scaling. Until measured, the implementation must not claim those details as verified. For the structural reader, accept only an exact match between the size and one of the two ordinary size conventions (whole block or bytes after the size field); preserve the convention on remux. A new fixture without original block header uses total block size provisionally; real-game output is not claimed. Palette triples are presented as stored, without unverified DAC expansion. No standalone audio, index, subtitle, or global metadata fields are described. Do not invent them. The generic DAT extension alone is never sufficient to identify the format.

## Behaviour

- Given a structurally valid block, walking packets returns its original picture payloads in order, with only the first marked as a key frame; palette bytes remain in that packet.
- Given consecutive blocks, each intra picture starts a new independently decodable sequence.
- Given a truncated picture, complete prior packets remain available and the next walk step reports invalid data.
- Given a packet-copy remux, preserve picture bytes, grouping and the size convention; reject streams and metadata that cannot be represented.
- Given no timing field, report unknown physical rate; no timestamp in seconds is manufactured.

## Evidence and limits

- [MultimediaWiki: Interspective animation](https://wiki.multimedia.cx/index.php/Interspective_animation) — layout description; independent implementation from factual format details.
- [NihAV game tool](https://nihav.org/game_tool.html) — GPL-3.0, use only as an external behavioural oracle (`na_game_tool -f guilty input.dat output.avi`); no code reused.
- [Dexvert sample index](https://sembiance.com/fileFormatSamples/video/interspectiveAnimation/) — eleven publicly indexed DAT files, including GBG_F04.DAT. A sample download was unsuccessful; actual bytes, palette component interpretation, precise block length semantics and oracle output remain unverified.
- No compatible FFmpeg implementation was located. Constructed test fixtures are not independently validated game files.

## Reproducing the external comparison

Set `NA_GAME_TOOL` to the independently built executable, `INTERSPECTIVE_SAMPLES` to a directory of original DAT cutscenes, and `FFMPEG` if ffmpeg is not on PATH. The `EncoderOracleTests.Interspective*` cases compare every RGB24 frame and frame count of the constructed fixture, original samples and packet copies with the tool's AVI output. Without those external inputs the tests report inconclusive. This is a runnable measurement procedure, not a recorded successful measurement.

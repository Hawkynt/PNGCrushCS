# Interspective cutscenes

Innocent Until Caught and Guilty use the animation files named `IUC_F??.DAT` and `GBG_F??.DAT`. There is no magic signature. The documented picture is 320 × 200 with 256 palette entries.

## Wire layout

All multi-byte fields are unsigned little-endian. The file comprises successive blocks. Each starts with a 32-bit block size and a 16-bit picture count. Each picture has a 16-bit payload size followed by its payload. The first picture of each block is intra-coded; the remaining pictures are predicted from the preceding picture.

The intra payload begins with 16-bit width and height, then PCX-style byte runs (bytes below C0 are literals; C1–FF introduce a run of the low six bits of the marker, followed by its value). The runs fill all 64,000 pixels (a C0 marker is a run of none); then come the PCX palette marker 0C and a 768-byte palette of eight-bit components. A predicted picture begins with two distinct marker bytes, short-skip and long-skip respectively. Other bytes are literal indices. The short marker consumes one skip byte, the long marker consumes a little-endian 16-bit skip count; a zero skip writes the marker itself. A skip leaves existing indices unchanged.

The block size counts the bytes after the six-byte block header (the size and count fields), as in the public GBG_F04.DAT (size 38,894 in a 38,900-byte file) and as na_game_tool 0.6.0 reads it; the reader accepts only that exact length and the writer writes it. The palette is stored as eight-bit components (GBG_F04.DAT has values up to 208) and is presented as stored, as na_game_tool does. A predicted picture covers the whole canvas: na_game_tool refuses one that ends early, this reader leaves the rest unchanged. na_game_tool plays the pictures at 12 per second; the physical cadence of the game is not established. No standalone audio, index, subtitle, or global metadata fields are described. Do not invent them. The generic DAT extension alone is never sufficient to identify the format.

## Behaviour

- Given a structurally valid block, walking packets returns its original picture payloads in order, with only the first marked as a key frame; palette bytes remain in that packet.
- Given consecutive blocks, each intra picture starts a new independently decodable sequence.
- Given a truncated picture, complete prior packets remain available and the next walk step reports invalid data.
- Given a packet-copy remux, preserve picture bytes, grouping and the size convention; reject streams and metadata that cannot be represented.
- Given no timing field, report unknown physical rate; no timestamp in seconds is manufactured.

## Evidence and limits

- [MultimediaWiki: Interspective animation](https://wiki.multimedia.cx/index.php/Interspective_animation) — layout description; independent implementation from factual format details.
- [NihAV game tool](https://nihav.org/game_tool.html) — GPL-3.0, use only as an external behavioural oracle (`na_game_tool -ifmt guilty input.dat -ofmt imgseq out%05d.ppm`); no code reused.
- [Dexvert sample index](https://sembiance.com/fileFormatSamples/video/interspectiveAnimation/) — eleven publicly indexed DAT files, including GBG_F04.DAT (one block of 25 pictures), which settled the block length, the 0C palette marker and the eight-bit palette.
- No compatible FFmpeg implementation was located. Constructed test fixtures are not independently validated game files.

## Reproducing the external comparison

Set `NA_GAME_TOOL` to the independently built executable, `INTERSPECTIVE_SAMPLES` to a directory of original DAT cutscenes, and `FFMPEG` if ffmpeg is not on PATH. The `EncoderOracleTests.Interspective*` cases compare every RGB24 frame and frame count of the constructed fixture, original samples and packet copies with the tool's picture sequence. Without those external inputs the tests report inconclusive.

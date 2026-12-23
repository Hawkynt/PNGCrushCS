# FutureVision FST (Harvester)

## Container contract

The disk signature is ASCII `2TSF`. All multi-byte integers are little-endian. The fixed 32-byte header contains eight 32-bit words:

| Offset | Meaning |
| --- | --- |
| 0 | Signature |
| 4 | Width |
| 8 | Height |
| 12 | Buffer size: 0x43800 in all seven Harvester movies, even where a frame is larger (preserved on packet-copy remux) |
| 16 | Frame count |
| 20 | Integer frames per second |
| 24 | Audio sample rate in Hz |
| 28 | Sample depth in low 16 bits; upper 16 bits unresolved |

The header is followed by one six-byte descriptor per frame: video byte count (u32), then audio byte count (u16). Payloads follow in descriptor order, video followed by audio. No alignment padding is specified. The table must fit before any packet is read; a payload extending beyond EOF is reported when that frame is reached. Complete earlier frames remain accessible. The reader does not allocate using unchecked disk lengths.

The documented soundtrack is mono signed 16-bit little-endian PCM, **not FCMP** (which is the separate IMA ADPCM resource format). Zero sample rate denotes no declared audio; nonempty audio in that case is rejected. Other audio depths are refused until confirmed. The first audio block can prebuffer several frames; the demuxer preserves all indexed bytes and timestamps audio by cumulative sample count. Whether the native player discards trailing padding is unverified; no heuristic discards bytes during packet-copy remux.

Video is tagged `FSTV`, audio `sowt` (the existing PCM tag; video tag is synthetic). Video timestamps are frame indices, with time base 1/fps; audio timestamps count samples with time base 1/sample rate. Frame zero is the initial decode point. Later frames are conservatively not flagged as random-access points because unchanged blocks and palette state can depend on previous frames. The index has lengths, not independent key-frame offsets.

Video packets retain the complete coded frame: a u16 control-bit count, floor(count/8)+1 control bytes, an optional 768-byte palette (first control bit, MSB first), then block payloads. In 4x4 raster-order blocks, a zero change bit preserves pixels; a one followed by zero selects 16 literal indices; a one followed by one selects two indices and a 16-bit little-endian selection mask whose top bit is pixel 0 (a set bit selects the second index). Palette values are VGA 6-bit components. The control-bit count always includes the palette bit and every block, the bottom block row included, and Harvester's movies code that row; NihAV and this decoder leave the bottom four pixel rows undrawn, as the decoder author describes for the original player. Harvester's first frames code every block.

## Mux policy

Packet copies retain the original header's unresolved fields; the descriptor table is rebuilt. A fresh stream needs integer fps, positive geometry, and documented PCM or no audio; its header stores 0x43800 at offset 12, raised to the largest frame if one is bigger. The writer accepts one video packet followed by at most one audio packet per frame and refuses unsupported streams, oversized audio blocks and incompatible timestamps. FCMP is not encoded.

## Encoder

`FstVideoEncoder` is lossless over a VGA palette. It writes what Harvester's movies hold: the palette bit set on the first frame and whenever the palette changes, every block of the first frame coded, and from then on unchanged blocks as a zero bit, one- and two-colour blocks as the two-colour form and all others as 16 literals. The bottom block row is coded too, so a player that draws it shows the right pixels. Pictures are 4–640 pixels wide and 8–480 high in multiples of 4, at 1–30 whole frames per second (NihAV's limits; 15 when the request states no rate). Indexed frames keep their indices; RGB frames are quantised to 256 colours, exact when they have at most 256 distinct opaque colours.

## Observable behaviors

- Given two indexed frames with audio, when demuxed, then the original packet bytes, frame and sample clocks are exposed in order.
- Given those packets, when remuxed, then the header metadata and packet contents survive.
- Given an incomplete descriptor table or oversized frame length, when parsed, then a controlled data error is reported without an allocation from the length.
- Given truncation in the second frame, when walking packets, then the first complete frame is available before the data error.
- Given a modified signature, when probed, then FST is not claimed.

## Evidence and limits

- [MultimediaWiki FST](https://wiki.multimedia.cx/index.php/FutureVision_FST)
- [MultimediaWiki soundtrack description](https://wiki.multimedia.cx/index.php/FutureVision_audio_formats#FST_Movie_Soundtrack)
- [Native-player reverse engineering, March 2026](https://alexbevi.com/blog/2026/03/23/reverse-engineering-harvester-with-ghidra-and-codex-part-3-file-formats/) (CC BY 4.0; factual layout only; its displayed magic conflicts with the wiki and issue).
- [Decoder author's observations](https://codecs.multimedia.cx/2021/01/a-look-on-futurevision-formats/)
- [NihAV Game Tool](https://nihav.org/game_tool.html) (GPL-3.0 per issue; independent oracle only, no source reused).
- [Public sample index](https://sembiance.com/fileFormatSamples/video/futureVisionFSTVideo/) lists nine FST files; seven Harvester movies (six 320x200, CREDITS.FST 640x480, all 15 fps with 22050 Hz 16-bit sound) were checked locally and are not committed.

Sourcing: published format descriptions; NihAV Game Tool 0.6.0 built locally and run only as a black-box oracle (rung 2, no code copied). NihAV decoded the encoder's output pixel-exactly above the undrawn bottom row, and Harvester's movies decoded, re-encoded and decoded again in NihAV gave identical pictures. Unverified: the game's own player on re-encoded files, and the upper half of the word at offset 28.

## Reproducing the independent comparison

Download the FST corpus from the sample index and build the separately distributed NihAV Game Tool. Set `NIHAV_GAME_TOOL` to the executable and `FST_SAMPLE_DIR` to the corpus directory, with FFmpeg available on PATH for unpacking the oracle's AVI. Run `dotnet test Tests/Hawkynt.FileFormats.Video.Tests --filter FullyQualifiedName~FstWriterMatchesNihavForRealCorpus`. The test requires byte-identical remux, RGB24 frame equality, and PCM equality. A missing oracle or corpus is reported as inconclusive, not as successful independent verification.

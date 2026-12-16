# MoonShell DPG container

DPG0 through DPG4 wrap contiguous elementary audio and MPEG-1 video streams, not a time-interleaved multiplex. All numeric header fields are little-endian 32-bit values. The first 36 bytes are:

| Offset | Meaning |
| --- | --- |
| 0 | ASCII DPG0 through DPG4 |
| 4 | Coded picture count |
| 8 | Frames/second multiplied by 256 |
| 12 | Audio sample rate |
| 16 | Audio selector: 0 MP2, 1 mono GSM, 2 stereo GSM (historical), 3 Ogg Vorbis |
| 20, 24 | Audio absolute offset and byte length |
| 28, 32 | Video absolute offset and byte length |

DPG0 has no pixel field (RGB24 default). DPG1 normally adds a pixel selector at 36, but historical dpg4x output may declare audio at 36; accept that layout as having no pixel field. DPG2 and DPG3 add index offset/length at 36/40 and pixel selector at 44. Pixel selector 0–3 means RGB15/18/21/24; this is a display hint, not MPEG chroma subsampling. DPG4 additionally has THM0 at 48 and 98,304 thumbnail bytes starting at 52, 256×192 little-endian BGR555 words (red low five bits, green next, blue next, high bit set by the reference writer). Audio normally follows the thumbnail. Index entries are pairs of 32-bit frame ordinal and byte offset relative to video start. Sequence-header positions leading into a GOP and GOP start codes are both accepted as seek anchors. Empty index is allowed. Refuse out-of-range, overlapping or truncated sections and invalid index entries; never allocate using an unchecked declared size.

The reader declares video first, audio if present. It walks the video using the existing MPEG elementary picture splitter, preserves sequence-end trailers, and uses the DPG clock. No presentation reordering is invented. Legacy audio is opaque when no safe packetization exists. The writer copies coded streams, computes lengths and index from MPEG start codes, retains DPG version/pixel selector and thumbnail on DPG remux, defaults to DPG3 for new output (DPG4 when an appropriate thumbnail is supplied). An explicit version can be selected. Unsupported stream types and incompatible codecs are refused by name. Native DPG thumbnails are retained verbatim; decoded RGB channels are available separately.

## Observable behaviors

- Given each supported magic and a valid section table, opening it reports the DPG clock, frame count, pixel selector and audio codec and returns the original coded bytes.
- Given a DPG4 thumbnail, opening it returns the original words and expands five-bit channels to eight bits.
- Given MPEG-1 picture packets and an MP2 audio stream, muxing any version writes correct section offsets, lengths and version-specific metadata; reading it back preserves coded content.
- Given an indexed file, a valid entry identifies a position inside the video stream; malformed entries or sections are rejected.
- Given unsupported extra streams, muxing refuses them rather than dropping them.

## Evidence and licensing

- [dpgv4](https://github.com/pawel-slowik/dpgv4) (MIT, copyright 2018 pawel-slowik), DPG4 header, pixel/audio enumerations and thumbnail/GOP layout; implementation-independent wire facts used.
- [dpg4x format documentation](https://dpg4x.sourceforge.net/dpg.html) and [DpgHeader.py](https://github.com/flashcarts/dpg4x/blob/master/dpg4x/DpgHeader.py) (GPL project): older layouts and audio selectors; only behavior and wire constants used.
- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Moonshell_DPG), elementary codec identification.

The issue description reverses the audio selector; both independent tools agree that zero is MP2, one is GSM. No public DPG corpus has been established. FFmpeg can independently decode extracted elementary streams but is not a DPG muxer/demuxer oracle. Device playback and legacy audio decoding require independent verification.

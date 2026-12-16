# Karl Morton's Video Codec (KMVC)

Sources: [FFmpeg kmvc.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/kmvc.c) (Konstantin Shishkov, LGPL-2.1-or-later, sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/KMVC).

## Contract

- PAL8, display dimensions 1–320 by 1–200; prediction uses a zero-initialized 320×200 canvas, not display width. Output is top-down indexed pixels and a snapshot of the RGB palette.
- AVI/VFW private data includes the 40-byte bitmap header followed by codec extradata: little-endian palette-update count at offset 10 (default 127 without extradata), and, for exactly 1036 bytes of extradata, 256 little-endian BGRA entries at offset 12. Default palette is grayscale.
- Packet header: bit 7 keyframe, bit 6 RGB palette update starting at index 1, low nibble method. The next byte after any palette update is block size (8). Palette-only events with second byte 127 carry two reserved bytes and 127 RGBx entries starting at header & 0x81; repeat the previous indices. Methods 0 and 1 without a coded tree repeat indices as in FFmpeg.
- Methods 3 and 4 traverse 8×8 tiles, including partial edge tiles, in raster order; split children top-left, top-right, bottom-left, bottom-right. One flag selects split vs fill; for 4×4 and 2×2 a second flag selects copy instead of fill. At 2×2 a split means four literal indices in raster order. In method 3 the root has no copy flag, subblock copies refer to the current canvas with negative nibble offsets. Method 4 root copy uses zero displacement from the previous canvas; subblock offsets are nibbles minus eight. Copy in raster order (intra may overlap). Match reference linear canvas addressing, including its clipped edge writes.
- Flags are MSB first. The next flag byte is fetched immediately on consuming the eighth bit, before reading any following literal.
- Empty packets repeat the previous picture. Invalid geometry, unknown methods, unsupported block size and truncated data are refused; state is committed only after successful parsing.
- Historical methods 1/2 with an old-style coded tree and 16×16 blocks lack FFmpeg support. Do not silently interpret these as modern trees; method 1 with block size 8 is the reference repeat convention. AVI external palette-change chunks require container integration and remain a separate verification item.
- Encoder writes independent method-3 frames, a full 255-entry RGB update each frame (index zero reserved, 255 distinct RGB colors maximum), using fill or split/literal blocks, padded edge samples and no motion search. No implicit quantization; alpha discarded. Stream extradata declares count 255. No native dependency.

## Observable behaviors

Given a solid intra block, decoding yields its index across the displayed tile. Given an inter root copy, decoding repeats the prior block. Given a palette-only event, indices stay unchanged and colors update. Given a truncated block, decoding refuses without changing previous state. Given an RGB frame with at most 255 colors, encode/decode preserves every RGB sample, including partial tiles. FFmpeg must independently read AVI output before conformance is claimed.

Real sample and legacy mode comparisons remain unverified until the corpus and oracle are run.

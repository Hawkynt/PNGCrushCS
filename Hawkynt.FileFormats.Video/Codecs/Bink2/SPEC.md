# Bink Video 2 (KB2a..KB2n) — not yet decoded

## Status

The container side is complete: `BinkContainer` reads every Bink 2 revision (`KB2a`..`KB2n`, with the
extra header word from `KB2i` on), describes the video stream as `CodecTag` = signature and `CodecId`
`binkvideo2` with the four bytes of video flags as `CodecPrivateData`, and `BinkWriter` writes it back
byte-identically. No decoder or encoder is registered for the video: `VideoFormatRegistry` reports the
stream and refuses to decode it as an unknown codec. That refusal is the contract until a decoder lands.

## What the format is (from the sources below, not yet implemented here)

- Pictures are coded in 32x32 macroblocks (four 16x16 luma quarters of four 8x8 DCT blocks each, one
  8x8 block group per chroma plane, an optional alpha plane coded like luma), in horizontal slices that
  decode independently: two slices up to `KB2f`; one or two in `KB2g` depending on height; from `KB2h`
  on two, three, four or eight as the low two bits of the video flags say, with the byte offset of every
  slice after the first stated at the start of the packet after a 32-bit frame-flags word.
- Each macroblock of an inter picture is intra, skip, motion or motion plus residual; its type comes
  either as two raw bits or, when a frame flag says so, as a move-to-front index over the last four
  types.
- Frames whose flags carry 0x2000 (always the case from `KB2h` on) use an integer 8x8 inverse transform
  and DC prediction across blocks; earlier frames use a floating-point transform with its own scans,
  quantiser tables and coefficient coding. Bit-exact output of the older path therefore depends on the
  order of single-precision operations.
- Motion vectors are half-pel for luma (a six-tap filter) and quarter-pel for chroma (bilinear).
- Output is full-range YUV 4:2:0, plus alpha when video flag 0x00100000 is set.

## Sources and licences

- NihAV `nihav-rad/src/codecs/bink2.rs` (Kostya Shishkov) — AGPL-3.0: rung 2, used for this description
  only; no code or identifier carried.
- mobipeg `libavcodec/bink2dec.c`, `bink2enc.c`, `bink2data.h` (quatric, ported from NihAV) — AGPL-3.0:
  rung 2.
- librempeg Bink 2 decoder — GPL-3.0: rung 2.
- No LGPL/MIT/BSD implementation and no published specification was found. RAD's own decoder (in the
  Bink 2 SDK DLLs) could be analysed statically under the clean-room rule if a permissive path is
  required.

## Oracle for the future decoder

NihAV's `nihav-tool` decodes three of the four public samples (`KB2f` sc13_01_partial, `KB2g`
ge_video_86l, `KB2i` QuanChi_Ending) to PGM pictures and can serve as an independent oracle; it refuses
the first frame of the `KB2a` sample (Open_Logos_partial) as invalid data, so the earliest revisions —
the ones issue #1162 names — have no working oracle yet. FFmpeg 9.0 has no Bink 2 decoder.

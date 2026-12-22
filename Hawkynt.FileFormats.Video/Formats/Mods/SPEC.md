# Nintendo DS MODS (MODSN2 / MODSN3)

## Wire contract

All fields are little-endian. The 48-byte fixed header starts with
`MODSN3 0A 00` or `MODSN2 0A 00`, followed by u32 frame count, width, height and frame rate
in units of 1/2^24 fps. At 0x18 are u16 audio codec and channel count,
u32 sample rate, u32 maximum frame record size, u32 audio codebook offset
(zero when absent), u32 keyframe table offset and u32 keyframe count.
The usual first record starts at 0x34 after HE plus two zero bytes. The
first index entry gives its actual position. N2 has no HE marker and its
first record normally begins at 0x30. N2 and N3 use different inline audio
keyframe framing; the packet payload is preserved, not reinterpreted.

A frame record consists of a u32 descriptor (upper 18 bits: payload byte
count, lower 14 bits: audio block count) followed by that many bytes.
The trailing keyframe table contains u32 frame-number / absolute record
offset pairs. Frame numbers are zero-based; one tick is one video frame.
The index must start at frame zero and increase in both coordinates.
The audio codebook area, when present, ends at the keyframe table.

The demuxer follows upstream FFmpeg for stream 0: one MOBI packet per
record, including any inline audio. It exposes the audio codec (0 none,
1 SX codebook, 2 FastAudio, 3 IMA ADPCM, 4 PCM16), channels and sample
rate on the container. Unknown audio IDs remain opaque.

When the header names a known audio codec, a second stream (index 1)
carries the inline audio split out of the records, following mobipeg's
`libavformat/mods.c` (LGPL-2.1-or-later). Locating the audio requires the
video decoder's exact consumption: the record is decoded by the Mobiclip
video decoder and the audio starts at `(bitsConsumed + 15) / 16 * 2`
bytes (four more on an N3 key frame for the key word, which N2 lacks).
PCM16 audio needs no decoding: when the record length leaves exactly
`blocks * channels * 512` bytes, they are taken from the end. Split packets:

- FastAudio (`FAST`, `fastaudio`): one packet per 40-byte-per-channel
  block, 256 samples each.
- IMA ADPCM (`INDS`, `adpcm_ima_nds`): one packet per record; on a key
  frame the per-channel step index and predictor header precedes the
  128-byte-per-channel blocks of 256 samples.
- PCM16 (`s16l`): one packet per record, planar blocks of 256 samples
  per channel turned into interleaved samples.
- SX (`VXAU`, `vx_audio`): one packet per record, a u32 block count
  (blocks times channels) and the bitstream; the codebooks from the
  header's codebook offset travel as codec private data.

Reading stream 0 is unchanged and copies whole records, audio included,
so packet-copy remux stays lossless. The writer accepts the audio stream
as a description only: stream-1 packets are refused, because MODS audio
can only travel inside the stream-0 records.

The FastAudio, IMA ADPCM (DS) and SX decoders live next to the Mobiclip
video decoder in `Codecs/` (`FastAudioDecoder`, `ModsImaAdpcmDecoder`,
`SxAudioDecoder`, `MobiclipVideoDecoder`), converted from FFmpeg's
`libavcodec/fastaudio.c` and `mobiclip.c` and mobipeg's `adpcm.c`
(ADPCM_IMA_NDS) and `vx_audio.c`, all LGPL-2.1-or-later.

For packet-copy remux, stream ContainerPrivateData holds the original
eight audio header bytes, u32 length of the bytes between fixed header
and first record, one byte containing the ASCII version digit (2 or 3),
those prefix bytes, then the codebook area if any. Packet
ContainerPrivateData holds the two-byte audio block count. Empty stream
private data requests the canonical silent header; empty packet private
data means zero audio blocks. The writer emits a new index and maximum
record size, preserving existing payloads and private fields. Independent
audio tracks and non-MOBI video are refused by name. New packets must
already be four-byte aligned for DS hardware; no implicit padding. Foreign
codec configuration and fragmented packets are refused rather than silently
losing data. The standard codec identifier is `mobiclip` (tag `MOBI`), as
used for MOFLEX.

## Observable behavior

- Given an indexed MODSN2 or MODSN3 file, when opened, then dimensions, exact frame
  rate, frame count, audio header and indexed key flags are available.
- Given complete frame records, when enumerated or accessed from an indexed
  keyframe, then their payloads and implicit timestamps match the index.
- Given a packet-copy remux, when reopened, then payloads, audio block
  counts, private audio metadata and timing are preserved.
- Given invalid index coordinates, when opened or walked, then an
  InvalidDataException is raised without speculative allocation.
- Given a record extending beyond the packet area, when walked, then
  complete preceding records are returned before an InvalidDataException.
  If the declared index is beyond EOF, canonical N2 (0x30) or N3 (0x34,
  HE marker) framing permits sequential recovery up to the first incomplete
  record, then an InvalidDataException. Only frame zero is marked key in
  this recovery mode because the actual index is absent. Seeking is refused.
  A partially present or structurally damaged index is refused at open.
- Given an invalid signature, when probed, then MODS does not claim it.

For SX codebook carriage the original codebook bytes follow all frame
records, before the index. The writer patches its offset and the index offset;
no codebook contents are changed or regenerated.

## Evidence

FFmpeg libavformat/mods.c (LGPL-2.1-or-later) is the upstream packet oracle;
Gericom/MobiclipDecoder ModsDemuxer documents header fields; the compatible
mobipeg libavformat/mods.c and modsenc.c (commit e88493f) document the audio
split and canonical writing. The mobipeg retail sample corpus contains N2
and N3 files; they are not redistributed here, and the external tests read
them from `MODS_SAMPLE_DIR` (and mobipeg's reference output from
`MODS_REF_DIR`).

Verified against that corpus:

- Video: all 226 pictures of the five MODS cuts and the audio-less MOFLEX
  cut are identical to FFmpeg's `mobiclip` decoder (yuv420p).
- Audio split: every split packet of the four audio cuts matches mobipeg's
  reference in payload MD5, timestamp and duration.
- Decoded audio: IMA ADPCM and SX match mobipeg's per-frame and whole-track
  MD5s sample for sample.
- FastAudio: the decoded samples of both cuts are byte-identical to those of
  FFmpeg n9.1's own `fastaudio` decoder fed the same split packets on
  x86-64, but not to mobipeg's reference MD5s (mono from frame 35, stereo
  from frame 0). The decoder is float arithmetic and the reference evidently
  comes from a build whose float results differ; neither fused
  multiply-add nor an AArch64 sample conversion reproduces it. The tests pin
  the FFmpeg-identical digests.

Not verified: PCM16 audio (no retail sample) and hardware playback.

Synthetic framing fixtures include arbitrary payloads; a separate external
oracle fixture uses a legal 16x16 intra picture with one macroblock,
quantizer 12, zero residual mask (Exp-Golomb 0), and DC prediction mode 3
for luma and chroma. In the native YUV420 planes all 384 samples must equal
128. Its 17 bits are stored MSB-first in 16-bit little-endian words, padded
to four bytes: `2D 86 00 80`. It follows FFmpeg's LGPL-2.1-or-later
`libavcodec/mobiclip.c` intra syntax.

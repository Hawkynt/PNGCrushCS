# Caimans Pro GBA video (#1429)

Source: [mobipeg decoder](https://github.com/quatric/mobipeg/blob/master/libavcodec/caimansprodec.c), [recovery notes](https://github.com/quatric/mobipeg/blob/master/doc/caimans_handoff.md), [license](https://github.com/quatric/mobipeg/blob/master/LICENSE.md). Distinct from 2.2. The reference reports 1068 decoded pictures from the Pooh HQ ROM. This is upstream evidence, not a measurement of this package.

## Packet contract

The internal codec identifier is `caimanspro` (no FourCC). A packet carries one picture, in MSB-first bit order. CodecPrivateData consists of the 0x7050-byte resident image (ROM offset 0x4f6c), followed by the entire caller-supplied ROM. Table references use IWRAM addresses 0x03000000 + offset, and codebook pointers may also address ROM at 0x08000000 + offset. Reject invalid pointers; never execute ROM code.

Start code is 22 bits, followed by 8 ignored bits and 2 picture-type bits (0 intra, 1 inter). Other start codes require descrambling four little-endian words at offset 4: rotate each by 16 bits and XOR its reverse-indexed partner among the eight words. Header geometry uses the fixed seven format sizes or explicit 12+12-bit dimensions, then optional flags. Support dimensions 1..240 by 1..160 within the fixed padded-plane capacities. Inter pictures inherit geometry. Output Yuv410P8 with ceil(width/4) by ceil(height/4) chroma. Macroblocks are 16x16 with each plane padded to multiples of 16. The reference layout offsets are 0, 0x9600, 0xa200 in a 0xae00-byte buffer.

Blocks use breadth-first binary subdivision, alternating horizontal and vertical, until the 4x2 minimum leaf. ROM mode and value prefix lookup tables determine fill, skip and additive VQ layers. Mode -1 is zero fill intra or unchanged inter; mode 0 is an intra fill or inter DC addition. Modes 1..6 sum signed codebook vectors on a base value (plus prediction for inter), clamped to byte. Inter macroblock types are skip, one vector, four vectors and intra. Motion vectors use median prediction, signed six-bit wrap, half-pel bilinear interpolation and the reference player's unaligned eight-byte copy quirk. A corrupt packet must not replace the reference picture.

Picture extent including word lookahead is 4 * ceil((consumed bits + 24)/32). The elementary writer emits the plain 0x20 start code, explicit dimensions, no optional fields, and only unsplit intra mode-0 leaves. It inverts the caller's actual VLC tables; no assumed fixed VLC codes or ROM firmware are supplied. Choose the representable value closest to each padded 16x16 plane-block mean. This is lossy; the maximum error is the largest within-block deviation plus quantisation, capped at 255. Uniform blocks whose value has a code are exact.

## Observable behaviour

- Given a synthetic valid table image and a flat intra packet, decode the three independent planes exactly, including partial edge blocks.
- Given an inter skip packet, reproduce the preceding image, refusing an opening inter picture.
- Given missing tables, invalid pointers, invalid dimensions or truncated syntax, refuse by name without changing state.
- Given native YUV410 input with constant representable planes, encode an independent intra picture that decodes to exactly those planes. Other layouts are refused.

## Recovered Pooh HQ cartridge

Only the layout in mobipeg's [demuxer](https://github.com/quatric/mobipeg/blob/master/libavformat/caimanspro.c) and recovery notes is claimed. At 0xc4b0 are 87 ascending LE u32 offsets relative to 0xc768; at 0xc610 are 86 cumulative presentation ticks. The first offset is 16 and the first tick is 60. Video begins at 0xc778 and the final picture ends at 0x147354; the opaque terminal record ends at 0x1473e1. Audio begins there and runs to EOF. The original source ROM and resident image are retained in CodecPrivateData (ROM image is also the required mux template). No new executable is generated.

Walk the video chunks with the codec's syntax-only picture extent parser: a chunk contains multiple pictures, and each starts at the preceding picture's word-lookahead boundary. No pixel reconstruction during demux. Assign successive ticks within each chunk, resyncing to the previous table entry at each new chunk; actual hold times within a chunk are unknown. Video time base is 256*0x1555 / 16777216. Audio is mono modified IMA ADPCM, 7884 Hz nominal, exact time base 2128 / 16777216, with 512-byte packets (1024 samples) except the last. Preserve bytes of terminal record, prefix and offset tables.

A template writer accepts the original number of pictures with identical individual byte extents and exactly the original audio byte count. Validate each replacement's syntax, geometry and key status; do not resize chunks or pretend to know the player's other seek state. An unchanged packet copy reproduces the original ROM. A newly encoded picture with a different extent is refused by name. Consequently general Pro ROM transcoding remains unavailable; elementary packet encoding is supported independently.

Given a synthetic cartridge with the recovered table layout and valid picture boundaries, detect and demux one packet per picture, then write it back without changing any bytes. Reject overlapping/truncated offsets, invalid picture extents, unsupported template revisions, missing tables, incomplete audio or replacement length changes.

## Remaining integration and validation

The recovered Pro ROM's presentation hold timing is not fully recovered. Other ROM layouts and Pro replacement pictures of different sizes are not supported. The shared [modified IMA ADPCM kernel](../Caimans22.md#shared-caimans-modified-ima-adpcm) encodes and decodes audio buffers; the container and viewer pipelines only copy audio packets. The viewer can open a supported Pro cartridge and save it by exact packet remux or convert it to another supported format; template-free output and arbitrary Pro re-encoding are not offered in the dialog. Set CAIMANS_PRO_SAMPLE to the supported Pooh HQ ROM and FFMPEG to mobipeg for opt-in native YUV410 comparison of 1068 pictures and the viewer regression (play, seek, exact remux and decode into RGB AVI). Set CAIMANS_PRO_ORACLE=1 to compare the newly encoded same-extent Pro replacement picture in a synthetic cartridge against mobipeg. Full-ROM/hardware oracle comparison and all build/test results remain unverified.

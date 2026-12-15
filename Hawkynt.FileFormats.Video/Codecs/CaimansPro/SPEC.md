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

## Remaining integration and validation

The recovered Pro ROM has seek-table chunks containing multiple pictures without length fields. Integrating a syntax-only packet boundary walk and template-based ROM output is distinct from this picture codec. The real sample's presentation hold timing is not fully recovered. The Pro audio kernel is shared with 2.2 but the repository currently only exposes compressed audio packets. Full-ROM/hardware oracle comparison and all build/test results remain unverified.

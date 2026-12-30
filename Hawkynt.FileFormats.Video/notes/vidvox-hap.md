# Vidvox Hap

Hap frames are meant to be handed to a graphics card almost unchanged: a `Hap1` or `Hap5` frame's
payload, once its second-stage compressor is undone, is exactly the DXT1 or DXT5 texture a GPU would
be loaded with, block for block. That is what sets this codec apart from almost every other one in
this package — a block's decoded pixels are not an approximation converging on a source picture and
not the output of a transform with a stated accuracy bound; they are the one and only picture that
block's bits mean, defined completely by S3TC (DXT1/BC1, DXT5/BC3) and, for the "Q" pixel format, by
van Waveren and Castaño's Scaled YCoCg-DXT5 reconstruction. Decoding is held to this package's
lossless bar — max delta 0 on every sample of every frame — even though the picture an encoder started
from was compressed to get there.

The frame layout is published in full, in the Hap project's own repository on GitHub
(`documentation/HapVideoDRAFT.md`): a run of sections, each a type byte and a size in a header that is
four bytes or grows to eight when the size does not fit in three. A top-level section's type names a
pixel format and how its data reaches it — as-is, through one Snappy block (Google's own
`format_description.txt`, which Hap names as an external reference rather than restating), or, for the
"consult decode instructions" forms, cut into chunks that are each decompressed independently, with
their own second-stage compressors, sizes and — optionally — explicit byte offsets. One type byte,
`0x0D`, names no pixel format at all and instead holds one or two further top-level sections whose
textures are combined into the final picture, the only combination the format defines being Scaled
YCoCg DXT5 with a separate RGTC1/BC4 alpha image — what the `HapM` code names.

**The Scaled YCoCg pixel format is a DXT5 block read for different meaning.** The eight-sample alpha
channel, reproduced at full precision rather than through a three-bit index into four values, carries
luma; the DXT1-style colour part carries the two chroma channels signed around 128 in its red and
green samples and a per-block scale factor in blue, which widens them back out before the 5- and
6-bit quantisation that crushed them. The reconstruction — `scale = blue/8 + 1`, `Co`/`Cg` divided by
that scale, `R = Y + Co - Cg`, `G = Y + Cg`, `B = Y - Co - Cg` — is carried over unchanged from the
[0,1] texture-space pseudocode van Waveren and Castaño give in "Real-Time YCoCg-DXT Compression" (id
Software / NVIDIA, September 2007), the paper the Hap specification itself names as this pixel
format's definition; every term of that pseudocode is an 8-bit sample divided by 255, and 255 is a
common factor of every term on both sides.

**Two things about the DXT1/DXT5 block decode measured differently from what this package's own
DDS and KTX block decoders do**, and Hap keeps its own decode of them rather than reuse that code.
The interpolated third and fourth colours of a four-colour block, and the six interpolated steps of an
alpha ramp, are a plain integer division with no rounding term — `(2*color0+color1)/3`,
`(6*alpha0+alpha1)/7` — which is what the OpenGL S3TC and RGTC extension texts themselves give,
literally, where the shared decoders round both to the nearest whole value; measured against the
corpus below, the rounded reading disagreed at a maximum delta of 2 and the literal one came out
bit-exact. And the 5-bit and 6-bit colour-endpoint expansion — what S3TC states only as "unpacked ...
as though a 16-bit packed pixel with a type of `UNSIGNED_SHORT_5_6_5`", no arithmetic given — is
**not** bit replication (the exact linear scaling the shared decoders use, and wrong for four of the
thirty-two five-bit values) and not a single rounding or truncating division by 31, at any constant
added before the divide from 0 to 30: every one of those still misses at least one value. What this
decoder uses instead was read directly off ffmpeg's own decode: every one of the thirty-two five-bit
and sixty-four six-bit values, at a colour index the extension text defines as an endpoint outright —
`code(x,y)` 0 or 1, `RGB0` or `RGB1`, no interpolation involved — appearing hundreds to hundreds of
thousands of times across the corpus below and never once disagreeing with another occurrence of the
same input.

**Measured, and lossless with respect to its own coded blocks**, which is the standard stated above:
max delta 0, not a bound on how close. ffmpeg's Hap encoder writes exactly the three pixel formats
named `Hap1`, `Hap5` and `HapY` in the table row above, so the corpus was built here rather than
fetched from samples.ffmpeg.org: six streams, 64x64 to 96x64, one to eight chunks, both second-stage
compressors, one hundred frames each. Decoded here and by ffmpeg (`-threads 1 -fps_mode passthrough`,
frame count cross-checked against `ffprobe -count_frames`) and compared **on raw RGB or RGBA planes,
never through a format that composites alpha** — Hap is RGB/RGBA-native, carrying no chroma
subsampling of any kind, so a direct plane comparison is the correct one and not merely a convenient
one, which is worth stating explicitly because that is what makes the number mean something: one
codec elsewhere in this package once read a maximum delta of 179 when its alpha-bearing frames were
compared through a format with no alpha channel, and 0 once the comparison was moved to its raw
planes. Six hundred frames, every sample of every plane, identical. Between the six streams: every
top-level pixel format ffmpeg writes; both of DXT1's colour branches, wherever the encoder happened to
choose one; a whole-frame Snappy block and an uncompressed one; and, at eight chunks, ffmpeg's encoder
chose the "consult decode instructions" form on its own, exercising the chunked path end to end rather
than only by construction. ffmpeg's own top-level section headers are all eight bytes regardless of
size, so the four-byte form and an explicit chunk offset table are reached only by hand-built frames in
this codec's own tests.

**Hap R (BC7) and Hap HDR (BC6U/BC6S) are decoded**, through the block decoders this package already
has for each and shares with the image formats that carry them. This paragraph used to say they were
refused by name at `Create`; that stopped being true when those paths went in and the entry was not
brought with it, which the codec table above has said all along. What remains true is the reason
they are worth treating carefully: ffmpeg's own Hap encoder writes none of the HDR or BC7 variants,
so there is no oracle to measure a decode of one against, and the numbers quoted here cover the
three formats the encoder below writes and nothing else.

What else refuses, by name: a section whose header does not fit, a size that runs past the data
holding it, a top-level type byte naming no pixel format and no multiple-image marker, a "consult
decode instructions" section missing its compressor table or its size table, a chunk naming a
compressor that is neither uncompressed nor Snappy, a Snappy block whose elements do not produce the
length its own preamble states, a Snappy back-reference pointing before the start of the output, and a
multiple-image section holding any combination other than Scaled YCoCg DXT5 with RGTC1/BC4 alpha.
There is no `catch` anywhere in this decoder that hands back a blank frame or repeats the one before
it.

**The encoder writes three of the seven pixel formats**: `Hap1` (DXT1/BC1), `Hap5` (DXT5/BC3 with
alpha) and `HapY` (Scaled YCoCg DXT5). Those are exactly the three ffmpeg's own `hap` encoder writes,
which is the whole reason they are the three: a BC7 or BC6H texture built from the specification alone
would be a plausible picture with no second encoder to check it against, and `HapM` and `HapA` — which
this package decodes — have no encoder anywhere to compare a writing of them with. All four refuse by
name at `Create`, before a frame is read, as does a picture whose width or height is not a whole number
of 4x4 blocks (a Hap frame carries the texture and nothing else, so there is nowhere to say that part
of the last block is to be thrown away; ffmpeg's encoder refuses the same size) and a picture that is
neither `Rgb24` nor `Rgba32` — those two being what the decoder hands back, so a decode and a re-encode
need no conversion, and whether any other conversion may lose something is not this codec's decision.

Each frame is one top-level section with the eight-byte header form, one chunk, no Decode Instructions
Container: the texture is offered to Snappy whole and the result kept only where it came out smaller
than the texture, the type byte's high nibble saying which happened. That is ffmpeg's own single-chunk
behaviour, header form included. The Snappy writer is this package's own — Snappy's block format is a
decoder's contract and states nothing about which elements a compressor picks — so the bytes around the
texture are not the reference's; the texture inside them is.

**The block compression is FFmpeg's `libavcodec/texturedspenc.c` carried across whole.** That file is
the one part of libavcodec touched here that is not LGPL: it carries its own MIT grant and states that
it is itself based on public domain code by Fabian Giesen, Sean Barrett and Yann Collet, so it is taken
rather than merely consulted (rung 1 of the sourcing ladder — see
`Codecs/Hap/THIRD-PARTY-NOTICE.FFmpeg.txt`). The principal-axis endpoint fit with its four rounds of
power iteration, the one-dimensional index match, the least-squares refinement, the DXT5 alpha index
derivation, the RGB-to-YCoCg transform and the `expand5`, `expand6`, `match5` and `match6` tables are
all its, value for value. Note that the encoder's own `expand5`/`expand6` are **bit replication** where
the decoder's, measured off ffmpeg's decode, **round** — the two disagree at nine of the thirty-two
five-bit values. That is not a mistake in either: the encoder's tables only ever decide which of a
block's four colours a pixel is nearest, and copying them exactly is what keeps the choice of endpoints
identical to the reference's.

**One place the encoder deliberately parts from the reference**, and it is the "a picture the format
can hold exactly must come back exactly" rule. A block holding one or two colours that the block
decode's own 5-6-5 widening states outright can be carried untouched — name them as the endpoint pair
and index 0 and 1 are them, unmixed, in either of DXT1's branches. The reference's constant-colour path
does not do that: its match tables aim at the one-third interpolation and are built against bit
replication rather than the rounding widening the decode uses, so such a block comes back a level or
two off. So the encoder writes the reference's block, decodes it back under the decoder's own rules,
and only where that does not reproduce the source block, and only where the block is one the format
could have held exactly, writes it exactly instead.

**Measured against ffmpeg, in both directions, and the two counts are kept apart.** Files ffmpeg wrote:
96 Hap streams at 4x4, 12x8, 68x36, 64x64, 96x64, 128x96, 160x120 and 320x240, in all three pixel
formats, at one, four and eight chunks and both second-stage compressors, ten frames each — 960 frames,
48435200 samples — decoded here and by ffmpeg at its own native pixel format for each variant (`rgb0`
for `Hap1` and `HapY`, `rgba` for `Hap5`, so no scaler stands between the two readings) and identical
on every sample, max delta 0. A further 24 ffmpeg-written streams at `-compressor none -chunks 1`, whose
packet is an eight-byte header and then the texture itself, gave 96 textures and 1210880 texture bytes
to compare byte for byte against this encoder's: 20 bytes differ, in 3 of the 96, and every one of them
is one of the exactness blocks above — 48 pixels exact here and not there, none the other way round.

Files written here: 24 streams, 240 frames, muxed and handed to ffmpeg's own Hap decoder at the same
native pixel formats. Against this package's decode of the same packets, 12108800 samples, every one
identical, max delta 0. 146 of those 240 frames went out Snappy-compressed and 94 uncompressed, so
Google's own Snappy — which is what ffmpeg reads them with — accepted this package's block writer on
146 of them. On the same corpus, ffmpeg's decode measured against the pictures that went in: 30.5 to
36.5 dB for `Hap1`, 31.7 to 38.2 dB for `Hap5` and 33.1 to 38.9 dB for `HapY` over gradients and flat
plates, and 13.5 to 16.2 dB over pseudo-random noise, which is what four colours to sixteen pixels does
to a picture that has no structure to find.

And what comes back exactly: every one of the 65536 colours the block decode's widening states — 32
red and blue values, 64 green — one to a block and again chequered two to a block, 1048576 pixels a
picture at max delta 0 through both `Hap1` and `Hap5`; and all 256 alpha values, one to a block, through
`Hap5`. Off that grid the coding is as close as the reference's search gets and no closer: no farther
than 2 from any of the 256 greys, of which only seven are on the grid at all, and no farther than 1
from any of the 32768 colours of the bit-replicated 5-5-5 grid. `HapY` is lossy even for a flat block,
its chroma transform not being reversible in eight bits — no farther than 1 from any grey and 3 from any
grid colour — which is the format's own transform and not a choice made here.

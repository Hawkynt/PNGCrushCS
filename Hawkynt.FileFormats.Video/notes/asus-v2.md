# ASUS V2

ASUSTeK's successor to ASV1, for the same TV tuner cards and read from the same document: Michael
Niedermayer's "ASUS V1/V2 Codecs" (asv1.txt, 2003–2016, GNU FDL/GPL). It keeps ASV1's macroblock shape,
its per-file quantisation parameter and its dequantisation against ISO/IEC 11172-2's own intra matrix,
and changes three things the document states outright: the packet's bit order is reversed within each
byte rather than swapped by four-byte word; a block states how many coefficient groups follow up front
rather than ending on an End Of Block code, reaching every one of the sixteen groups the coefficient-group
diagram names rather than only the first ten ASV1's coding can reach; and the dequantisation scale is a
hundred and twenty-eight rather than sixty-four. Like ASV1, this reuses ITU-T H.263's picture buffer,
inverse transform and studio-range colour conversion, and every picture is coded independently.

**Two things settled the same way ASV1's were.** The coefficient-group scan needs the same row-and-column
swap, at both levels, that ASV1's own two diagrams need — the document draws them once, for both codecs
at once. What is ASV2's own: a coefficient group's pattern bit for one of its four positions is read most
significant bit first, where ASV1 reads the same shape of pattern least significant bit first.

**A fixed-width field is not a variable-length code, and needs a second reversal on top of the byte-wide
one.** The coefficient group count, the DC field and an escaped level's own raw byte are plain binary
numbers rather than codes read bit by bit for their shape, and reading them the way a variable-length
code is read — most significant bit first out of the once-reversed stream — answers with the bit-reversal
of the field's real value. Caught on a flat frame, whose every DC field has to equal the picture's one
known luminance: five of a macroblock's six blocks matched regardless, because a value that happens to be
a palindrome at eight bits cannot tell the two readings apart, and the sixth read 1 where the file states
128 — each other's mirror image at eight bits, which is exactly what confirmed the fixed-width fields need
their own second reversal rather than only the byte-wide one clause 4.1 states.

**What the document leaves as an ellipsis, and how this closes it.** Clause 5.2.3's level table prints
magnitudes one to seven and the boundary magnitude thirty-one in full, and leaves magnitudes eight to
thirty unstated behind three dots. Every printed value — including both signs of the boundary magnitude —
fits one formula at once: a nested code of `k` zero bits, a one, `k` further bits and a sign, the `k` bits
naming a magnitude offset from `2^k` when read least significant bit first rather than in the order they
arrive. Applying that formula to the twenty-three unstated magnitudes was not shipped on the strength of
the pattern alone: a real file encoded at a quantiser fine enough to need the full range, decoded here and
compared against ffmpeg's own decode, uses the formula's magnitudes eight to thirty-one several hundred
times over one 64x64 frame with no decoding error and no difference from ffmpeg's decode beyond the same
one-level transform rounding every other measured stream shows.

**Measured.** Six streams — five built here with ffmpeg's own encoder, 64x64 to 352x288, one of them
100x60 and so not a whole number of macroblocks in either direction, quantisers 1 to 35, and a sixth built
at quantiser 69 specifically to force the full level range — 302 frames in all, decoded here and by
ffmpeg and compared **plane by plane**, sampling every frame. Every plane of every frame differs from
ffmpeg's decode by at most one level, flat across every stream, the same transform-rounding residual
ASV1 and this library's MPEG-1, H.263 and H.261 decoders already measure against the same oracle.

**Writing it.** As with ASV1, the encoder is the decoder read backwards: the same three variable-length
code tables inverted at start-up, the same scan, the same macroblock walk, and the same byte-wide bit
reversal — its own inverse, so applying it is the decoder's own call. The fixed-width fields need their
second reversal on the way out exactly as they need it on the way in. What the document leaves to the
encoder: one quantisation parameter of sixteen for the whole file, which against ASV2's scale of a
hundred and twenty-eight is the same effective step ASV1's eight gives against sixty-four, so the two
encoders code a picture at the same fineness and what differs between their outputs is the coding rather
than the quality. The coefficient-group count is the serial number of the last group holding anything,
so an empty group in the middle costs its pattern code and a trailing one costs nothing.

**All sixteen groups.** ASV2 reaches every block position, which is the one place the two codings differ
in what they can express: a checkerboard puts its whole energy in the last coefficient group, which ASV1
states must be nought and this carries.

**Measured, the other way round.** The reading direction was re-confirmed first, the same way ASV1's
was: eight streams **ffmpeg's own encoder** wrote — 34x18 to 352x288, quantisers 1 to 31, 72 frames —
decoded here and by ffmpeg and compared plane by plane, every plane of every frame within one level and
two of the eight identical. Only then is this package's decode admissible as the second opinion below.

Ten streams written here — the same sizes and sources as ASV1's, 82
frames in all — were muxed to AVI by this package's own writer and handed to ffmpeg 9.0.1. It accepted
every frame of every file with no message at all. Compared **plane by plane** against this package's own
decode of the same bytes: 15233 differing samples of 2869164, none by more than one level. Against the
pictures that went in, the mean peak signal-to-noise ratio over the nine non-flat streams is 42.8 dB and
the flat one is exact. On the same ten clips at the same quantiser, ffmpeg's own ASV2 encoder writes
331188 bytes of AVI where this one writes 266454, and is closer to the source on two of the ten (by 0.17
dB and 0.01 dB) and further on seven — furthest by a long way on uniform noise, 19.84 dB against 33.91,
where the coefficients are loud enough that what an encoder does with a level too large for the
eight-bit escape decides the picture. This one clamps such a level; whatever the reference does with it,
a sample there comes back up to 107 levels out where the worst here is 23.

What refuses, by name: a quantisation parameter of zero, which the dequantisation divides by; and
codec-private data shorter than the eight-byte global header the document's own bitstream clause needs.
The encoder refuses a stream that is not video, a picture size the container never stated, and a picture
of a size other than the one the stream was opened at.

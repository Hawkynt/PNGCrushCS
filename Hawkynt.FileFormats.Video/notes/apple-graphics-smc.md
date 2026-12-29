# Apple Graphics (SMC)

A vector quantizer over 4x4 blocks of eight-bit palettised pixels, named after its author Sean M.
Callahan and read from the description Mike Melanson published, which the MultimediaWiki page itself
is drawn from. Blocks run left to right, top to bottom. A block is skipped, so the frame before it is
left alone; the last block, or the last two blocks together, is repeated forward; one, two, four or
eight colours are chosen per pixel by packed indices; or sixteen raw palette indices arrive with
nothing shared between them at all. Two, four and eight colours each have two spellings — a set of
colours given in the stream, or a number naming one of three small circular caches the decoder keeps
of the most recently given sets. Each chunk restarts those caches' write positions but leaves their
contents standing, so a chunk may name a set an earlier one stated; this reader used to clear them,
and the paragraph on writing below says what settled it.

The eight-colour block's index bytes are not six bytes of four pixels apiece. They are permuted:
twelve nibbles come out of the six bytes and two 24-bit numbers are built by picking six of those
twelve for each, in an order that is not the format's usual left-to-right, top-to-bottom shape and
was recovered from a worked example in the source document rather than derived from anything else
about the format.

Most real Apple Graphics streams carry no colour table of their own — six of the eight downloaded end
their sample description exactly where a table would begin — and that is not the same thing as
carrying no colours. QuickTime defines a standard colour table for every indexed depth, the classic
Macintosh system palette, and a sample description naming that table's own identifier, or the generic
"no table" value, with nothing following it, is stating "use the standard table" rather than "there
is none". All six of those streams name one or the other, and one of the six — the one whose depth
states forty rather than eight, QuickTime's convention for an eight-bit greyscale capture — asks for
the standard table's greyscale counterpart, the linear ramp white to black this library's QuickTime
Animation decoder already reads the same way for its own greyscale depths. Both tables are generated
by formula rather than looked up: the colour one from the six-level red/green/blue count and the ten
supplementary shades the classic Macintosh 'clut' resource of ID 8 is itself built from, the
greyscale one as the plain 256-level ramp.

Eight real streams — 60x64 up to 640x480, one to 399 frames, six of them reaching only the standard
tables above and two carrying an explicit one — were decoded here and by ffmpeg and compared pixel
for pixel on every frame: 950 frames in all, identical. Between them the eight streams cover every
opcode the format defines, including thousands of individual eight-colour and cached-reference
blocks and, in one stream, the "repeat the last two blocks together" opcode's only occurrence
straddling a row of blocks — which is what settled that opcode's reading after earlier hand-built
chunks exercising it had disagreed with ffmpeg in ways nothing about the format explained; the
disagreement was in those hand-built chunks, and the real stream's own use of the opcode matches the
reading the format's documentation gives without exception.

What refuses: a depth other than the two this format's sample descriptions state — eight bits with a
colour table, or forty for the greyscale convention — a colour table identifier that is neither "no
table" nor the stream's own depth and has no table bytes to fall back on, naming a system colour
resource genuinely outside the file; a chunk shorter than its four-byte header; an opcode's run
reaching past the last block; a chunk that stops before every block is accounted for; a repeat opcode
with nothing before it to repeat; and the one opcode value the format leaves undefined, which ffmpeg
does not refuse either but answers with palette index zero — not a reading of anything the format
states, and not reproduced here. A skip opcode is not refused on the very first frame: the canvas a
freshly built decoder starts with is already what a skip states, so an encoder using one there is
stating that canvas rather than pointing at a frame that does not exist.

**Writing it.** The encoder is converted from FFmpeg's `libavcodec/smcenc.c`, which is
LGPL-2.1-or-later and so takeable — the first rung of the ladder — with the attribution beside the
code in `Codecs/AppleGraphics/THIRD-PARTY-NOTICE.FFmpeg.txt`. What is taken is the block walk: at
every block four runs are measured — how many blocks from here are unchanged since the frame before,
how many repeat the block just written, how many share one set of distinct colours, and how many
colours that set holds — and the longest of them is spent. The picture is coded over a canvas padded
out to whole blocks with its last row and column repeated into the padding, which the decoder crops
off again, so a width or height that is not a whole number of blocks costs compression at the edges
and nothing else.

It is lossless, and that is a property of the format rather than of the effort spent: one distinct
colour in a block is the one-colour opcode, two the two-colour, three or four the four-colour, five to
eight the eight-colour, and anything above that the sixteen raw indices, which hold any block
whatever. There is nothing here to round. The other side of that is that an eight-bit palettised
picture is the only thing it takes — a true-colour picture would have to be reduced to 256 colours
first, and which 256 is not a codec's decision — so every other pixel format is refused by name, as
are a depth other than eight (including the greyscale spelling, depth 40, which is written back as
ordinary eight bits with the ramp stated as a colour table), a palettised picture carrying no palette,
a palette or a picture size that changes between frames, and an index past the end of the palette.

**The one thing the two readings of this format disagree about, measured.** Fourteen movies written by
ffmpeg's own SMC encoder — 262 frames, 6x4 up to 640x480, test patterns, noise, gradients and a still —
were decoded by ffmpeg and by this decoder and the index planes compared. Three of the fourteen agree
and eleven do not. The whole of the difference is the colour caches: this decoder resets them at every
packet, where ffmpeg's leaves the previous chunk's contents standing and only restarts the write
pointer, and ffmpeg's encoder relies on that, matching a run against a set of colours an earlier frame
wrote. Leaving the caches standing here makes all fourteen files agree with ffmpeg on every one of the
262 frames, byte for byte, which locates the disagreement exactly and nowhere else. Nothing published
about the format settles which reading is meant, and the eight real Apple-authored streams above agree
with both, because none of them ever names an entry its own chunk has not written.

So the encoder does not write one either: it resets the caches with every packet and only ever emits a
cached-colour opcode for an entry the same packet has already written. Such a stream reads identically
under either reading, which is the only kind worth writing while the question is open.

**What ffmpeg makes of what this writes.** The 262 index planes above, written by this encoder, muxed
into QuickTime and handed to ffmpeg: every frame of all fourteen comes back with the index plane
identical byte for byte and the 256-entry colour table identical to the one handed in. Thirteen further
geometries went the same way round — 1x1, 3x1, 1x7, 5x3, 7x5, 17x13, 63x47, 65x49, 4x4, 16x16, 255x129,
301x3 and 640x480, 132 frames, sizes ffmpeg's own pal8 conversion will not produce because it rounds
odd dimensions down — and ffmpeg decodes every one of them exactly as well. That is 27 files this
encoder wrote and 394 frames read back by the other tool, against 14 files and 262 frames that tool
wrote itself; the two counts are of different things and are not added together. Between them they
exercise every opcode this encoder emits: both spellings of skip, both of repeat, both of one colour,
and the stated and cached spellings of the two-, four- and eight-colour blocks, plus the sixteen raw
indices. The two "repeat the last two blocks" opcodes are never written, since nothing they can say is
cheaper than what is written instead.

On the same 262 pictures this encoder's packets total 802,858 bytes against ffmpeg's 827,671.

# Interplay Video

Interplay's own FMV codec, behind Baldur's Gate and the rest of their DOS-and-Windows-era catalogue,
carried in the same kind of self-contained container as RoQ: a twenty-byte signature and then a flat
run of chunks, each wrapping a stream of opcodes rather than one packet per picture. `MveContainer`
answers where each opcode is and which stream it belongs to; `MveVideoDecoder` is the only thing here
that reads an 8x8 block encoding. A picture needs three opcodes read together — `INIT_VIDEO_BUFFERS`
for the size, `DECODING_MAP` for which of sixteen encodings each block uses, and only `VIDEO_DATA`
reads that map and produces one — the same seam RoQ's `INFO`/`QUAD_CODEBOOK`/`QUAD_VQ` opcodes use.

The coding is a fixed 8x8 grid, each block one of sixteen encodings: a plain copy, a true no-op, four
kinds of motion compensation, a two-colour or four-colour bit-packed pattern at several block-splitting
granularities, three flavours of raw pixels, a solid fill, and a checkerboard dither. Interplay's own
published description — Mike Melanson's `interplay-mve.txt`, which ffmpeg's own decoder is written
from and credits by name — is thorough by the standard of this family of formats, and two things in it
were measured against real files and found wrong.

**Every `VIDEO_DATA` opcode opens with a fourteen-byte header nothing published mentions.** It was
found by noticing that bytes 8–11 of the payload restate the picture's own size in macroblocks — the
same figures `INIT_VIDEO_BUFFERS` already gives — and confirmed because a decode starting at the wrong
(zero) offset put every block needing more than a plain copy fifty per cent wrong and every raw or
solid block correct, which is exactly the shape a constant offset error draws: the opcodes that read
their own colour values regardless of position land anywhere, and the opcodes that read a byte meant
to be a motion vector or a pattern's first colour instead read whatever the header happened to hold.

**Every bit-packed pattern reads low bit first, not high bit first.** The description states a rule
for one case — the plain eight-byte two-colour block, "the rightmost pixel is represented by the
low-order bit" — and that statement does not hold for any pattern-coded block measured, this one
included: reading high bit first there reproduces no sample from either file, and low bit first
reproduces both completely, checkerboard splits and the two- and four-colour quadrant and half-block
patterns alike.

**A skip reaches back two pictures, not one — the same finding as RoQ's, this time from a description
that states it outright rather than leaving it to be found.** Interplay's own text says a skipped block
(encoding `0x1`) "has the same value it had 2 frames ago", which only makes sense built on exactly two
alternating picture buffers: every other encoding writes into the buffer being built and reads the
*other* one — the most recently completed picture — while a skip writes nothing at all, so whichever
content that same buffer slot held the last time *it* was written, two pictures back, shows through.
Encoding `0x0`, a plain copy naming no offset, is the ordinary one-picture-back reference by contrast,
and the two are easy to conflate from the description alone since both read as "unchanged". The first
picture has no second buffer to have been built into two pictures ago, so its result is copied into
both buffer slots once it is painted — the same bootstrap RoQ's decoder needs and for the identical
reason.

**Measured.** Four files from `samples.ffmpeg.org/game-formats/interplay-mve/` — interplay-logo at
432x320, baldursgate-logo at 640x272, MARIO1 at 320x200 and descent3-level5-16bit at 640x320, 2,648
pictures in all — were decoded here and by ffmpeg and compared picture for picture. Every picture is
identical.

That set is chosen to spread the vocabulary rather than to be large. The three that use the ordinary
`0x11` video-data form exercise fifteen of the sixteen block encodings between them; the sixteenth,
`0x6`, appears in none of them, which is the same answer the format's own description reaches by
doubting its own reading of it. MARIO1 uses the legacy `0x10` page-update form throughout instead —
skip map, decoding map and raw data as three separate streams — so it covers the older path the other
three never touch. descent3-level5-16bit is the true-colour one, and is the only evidence here for the
RGB555 block decoder; all 1,624 of its pictures match.

Two of the four also settle what counts as a picture. baldursgate-logo carries 353 `SEND_BUFFER`
opcodes against 330 video-data ones, and descent3-level5-16bit 1,702 against 1,624: the difference is
chunks that redisplay a page without rebuilding it. This package presents a picture on every
`SEND_BUFFER`, held frames included, which is what the original player does and why its frame counts
here exceed ffmpeg's by exactly those 23 and 78 — ffmpeg emits no packet for a chunk carrying no video
data. The comparison above is therefore over the pictures ffmpeg produces; the extra ones are held
repeats of the picture before them.

Palette entries are six-bit VGA precision, widened to eight bits by repeating the top two bits into the
bottom rather than shifting — the same rule this project's other six-bit channels use, and the one that
reproduces ffmpeg's installed palette exactly where a plain multiply by four does not.

Most of what this used to refuse is now read. The true-colour video buffer a version-2
`INIT_VIDEO_BUFFERS` selects is decoded as RGB555, with its own block decoder: the sixteen-bit form
keeps its motion bytes in a second stream rather than inline, and gives encoding `0x6` a defined
second-previous signed-vector meaning the eight-bit form does not have. The compressed palette opcode
is decoded, installing only the entries its mask names. The legacy `0x06` and `0x10` page-update forms
are decoded. And a picture size that changes part way through is adopted rather than refused, because
ffmpeg adopts it — `ipmovie.c` compares the stated geometry against the one it holds, counts the
change and takes it, and has no path that rejects the opcode for differing — so refusing made this
package stricter than the only decoder there is, on a case no sample carries. Adopting it means
starting over: both page buffers, both maps, the pending picture and both history frames belong to the
old geometry and none of them survive it.

What still refuses is block encoding `0x6` in the eight-bit form, and it refuses rather than guessing
because there is nothing to guess from: the published description doubts its own reading of it, and
none of the four samples contains one.

**Writing.** The muxer closes a file the way every shipped MVE closes it — a `SHUTDOWN` chunk holding
`END_OF_STREAM` and `END_OF_CHUNK`, then an `END` chunk of length zero — and that is not cosmetic.
Putting the closing opcodes in the `END` chunk instead produces a file ffmpeg decodes completely and
then complains about: its chunk loop tests `avio_feof` before each opcode header, so a chunk running to
the last byte of the file yields `CHUNK_EOF`, which `ipmovie_read_packet` maps to `AVERROR_INVALIDDATA`
rather than to a clean end. The exit status stays zero and every picture is right, so only a check that
reads what ffmpeg says — rather than counting the frames it produced — ever sees it.

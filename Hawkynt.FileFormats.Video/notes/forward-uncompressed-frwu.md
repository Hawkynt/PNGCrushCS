# Forward Uncompressed (FRWU)

Uncompressed 4:2:2 YUV in the guise of a two-field packet: an `FRW1` marker, then the picture as two
fields one after the other, each field four flag bytes, a little-endian size and that many bytes of
UYVY rows — two pixels to four bytes, Cb, luma, Cr, luma, a row exactly `width` times two with no
padding of its own. The first field holds the even, top rows and the second the odd, bottom ones, and
with an odd height the top field carries the extra row, `(height + 1) / 2` of it against `height / 2`
below. A field's size may run past its rows into padding, which the decoder steps over with the stated
size rather than reads. The FourCC is uppercase `FRWU` in the film's own headers and nowhere else in
them; the codec lives in AVI in practice, and the layout is what the decoder reads whatever the
container says.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/frwu.c`,
Copyright (c) 2009 Reimar Döffinger, is LGPL-2.1-or-later, which this package's LGPL-3.0-or-later can
absorb — rung 1 of the ladder, taken because the format's own films and ffmpeg's own decoder could
check it. It was converted rather than vendored: the whole of frwu.c's decode is some sixty lines of
size checks and row copying welded to FFmpeg's internals — `AVCodecContext`, the bytestream readers,
`ff_get_buffer` — so a verbatim subtree would carry a shim layer thicker than the code itself. The
marker, the two-field structure, the `(height + 1) / 2` split, the even-and-odd landing, the flag
bytes read and stepped over, the size checks and the padding skip are all frwu.c's; the attribution
sits in `Codecs/THIRD-PARTY-NOTICE.FFmpeg.Frwu.txt` beside the code, a top-level notice because
nothing here is shared DSP.

**The flag bytes are a hint the format never agreed on.** The FATE films put `0x80` in the top byte
of the second field's four flags and nought in the first's; ffmpeg's decoder steps past all eight
with a question mark of its own — *"flags? 0x80 == bottom field maybe?"* — and this decoder does the
same. They are not a state the picture depends on, so the rows are the rows either way; the encoder
writes the bytes the films carry, so what it writes is indistinguishable from a film's packet.

**One thing ffmpeg's decoder can do that this package does not.** It carries a `change_field_order`
option that swaps which field lands on top. The option is a decoder preference, not a bitstream
state — nothing in a packet says which order a file was authored in, and every file measured here
decodes under the default — and this package has no option system to put a preference in. The default
order is what is implemented; a file that needed the swap would come out with its fields exchanged,
which the measurement below puts a number on rather than leaves to the imagination.

**Measured, in both directions and on the samples themselves.** The decoder against the real world:
all ten pictures of the FATE `frwu.avi` (320x240, each packet exactly 153,620 bytes — the marker, two
field headers and 76,800 bytes of rows per field, no padding in any of them) decoded here and compared
against ffmpeg's own decode of the very same packets: **not one of the 1,536,000 bytes differing**.
The control is the point of the exercise — the same comparison with the two fields swapped lands
**590,532 bytes elsewhere across the ten pictures, 57,870 of them on the first alone**, which is why
the order is not a free parameter that happens to work either way. The encoder against ffmpeg's own
decoder: packets written here, muxed into an AVI and read back at 320x240, 64x48 and 16x17 — an odd
height, which nothing about 4:2:2 forbids — **every picture byte for byte what was written**, three
frames each. Both comparisons are on the eight-bit samples, the UYVY bytes and the `Yuv422P8` planes,
never through a colour conversion; the rule this file opens with applies to a format whose whole
content is the samples. The real-film comparison runs as an opt-in test — `FRWU_SAMPLES` names a
directory holding the film — because this repository keeps no room for the file itself; the hand-built
packets and the encoder's oracle run in the normal suite.

**What comes out is the samples, not colour.** Reassembling the two fields into one UYVY raster and
unpacking it is a rearrangement of eight-bit bytes and nothing more, so the picture is handed back as
`Yuv422P8` rather than converted on the way out — the reasoning the ten raw pixel layouts above give,
and the same `PackedYuv422Packing` that reads and writes those layouts does the work here.

What refuses, by name: a packet shorter than the marker, the two field headers and one whole picture
of rows — the same floor frwu.c checks, `width · 2 · height + 4 + 16`; a marker that is not `FRW1`; a
field whose stated size is smaller than its rows need or larger than the packet carries; a packet that
runs out before the second field's header; and an odd width, which two pixels to a macropixel cannot
express and which `Create` refuses for the reason the UYVY decoder gives.

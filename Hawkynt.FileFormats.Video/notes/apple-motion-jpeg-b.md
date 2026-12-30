# Apple Motion JPEG-B

Baseline JPEG under a QuickTime-native framing that finds its four sections by an offset instead of
by scanning for a marker, and with one or two whole coded pictures — QuickTime's own two interlaced
fields — packed one after the other inside a single packet. There is no published bitstream
description of this one, so what follows was recovered directly from two real captures — a 720x480
broadcast clip and a 160x120 one, six and twenty-seven pictures — by reading the bytes against what
`ffprobe` already states about them and confirming every reading against ffmpeg's own decode of the
same files.

**The 48-byte field header.** Twelve big-endian 32-bit words: a reserved word that is zero on every
field measured; the four characters `mjpg`; two sizes that were not needed to decode a single frame
correctly and so are read and ignored; an offset to a second field's own header of this same shape,
zero when this is the only field or the second one; and four more offsets — to the quantisation
table, the Huffman tables, the frame header and the scan header — each counted from this field's own
start, followed by two words that were zero on every field measured and are otherwise unused.

**What sits behind each of those four offsets is a JPEG marker segment's own payload with its length
but not its marker** — the same two-byte big-endian length, counting itself, that would follow `FF
DB`, `FF C4`, `FF C0` or `FF DA` in an ordinary JPEG, with the marker itself never written because the
header's own offsets already say which section is which. Put the marker back in front of each one and
what results is byte for byte a standard JPEG quantisation, Huffman, frame or scan segment, which is
why this reuses the same JPEG reader Motion JPEG does for everything after reassembly rather than
decoding any of it itself. Both captures measured carry the ITU-T T.81 Annex K standard Huffman tables
and a real, per-picture quantisation table — nothing here is fixed the way some of this family's other
members turn out to be.

**The scan data itself is not byte-stuffed.** An ordinary JPEG escapes every `FF` byte inside
entropy-coded data with a trailing zero so a decoder scanning for the next marker cannot mistake
picture data for one; this format has no need of that, because nothing ever scans for a marker inside
it — every section starts at a stated offset instead. Both captures' entropy data carry roughly one
unescaped `FF` byte every three hundred bytes, and reassembling it for a standard reader without
putting the escape back in front of every one of them decodes the picture that happens to have few
enough of them to get away with it and fails outright on the one that does not — the second field of
the very first frame tried, with a "huffman table decode error" hundreds of bytes short of where the
real fault was. The escape is put back before the data reaches the reader.

**Two fields, not one picture.** Every stream measured carries exactly two, matching the `fiel` atom
QuickTime's own sample description states beside this codec — top field first, which is also the
order the header's own chain of fields arrives in. Each field is a whole, independently coded JPEG at
half the picture's height, with no shared state and no prediction between them or between one coded
picture and the next. Decoding both and interleaving their rows — field one into the even rows, field
two into the odd ones — reproduces ffmpeg's own decode of the same packet exactly. A packet naming a
third field is refused rather than guessed at, since none was ever measured and nothing here says what
order it would arrive in.

**Measured, at the transform-rounding floor rather than exactly.** This entry claimed exact equality
before it was merged, and the claim did not survive being re-measured; what is written here now is what
the files show.

The difficulty is that this decoder hands back RGB — its framing work ends by handing four reassembled
JPEG marker segments to this library's own JPEG reader, which converts — so there is no plane of ours
to lay against a plane of ffmpeg's directly, and an RGB comparison of a 4:2:2 codec stacks chroma
siting and a colour conversion on top of whatever the decode did. Against `fate-suite.ffmpeg.org`'s
`mjpegb/mjpegb_part.mov`, 160x120 over ten frames, that comparison reads max delta 20, with 91% of
samples within two levels and the distribution decaying smoothly — flat across all ten frames, none of
which could drift into another since every one is independently coded.

Splitting that error by chroma column parity shows it is **not** siting: the co-sited columns measure
the same 20 as the interpolated ones. What isolates the decode is the 2,950 pixels across those ten
frames whose chroma is exactly neutral in their own column and both neighbours, where no conversion or
siting term survives and our red channel is the luma sample outright. There, against ffmpeg's own
`yuvj422p` planes: **max delta 1**, exact on 2,865 of 2,950.

That is the same one-level residual this library's ASV1, ASV2, MPEG-1, H.263 and H.261 decoders
measure against the same oracle, for the same reason — the inverse transform is specified as a formula
rather than an algorithm, so two correct implementations round apart. It is the right bar for this
codec and the wrong one to have called exact.

What refuses, by name: a field header whose tag is not `mjpg`; a packet too short to hold one; a field
naming a third field; and two fields whose decoded pictures disagree on width or height. There is no
`catch` anywhere that hands back a blank or a repeated picture.

# How the containers were measured

The two support tables that used to sit here are gone, and not because they were long: they were
wrong. They claimed no container could be written when all twenty-nine can, and they listed 67 of the
82 codecs and no encoder at all. A table kept in two places drifts, and the copy nobody regenerates is
the one people read. One table now, in
[`README.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/README.md), re-derived from the compile-time registry by a test that fails the build
when it disagrees. What is left in this file is the part a table cannot hold: how each reader and each
decoder was measured, and against what.

One reader for MP4, MOV, M4V and 3GP because they are one format under four names — the same box
structure with different brands in `ftyp`. Its packet boundaries are not in the data at all: `mdat`
is an undivided heap of bytes, and where each packet starts and stops is a computation over five
tables in `stbl`, which is why a file whose `moov` follows its `mdat` needs no second pass. A
fragmented file keeps its sample tables in `moof` boxes instead; each `traf` is read with the
defaults `trex` and `tfhd` hand down, its run placed from `default-base-is-moof` or the data offset,
and its clock from `tfdt` — the same rules FFmpeg's `mov.c` applies.

Classic QuickTime allows the whole movie atom to be written deflated into a single `cmov` — what
"Save As" writes for a file meant to start playing before it finishes downloading — and a reader
that only ever looked for `mvhd` straight off `moov`'s own children refused every one of these,
naming the box that happened not to be there rather than the one that was. Inflated with the zlib
the file itself names in `dcom`, what `cmvd` holds is an ordinary uncompressed `moov`; nothing about
reading it afterwards changes, because a chunk offset inside it still counts from the start of the
real file, exactly as one in an uncompressed `moov` does — a compressed header moves where the atom
tree lives and not one byte of `mdat`. A method other than `zlib`, which is the only one any file
this was measured against names, is refused by name instead of guessed at.

Measured on thirty-eight files a sweep of samples.ffmpeg.org's QuickTime and MOV samples found
written this way, seven of them opened in full — Sorenson SMC, VP3, QuickTime RLE twice over, ALAC,
SVQ1 with QCELP sound, and ZyGo — every video track's packets agreeing with `ffprobe -fflags
+noparse` on count, size, timestamp and key-frame flag, all of it: 962, 622, 1440, 214, 1 and 3586
packets across the six with pictures, matched one for one.

An MPEG program stream states its packet boundaries even less than that. It chops each elementary
stream into PES packets sized to fill 2048-byte packs, so a picture routinely spans two of them and
one of them routinely holds seven pictures. The payloads are stitched back together and cut again
where the elementary stream itself says a picture starts, which makes a packet the coded picture a
decoder wants with nothing of the container left in it — measured against `ffprobe -fflags +nofillin`
on eleven files, agreeing on every packet's size and timestamp, and reproducing ffmpeg's own extracted
elementary stream byte for byte. Its two systems standards, ISO/IEC 11172-1 and ISO/IEC 13818-1, share
one reader and one start code and no layout at all; which of them a file is, is read off its first
pack header, because a program stream has no version field, no index and no header listing its
streams.

One reader for Matroska and WebM for the reason MP4 and MOV share one: WebM is a Matroska document
with a `DocType` that says so and a shorter list of codecs allowed inside it, and which codecs are
allowed is the business of whoever is asked for a decoder. Its packet boundaries are in neither a
table nor a chunk header but in the clusters themselves, and a single block may carry several frames
at once — all four lacings are unpacked, so a laced block comes out as the packets it holds rather
than as one. Elements the writer stated no length for, which is what a stream written live produces,
end where the next element that cannot be inside them begins.

Matroska names its codecs with strings rather than four-character codes, so a stream from it carries
a `CodecId` and no tag — the exception being `V_MS/VFW/FOURCC`, whose `BITMAPINFOHEADER` holds a real
code. A stream whose blocks were compressed, header-stripped or encrypted before being written is
refused by name rather than handed on as frames it is not.

ASF is one format under several extensions: `.asf` is its own name, `.wmv` one whose first stream
carries pictures and `.wma` one whose streams carry only sound. Nothing in the file distinguishes
them, so nothing in the reader does either. Its whole structure is objects keyed by sixteen-byte
GUIDs, each stating its own length, which means an object nobody has heard of costs a skip — a file
carrying a mutual exclusion or an index reads exactly as fast as one carrying none.
Known content-encryption objects are refused.

Its packets are a fixed size and frames are not, so a frame larger than a packet is cut across
several and several small frames share one. Both are put back together, because a reader that handed
the pieces out would be reporting the shape of the wire rather than the shape of the film. Three
payload forms have to be handled or ordinary files come out wrong: the one ffmpeg writes, the
single-payload form that states no length at all, and the compressed form, whose one byte of
replicated data means the payload is a run of whole frames rather than a piece of one. Every
timestamp has the file's preroll taken off it — ffmpeg writes 3100 milliseconds of it, and a reader
that kept it would report every frame of every such file three seconds late.

Measured against `ffprobe -fflags +noparse` on fifteen files — Microsoft MPEG-4 v3, WMV1, WMV2, sound
alone, sound and pictures together, two video streams at different rates, and eight assembled by hand
for the forms ffmpeg will not write — agreeing on the count, order, size and presentation timestamp of
all 549 packets. The one difference is the key frame flag on sound: ffprobe reports every audio packet
as a key frame whatever the file says, because an audio frame is independently decodable, and that is
a fact about the codec rather than anything an ASF file contains.

DVR-MS shares the ASF signature and has its own `DvrMs` registry target backed by ASF.
The embedded audio WAVEFORMATEX and native `DVR ` MPEG-2 tag are recognized using
FFmpeg's `asfdec_f.c`, `asf_tags.c` and `riff.c` (LGPL-2.1-or-later; factual wire values).
The extension GUIDs and masks are factual values from VLC's ASF demuxer; the NTSC and ATSC
caption media type GUIDs are from CCExtractor's ASF constants (no implementation copied).
Constructed tests cover native remux, MPEG access-unit reconstruction, bounded MP2/AC-3 probing,
DRM refusal, opaque caption streams, typed metadata and fixed-packet Simple Index seeking.
An opt-in corpus test compares elementary stream hashes with FFmpeg; the writer oracle authors
native MPEG-2 descriptions. Neither external test has supplied a verified result yet.
Native audio-only authoring without an embedded stream declaration, caption rendering,
unsupported indexes, real-sample packet parity and Windows Media Center authoring remain
limited or unverified. See `Formats/Asf/DVR-MS.md` for the wire layout and limitations.

FLV is the one container here that declares nothing. Its nine-byte header says whether sound and
pictures are present and stops, so the streams are discovered from the tags and each codec from the
first tag belonging to it — which also means the streams are numbered in the order their first tag
appears, as ffprobe numbers them. Two payload shapes are not frames and never become packets: an AVC
sequence header, whose configuration record becomes the stream's private data, and an AAC one, which
does the same.

A transport stream is the one container here that was not designed for a file. It is a broadcast, so
there is no index, no directory and no header: the streams are found by reading the tables the
multiplex repeats — the program association table at PID 0, then a program map per program — and a
coded unit is reassembled out of the 188-byte packets it was cut into, which is also why its packets
are copies rather than windows onto the file. Blu-ray and AVCHD put a four-byte arrival timecode in
front of every packet, so the stride is 192 rather than 188; which of the two a file uses is measured
from its sync bytes rather than taken from its name. A lost packet is caught by the continuity
counter and refused by name, because a unit assembled across one is a frame with a hole in it.

HLS and DASH are not containers in the sense the others are: each is a text file naming other files,
and the film is in those. A playlist read here is a list of segments — MPEG-TS, fragmented MP4 or
packed audio — each opened by the reader this package already has for it and played one after the
other; the reading itself is converted from FFmpeg's `hls.c` and `dashdec.c` (LGPL, rung 1; see
`Formats/Hls/THIRD-PARTY-NOTICE.FFmpeg.txt` and `Formats/Dash/THIRD-PARTY-NOTICE.FFmpeg.txt`). Because
the registry hands a reader bytes and not a file, a manifest opened from disk is first rewritten with
every relative reference made an absolute `file:` URI, so the bytes still lead to the segments beside
it; a manifest written to bytes carries its segments inline as `data:` URIs instead, and one written to
a file is the manifest plus its segments, written side by side. Nothing is ever fetched from a network.

The HLS reader decrypts the two methods RFC 8216 defines without a key system: AES-128 whole-segment
CBC, its initialisation vector the media sequence number where the tag states none, and SAMPLE-AES in
MPEG-TS segments, whose pattern differs per codec — H.264 encrypts one block in ten of each slice NAL
unit over 48 bytes from its 32nd byte on, with emulation prevention removed first and put back after;
AAC, AC-3 and E-AC-3 encrypt each frame after its header and a clear 16-byte lead. That pattern is
FFmpeg's `hls_sample_encryption.c`. The tests hold this reader's clear bytes to the encoder's own and
to the ones FFmpeg decrypts from the same segment — all but the segment's last video packet, which
FFmpeg n9.1 hands on still encrypted because it is flushed at the end of the segment past the
decryption; the clear source is the judge of that one. An encrypted NAL unit is the NAL unit as it
stood in the byte stream, emulation prevention and all, escaped once more after encryption, and
decryption removes only that second escaping. Packed audio takes its clock from the ID3 PRIV
`com.apple.streaming.transportStreamTimestamp` frame in front of it, as FFmpeg does, and counts each
frame's duration on from there.

DASH segments are fragmented MP4 (or WebM), which the MP4 reader now follows fragment by fragment:
the defaults chain from `trex` through `tfhd` to `trun`, `tfdt` as the decode clock, a sample a sync
sample unless its flags say non-sync or depends-on-others — FFmpeg's `mov.c` rules. An on-demand
representation's `SegmentBase` names a `sidx`, whose subsegments become the segments seeking walks;
`SegmentList`, `SegmentTemplate` with `$Number$`/`$Time$` and printf widths, and `SegmentTimeline`
with negative repeat counts are expanded as ISO/IEC 23009-1 states them. Periods play one after the
other, each on the clock its `start` sets. A representation under `ContentProtection` is reported as
encrypted and its ciphertext passed on as stored; common encryption is not decrypted.

Measured against `ffprobe -fflags +noparse` on presentations FFmpeg's own muxers write — HLS with
three MPEG-TS segments, fMP4 segments behind `EXT-X-MAP`, AES-128 with a key file, single-file byte
ranges, a master playlist with an audio rendition, SAMPLE-AES H.264 and AAC; DASH with a template and
timeline, an on-demand file through its `sidx`, and WebM — every packet's stream, size and timestamps
agree. The one difference is the key flag on MPEG-TS video, which ffprobe without its parsers leaves
unset where the random access indicator sets it; this reader honours the indicator. In the other
direction FFmpeg plays every presentation the writers here produce — TS or fMP4 segments, clear or
AES-128, with or without a master playlist — without a diagnostic, packet for packet as read here.

Ogg is the purest framing layer here: pages, a lacing that divides them into packets, a serial number
saying which of the multiplexed bitstreams a page belongs to, and a checksum of its own — a CRC-32
sharing only its polynomial with the usual one, computed over the whole page with the checksum field
read as zeroes. Packets routinely span pages, because a page holds at most 65 025 bytes and a keyframe
of a large picture does not; they are put back together, and only those packets are copied rather than
windowed onto the file. A page's last lacing value of exactly 255 is the only thing that says a packet
continues, which is also why a packet whose length divides by 255 ends on a zero-length segment.

Its granule position is not a timestamp and the format says so — it is a stream position whose meaning
each codec's mapping defines. Vorbis and FLAC count output samples; Opus counts them at 48 kHz
whatever the encoder was fed, and the first playable one sits at the granule less the header's
pre-skip; Theora packs the count of frames to the last keyframe and the count since it into two bit
fields, whose sum counts from one, so the frame index is one less. A position also sits at the *end*
of a page and belongs to the last packet finishing on it. For Theora, where one packet is one frame,
the packets before it are counted back from it exactly; for the audio mappings, where a packet is
worth a block whose length is in the codec's own setup data, they are not, and the reader reports the
one position the file states — the timestamp of the packet beginning at the page boundary — rather
than a reconstruction.

Measured against `ffprobe -fflags +noparse` on nine files: Theora alone at three sizes, with a long
group of pictures, at 30000/1001, with duplicate-frame packets, with keyframes large enough to span
three pages, with Vorbis, with Opus, and Opus and FLAC alone. Every packet's stream, order and size is
identical across all of them, and every video packet's presentation timestamp as well. The header
packets are not packets — they are the codec's private data, reported once, framed in the Xiph lacing
Matroska uses for the same codecs so that one decoder reads a stream out of either container.

RealMedia is a flat run of chunks, each naming itself and stating its own length: `PROP` for the
rates and the duration, one `MDPR` per stream carrying that stream's codec-specific description
verbatim, `CONT` for the title, author, copyright and comment, `DATA` for the packets, `INDX` for
seeking. A chunk nobody here has heard of costs nothing to step over, which is what makes the reader
complete for the format while it decodes none of its codecs.

Its packets are capped at a size the writer chose and its pictures are not, so a picture arrives in
pieces, each behind a small header of its own saying which piece of which picture it is. Two of that
header's fields are the trap: for every piece but the last they are the whole picture's length and
this piece's offset, and for the last they are the whole length and this piece's *own* length, the
offset following by subtraction. A picture is handed over when its bytes are all present rather than
when a piece is marked as the last, because plenty of pictures are never marked; a piece sent twice is
skipped rather than costing the picture; a piece that leaves a hole drops it. Only the element that
opens a packet takes the packet's timestamp — a second picture in the same packet is one the file gave
no time to, and it is reported as having none rather than being given an interpolated one.

Where it cut is reported and not thrown away. RealMedia cuts a picture at its slices, one slice to a
piece, and a RealVideo slice carries no start code and no fixed padding — so once the pieces are
joined the boundaries are gone, and a RealVideo decoder needs them. They go out on the packet as
`CodedPacket.FragmentOffsets`. ffmpeg carries the same fact by writing a table of those offsets in
front of the picture's bytes, one count byte and eight bytes a slice, which is why a packet from its
demuxer is `8n+1` bytes longer than the picture; the fact is identical and only the spelling differs,
and a byte layout invented by one demuxer for one decoder is the private arrangement the split
between demux and decode exists to prevent.

Sound comes out as it is stored. RealAudio's codecs interleave their sub-packets across the packets
carrying them, and the geometry that undoes it is in the RealAudio header this reader hands across as
codec-private data, which makes deinterleaving the codec's business; ffmpeg's demuxer does it there
and so reports five or six times as many audio packets for the same file.

Measured against `ffprobe -fflags +noparse` on twelve recordings — RealVideo 1, 2, 3 and 4, 50 KB to
18 MB, 360 330 coded pictures — every file yields the same picture count with the same timestamps,
key-frame flags and byte lengths, and the piece offsets are compared entry for entry against
ffmpeg's own table and are identical. Three of the twelve are damaged: two cut off mid-recording, one
whose data chunk length was never filled in and which re-sends a piece. All three are read. On the
last, one picture in 338 672 differs on purpose — the repeat is skipped and the picture recovered
whole, where ffmpeg, having lost the sequence there, hands back the 46 bytes it still had as though
they were a picture.

Electronic Arts' own family of game cinematics — CMV, TGV, TGQ, TQI, MAD and the rest, carried under
`.wve`, `.cmv`, `.tgv`, `.uv` and a handful of other extensions the studio never settled on one of —
share one container underneath every one of them: a flat run of chunks, each a four-character name, a
four-byte little-endian size counting its own eight-byte header as well as the payload behind it, and
nothing else. `EaReader` answers only where a chunk is and which of the handful this reads anything of
it is; a chunk it has no name for — every audio stream, every one of EA's own video codecs this package
does not decode — costs nothing to step over, the same as an unrecognised RealMedia chunk.

The format carries no signature of its own: which of EA's codecs a file holds is stated nowhere outside
the chunk names themselves, so what stands in for one here is the same shape of plausibility check id
Cinematic's reader already needs — the file's first chunk names one of the handful of kinds this reader
is built from, and the size behind it is at least the eight bytes that size is itself supposed to cover.

A file is not necessarily one video stream from start to end. The one real sample this reader was built
and measured against, EA Sports' own `TITLE.CMV`, closes its first forty-nine pictures with an `MVIe`
chunk and opens straight back into a fresh `MVIh` that restates the palette for a second run of
pictures — 194 pictures across the two runs in all, matching `ffprobe -count_frames`'s own count exactly
— walked as one stream by this reader rather than as two, because nothing in the format calls that
boundary anything more than another header restatement.

Sierra VMD — "Video and Music Data", the format behind Phantasmagoria, Gabriel Knight 2 and Sierra's
other CD-ROM adventures — carries no signature either, only a fixed 814-byte length field at the very
start of its own 816-byte header. A file is that header, a run of coded frame data the header's own
multimedia data offset names the start of, and a table of contents near the end holding two tables of
its own: a block offset table, a seeking aid over units this format calls blocks, and a frame
information table stating every audio or video frame's own byte length and, for a video frame, the
rectangle it repaints and whether it opens with a new palette. Nothing here needs the block table to
walk the file in order — a running cursor that starts at the header's own multimedia data offset and
advances by each frame's stated length lands on every frame in turn, and, checked rather than assumed,
lands exactly on the table of contents' own offset once the last one has been walked; a file whose
lengths do not sum to that offset is refused. The block table earns its keep at exactly one thing this
reader does need it for: naming which block a video frame belongs to, which is the timestamp this
reader reports for it, because a block may hold more sound than a single frame's worth and no picture
at all — a run of such blocks leaves the video frames on either side of it further apart in time than a
plain count of pictures would say.

**Measured.** Five real recordings from `samples.ffmpeg.org/game-formats/sierra-vmd/` — four of
Sierra's own SWAT and one of Leisure Suit Larry 7, 280x218 and 320x240, 36 to 117 pictures apiece, 335
video packets in all — were opened here and their packet stream compared against `ffprobe`'s own,
stream index, presentation timestamp and size all three: identical on every one, including the Larry 7
recording whose video timestamps repeatedly jump by more than one where a run of sound-only blocks
sits between two pictures, which is the one thing a plain frame count would have gotten wrong. A sixth
file, a Coktel Vision title carrying a later revision of the format, is refused: its table of contents
holds a frame type this reader has no independent description of the meaning of, and guessing would
hand a decoder bytes under the wrong description. Only the classic 816-byte header is read; the later
revision's own shorter, palette-free 52-byte form, and the 816-byte form's two-field extension naming
an external audio codec, are refused by name rather than guessed at. What a video frame's own bytes
mean — the LZ compression and the three ways of painting a rectangle from them — is not this container's
business and is not yet decoded.

The PlayStation's own movie format carries no header of its own at all. A `.str` file is a raw run of
2352-byte CD-XA sectors — the console's own disc format is the container, because nothing here plays
outside a drive that already knows how big the file is and where it sits on the disc. A sector is a
twelve-byte sync pattern, a three-byte time code and a mode byte, an eight-byte subheader stated twice
for redundancy, and 2328 bytes of user data shaped by that subheader's own `submode` byte: 2048 bytes
for a Form 1 sector carrying the `Data` or `Video` bit, 2324 for a Form 2 sector carrying the `Audio`
bit. Neither bit is universal — one real sample states `Data`, another states `Video`, for the same
kind of sector — so this reader tells a video sector from an unrelated one not by either bit alone but
by its own thirty-two-byte per-chunk header, which every real sample opens with the same two fixed
marker words this reader treats as a plausibility check without knowing what either one is for.

A frame is not one sector. A picture routinely needs several chunks, each numbered `0` to
`chunk_count - 1` in its own header, and — because the header also states the whole frame's own
compressed byte length, smaller than the chunk budget a constant-bit-rate encoder reserves for it — a
frame's packet is that stated length trimmed out of the chunks concatenated in order, padding beyond it
left behind rather than folded into the bitstream. Nor are a frame's chunks necessarily consecutive
sectors: a disc interleaves audio sectors between them, so this walk tracks an open frame by chunk index
rather than by counting sectors forward — a chunk numbered `1` two sectors after chunk `0` is still that
frame's second chunk, with the audio sector between them handed out on its own stream. The timestamp
this reader reports for a video packet is the frame number the
chunk's own header states, not a running count of pictures handed out — nothing forces the two apart in
any sample measured here, but nothing in the format promises they stay together either, and Sierra VMD's
own block-timed frames are exactly the shape of thing that would separate them on a file this reader has
not seen.

A video packet is exactly that trimmed, reassembled bitstream and nothing more — the thirty-two-byte
per-chunk header is not carried on it, which is a decision and not an oversight. `chunk_index`,
`chunk_count` and the frame's own byte length are spent reassembling and trimming the very packet they
describe; the frame number is spent on the packet's own timestamp; and width and height are restated on
the stream rather than on every packet, the same fields this reader already read out of this same header
to do it. Carrying any of those four forward regardless would be handing the codec bytes this reader has
already read for it, at an offset that exists only because of how this one container happens to be
written — the coupling the seam between demuxing and decoding exists to prevent. The header's other four
fields — a per-frame quantiser scale, a count this reader has not interpreted, a version number, and the
two fixed marker words above — are left off for the opposite reason: nothing measured here says whether
MDEC's own bitstream needs any of them restated at all, and ISO/IEC 11172-2, whose coefficient table
MDEC's is compatible with, reads its own quantiser scale out of the bitstream rather than from a
container field. Whichever of the four the codec turns out to need, reading Sony's own document, is this
container's to add back — named and justified — rather than to guess at ahead of that reading.

Three of the five real samples measured here wrap that same run of sectors in a RIFF container stating
the form type `CDXA` — a shell PlayStation development tools wrote around the sectors without touching
one byte of them. What comes after the form type is not a `fmt ` chunk and a `data` chunk a generic RIFF
walk could key off: every wrapped sample measured here states thirty-two bytes there that are either
zero or a size nothing downstream needs, never a fourCC. This reader finds the sectors by searching for
the sync pattern instead, which reads the wrapped shape and the raw one with the same code once that
search is done — nothing about a sector changes once it is found.

**Measured.** Five real recordings from `samples.mplayerhq.hu/game-formats/psx-str/` — Descent and
Serial Experiments Lain, raw; `abc000`, `river1` and Lunar 2, wrapped in RIFF/CDXA, one of them stating
a real RIFF size where the other two state nought — 160 to 240 pixels tall, 320 to 640 wide, 73 to 870
pictures apiece, 2,461 video packets and 1,377 audio packets in all — were opened here and their packet
stream compared against `ffprobe -fflags +noparse`'s own: every video packet's stream index, size and
presentation timestamp identical, every audio packet's size identical. On three of the five — Descent
and both RIFF/CDXA samples above, raw and wrapped both represented — every packet's own bytes were
checked against `ffprobe -show_data_hash MD5`'s own hash of that same packet, computed by ffmpeg over
bytes this reader never touched: 1,212 video packets and 891 audio packets, byte for byte identical.
That is what settled the packet this reader hands out is the reassembled, trimmed bitstream and nothing
wider — an earlier pass of this same check compared content only against this reader's own independent
reconstruction of the same sectors, which shares this reader's own assumptions about where a packet
begins and could not have caught a packet carrying thirty-two bytes more than ffmpeg's own, the way
ffmpeg's own hash immediately did. The Lain recording is the site's own known-odd one, its video track
described as carrying an unrelated encryption layer; this reader's own walk does not need to know that,
since nothing about a chunk's declared shape depends on what its bytes decode to, and the packet stream
reads exactly as cleanly as the other four. What a video packet's bytes mean — the per-block quantiser,
the DC and AC Huffman tables, the inverse DCT — is not this container's business and is not yet decoded.

ARMovie/RPL — the container early PC Tomb Raider games and Eidos' other Escape-codec titles use —
carries no relation to RIFF at all: a text header of twenty-one newline-terminated fields, then a flat
binary catalogue at the offset the header names, stating every chunk's own file offset and the byte
length of its video and sound payloads, video first and sound immediately after at that same offset.
The header's own "number of chunks" field states the highest chunk index rather than a count, so the
catalogue holds one more line than that field says — the same off-by-one Escape 124's own investigation
found and recorded in `codec-investigations.md` before any codec riding this container was implemented,
confirmed again here against real files whose header states three chunks and twenty-five frames a
chunk, seventy-five frames read literally, where the catalogue holds four lines and ffmpeg reports the
true count, `4 x 25 = 100`. Every catalogue entry's own offset and two sizes land exactly on the next
entry's own offset in every file measured, closing the loop on the catalogue being internally consistent
rather than merely present.

A chunk's video bytes are handed to the codec whole rather than split into pictures here, because that
split needs a per-codec frame header this reader does not read — Escape 130's own sixteen-byte one and
Escape 124's own eight-byte one are different shapes entirely, and reading either one here would make
the demuxer codec-specific the way RoQ's and Sierra VMD's own readers are not. Every real Escape 130
clip found for this reader states exactly one frame a chunk, which is the only shape read; a file
stating more than one is refused by name rather than guessed at.

**Measured.** Five real ARMovie/RPL files from `samples.ffmpeg.org/game-formats/rpl/` — 320x240, 25 to
869 chunks apiece, spanning four different Eidos titles and a Watch advertisement's own intro reel —
were opened here and every packet fully decoded and compared against ffmpeg's own decode, sample by
sample: 1,297 pictures measured in all, every one of every file identical to ffmpeg's own `yuv420p`
planes. See Escape 130's own section below for what that decode measures and how.

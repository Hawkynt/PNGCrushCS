# Hawkynt.FileFormats.Video — how it was measured

> Pure-C# video containers and codecs, with demuxing, decoding, encoding and muxing kept as four
> separate things.

The video sibling of [`Hawkynt.FileFormats.Images`](https://www.nuget.org/packages/Hawkynt.FileFormats.Images).
A decoded frame is a `FileFormat.Core.RawImage` — the same type every image format in that package
reads and writes — so saving a frame, resampling it, quantising it or comparing it uses the code that
already does those things to a photograph.

## The four contracts

| Contract | Interface | Knows about |
| --- | --- | --- |
| Demux | `IVideoContainerReader<T>` | where the packets are; nothing about what is in them |
| Decode | `IVideoCodecDecoder<T>` | one codec; nothing about which container it came from |
| Encode | `IVideoCodecEncoder<T>` | one codec; nothing about where its packets will be written |
| Mux | `IVideoContainerWriter<T>` | where to put packets; nothing about how they were made |

A container reader hands out `CodedPacket`s and never a picture. That is what makes remuxing
possible at all: reading one container and writing another is a demuxer and a muxer with nothing in
between, and the pictures come out the far side bit for bit. A reader that decoded as it demuxed
could only ever produce pictures, which turns every remux into a re-encode.

Packets and frames are reached lazily. A film is not a list of pictures held in memory, and a caller
who wants one frame of a two-hour recording pays for one frame.

## What a codec has to clear to be counted

Nothing goes in the first table because it produces a plausible picture. Each one is compared with
ffmpeg's decode of the same bitstream, and the rules that comparison follows were all learned by
getting them wrong first:

- **Compare planes, not RGB**, for any subsampled codec. This library interpolates chroma when
  upsampling and ffmpeg replicates, so an RGB comparison of a 4:2:0 codec shows tens of thousands of
  differing samples at a maximum delta around 130 *even when the decode is exact*. That metric once
  condemned a correct H.263 decoder here, and the same measurement applied to an already-accepted
  MPEG-1 decoder produced 5,928 differing samples of 9,216 — which is how it was caught.
- **Sample every frame, not the endpoints**, and use a long group of pictures (`-g 1000`) so a single
  intra picture anchors the chain. A 25-frame test once read a maximum delta of 3 where the same
  decoder over 100 frames read 204.
- **Read the shape of the error, not only its size.** Flat error across a group of pictures is
  rounding. Error that grows and resets at each intra picture is motion compensation, dequantisation
  or reference handling — a real defect wearing a small number.
- **Know what the oracle actually does.** ffmpeg's default integer inverse transform is itself an
  approximation, so a codec measuring 3 against it measured 1 against `-idct faani`; ffmpeg's
  frame-threaded Theora decode is not deterministic on large frames; `ffprobe` without
  `-fflags +noparse` invents timestamps a container never carried.
- **Know what the tool did to the pictures before you compare them.** Every one of these has produced
  a false alarm here, and each looks exactly like a decoder defect:
  - `ffmpeg -i in out%04d.ppm` runs the image2 muxer at a constant frame rate and **duplicates
    frames** to fill it. It reported a 348-frame file as 824 and a 272-frame one as 3485. Pass
    `-fps_mode passthrough`, and check against `ffprobe -count_frames`.
  - Decoder options go **before** `-i`. `-idct faani` placed after is an output option and silently
    does nothing — with it misplaced a codec measured 6 where it actually measures 2.
  - **PPM carries no alpha.** Comparing an alpha-bearing format through it makes both sides
    composite and invents a large error; one codec read max delta 179 that way and 0 on its planes.
  - Frame files named with a fixed two-digit index sort lexicographically as 10, 100, 11 once a
    stream passes a hundred frames. That put frame 100 against frame 12 and looked precisely like a
    decoder diverging mid-stream.
  - Decode with `-threads 1`: ffmpeg's frame-threaded decode is not deterministic for every codec.

- **Refuse by name.** No `catch` may hand back a blank frame or repeat the last one. That silent
  zero-fill is the worst defect shape in this repository — a wrong picture nothing announces — and
  several instances have been removed from it.


## How each reader and decoder was measured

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

### MPEG-1 video

I, P and B pictures, with the full block layer: the Annex B variable-length codes, dequantisation
against the default and any loaded quantiser matrices, the inverse transform, and motion compensation
at half-pixel resolution in both directions. Frames come out in display order, so an anchor is held
until the next one arrives and `Flush` is not empty at the end of a stream.

Thirty-one encoded streams were compared with ffmpeg's decode of the same bitstream, plane by plane
and frame by frame: sixteen match byte for byte against ffmpeg's floating-point inverse transform and
the rest differ in at most thirty-two samples of one frame, by one level, without growing across a
group of pictures. That residual is the transform's, which ISO/IEC 11172-2 specifies as a formula
with an accuracy bound rather than as an algorithm; ffmpeg's own two transforms differ from each other
by more.

What is not implemented refuses and says so: D pictures, and a picture size that changes while
pictures predicted from the old one are still held.

**Encoding writes I and P pictures, and predicts against a decoder rather than against the source.**
The encoder drives an `MpegVideoDecoder` with its own output and reads the anchor back out of it, so a
P picture is predicted from the samples the receiving decoder will hold, not from the frame that was
handed in. Those two differ by the quantiser's loss, and an encoder that ignores the difference is
correct on its first predicted picture and a little further out on each one after it, which is the
failure a group of twelve is long enough to make visible and a two-frame test is not. Groups are
twelve pictures, the length the constrained-parameters material uses, so nothing predicted is ever
more than eleven pictures from an independently decodable one. Every codeword is the Annex B table
`MpegVlcTables` decodes with, inverted at load rather than typed a second time, for the same reason it
is in H.261: a table entered twice can disagree with itself, and a round trip through this library
alone cannot see it, because both halves would be wrong identically.

Forward vectors are whole-pixel — `full_pel_forward_vector` is set, so no half-pixel interpolation
stands between the prediction and the samples the search compared — and coded with `forward_f_code` 2.
That is not a spare bit spent for its own sake. The decoder folds **the reconstructed vector**, not the
difference that was coded, into `[-16f, 16f)`; with an f_code of one, motion beyond sixteen pixels does
not cost more bits, it silently comes back as a *different vector*, so the f_code is what decides how
far anything may move, and the search is clamped to what it states rather than to what the table can
spell. The difference is folded by the same range before it is written, because both vectors lie inside
the range while their difference need not.

A macroblock that neither moved nor left a residual is not written at all: the next coded macroblock's
`macroblock_address_increment` steps over it, escaping in thirty-threes when a run outruns Table B.1.
This is what makes a predicted picture cheap, and the search has to cooperate with it — on flat or
repeating content many vectors score identically, so the zero vector is the incumbent and is only
displaced by a strictly better one. Taking the first equal-scoring candidate instead picks whichever
corner the scan began at, every macroblock then states a type and two vectors to say nothing happened,
and a predicted picture ends up *larger* than coding the picture whole. The first and last macroblock
of a slice are always coded regardless: the first fixes where the slice starts, and a slice ending on a
skip would not say where it ended. Skipping resets the vector and DC predictors, which the encoder
mirrors.

B pictures are not written, and that is a contract decision rather than a missing table. They reorder
coding against display, so the encoder would hand its caller packets in an order that is not the order
frames arrived, changing what `TryEncode` means to every caller — and against this encoder's
whole-pixel forward search they express nothing a P picture does not. Reading them is complete.

Verification runs in both directions. The round trip through this library alone codes a full group and
compares the *last* frame, where drift would have accumulated, not the first, where it cannot have.
The direction that matters more is outward: a twenty-four frame clip, crossing a group boundary, is
written out as an elementary stream and decoded by **ffmpeg**, every frame compared and not merely the
first — the registry's own oracle asks only for frame one, which in a group is the intra picture, so a
malformed vector, a miscounted address increment or a coded block pattern disagreeing with the blocks
behind it would pass it and fail in a real player on frame two.

### MPEG-2 video

One decoder reads both standards, because ISO/IEC 13818-2 is written that way — it requires a decoder
of itself to decode ISO/IEC 11172-2 as well, and the picture, slice, macroblock and block layers are
the same walk with more fields in them. Which standard a stream is decides itself, from the sequence
extension after the sequence header, and not from what a container called the codec. The two decoder
types exist to claim different four-character codes; behind them is one engine.

What MPEG-2 adds and this reads: the sequence and picture coding extensions; 4:2:0 with MPEG-2's own
chrominance siting, and 4:2:2; `intra_dc_precision`, so a picture may code its DC to nine, ten or
eleven bits; the non-linear quantiser scale; the alternate scan; the second intra coefficient table
(Table B.15); loadable chrominance quantiser matrices; concealment motion vectors; 13818-2's own
dequantisation, which corrects each block's parity once at the end rather than forcing every
coefficient odd; interlaced coding within a frame picture — field DCT, and field-based motion
compensation where the two fields of a macroblock are predicted separately from either field of the
reference; field pictures, where each field is its own coded picture reconstructing into one parity of
a shared frame buffer and the first field of a P-coded frame is immediately a reference for the second;
16x8 motion compensation; dual-prime prediction; and the 4:4:4 syntax H.262 defines and Annex D.2
assigns to no profile.

What it refuses, by name and with the clause: the three scalability extensions.

Two of those were found by asking ffmpeg rather than by asking this package twice. The dual-prime
differential belongs after each *component* of motion_vector() and not after the whole vector
(6.2.5.2.1); reading it in the wrong place costs the same bits for as long as every dmvector is zero,
which is what the test stream coded, over a flat anchor, where every vector predicts the same samples.
ffmpeg answered `ac-tex damaged` on exactly the rows that used dual prime. And 4:4:4 chrominance is not
subsampled horizontally, so reading it at half the luminance column showed the left half of every
macroblock twice — a picture, not an error.

Thirty-seven encoded streams, eleven hundred frames in all, were compared with ffmpeg's decode of the
same bitstreams — every frame, every sample. Progressive and interlaced; 4:2:0 and 4:2:2; 64×48 up to
704×480; sizes that are and are not whole macroblocks in either direction; greyscale, so that no
chrominance convention could mask a luminance error; every intra DC precision; the alternate scan, the
non-linear quantiser and the second intra table, separately and together; and the same video through
an elementary stream, a program stream and a transport stream. Every one produced the frame count
ffprobe counts.

Against ffmpeg's floating-point inverse transform, twenty-seven of the thirty-seven are identical
sample for sample on every frame. The other ten differ in at most thirteen samples of one frame — out
of a million — by at most three levels, flat across a group of pictures rather than growing, which is
what separates a rounding difference from a fault in prediction or dequantisation. For scale: on those
same streams ffmpeg's own two inverse transforms differ from each other by tens of thousands of samples
per frame. The residual is the transform's, which both standards specify as a formula with an accuracy
bound rather than as an algorithm, and not a disagreement about the bitstream.

**Encoding writes I, P and B pictures, Main Profile at Main Level.** The arrangement is MPEG-1's and
for the same reasons — groups of twelve, prediction taken from a decoder this encoder drives with its
own output rather than from the source, macroblocks that neither moved nor left a residual not written
at all, and a search whose incumbent is the zero vector so that a background macroblock can reach that
state.

Two B pictures sit between anchors, and that is what puts coding order and display order apart. The
encoder holds three display pictures, codes the future anchor first and emits it before the two that
display in front of it, so the bitstream a caller receives is already in decode order; presentation
timestamps stay attached to their own pictures. The two pictures before a key frame are written as P
instead, because the alternative is a packet flagged as a key frame followed by B pictures that still
need the anchor from before the seek — a random-access point that is not one. A short tail with no
following anchor is flushed as P pictures rather than dropped.

A B macroblock is not automatically an interpolated one. Table B.4 gives forward, backward and
interpolated, and coding all three as interpolated is legal, round-trips perfectly, and agrees with
ffmpeg perfectly — which is exactly why nothing would have caught it. The choice is made by summing
absolute luminance differences against the forward prediction, the backward prediction and their
rounded average and coding the cheapest; only a direction the macroblock actually codes moves its
motion vector predictor (7.6.3.1), and a macroblock that would repeat the previous one's directions on
the vectors already predicted with no coefficients is left to macroblock_address_increment as a skip.
Three solid-colour runs pin the three modes, and the same three go through ffmpeg, because a backward
path that is wrong in the writer and the reader alike agrees with itself forever. What is not shared is the vector arithmetic. MPEG-2 has no `full_pel_forward_vector`: every
vector counts half-samples, and f_code 3 is what buys a range of [-32, 31] whole pixels, because
7.6.3.1 folds the *reconstructed* vector into the range the f_code states and a vector beyond it comes
back as a different vector rather than as an expensive one.

**The prediction is formed by the routine the decoder predicts with, not by a copy of it**, and
chrominance is why. The search is whole-pixel, so a luminance vector is always an even number of
half-samples and its prediction is a plain copy; but 7.6.3.4 halves the vector for a 4:2:0 chrominance
plane, so an odd luminance displacement lands chrominance *between* two samples and the decoder
interpolates. An encoder that rounded to the nearer sample there would compute its residual against a
prediction its decoder never forms, and the error — a colour fringe on moving edges — would accumulate
along the group while every luminance comparison stayed clean. The same routine also decides which
vectors the search may consider at all: an interpolated prediction reaches one sample further than a
copied one, so chrominance can fall off the reference where luminance does not, and neither standard
permits a vector that reads outside the reference picture.

The quantiser is the one place a predicted picture is not cheap here. A residual is quantised as
finely as an intra picture is, so a predicted picture buys its saving by not restating the background
rather than by stating what it does state coarsely, and the measured margin against coding every
picture whole is accordingly modest. What the tests pin instead is the property that actually proves
skipping works: a still scene converges — the first predicted picture corrects the intra picture's own
quantisation error, and once that correction is in the reference, every macroblock but the two a slice
must always code goes unwritten.

Verification runs outward as well as in a circle. A twenty-four frame clip crossing a group boundary is
written as an elementary stream and decoded by **ffmpeg**, with every frame compared rather than only
the first, and compared against the *source* in display order rather than against this package's own
decode: the registry's own oracle asks for frame one, which in a group is the intra picture, so a
malformed vector, a miscounted address increment or an anchor emitted after the B pictures that
display before it would pass it and fail in a real player on frame two.

Where a stream is compared sample for sample with ffmpeg, the comparison is made on the planes both
decoders reconstructed and not on converted colour. ffmpeg's scaler rounds Y'CbCr to R'G'B' its own
way — a flat luminance of 136 leaves it at 139 where the integer conversion here reaches 140 — so an
RGB comparison reports a disagreement for every picture whose luminance lands on a rounding boundary,
whichever decoder is right.

### Microsoft RLE

Run-length coded palettised frames at four bits a pixel and at eight, with the end-of-line, delta and
end-of-bitmap escapes. There is no second copy of the coding here: a run-length Windows bitmap is the
same opcodes over the same kind of picture, so the walk lives with the bitmap reader and takes the
canvas it paints on as an argument. That argument is the whole difference between the two uses — a
still starts on an empty canvas, and a frame starts on the frame before it, which is what turns the
escapes from a way of leaving parts of a picture unstated into the entire inter-frame coding.

The coding is lossless, so there is nothing to round: every frame of every stream measured came out
identical to ffmpeg's decode of the same file, key frames and delta frames alike, with no differing
samples at all.

What is not implemented refuses and says so: a depth the coding is not defined at, a depth that
disagrees with the compression stated beside it, a stream carrying no palette, rows stored top-down,
and any opcode that runs off the picture or off the end of the data. QuickTime's `WRLE` — the same
coding with a QuickTime colour table in place of the bitmap header's palette — is not claimed, so a
`.mov` carrying it is refused by name rather than decoded against the wrong colours.
### Microsoft Video 1

Vector quantisation over 4x4 blocks: a block is one colour, two colours chosen per pixel by a
sixteen-bit mask, or eight — the block split into four 2x2 quads with two colours each, chosen by the
same mask. A fourth code skips a run of blocks, and that is the whole of the inter-frame coding: a
skipped block is one that did not change, so the frame before has to still be there to be left alone.
Blocks run bottom to top as a bitmap's rows do, and left to right within a row.

Both depths are one decoder because they are one algorithm. What differs is how wide a colour is and,
at sixteen bits, that the choice between two colours and eight is made by the spare top bit of the
first colour rather than by the second flag byte.

The quantisation is the encoder's, so a decoder reading the same bitstream has nothing to round.
Eleven streams were compared with ffmpeg frame by frame — 4x4 up to 320x240, fifty frames of moving
content, noise, colour bars, in AVI and in Matroska — and every frame of every one is identical,
sample for sample. The eight-bit variant is measured the same way against hand-built streams, since
ffmpeg's own encoder writes only the sixteen-bit one.

Colours are 5-5-5 with red in the high bits, which is what ffprobe calls the codec's pixel format and
what decoding a frame each way and comparing with ffmpeg settles; the format description on
multimedia.cx names the channels the other way round. Five bits are widened to eight by repeating
the pattern rather than shifting, the same rule this library's bitmap reader arrived at against the
same tool.

What is not implemented refuses and says so: a depth other than eight or sixteen, a picture whose
sides are not whole blocks, an eight-bit stream with no palette, a skip run reaching past the last
block, a frame that stops before every block is accounted for, and an opcode wanting more bytes than
the packet holds. A skip run of *no* blocks is refused too, and for a different reason: read as the
format describes it the run is a no-op, where ffmpeg abandons the rest of the frame at one. Both
readings produce a picture, they differ across everything after the run, and nothing in the file says
which was meant.
### Cinepak

Vector quantisation with two codebooks per strip. A codebook entry is four luminance samples and one
chrominance pair — a 4x4 block at 12 bits a pixel — and a block is coded either as one entry, whose
four samples are each stretched over a 2x2 square, or as four, one per quadrant. One byte a block or
four, and everything else is in the codebooks. Both codebook depths are read, the 12-bit one and the
8-bit grey one.

The inter-frame coding is in two places at once, which is what makes the format small: a vector list
may say a block is unchanged and code nothing for it, and a codebook chunk may restate a handful of
entries and leave the other two hundred. So both the picture and the codebooks carry over between
frames, and a strip that states nothing is not a strip of nothing.

Fifteen streams were compared with ffmpeg frame by frame — 4x4 up to 640x480, a hundred frames of
zooming fractal, noise, greyscale, one strip forced and eight, in AVI and in QuickTime — and every
one of 303 frames is identical, sample for sample. Nothing drifts because nothing differs.

Two things measurement decided rather than the documentation. The chrominance bytes are **signed**
and not biased by 128, which the technical note has the other way round; a stream whose codebook
sweeps every value of each byte gives 5120 samples of what the answer must be, and the signed reading
reproduces all 5120 where the biased one reproduces none. And the halving in the green row truncates
toward zero rather than shifting right, which is a different number for a negative odd difference and
wrong in 319 of those same samples.

Every strip after the first states a top of zero and a bottom that is really its height, so it is
placed under the one before it. Read literally, a three-strip frame draws all three strips across the
top third of the picture — a picture rather than an error, and so one that would never be noticed.

What is not implemented refuses and says so: a strip identifier that is neither intra nor inter, a
chunk type the format does not define, a strip reaching outside its frame or not made of whole
blocks, a picture size that changes part way through a stream, a vector list stopping before every
block is accounted for, and any chunk shorter than it says it is.
### Intel Indeo 2

The simplest of the Indeo family and nothing like the three that follow it: no blocks, no motion
vectors, no transform. A plane is a stream of Huffman codes read least-significant-bit first, and a
code either names a pair of entries in one of four delta tables or a run of pairs that change nothing.
An intra frame's first line takes the entries as sample values outright and every line after it as
differences from the line above; an inter frame takes them as differences from the same plane of the
previous frame, at three quarters of their stated strength. The three planes come out in the order
luminance, red difference, blue difference — that crossing over is the format's, not a slip.

Neither table is in any file. The Huffman table is never named at all, and a frame states which of the
four delta tables its luminance uses and which its chrominance uses in two bit pairs of one header
byte. That is the whole reason this decoder carries them, and the reason they are copied exactly
rather than derived: see `Codecs/Indeo/THIRD-PARTY-NOTICE.FFmpeg.txt`.

**Measured.** Six real files from `samples.ffmpeg.org/V-codecs/RT21/` — all 160x120, 103 to 815 frames
apiece, 1,984 in all — were decoded here and by ffmpeg and compared against ffmpeg's own decoded
`yuv410p` planes, sample for sample, every frame of every file: all 42,854,400 samples are identical,
Y, Cb and Cr alike, with no difference at all on any frame of any file. The planes and not RGB settle
it: the RGB is a display convention this decoder chose, and the planes are the decode.

What refuses, by name: a picture whose width does not divide by eight or whose height by four — every
code writes a pair of samples and a chrominance plane is a quarter of the width, so a quarter of the
width has to be even; a frame shorter than its own 48-byte header; a chrominance table index outside
the four the codec defines; a run overrunning the line it starts on; a plane whose bits run out before
its samples do; and any bit pattern that is not one of the 143 codes.

### Intel Indeo 3

A binary tree cuts each plane into cells; each leaf says its cell is still, moved by a vector, or
coded; and a coded cell names one of twenty-four quantisation tables and one of six coding modes and is
then a run of bytes, each naming a pair of deltas, or two pairs packed into one byte, or saying that
some number of lines or of whole blocks carry no change.

**The tree and the cell data share one buffer and interleave**, which is the one thing a decoder of
this format has to get right. The tree is a bit stream; the motion vectors and the coded cells are
whole bytes taken from the point the tree has reached, rounded up to a byte boundary. Reading a leaf
therefore moves the byte position and the tree has to be pushed past what the leaf took — but only once
the tree itself reaches a byte boundary, because until then it is still inside the byte the leaf began
in. Take the skip early and the tree and the cells desynchronise, and what comes out is still a
picture.

Samples are seven bits and every write masks the eighth away, but the additions are done on two, four
or eight samples at once as one wide integer, so a delta that overflows one sample carries into the
next before the mask removes it. That is what the format's own encoders coded against, so the
arithmetic is reproduced as it stands rather than clamped sample by sample.

**Measured.** Nine real files from `samples.ffmpeg.org/V-codecs/IV32/` — 152x116 to 320x240, 40 to
1,811 packets apiece, one of them a QuickTime file rather than an AVI — were decoded here and by ffmpeg
and compared against ffmpeg's own decoded `yuv410p` planes, sample for sample: 4,828 pictures out of
4,986 packets, 179,742,150 samples, all identical with no difference at all. The 158 packets that made
no picture are the same 158 ffmpeg refuses, on the same three damaged files and for the same reasons —
`indeo3sux.avi` is refused from its first packet to its last by both, and `iv32_example.avi` loses the
same single packet 112 in both. That the refusals line up frame for frame is part of the measurement: a
decoder giving up one packet earlier or later than ffmpeg would produce a different film out of the
same file even with every surviving frame identical.

`IV31` is accepted as well as `IV32`. The two codes name one bitstream and a frame states its own
version in its header rather than taking it from the code, but no file coded as `IV31` could be found
to measure, so that is a claim about the format and not a measurement.

What refuses, by name: eight-bit samples and half-sample motion vectors, both flagged in a frame header
and neither written by any encoder a corpus holds; the "skip cell" null code, whose effect on the two
frame buffers is stated nowhere and which no measured file uses; a coding mode outside the six the
format defines; a picture outside 16x16 to 640x480; a header failing its own checksum; plane offsets
outside the frame; a cell reaching outside its plane or a motion vector off the picture; and a tree
deeper than twenty levels or one that runs out of bits.

### Intel Indeo Video Interactive 4 and 5

One codec with two picture headers, which is why `Codecs/Indeo/` holds the layer below them once: the
bit reader, the generated codebooks, the run-value maps, planes, wavelet bands, tiles, macroblocks,
blocks, the slant and Haar transforms, motion compensation and the wavelet recompositions. Only
`Indeo4Decoder` and `Indeo5Decoder` differ, and only in how a picture states its geometry, its
quantisation and its transform.

A plane is one band or four. Four means a wavelet: the low band carries the picture at half size in
each direction and the other three carry what recomposing it needs, and the recomposition is Haar in
Indeo 4 and five-three in Indeo 5. A band divides into tiles, a tile into macroblocks and a macroblock
into blocks of eight or four samples; a block's coefficients are run-value coded against one of nine
maps, scanned by one of the format's scan patterns, dequantised by a matrix the band header names, and
transformed by a transform the band header names too.

**None of it is in the file.** A band header names its transform, its scan, its quantisation matrix
and its codebook by index; the smallest Indeo 4 frame in the corpus below is fourteen bytes for a
360x288 picture, and the smallest Indeo 5 frame is two. What those indices name exists only in a
decoder, which is the whole reason this one carries the tables and copies them exactly rather than
deriving them: see `Codecs/Indeo/THIRD-PARTY-NOTICE.FFmpeg.txt`.

**Measured.** Twenty-one real files from `samples.ffmpeg.org/V-codecs/IV41/` and `V-codecs/IV50/` —
twenty of them matching the archive's own `md5sum` and the twenty-first, `00186002.avi`, having none
published — were decoded here and by ffmpeg 9.0.1 and compared against ffmpeg's own decoded `yuv410p`
planes, sample for sample, on every frame:

| | streams compared | pictures | samples | differing |
| --- | ---: | ---: | ---: | ---: |
| Indeo 4 | 5 | 17,261 | 1,910,624,004 | 0 |
| Indeo 5 | 15 | 5,516 | 936,074,736 | 0 |

176x144 to 836x500, 40 to 15,363 packets apiece, one QuickTime file among the AVIs, and one clip whose
picture is 300x228 where its container says 225 — the picture header is believed over the container, as
ffmpeg believes it. Where a picture came out of fewer packets than the file holds, the missing ones are
empty frames, which state that nothing changed and which neither decoder turns into a picture; ffmpeg
drops the same packets on the same files. `00186002.avi` is the one that matters, because its 153
dropped packets are empty frames inside a scalable stream, where what an empty frame would repeat is
wavelet bands that no buffer still holds: both decoders refuse those 153 and agree on all 15,210 of the
rest. Three files in the corpus are damaged — `crashtest.avi` and `sample.avi` stop mid-frame and
`miss_congeniality_cryptedindeo5_sbcaudio.avi` is password-protected — and on all three this package and
ffmpeg give up on the same packet.

Two of the twenty-one, `cat_attack.avi` and `volcano.avi`, write their video chunks as `00iv` instead
of `00dc`, which the AVI reader in this package does not take, so neither could be read through its own
container. Both were remuxed with `ffmpeg -c:v copy`, which rewrites the container and leaves the coded
frames untouched, and the figures above include them decoded from the remux. That is a limitation of
the AVI reader and not of these decoders.

The planes and not RGB settle it, as with Indeo 2 and 3: the RGB is a display convention this package
chose, and the planes are the decode.

What refuses, by name. Indeo 4: a band selecting one of the five transforms the format numbers and
Intel never shipped — the four discrete cosine transforms and the four-by-four pass-through; a band
spelling out a scan pattern or a dequantisation matrix of its own, both of which the format reserves an
index for and no clip uses; and a clip stating a chrominance subsampling other than YVU9. Indeo 5: a
password-protected clip, whose frame data is scrambled with a key the file does not carry; a clip
stating the YV12 picture format or coding its luminance in four-by-four blocks, both defined by the
format and neither ever written by an encoder; and a band header carrying extended transform
information. Both, for malformed input: a coded block running past its last coefficient without ending,
a band whose block size disagrees with its transform or its scan, a frame carrying picture data before
any header has said how the picture divides, a block sitting past the end of its band's buffer, a tile
whose blocks account for a different number of bytes than it states, a frame predicting from a band
buffer the picture layout does not have, and an empty frame opening a stream or standing in for wavelet
bands no buffer still holds.

### Duck TrueMotion 1

Adapted from FFmpeg's `libavcodec/truemotion1.c` (LGPL-2.1-or-later), with the delta and vector
tables of `truemotion1data.h` copied value for value. None of those tables is in the stream — the
smallest frame in the corpus is empty — which is why this codec waited in `codec-investigations.md`
until a licence-compatible implementation counted as a source.

Measured over the eleven films in `samples.ffmpeg.org/V-codecs/DUCK/`: nine sixteen-bit AVIs and
QuickTime films from 288x144 to 336x168, `salsa.avi`, whose frames switch between 288 and 192 wide
part-way through, and `sonic3dblast_intro.avi`, the one twenty-four-bit film. FFmpeg is asked for its
native layout — `rgb555le`, or `bgr0` for the twenty-four-bit form — with `-noautoscale`, so that a
change of size reaches the comparison as the coded pictures rather than through a scaler, and every
coded bit is compared. 16,369 of 16,395 pictures are identical.

The other 26 are all in `sonic3dblast_intro.avi`, and the disagreement is FFmpeg's. That film has 23
frames whose compression type, 0, codes no picture. FFmpeg sizes such a frame as sixteen-bit at the
header's unhalved width, which in a twenty-four-bit film is a change of format: it drops its picture,
emits a blank one, drops it again on the next coded frame, and decodes the following inter frames onto
that blank picture until the next key frame. This decoder repeats the previous picture for a frame that
codes nothing, which is what such a frame is for. The comparison skips exactly the pictures FFmpeg
decodes onto its blank one, and requires each empty frame here to repeat the picture before it.

Two further points where the decoder does not follow the reference: where FFmpeg stops decoding a
frame part-way because the index stream has run out or an index has run off its table, keeping the
rest of the previous picture, this decoder refuses the frame; and the predictor tables are rebuilt when
the depth changes as well as when the delta set or vector table does. Neither occurs in the corpus.

The encoder is original — FFmpeg has none to adapt. It replays the decoder's walk and, at every byte
the decoder would read, tries every byte and every escape pair, keeping the one whose reconstructed
pixels come closest; each key frame is coded under all twelve delta-set and vector-table pairs and the
best kept. On a 64x48 textured gradient that gives 34.0 dB at sixteen bits and 37.8 dB at twenty-four.
FFmpeg decodes fourteen-picture clips it writes, at both depths, to exactly the pictures this decoder
does (`TrueMotion1VideoCodecTests`).

### QuickTime Animation (RLE)

Lossless, and line-based rather than block-based: a frame names the band of lines it touches and
writes them as runs, literal pixels and skips over a canvas the frames before it left behind. All of
1, 2, 4, 8, 16, 24 and 32 bits, and the greyscale depths 33, 34, 36 and 40 that are the same indices
into a ramp running from white. Thirty-two bits carries alpha and the alpha survives.

Every count in the bitstream is in coded units and not in pixels. Above eight bits a unit is a pixel;
at eight and below it is four bytes — four indices at eight bits, eight at four, sixteen at two — and
at one bit it is two bytes, which is sixteen pixels again. One bit is a different shape altogether:
each opcode carries its own skip, and the skip's top bit is what starts a line.

Twenty-two streams covering every depth ffmpeg's encoder can write were decoded here and by ffmpeg and
compared pixel for pixel on every frame, alpha included: 360 frames, all identical. The depths ffmpeg
cannot encode — one, two and four bits, eight bits through a colour table, and widths that are not a
whole number of coded units — were checked the other way round, by building streams that say a known
picture and confirming ffmpeg reads them as that picture and this reads them as ffmpeg does: another
sixty frames across fifteen streams, all identical.

What refuses: a depth the compressor does not code; an indexed depth carrying no colour table, since
the Macintosh default palettes cannot be checked against anything here and a picture drawn through a
guessed table cannot be told from one drawn through the right one; a stream that opens with a frame
touching only part of the picture; and any count that would write outside the line it is on.
### On2 VP3.1

The codec Theora was built from, and all of it: the run-length coded block flags, all eight macro
block coding modes with the eight schemes for coding the modes themselves, motion vectors from either
of two reference frames at half-pixel accuracy, the eighty built-in DCT token codebooks, DC prediction
from four weighted neighbours, the normative integer inverse DCT with its DC-only shortcut, and the
deblocking loop filter.

On2 donated VP3 to Xiph.Org, who built Theora on it, so the free and complete Theora specification is
also the specification for most of VP3 — the two share the frame layout, the transform, the
quantisation, the coding modes, the motion vector coding and the loop filter, and Appendix B of that
document writes down the tables VP3 has hard-coded where Theora carries them in a setup header. What
it does not write down is VP3's own frame header, which it says only is "substantially different".
That was derived from VP3 streams and the derivation is written out where the code parses it: the
number of bits before the coded-block flags was found by decoding whole frames at each candidate
length and keeping the one where every coded block's coefficients were accounted for, and which six
bits hold the quantisation index was settled by decoding both ways and comparing against a reference
decoder. The same goes for where the picture sits inside the coded frame when the size is not a
multiple of sixteen: the specification says the lower left, VP3 files say the upper left, and the
files win.

Seven streams and 3,182 frames — 640x480, 640x272, 480x256, 350x141, 320x240 and 280x200, the last two
of which are not a whole number of macro blocks — were decoded here and by ffmpeg and compared plane
by plane, sample by sample. Every plane of every frame is identical: not close, not on average, the
same bytes, on the 1,505th frame of a run as on the first. That is the only acceptable result, because
the loss happened in the encoder and both decoders are reading what came out of it — and because an
error of one anywhere in the transform or the loop filter is added to the next frame's error and the
one after that, growing until the next intra frame. Counting what two of the streams contain, between
them they use all eight coding modes — including the four-vector mode and both golden-frame modes —
both ways of coding a motion vector, quantisation indices between 17 and 63, and 645,877 half-pixel
predictions.

What is not implemented refuses and says so: a `VP30` stream, which is the earlier VP3.0 bitstream and
cannot be read with VP3.1's rules at any bit offset; a stream whose container states no picture size,
since VP3 carries none of its own; a stream that begins at an inter frame; a packet that ends in the
middle of a frame; a run of block flags longer than the frame has blocks; a coefficient token that
would write past the end of a block; and a frame whose tokens do not account for every coefficient of
every coded block. None of them hands back a picture. That matters more here than in most codecs,
because a frame in which nothing changed is a normal thing for a VP3 stream to contain — so a decoder
that repeated the previous frame on failure would be producing exactly what working looks like.
**Encoding writes intra and inter frames.** A group opens with a key frame and continues with eleven
inter frames, each predicted from the frame before it — read back out of a decoder this encoder drives
with its own output rather than taken from the source, so what the residual is measured against is what
the receiving decoder will hold.

Three of the encoder's choices are worth stating because each is a real property of the bitstream rather
than an internal detail.

**Codedness is decided a whole super block at a time**, and that is not only simplicity. The
block-level pass of the coded-block flags is run-coded with runs that alternate and — unlike the super
block passes — have no escape for a run longer than the table can state. Such a run cannot be split into
two of the same value, because the reader flips between them. Deciding per super block leaves that pass
empty and the question does not arise; the writer refuses an over-long short run outright rather than
emitting a stream that reads back inverted from that point on. The cost is that a super block with one
moving block in it codes all sixteen, which on a codec whose frames are mostly untouched background buys
a whole class of unwritable stream cheaply.

**Modes and motion vectors are written in their literal forms** — three bits for a mode, five bits and a
sign for a vector component. Both are ordinary VP3, selected by flags the decoder reads before either
field, and both avoid a second transcription of tables that exist here only to be read.

**A macro block whose blocks are all uncoded carries no mode at all.** The reader takes its silence as
"inter, no motion" and moves on, so writing one would put every macro block after it a codeword out of
place — and the encoder's own mode array has to agree with that silence, because the DC predictor asks
every block which reference its macro block used before it will use it as a neighbour.

The golden frame is never referenced: every inter macro block predicts from the previous frame, with or
without a vector. The modes that reach for the golden frame, the two that reuse an earlier vector and
the four-vector mode are all read and none is written.

Verification: a twenty-four frame clip crossing a group boundary is muxed and decoded by **ffmpeg** with
every frame compared, not only the first — the registry's own oracle asks for frame one, which is the key
frame, so a miscounted coded-block run, a mode written for a macro block that carries none, or a vector
in the wrong units would pass it and fail in a real player on frame two. A still scene is also required
to converge, which is what demonstrates the coded-block flags firing at all.

### On2 VP4

Converted from the `version >= 2` paths of FFmpeg's `libavcodec/vp3.c` and from `vp3dsp.c`, with every
table of `vp4data.h` and the token tables of `vp3data.h` transcribed by script, all LGPL-2.1-or-later.
It is a decoder of its own rather than a branch of the VP3.1 one above, because VP4 changes almost every
layer while keeping VP3's shape. Which blocks are coded comes as runs over every macroblock of the three
planes — fully, partly, not — with a block pattern for the partly coded ones from one of two tables the
previous pattern chooses. The eight coding modes are VP3's, but a vector is coded relative to the last
one of its kind with one of seven tables picked by that vector's size, and golden-frame vectors keep a
history of their own. The coefficients are read a block at a time in Hilbert order, with an end-of-block
run counted per coefficient position — a run ends that many later blocks at the same position, and a run
of nought ends every later one there — and the DC is predicted as it is read, from the mean of two
same-kind neighbours or the last DC of that kind. The quantiser and filter tables are VP4's own, and
there is no loop filter over the picture: a motion-compensated prediction that straddles a block edge of
its reference has that edge filtered in a copy first. The picture is held as FFmpeg holds it, bottom row
first and padded to whole macroblocks, and cropped from the top left.

The left neighbours of the DC predictor carry from the last superblock of one row into the first of the
next, which is FFmpeg's behaviour and is kept. Measured against FFmpeg's `yuv420p` planes decoded with
`-flags +bitexact`: the 364 pictures of `samples.ffmpeg.org/V-codecs/VP4/ot171_vp40.avi`, 160x112, four
key frames and every one of the eight coding modes — golden frames and four-vector macroblocks
among them — with 29,519 predictions passing through the motion-compensation filter; every one
identical. It is
the only public VP4 film.

FFmpeg has no VP4 encoder, so the encoder is the package's own. It writes a key frame every thirtieth
picture and inter frames whose macroblocks are copied, partly coded or wholly coded with VP4's "inter,
no motion vector" mode, using mode scheme 5 where that mode is one bit, the first coefficient table of
every group, each DC as its difference from VP4's prediction, and an end-of-block run of one wherever a
block stops short. It decodes each frame it writes with the decoder above to get the reference for the
next. FFmpeg decodes what it writes, in AVI and Matroska and at sizes that are and are not whole
macroblocks, to exactly this decoder's pictures.

### MS Screen 2

Converted from FFmpeg's `libavcodec/mss2.c`, `mss12.c` and `mss2dsp.c`, LGPL-2.1-or-later. The region
coder is `mss12.c` in its second version — adaptive frequency models that swap a symbol upwards when it
draws level with the one above it, a move-to-front colour cache seeded 1, 2, 4 for the inter-picture
masks, second-order contexts chosen by how many distinct colours the four neighbours hold — driven by
MS Screen 2's own arithmetic coder, which works in 24 bits a byte at a time and maps non-power-of-two
ranges piecewise, after Stuiver and Moffat. A frame may move the whole last picture by one vector, in
which case it is drawn into a fresh picture and copies and moves come from the last one; otherwise it
is drawn over the last one in place, and FFmpeg's in-place moves, row by row, are kept. The picture can
be cut into two slices with their own models, at a row the frame or the extradata states. The
run-length mode builds a Huffman code each frame from the codes it lists and the rest of the alphabet in
order; the 15-bit mode is byte-oriented runs.

The WMV9 rectangles — up to twenty a frame, or one implicit rectangle over the whole picture — are each
a Windows Media Video 9 Main profile intra picture preceded by its size in 24 bits. They are decoded by
the package's VC-1 intra decoder, taught for this the I-picture deblocking filter (8.6: every horizontal
block edge, then every vertical one, which is the order FFmpeg's trailing filter amounts to), per-frame
range reduction, and MS Screen 2's variant of the picture header, in which the frame-count bits become
the one flag that switches range reduction and resolution scaling on. A rectangle coded at half size in
both directions is doubled with `mss2dsp.c`'s interpolation, converted to RGB with its fixed-point
BT.601 matrix, and laid over the palette picture, only where the palette picture holds the mask colour
when there is one; a rectangle with nothing coded is mid-grey.

Measured against FFmpeg's `rgb24` output decoded with `-flags +bitexact`: the 1,438 pictures of
`samples.ffmpeg.org/V-codecs/MSS2` — `intro_windows.wmv`, `msn08_VBRq70_800x600.wmv`, `mss2_speech.wmv`
and `msscreencodec.wmv`, 320x240 to 800x608 — every one identical. Between them they hold 307 frames
with WMV9 rectangles, 154 of them implicit, 307 masked, up to nine rectangles a frame, 163 range-reduced
and half-resolution rectangles at quantisers 2 to 29, 375 moved frames and 220 two-slice frames. They
hold no run-length or 15-bit frames, so those are checked instead against what this encoder writes and
against hand-built 15-bit frames, which FFmpeg decodes to the same pictures. A rectangle scaled in one
direction only, which FFmpeg asks for a sample of, is refused.

FFmpeg has no MSS2 encoder, so the encoder is the package's own. It writes run-length frames: a key
frame restates the palette, and an inter frame codes only the rectangle that changed, as runs of
unchanged pixels, of the row above and of one colour, with the frame's own Huffman code. A picture of
255 colours or fewer comes back exactly; one needing a colour the palette lacks starts a new key frame,
and one of more colours is mapped to a 6x7x6 cube.

### MS ATC Screen

Converted from FFmpeg's `libavcodec/mss3.c` and `mss34dsp.c`, Konstantin Shishkov, LGPL-2.1-or-later
(rung 1); `Codecs/Msa1/SPEC.md` and the notice beside it carry the details. A packet is a 27-byte header
and a range-coded rectangle of 16x16 macroblocks, each plane's block a fill, palette/escape, DCT, Haar
or skip block. Pictures come out in their native `Yuv420P8`, so the comparison is free of any RGB
conversion.

Measured against FFmpeg's `yuv420p` output: all 232 pictures FFmpeg produces from
`samples.ffmpeg.org/V-codecs/MSA1.wmv` (1920x1200, 234 packets) are identical. Both decoders reject
packet 87 (FFmpeg: "Error decoding block 2,0"; here "invalid AC run") and then wait for the next key
frame, and the pictures after it still agree.

FFmpeg has no MSA1 encoder, so the encoder is the package's own. It writes fill, palette/escape and
skip blocks, which hold the native samples exactly. Re-encoding the first twelve pictures of
`MSA1.wmv` into AVI gives a file FFmpeg decodes to the same planes as this decoder, and those planes
equal the source's (PSNR infinite).

### MS Expression Encoder Screen (MTS2)

Sourcing rung 1: converted from FFmpeg's LGPL-2.1-or-later `libavcodec/mss4.c`
and `mss34dsp.c` (Konstantin Shishkov, 2012); fixed JPEG AC/quantisation tables
are Annex K values. See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Mts2/SPEC.md)
and the notice beside the implementation. The decoder returns native 8-bit
YUV444, with 4:2:0 DCT chroma expanded by replication. The encoder writes the
quality-100 vector subset, including escapes, skips and repeat frames, using
the shared MSB-first writer. RGB24 input is converted to BT.601 limited-range YUV.
DCT output is not written. Narrow coded rasters update only their macroblock columns;
invalid packet geometry and pictures with padded area greater than 64 Mi pixels are refused.

Constructed tests exercise odd dimensions, one-pixel and 1080p pictures, DCT
zero coefficients and DC quantisation, vector row selectors, quality-dependent literals,
ASF inter frames, narrow coded rasters and transactional truncation handling.
EncoderOracleTests compares a generated AVI to FFmpeg's native yuv444p output.
The real-film test reads ScreenCapture.xesc and sample.xesc from
https://fate-suite.ffmpeg.org/mts2/ through MTS2_SAMPLES. Against FFmpeg n9.1's
mss4 decoder (yuv444p), all 128 pictures of ScreenCapture.xesc and all 17 of
sample.xesc agree sample for sample. Ten pictures of ScreenCapture.xesc
re-encoded into AVI decode in FFmpeg identically to this decoder and equal to
the source pictures.

### Go2Meeting

Converted from FFmpeg's `libavcodec/g2meet.c` and `elsdec.c`, LGPL-2.1-or-later, with the ELS ladder,
its allowable-value table and G2M's two quantisation matrices transcribed by script. A packet is a list
of chunks — display information, tiles, cursor position and shape — painted into a frame buffer that
every packet hands out, the cursor alpha-blended over the copy and never into the buffer. ePIC tiles are
a lossless context model over the ELS binary coder: each pixel is the left or the upper neighbour, a
run along the row or along the row above, the upper-left or upper-right neighbour, a colour that has
followed the left one before in this tile, or a median-predicted colour coded in its green and two
colour differences, with every candidate turned down pushed onto a stack so later ones skip it. A
transparent colour marks where a JPEG part shows through, coded in 4:2:0 at G2M's fixed matrices for
only the 8x8 blocks that hold it. Kempf tiles are a flat colour, a palette of up to 256 entries with
deflated indices and per-row "unchanged" flags, the same with JPEG behind one palette entry, or JPEG
alone.

FFmpeg's quirks are kept where they change what is decoded. The ePIC tile is decoded into a buffer it
keeps across tiles and pictures and never clears, and the block mask for the JPEG part reads whole 8x8
blocks of it past the tile's edge, so the buffer here is kept the same way; ELS errors come back as
negative bits that some contexts take as ones; a tile that fails is left as it was, and a packet FFmpeg
refuses whole — shorter than twelve bytes, or with the wrong magic — gives no frame.

Measured against FFmpeg's `rgb24` output decoded with `-flags +bitexact`: 1,287 pictures, every one
identical, from `SarbanesOxelyReporting.wmv` (G2M2, 1280x1024, its first 381 pictures, as far as the
comparison's memory budget reaches), `101807.wmv` and `smp3.wmv` (G2M3) and `labor.wmv` (G2M4). The films,
decoded whole, hold 2,620 pure ePIC tiles and 5,177 with JPEG behind them, Kempf flat, palette and
palette-plus-JPEG tiles, and both cursor formats; the pictures of `SarbanesOxelyReporting.wmv` past
its 381st decode without a fault but are not compared. A tile of JPEG alone, in either coding, appears in none
of them. The fifth film, `g2m4.wmv`, is cut short at ten megabytes, and the package's ASF reader finds
no packet of it where FFmpeg reads up to the cut.

FFmpeg has no G2M encoder, so the encoder is the package's own. It writes `G2M4` with Kempf tiles of
64x64: the first picture states the display information and every tile, later ones only the tiles that
changed, with each unchanged row flagged so the decoder keeps it. A tile of 256 colours or fewer comes
back exactly; one of more is mapped to a 6x7x6 cube.

### Star Control II 3DO TrueMotion

The 3DO release of Star Control II plays its intro, ending and ship spins from Duck TrueMotion films
split across four files of one name, which The Ur-Quan Masters reads as an add-on: `.hdr` (a version,
1 or 3, the picture size in eight-pixel blocks and two eight-entry delta tables for luminance and
chrominance), `.tbl` (256 codebook vectors of up to seven pairs of delta indices), `.frm` (the offset
of every chunk) and `.duk` (the chunks: a sound length, a picture length, Duck's 4-bit stereo ADPCM at
22,050 Hz and the picture). The only implementations are NihAV's `na_game_tool` (GPL-3.0) and The
Ur-Quan Masters' own player (GPL-2.0), so this is rung two: the format was written up from
`na_game_tool`'s reading of it, implemented from that description, and `na_game_tool` is the oracle.

A picture is words of two RGB555 pixels. Each of its bytes names a codebook vector, read a pair of
indices at a time. In the eight-row layout (method 1) every band is two rows of words, each predicted
from the one above, the first starting from the band before's second; every four words open with a
chrominance pair, which only the first row's running sum receives, then four luminance pairs a row.
In the four-row layout (method 3) a band is one row of words with a chrominance pair every fourth.
Each band row is shown four times. Chrominance adds its deltas to red and blue of both pixels;
luminance adds half its delta to all three components of its own pixel, and in the eight-row layout
the delta's odd bit toggles the pixel's spare top bit in a running XOR, which the next addition carries
through — the arithmetic is wrapping 32-bit throughout, and the decoder keeps the spare bits so the
carries come out the same. Every picture starts from black, so every picture stands alone.

No film may be redistributed: the cutscenes exist only on the commercial 3DO disc, The Ur-Quan Masters
leaves them out of its official packs, and the one prebuilt pack is described on its own forum as of
questionable legality. The tests therefore build a seeded film of both layouts with codebook vectors
of every length up to fourteen, odd and even deltas and junk in the codebook bytes no vector uses, and
its six pictures are bit for bit — every 16-bit word, spare bits included — those `na_game_tool` 0.6.0
writes to AVI for it; their hashes are committed, and an opt-in test reruns the tool. The sound is
handed out as it is stored, under its own tag, since the package decodes no audio. The container's
writer puts that film back byte for byte — `Finish` returns the `.duk`, and the header, codebook and
chunk offsets are written beside it — so what `na_game_tool` read is also what the writer writes; it
claims no oracle in the registry only because `na_game_tool` is not one the conformance fixture can
run on CI. There is no picture encoder: nothing plays a new film of the format, and copying a film's
pictures from one set of files to another needs none.

### Sorenson Video 1

Converted from FFmpeg's `libavcodec/svq1dec.c` with its codebooks, codes and frame-size table parsed
out of `svq1_cb.h`, `svq1_vlc.h`, `svq1.c` and H.263's `h263data.c`, all LGPL-2.1-or-later. The vector
reconstruction is kept in FFmpeg's packed form — four samples in a word, odd and even bytes summed in two
16-bit lanes and clipped by a bit trick — because a lane that goes negative borrows from its neighbour,
and the result is then not always the clamped per-sample sum; every SVQ1 decoder in use computes the word
form. Output is `Yuv410P8`, a planar 4:1:0 format added to `FileFormat.Core` for it.

Measured over `samples.ffmpeg.org/V-codecs/SVQ1/` and the FATE suite's `svq1/`: eleven of twelve films,
128x72 to 800x200, 16,043 pictures, every one identical to FFmpeg's `yuv410p` planes. Three needed the
comparison to be fair rather than the decoder changed: `audi_a4.mov` is truncated, and is compared up to
the last sample its index can reach; `menace_640qt4.mov` has an edit list whose first six pictures are
decoded and not shown, by either; and `101.mov` is 600x450, whose last chrominance row no decoder writes,
because SVQ1 codes chrominance at a quarter of the picture rounded down to whole 16x16 blocks. The
twelfth, `alice_lo_m.mov`, codes its pictures under a second sample description and this package's MP4
reader reports the first; that is a demuxer gap, not a codec one.

The encoder takes FFmpeg's `encode_block` from `svq1enc.c` — one to six codebook stages and the mean
alone tried for every vector, then whether splitting it codes it more cheaply, each level's bits in a
buffer of its own because the decoder reads the tree breadth first — and puts this package's own motion
search and mode decision around it: whole-sample over ±8 then half-sample, and skip, inter or intra by
squared error plus λ times bits at λ = 8. The temporal reference counts up, so the ±128 mean swap never
applies. The reference is what the decoder makes of each packet. A 160x120 gradient comes back at 43.8
dB luma; FFmpeg decodes fourteen-picture clips it writes, in AVI and in QuickTime, to exactly this
decoder's planes. QuickTime needs a sample entry, and the MP4 writer now writes the plain visual one for
SVQ1, the first of a list of codecs whose decoders read every parameter from the frames.

### Sorenson Video 3

Converted from FFmpeg's `libavcodec/svq3.c` and the H.264 pieces it calls — `h264pred.c`'s intra
predictors, `h264_parse.c`'s mode checks, `hpeldsp.c` and `tpeldsp.c`'s motion compensation and
`h264data.c`'s tables — all LGPL-2.1-or-later, with every table transcribed by script. SVQ3 is an early
H.264 draft and keeps H.264's 4x4 block order, intra predictors, coded-block patterns and chroma DC
transform, but codes everything in interleaved exp-Golomb codes with its own run/level tables, its own
transform (13, 17 and 7 rather than H.264's 1 and 2) and dequantisation, its own intra 4x4 mode coding,
and vectors at a third of a sample with a precision chosen per macroblock. The `SEQH` atom in the
QuickTime sample description, found by searching it as FFmpeg does, states the picture size, which
precisions the stream may use, whether it has B pictures and whether it carries a watermark; a
watermarked stream's zlib logo is inflated and its CRC-16 taken as the key that unlocks four bytes at
the head of every slice.

FFmpeg's quirks are kept where they change what is decoded. A skipped P macroblock writes no vector, so
its neighbours' predictions read whatever the reused picture buffer last held there — the three
buffers rotate exactly as FFmpeg's do. A B macroblock's direct mode scales the co-located vector of the
next anchor by the picture-number distances, and the 4x4 partitions of the direct and bidirectional
modes use `hpeldsp`'s two-wide diagonal function for chrominance, which is marked "FIXME non put" in
FFmpeg and is one: the averaging pass of a 2x2 chroma block at a diagonal half-sample position replaces
the forward prediction instead of averaging with it. That was the last difference found, and it shows
only on B pictures, only in chrominance, and only in 2x2 blocks. A packet FFmpeg drops whole — an
unknown slice header byte, as `broken_sword_Large.mov` has at one point — is dropped here as well and
the stream goes on.

Measured against FFmpeg's `yuvj420p` output decoded with `-flags +bitexact` and `-fps_mode
passthrough`: 10,710 pictures, every one identical, from `samples.ffmpeg.org/V-codecs/SVQ3/`'s
`rotk_trailer_480x280.mov` (4,108, B pictures throughout), `broken_sword_Large.mov` (2,504, B
pictures, 800x600; the opt-in comparison's memory budget reaches 2,083 of them, and the rest were
compared from both decoders' raw output), `Vertical400kbit.sorenson3.mov` (1,308), `shrek2_tsr_qt_240.mov` (1,452),
`lucy_letters_to_satan_2007.mov` (1,191, watermarked), `blade_2_m480.mov` and `gl2.mov` (124 and 23,
 both truncated files read up to the cut). Two more watermarked films there, `finalfantasy_cc.mov` and
`starfox2.mov`, open with a compressed `cmov` movie header that the package's QuickTime reader does
not recognise, so their pictures never reach the decoder; that is the container's.

FFmpeg has no SVQ3 encoder, so the encoder is the package's own. It writes a low-delay stream with
whole-sample vectors only — the `SEQH` atom goes after the BITMAPINFOHEADER in AVI and Matroska — and
uses nothing that predicts from inside the picture being coded: an intra macroblock is type 33, whose
luminance and chrominance both predict from a flat 128, and an inter macroblock is a 16x16 block whose
vector is nought. With every vector nought the median prediction is nought, so a difference of nought
states it. Each macroblock is skipped, coded over the co-located reference block or coded intra by
squared error plus weighted bits, and each 8x8 luminance group and the chroma DC and AC are coded only
where they pay for themselves. The reference for the next picture is what the package's decoder makes
of the packet just written, so the two cannot drift apart. At quantiser 18 a 480x264 trailer comes
back at about 40 dB with slightly fewer bytes than the original stream spent with motion search and B
pictures.

### NewTek SpeedHQ

Converted from FFmpeg's `libavcodec/speedhqdec.c`, with the AC run-level table and its codes taken from
`speedhq.c` and MPEG-2's DC size codes from `mpeg12data.c`, all LGPL-2.1-or-later. The AC codes are
MPEG-2's Table B.15 with some codewords moved, written least-significant bit first. Fields, the four
slices per field with their 24-bit lengths, run-length and DCT alpha and the half-macroblock border
column of a width that is a multiple of eight follow the decoder one for one. The inverse transform is
FFmpeg's `simple_idct`, which this package already had for DV.

Measured against FFmpeg's planes over pictures FFmpeg's own `speedhq` encoder writes at 4:2:0, 4:2:2
and 4:4:4 — 210 pictures, every one identical — and against the Adler-32 checksums FATE records for its
progressive (`0x9bb6dc6d`, 112x64) and single-field (`0x75de4109`, 112x32) samples, which this decoder's
planes reproduce exactly.

The encoder is this package's own around FFmpeg's `encode_dc` and `encode_block` from `speedhqenc.c`:
progressive pictures, one quantiser scale for every slice (4 of the format's 1-100), each 8x8 block
through MPEG's forward transform. FFmpeg's encoder writes only the three alpha-less forms at widths that
are multiples of sixteen; this one writes all eight, the border column and both alpha codings included.
A 64x48 gradient comes back at 38.5 dB in 4:2:0, 40.5 in 4:2:2 and 41.3 in 4:4:4 (RGB PSNR); run-length
alpha comes back exactly, and so did DCT alpha on the test picture. FFmpeg decodes three-picture clips
of every form, written into AVI at widths that are and are not multiples of sixteen, to exactly this
decoder's YUV and alpha planes.

### On2 VP7

Converted from the VP7 paths of FFmpeg's `libavcodec/vp8.c` and `vp8dsp.c`, with its tables parsed out of
`vp8data.h` mechanically, all LGPL-2.1-or-later. VP7 shares VP8's boolean coder, prediction modes, six-tap
filter and coefficient tree, and those come from this package's own VP8 decoder, whose edge constants are
now parameters because VP7 puts 128 where VP8 puts 127 and 129. What is VP7's own is converted: the frame
header with its four macroblock features (read and, as by FFmpeg, not applied) and fading; the quantiser
tables; a census over twelve neighbours, scored, with the reference decoder's wrap of a column offset
across its padding column into the row before; Y2 DC prediction across inter macroblocks in sixteen-bit
arithmetic; tokens that may end after a zero; a scan order the stream can restate; left coefficient
contexts that carry from one macroblock row into the next; the transforms with their sixteen-bit
intermediate rows and DC-only shortcuts; and the loop filter, whose limits, rounding and edge order
differ from VP8's.

Measured over `samples.ffmpeg.org/V-codecs/VP7/`, the FATE suite's one VP7 film among them: eight films,
320x176 to 704x272, 17,518 pictures, every one identical to FFmpeg's `yuv420p` planes. They are all
profile 0 and use neither fades, the simple filter nor the features; 2,784 of their frames restate the
scan and 1,655 refresh the golden frame.

The encoder is this package's own, FFmpeg having none. It reconstructs with the decoder's code —
prediction, transforms, census and DC predictor — and takes the decoder's reading of each packet as its
reference; with the loop filter off, its reconstruction is the decoder's picture byte for byte in both
profiles. A key frame every twelfth picture; 16x16 and per-subblock intra modes chosen by sum of absolute
differences; one vector a macroblock, whole-sample around zero and the census's nearest then half and
quarter, against the previous or the golden frame; the golden frame refreshed every fourth interframe;
and a change of mean brightness of two levels or more coded as a fade. Quantiser 24, normal filter at
level 12. A 160x120 gradient key frame comes back at 43.2 dB luma.

FFmpeg decodes what it writes — both profiles, both filters, fine and coarse quantisers, an odd size,
fades — to exactly this decoder's pictures, with one exception that is FFmpeg's: when a frame fades a
previous frame the golden frame is not, `vp7_fade_frame` fades that buffer in place, and that buffer is
the picture it has just returned. Whether its caller sees the faded or the unfaded copy is then a race —
three runs of the same `ffmpeg` command over the same file gave two different outputs. The pictures it
predicts from are right either way, so the comparison skips only the pictures that race.

### On2 VP6

Converted from FFmpeg's `libavcodec/vp6.c` and `vp56.c` with the DSP they lean on — `vp6dsp.c`,
VP3's IDCT and loop filter, H.264's bilinear chroma filter and `huffman.c`'s tree builder — all
LGPL-2.1-or-later; the VP6 tables were parsed mechanically out of `vp6data.h`, and the tables VP6
shares with VP5 are the VP5 decoder's. `codec-investigations.md` records how far a decoder built from
On2's published specification got; converted from FFmpeg, it follows every film.

Measured over thirteen films: `samples.ffmpeg.org/V-codecs/VP6/` (VP60 and VP61 `predator2`, VP61
`vid.avi` and `Xmen-avc-500`, VP62 `harry3-40` and `wagner-700`, and the Huffman-coded VP6F
`backcountry_bombshells`, of which the first 2,439 pictures are compared to keep the decode under
.NET's two-gigabyte file limit) and the FATE suite's `vp6/interlaced32x32`, `interlaced32x64` and
`flash-vp6/clip1024` and `300x180-Scr-f8-056alpha`. FFmpeg is asked for `yuv420p`, or `yuva420p` for
VP6A, at each picture's own size, and the planes are compared byte for byte: all 15,194 pictures are
identical. That covers the bottom-up AVI form and the top-down Flash form, sub-versions 0 to 8, field-
coded macroblocks, both coefficient codings, the separate partition, the bicubic filter sets with the
variance and vector-length switch, and the alpha bitstream. The NSV sample `size_change.nsv` is not
read because this package has no NSV demuxer (a missing-format issue of its own).

Two choices differ from FFmpeg where FFmpeg patches over damage: a frame whose coefficient data runs
out is refused rather than concealed with copied macroblocks, and an inter frame with no reference
picture is refused rather than decoded onto a blank one. Neither occurs in the corpus.

The encoder is original. It writes a single range-coded partition with the default models, bilinear
filtering and no loop filter: intra key frames every twelfth picture, and inter frames whose
macroblocks are copied, moved by a whole-sample vector from a ±8-sample search — named by the
neighbour that already carries it where one does — or intra-coded, by whichever leaves the least error.
Its residuals are coded against the prediction the decoder will form, obtained from the decoder
itself, and its reference is the decoder's reconstruction of what it has just written. A 48x32 textured
gradient comes back at 35.8 dB at quantiser 56. FFmpeg decodes fourteen-picture clips it writes as
VP6F and VP6A in FLV and as VP60 and VP62 in AVI to exactly the planes this decoder produces
(`Vp6VideoCodecTests`).

FLV carries a VP6 frame's crop byte between the tag header and the bitstream. The FLV reader now hands
it over as the packet's container data rather than as the first byte of the frame, as FFmpeg's FLV
demuxer moves it into extradata, and the writer puts it back.

### On2 VP5

**Encoder.** A managed inverse of the existing FFmpeg-derived decoder (LGPL-2.1-or-later, existing attribution), reusing the VP3 forward transform, VP9 bool writer and shared VP5 probability and reconstruction logic. Version 5 headers, fixed q=0–63, periodic or all-intra keyframes, previous/golden references, explicit and candidate vectors, four-vector prediction and optional adaptive field coding. See `Codecs/Vp5/ENCODING.md` for the coding contract and refused geometry/header features. FFmpeg decodes the encoder's AVI to exactly the managed decoder's native planes, for progressive and field-coded constructed sequences and for 36 pictures of FFmpeg's `testsrc2` (176x144, three key pictures); on that clip q=20 gives 33.27 dB luma PSNR against the source in 46350 bytes. The decoder refactor in this change decodes the public potter512-400.avi (2084 pictures) and vp5_interlace.avi (2395 pictures) byte-identically to the decoder before it. Individual mode selection is checked by the constructed tests, not against another encoder.


VP5 (`VP50`) is the step between VP3 and VP6: VP3's 4:2:0 block structure and VP3's 8x8 integer
inverse transform, with an arithmetic coder and a context-conditioned coefficient model where VP3 had
Huffman tables. All of it is decoded — intra and predicted pictures, all ten macroblock modes across
the previous and the golden reference, one vector or four, half-sample luminance and quarter-sample
chrominance motion, the prediction-time edge filter, direct-current prediction from up to four
neighbours, and interlaced field-coded macroblocks.

**Where the implementation came from, and why that rung.** It is a conversion of FFmpeg's `vp5.c`,
`vp56.c`, `vp5dsp.c`, `vp3dsp.c`, `vp56data.c`, `vp5data.h` and `vpx_rac.h`, which are
LGPL-2.1-or-later and so absorbable by this package's LGPL-3.0-or-later; the notice beside the source
records it. That is the first rung of the sourcing ladder and there is no rung above it to take here.
On2 published a VP6 bitstream specification and never published a VP5 one, and the community
description of VP5 covers its range coder and its frame header and stops. FFmpeg's decoder is
therefore not a convenient second opinion about VP5 — it is the only complete account of the format
that exists, and every VP5 file in circulation has been checked against it and against nothing else.

That is worth saying plainly beside [the investigation of VP6](codec-investigations.md), which failed.
That attempt was a clean-room reimplementation from On2's own document and it desynchronised inside
the first coefficient block; the note it left says VP5 is behind the same wall. It is behind the same
wall only for that method. Nothing about the wall moved: the ladder's first rung was taken instead of
its third, which is what the ladder says to do when the first rung is available, and VP5's is.

**Two things the reference does that look like mistakes and are not.** The transform here is not the
one in `Vp3InverseDct`, which is the Theora specification's normative form and truncates a sum to
sixteen bits before each multiplication by the C4 constant. FFmpeg's does not, and the two differ
wherever an intermediate overflows. Since VP5 has no normative text, what real files decode as is
FFmpeg's arithmetic, and that is what is implemented. Separately, a field-coded macroblock's
chrominance blocks are read out of the prediction window at a different depth from its luminance
blocks — four rows in rather than two — which has no evident reason behind it and is kept because
removing it makes real interlaced files decode wrongly. Both are stated in the source at the point
they bite.

**What it was measured against.** ffmpeg has a VP5 decoder and no VP5 encoder, so the comparison is
over real files rather than over a round trip: `potter512-400.avi` (512x304, 2,084 frames, thirty-four key
frames) and `vp5_interlace.avi` (352x576, 2,395 frames, thirty-nine key frames, interlaced) from
`samples.mplayerhq.hu/V-codecs/VP5/`, which between them are every VP5 file published in a container
this package reads — the rest of that directory is six raw `.vp5` elementary streams and one Nullsoft
NSV file, neither of which has a reader here. Both were decoded here and by ffmpeg and compared plane by plane, sample by
sample. **Every plane of every frame of both files is identical** — not close, not on average, the
same bytes, on the 2,000th frame of a run as on the first. That is the only acceptable result, because
the loss happened in an encoder neither decoder has, and because an error of one anywhere in the
transform, the prediction or the edge filter is added to the next frame's error and the one after
that until the next key frame.

Counting what those two files contain says how much of the format that measurement actually reached.
Between them they use **all ten macroblock modes** — including the four-vector mode and all four that
predict from the golden picture, the rarest of which occurs 1,776 times — both ways of starting the
macroblock-type statistics, all six coefficient magnitude classes, quantisers from 7 to 63, and
792,335 field-coded macroblocks. Nothing in the decoder is reached only by a path no file takes.

Three cuts of those two files are committed beside the tests with ffmpeg's own `framemd5` output, so
the claim runs on a machine that has no ffmpeg and no network: sixty frames off one key frame, which
is the shape that catches a prediction loop drifting; twenty-five frames carrying three key frames,
which exercises the entropy-model reset and the golden-picture replacement; and ten interlaced frames,
which is the only way the field-coded path can be measured at all. Where ffmpeg is present the tool
is also asked directly, so the committed digests cannot quietly become a record of this decoder
agreeing with its own past mistake. The comparison is on the sample planes and never on RGB: the RGB
is a display convention this package chose — it interpolates chrominance where ffmpeg repeats it — so
an RGB difference measures the convention and not the decode.

The interlaced path was checked the same way a reviewer would want it checked: disabling it makes
every frame of the interlaced file wrong, and moving the chrominance window depth from four to two
makes 2,400 samples a frame wrong. Neither is a path that quietly does nothing.

**What is refused, by name, rather than guessed at.** A packet with no bytes; a stream that begins at
an inter frame, since there is nothing to predict from; a key frame stating a picture with no area; a
key frame stating a display size that does not fit inside its coded size; a bitstream version outside
the defined zero to five; and a frame whose coefficient data runs out before its macroblocks do. That
last one matters more than it looks. A range coder answers every question it is asked whether or not
anything is left to answer with, so a truncated VP5 frame does not announce itself — it produces a
picture. Nothing separates that picture from a real one except the count of how far past the end the
coder has read, which is why the count is kept and why it is checked once a macroblock.

### Apple Video (RPZA)

A vector quantizer over 4x4 blocks of 15-bit RGB colour, also called Road Pizza, and QuickTime's own
alternative to Microsoft Video 1: the same one-colour, several-colour and skip shape of coding, over
blocks read left to right and top to bottom rather than Microsoft's bottom-up bitmap order. A block is
one colour; a quad of colours, two given by the stream and two built from them by a fixed blend,
chosen per pixel by a two-bit index; or, one block at a time only, that same quad built inline or
sixteen colours with nothing shared between them. A run of blocks under one opcode shares one set of
colours and reads its own index bytes per block, which is what makes a flat run cheap without
changing which opcode reads it.

Two things measurement decided rather than the format's own documentation, both in the "special"
opcode — the one whose first byte doubles as a colour rather than naming an operation. Which of its
two variants a block uses is not decided by that colour's own low byte, tempting as that reading is;
it is decided by the byte after it, which is also the first byte either variant goes on to read
regardless of which one it turns out to be. Reading the choice off the wrong byte still produces a
picture — every byte after it is still there to be read as something — so this was only caught by
comparing decoded pixels against ffmpeg's, where a real chunk's second block came back as nine
scattered colours in a block that should hold one. And a standard opcode names four code points; the
format's documentation describes three and calls the fourth, 0xE0, unused. A real chunk from Apple's
own QuickTime encoder uses it seven times in one keyframe, and every block it names decodes correctly
against ffmpeg when read as a second spelling of skip.

Eight streams — QuickTime and AVI, geometry that is and is not a whole number of blocks in either
direction, 60x64 up to 574x252 — were decoded here and by ffmpeg and compared pixel for pixel on every
frame: 924 frames, all identical, RGB-native so there is no chroma-siting convention to disagree about.
The coding is lossy at the encoder and exact at the decoder — every colour a chunk paints with is
either read from the stream or built from two others by an integer formula the format states in full
— so there is nothing here for a decoder to round, and none of the 924 frames differ by so much as one
level.

What refuses: a chunk shorter than its four-byte header, a standard opcode's run reaching past the
last block, and a chunk that stops before every block is accounted for. A skip opcode is not refused
on the very first frame — the canvas a freshly built decoder starts with is black, which is exactly
the picture a skip paints when nothing has been decoded yet, so an encoder using one there is stating
a black block rather than pointing at a frame that does not exist.

**Writing it.** The encoder is FFmpeg's `libavcodec/rpzaenc.c` carried across — LGPL-2.1-or-later, so
this package can absorb it, with the attribution beside the code — at the thresholds that file
defaults to. It writes three of the format's four codings: a run of skipped blocks, a run of one
colour, and a block stating all sixteen of its pixels, chosen in the reference's own order. A run
stops at thirty-two blocks, which is all its opcode's count bits can say, and at the end of a block
row.

The fourth coding, the four-colour block, is read and written by nothing here, and that is a decision
rather than an unfinished corner. The reference's own path for it never runs at the reference's own
thresholds: six lavfi sources over eighteen frames, and separately every frame of twenty-one real
streams, coded without a single four-colour block between them. Forcing it with a raised threshold
shows why that went unnoticed. The path indexes its colour triple the way the bitstream numbers
channels, blue first, and hands it to a packer that reads the same triple red first, so the block it
writes carries red and blue exchanged; and it clips the two endpoints of its least-squares fit to
eight bits before shifting them into a five-bit field, which measures as a channel error of 31 out of
31. A block that would have been coded that way is written as sixteen colours instead, which is exact
and costs twenty-four bytes more. Reinventing the coding was not attempted either: a four-colour
block wants a quantiser, and choosing one is a decision with no evidence behind it.

What that leaves is a loss with a bound rather than an average. Eight-bit colour is rounded to the
five bits the format stores, and after that a pixel moves at most one level further: a sixteen-colour
block states every pixel exactly, a skip is written only where every pixel still equals what was coded
there before, and a one-colour run stays open only while every pixel of it is within one of the run's
own average. Nothing accumulates over a stream, since a skip is exact by construction.

Both directions were measured against ffmpeg, which has an `rpza` encoder as well as an `rpza`
decoder, and in RGB555 rather than RGB — comparing RGB would compare two colour conversions as much
as two codecs. ffmpeg is fed and read as `rgb555le` raw video so that swscale never runs, and the
five-bit values are widened and narrowed here by bit replication, which is exactly invertible; bit 15
is masked off on both sides, being no part of any channel. First the reader was calibrated on files
neither side wrote: twenty-one real streams — the eight at `samples.ffmpeg.org/V-codecs/RPZA` and the
thirteen in its `odd_sizes/` directory, 3,830 frames and 108,728,920 pixels, 60x64 up to 574x252 —
decode identically here and in ffmpeg, not one pixel apart. Then the same pictures were re-coded by
both encoders, and this one writes byte for byte what ffmpeg's writes: all 3,830 frames of those
streams, 42,032,609 bytes, and 149 further frames of thirteen clips ffmpeg generated, geometry that is
and is not a whole number of blocks and down to four pixels wide included. ffmpeg's decode of what
this encoder writes is identical to this package's decode of it on every one of those pixels, and
against the pictures handed in no channel of any pixel moved by more than one level of thirty-two.
### Apple Graphics (SMC)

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
### VP8

The encoder is intentionally all-intra. Every input picture is written as a version-0 key frame at quality 75 through the image package's existing VP8 encoder, so packets carry no dependency on earlier reference frames. That spends compression ratio to keep the bitstream implementation in one place. The video adapter is separately exercised through the registry's FFmpeg oracle, which muxes three packets and asks FFmpeg to decode a frame back at the stated geometry.

The codec WebM was built around, and all of it: the boolean entropy decoder, segmentation, both loop
filters, up to eight token partitions, all fourteen intra prediction modes, prediction from any of
the three reference frames with the six-tap and bilinear sub-pixel filters, and the probability state
that carries from one frame to the next. A frame the stream asks not to be shown — an alternate
reference built from several frames at once — is decoded, kept as a reference, and not handed back.

Fifty-three encoded streams and six built by hand — 3,189 coded frames, 3,116 of them shown — were
compared with ffmpeg's decode of the same bitstreams plane by plane and sample by sample. Every plane
of every frame is identical: not close, not on average, the same bytes. That is the only acceptable
result, because the loss happened in the encoder and both decoders are reading what came out of it —
and because an error in prediction or in the loop filter shows up as a small difference everywhere
that grows with every frame until the next key frame.

The streams cover both filters, sharpness zero to seven, all four bitstream versions, one to eight
token partitions, segmentation, hidden reference frames, motion vector sign bias, every split
partitioning, every subblock mode, every range token, and picture sizes from 16x16 to 1280x720
including sizes that are not a whole number of macroblocks. The reference-buffer copies and the
segment-based filter levels, which no encoder here will emit, were reached with hand-written frame
headers — decoded by ffmpeg as well, so agreement is still the measurement.

What is not implemented refuses and says so: a bitstream version RFC 6386 reserves, a key frame that
sets the reserved colour space or clamping fields, a stream that begins at an interframe, a truncated
packet, and a partition table that does not fit in one.

### VP9, profile 0

Profile 0 — eight bits a sample at 4:2:0 — and all of it: superframes, the uncompressed and
compressed headers, the four frame contexts and the probability updates they carry, tiles in both
directions, the recursive superblock partition from 64x64 down to 4x4, the motion vector reference
scan, the coefficient tokens with a scan order per transform type, the cosine transform at four sizes
and the sine transform at three, the lossless Walsh-Hadamard transform, all ten intra prediction modes
at four block sizes, eight-tap inter prediction with reference frame scaling and compound prediction,
the loop filter, and the backward probability adaptation — which needs every syntax element the frame
contained counted, in the context it was read in.

Profiles 1, 2 and 3 are refused by name rather than half-decoded. They carry chrominance at 4:2:2,
4:4:0 or 4:4:4, or ten and twelve bits a sample, and the transforms, the prediction and the loop
filter all change shape for those. Profile 0 is what WebM overwhelmingly carries, and this decodes an
eight-bit 4:2:0 stream completely or not at all.

Ninety-two encoded streams and twenty-two built by hand — 6,196 decoded frames — were decoded here, by
ffmpeg and by libvpx, and compared plane by plane and sample by sample. Every plane of every frame is
identical in all three: not close, not on average, the same bytes. VP9's inverse transforms are
specified down to the rounding of every intermediate, so that is the only acceptable result — and it
is the measurement that matters, because a mistake in the loop filter, in prediction or in the
probability adaptation shows up as a small difference that grows with every frame until the next key
frame. The one thing the adaptation is measured by is the frames *after* the ones it ran on: a frame
whose counts were wrong still decodes perfectly, and its successor is noise.

The encoded streams cover picture sizes from 2x2 to 1920x1080 including sizes that are a whole number
of neither superblocks nor blocks, one to four tile columns and one to four tile rows, lossless
frames, every intra and inter prediction mode, every transform size and type, every coefficient token
including the largest category, alternate reference frames and the superframes and repeated-frame
headers that come with them, compound prediction, segmentation, error resilient and frame parallel
frames, all four frame contexts, and reference frame scaling — libvpx resampling mid-sequence under a
starved buffer, so that later frames predict from references of a different size. The syntax libvpx
has but never chooses — intra-only frames, the frame context resets, segmentation stating absolute
values, the per-segment filter level and the per-reference filter adjustments — was reached with
hand-written frames, decoded by ffmpeg and libvpx as well, so agreement is still the measurement.

Two paths are implemented from the specification and reached by neither: a frame stating that *every*
inter block is compound rather than letting each block choose, and the segment feature that names a
block's reference frame. No encoder emits either, and neither can be reached from an intra frame.

What is not implemented refuses and says so: a profile other than 0, an sRGB colour space a profile 0
stream cannot carry, a missing frame marker or sync code, a compressed header or tile that does not
fit in the packet, a superframe index stating more than the chunk holds, a frame that shows a
reference slot nothing has written, and a reference too far from the current frame's size to be
scaled. There is no `catch` anywhere that hands back a blank frame or repeats the last one — which
matters more here than for most codecs, because a repeated frame is exactly what a still passage of a
film looks like.

### H.263 and Sorenson Spark

Baseline ITU-T H.263: the picture, group of blocks, macroblock and block layers, intra and predicted
pictures, one motion vector per macroblock at half-pixel resolution with the median predictor of
clause 6.1.1, and the inverse quantisation of 6.2.1. Group headers are optional in the bitstream and
whether each one was present is remembered, because the prediction rules treat the macroblocks above
a group as unavailable only when that group opened with a header of its own.

Sorenson Spark — what Flash Video calls `FLV1` — is the same codec from the group of blocks layer
down and a different bitstream above it, so it shares everything here but the picture header. Its
three real differences are all in the decoder by name: it states its own picture size rather than
naming one of five formats, it has no group of blocks layer at all, and a stream of version 1 puts a
bit in front of the coefficient escape choosing between a seven-bit and an eleven-bit level. A
Sorenson picture may also be disposable — predicted, shown, and never predicted from — which is kept
rather than ignored, because keeping it as a reference would put every picture after it one
prediction out of step.

Thirty encoded streams, seven hundred and forty-three frames, were compared with ffmpeg's decode of
the same bitstreams **plane by plane** and sample by sample — sizes from 100x60 to 704x576, quantisers
1 to 31, groups of pictures from one frame to fifty, and streams with and without group headers.
Plane by plane and not in RGB, because turning 4:2:0 samples into RGB is a display convention rather
than part of the decode and the two conventions differ: this library interpolates the chrominance
planes back up and ffmpeg repeats each sample across its square, which on a picture of hard colour
edges puts nearly half the samples of every frame tens of levels apart while the decoded samples are
identical. Feeding ffmpeg's own decoded planes through the conversion here reproduces that difference
exactly, with no decoder of ours involved, and the same comparison does the same thing to the MPEG-1
decoder above.
Twenty-one of the thirty match sample for sample on every frame against ffmpeg's floating-point
inverse transform; the rest differ in at most about forty samples of a frame out of thirty-eight
thousand, always by exactly one level, and the difference stays at one level across fifty frames with
no intra picture to reset it. That residual is the transform's, which H.263 Annex A specifies as an
accuracy bound rather than as an algorithm; ffmpeg's own two transforms differ from each other by an
order of magnitude more on the same streams.

#### H.263+ custom picture formats

The extended picture header of clause 5.1.4 is read in the one shape that is self-contained:
UFEP=001, which carries the whole optional part in every picture. UFEP=000 says "the modes are the
ones the last picture stated", and honouring it means carrying coding-mode state across packet
boundaries; that is refused by name rather than guessed at, because a packet whose modes were set by
a packet that never arrived decodes to something plausible and wrong.

Source format 110 is the custom one. CPFMT states the width in units of four pixels and the height
as a picture height indication, also in fours, and the parser holds PHI to the 1..288 the
Recommendation gives it — a stream stating 289 asks for 1156 lines, which is past the format's own
maximum, and is refused rather than allocated. A pixel aspect ratio of 15 adds EPAR, whose two
components must both be non-zero and relatively prime; a ratio of 0 or 6 through 14 is reserved and
refused.

A custom size need not be a whole number of macroblocks, and the ones that are not are the reason
this is more than a different width. The picture is *coded* as the next complete macroblock grid —
180x100 is coded as 192x112, twelve by seven macroblocks — and cropped only when it is handed out.
The rows and columns past the edge are coded, transmitted and reconstructed like any others, and a
later picture's motion vector may point into them, so they are kept in the reference and dropped at
display. The writer fills them by repeating the nearest real edge sample, which is what makes those
macroblocks cheap rather than noise.

What the custom-format work does not cover, and says so where the bit is read, is the custom picture
*clock* frequency: CPCFC and the extended temporal reference that goes with it are refused by name.
The number of GOB rows a custom picture gets follows the height rather than a format name — one row
per group up to 400 lines, two to 800, four above — which is clause 5.1.4.6's rule and not an
invention.

#### Annex O temporal B-pictures

B-pictures are the temporal half of Annex O and are off unless asked for: the writer stays I/P and
one packet per input picture until a count of B-pictures between references is set, which must
happen before the first picture because changing it later would change what the pictures already
buffered mean. Asked for, the writer buffers display order, sends the future anchor ahead of the
pictures that display before it, and records the difference in the packet's presentation and decode
timestamps the way the MPEG-1 writer here already does. A B-picture is an enhancement-layer picture
that nothing predicts from, so it never enters the reference chain and its error cannot accumulate.
The decoder holds a reference whose timestamps say it was decoded early and releases it when the
next reference arrives, so a container that carries both timestamps gets display order back; a bare
elementary stream, which gives a packet-at-a-time interface no warning that B-pictures are coming,
gets coding order with every picture still correctly predicted.

All five prediction types of Table O.1 are decoded — direct, forward, backward, bidirectional and
intra — with the separate forward and backward vector predictor fields of O.5, in which a neighbour
that carries no vector in the direction being predicted contributes zero and a direct macroblock's
derived vectors feed neither field. COD=1 in a B-picture is not "copy the reference" but direct mode
with no coefficients (O.4.1), and direct mode scales the vector of the co-located macroblock of the
*temporally subsequent* reference, which is why a reconstructed picture carries its motion field
beside its samples rather than leaving it in the picture decoder that read it. The temporal distances
are taken modulo 256, so a group that straddles a temporal-reference wraparound scales by the same
numbers as one that does not.

The writer uses less of that table than the decoder reads: every B macroblock it writes is an
explicit bidirectional one with zero transmitted vectors, coding its residual against the average of
the two co-located anchors. That is conformant Annex O and costs compression rather than
interoperability — direct mode would tie a B macroblock to the future anchor's motion field, which is
a rate decision. Forward-only, backward-only and non-zero-vector bidirectional macroblocks are
therefore decoder-side only, and are measured as such: a B-picture whose macroblocks cycle through
forward, backward and bidirectional prediction with non-zero vectors is built by hand in the test
suite and handed to ffmpeg, whose reconstruction of the forward and backward ones — which average
nothing and code nothing — is identical to this decoder's on every sample.

#### Where ffmpeg and the Recommendation disagree

Clause O.4 is explicit about the bidirectional average: "the prediction pixel values are calculated
by averaging the forward and backward prediction pixels. The average is calculated by dividing the
sum of the two predictions by two (division by truncation)" — the same wording Annex M uses for
Improved PB-frames. ffmpeg predicts those macroblocks through the MPEG-style averaging it shares
across its codecs, which carries a rounding term, so wherever the two predictions sum to an odd
number ffmpeg's sample is one level higher than the Recommendation's. On a 176x144 clip that is
between 1900 and 2500 samples of every bidirectional picture, every one of them high by one and none
low, against an intra and a predicted picture of the same clip that match ffmpeg on every sample.

The normative text wins, so the truncation stays and the disagreement is recorded here instead. The
test that pins it down chooses its two references so that the predictions sum to an odd number and
asserts that they do, because with an even sum truncating and rounding give the same answer and the
test would be measuring nothing — which is what it had been doing.

What is not implemented refuses and says so, naming the annex and the field. From baseline PTYPE:
continuous presence multipoint (Annex C), unrestricted motion vectors (Annex D), arithmetic coding
(Annex E), advanced prediction and its four vectors per macroblock (Annex F), PB-frames (Annex G),
and the escape level Annex T reserves. From PLUSPTYPE, each named where its bit is read: UFEP=000,
the custom picture clock, Annexes D, E, F, I, J, K, N, P, Q, R, S and T, continuous presence
multipoint, Improved PB-frames (Annex M), and Annex O's spatial and SNR scalability — EI and EP
pictures — of which only the temporal B-picture half is implemented.

### Intel H.263 (I263)

Rung 1: the Intel header is adapted from FFmpeg's LGPL-2.1-or-later
`libavcodec/intelh263dec.c`, cross-checked against the MultimediaWiki I263 description.
The macroblock decoder and encoder are the existing H.263 engines, including their vector
prediction and transform. Extended dimensions and PAR fields are consumed before quantisation;
the native cropped 4:2:0 planes are returned. The writer emits ordinary I/P macroblocks and
the Intel extension for custom dimensions. AVI and Matroska already carry arbitrary VFW tags.
The detailed contract and refusals are in [I263.md](Codecs/H263/I263.md).

No corpus measurement or performance measurement has been completed. The constructed fixtures
exercise the registered codec; the AVI oracle test checks all three frames for each size
with an eight-level bound for quantised flat residuals. The real-film oracle test is opt-in via
`I263_SAMPLES`, and uses a two-level tolerance for the H.263 inverse transform.
Combined and extended PB payloads reconstruct B using the Annex G temporal scaling, Table 6 quantiser and intra-macroblock backward prediction bounds, or the older Intel Annex M forward-only mode. Native display yields B then P at the eight-byte display packet (or flush). A reference-only decoder is used for FFmpeg's P-only output. B reconstruction has constructed tests but no independent sample oracle. Annex J uses the existing WMV2 filter with per-macroblock quantisers. The older Intel Annex J description differs from FFmpeg's filter, so the selected behaviour is explicitly FFmpeg's; real files remain unmeasured.

### RealVideo 1

RealVideo 1 is ITU-T H.263 from the macroblock layer down with a different picture header on top, so
it is the H.263 decoder above with its own header reader and its own idea of where a picture begins
and ends. Nothing of the block layer is written twice.

What the header replaces: H.263 states the picture size as one of five named formats, where RealVideo
carries none at all and takes it from the container — a stream whose container lost the size is one
nothing can decode. H.263 codes a picture as one run of macroblocks broken by optional group headers,
where RealVideo cuts a picture into independently coded runs, each restating the picture's type and
quantiser and naming the macroblock it begins at and the number it carries, and sends each run in its
own packet so that losing one costs part of a picture rather than all of it. And H.263 keeps its
vectors inside the picture unless Annex D is signalled, where RealVideo always lets them point
outside it and reads the edge sample — there is no bit to turn that off with.

The runs carry no start code and the padding between them is not fixed, so where each begins is taken
from `CodedPacket.FragmentOffsets` rather than searched for. That is the seam working: the container
knows where it cut because it did the cutting, the decoder needs it and cannot recover it, and neither
has to know anything else about the other.

**Measured.** Twenty-seven encoded streams, 238 frames, compared with ffmpeg plane by plane and frame
by frame — 96x64 to 352x288, quantisers 2 to 31, intra-only and groups of pictures up to fifty.
Against `-idct faani`, **235 of 238 frames are identical sample for sample**; the other three differ
in five samples between them, always by one level. Against ffmpeg's default integer transform, 87 197
samples of 24 million differ at a maximum of two levels — the same size as the difference between
ffmpeg's own two transforms, which is the residual H.263 Annex A exists to allow.

**What it refuses, by name.** RealVideo 2, 3 and 4 are not accepted at all rather than accepted and
then failed, so a caller asking whether anything reads an `RV40` stream is told no once. Within
RealVideo 1 only revision 0 of the bitstream — version word `0x10000000`, which is what ffmpeg's own
encoder writes — is implemented; the recordings on the sample servers state `0x10001000` and
`0x10003001`, and those are a different bitstream below the picture header rather than the same one
shifted, since no offset into one of their pictures decodes even three macroblocks with the H.263
tables. A first run that leaves its macroblock position out is refused for the same reason: no
measured stream does it, so the shape of such a header is unverified, and reading it wrongly would
produce noise shaped like a picture instead of an error. A PB-frame is refused where it is signalled.

**Encoding writes intra and predicted pictures.** The shape is the one MPEG-1 and H.261 use here —
groups of twelve, prediction taken from a decoder this encoder drives with its own output rather than
from the source, a whole-pixel search whose incumbent is the zero vector so a background macroblock
can reach the state that lets it go untransmitted — but two things in the macroblock layer are H.263's
alone and are where a writer built from the MPEG one would go wrong.

The first is the vector predictor. Clause 6.1.1 predicts from the **median of three neighbours** —
left, above, above-right, with substitutions at the edges applied in the Recommendation's own order —
and not from the previous macroblock's vector. The predictor a decoder forms therefore depends on
macroblocks a whole row apart, so an encoder keeping a running vector of its own would agree with the
decoder about the first macroblock of a picture and about nothing after it. The rule is read here in
the same order it is read there, which is what makes the first macroblock predict from zero instead of
from whatever the arrays happen to hold.

The second is CBPY, which **states the complement of an inter macroblock's luminance pattern** and the
plain value of an intra one's. Writing it uncomplemented names exactly the blocks that were coded as
pure prediction: a picture, and the wrong one. Alongside it, COD (5.3.1) is the bit that makes a
predicted picture cheap at all — set, and the macroblock is not transmitted, is the co-located
macroblock of the reference, and counts as a zero vector for every later predictor.

Vectors are whole-pixel in luminance and so land between chrominance samples half the time, where the
prediction is formed by the decoder's own interpolation rather than rounded to the nearer sample; the
search is kept inside the -16 to 15.5 whole pixels the baseline allows, because each Table 14 code
stands for two differences sixty-four half-pixels apart and a vector beyond the range comes back as
the other member of the pair.

Verification runs outward: a twenty-four frame clip crossing a group boundary is written out and
decoded by **ffmpeg**, every frame compared rather than only the first — the registry's own oracle asks
for frame one, which in a group is the intra picture, so a vector coded against the wrong predictor, a
CBPY written uncomplemented or a misplaced COD bit would pass it and fail in a real player on frame
two. A still scene is also required to converge, which is what actually demonstrates COD firing.

### H.264 / AVC

I and P slices of the Baseline and Constrained Baseline profiles, and every Main or High profile
stream that happens to be coded without the tools those profiles add. That is: CAVLC, 4:2:0, 8-bit
samples, progressive frames, one slice group, the 4x4 transform and flat quantiser matrices. Within
it, everything — the nine Intra_4x4 modes, Intra_16x16 and chroma prediction, `I_PCM`, all four
macroblock partitionings and all four sub-macroblock partitionings, multiple reference frames with
list reordering, quarter-sample motion with the six-tap luma filter and bilinear chroma, constrained
intra prediction, and the deblocking filter with per-slice offsets and both disable modes.

Both delivery forms, because H.264 has two. A transport stream, a program stream and a bare `.264`
carry NAL units separated by start codes; MP4, Matroska and FLV carry each unit behind its length,
with the parameter sets in an `AVCDecoderConfigurationRecord` in the container's header. Which form a
stream is in is decided from whether that record is present rather than guessed at each packet, and
the same content in either form decodes to identical frames.

Forty-six encoded streams were compared with ffmpeg's decode of the same bitstream, plane by plane
and frame by frame, and **every sample of every frame is identical** — across quantisers 1 to 51,
picture sizes from 16x16 to 640x480 including one whose size is not a whole number of macroblocks and
is therefore cropped, one to eight reference frames, one to nine slices a picture, deblocking off and
at both offset extremes, constant quantiser and two rate-controlled modes, intra refresh, a High
profile stream that uses none of the High profile tools, and the same content through all five
containers. Four of them are a single intra picture followed by 125 to 200 predicted ones, which is
the shape in which a small error compounds: the difference stays at zero for the whole chain. H.264
specifies its inverse transform as exact integer arithmetic rather than as a formula with an accuracy
bound, so exact equality is the right bar here, unlike MPEG-1 above.

Three things no encoder in ordinary use emits are covered by built streams instead, because a
comparison cannot reach what nothing produces: `I_PCM` macroblocks, reference picture list
reordering, and marking a reference unused part way through a sequence.

What is not implemented refuses by name and cites the clause: CABAC, B slices, SP and SI slices, the
8x8 transform and scaling matrices, 4:2:2, 4:4:4 and monochrome, sample depths above eight, field
pictures and MBAFF, flexible macroblock ordering, weighted prediction, long-term references, slice
data partitioning, redundant coded pictures, and the scalable and multiview extensions.

### HuffYUV and FFVHUFF

Lossless and intra only: no transform, no quantiser. A sample is predicted from its neighbours — from
the left, by gradient, or by the median of the two and the plane through them — and the difference is
Huffman coded with one table a plane.

Two things about it are easy to get wrong and both are load-bearing. **The bits are in little-endian
words**, so every four bytes of a frame have to be turned round before any of it decodes; the raw
first pixel arriving as alpha, red, green, blue is that swap showing through. And **the Huffman codes
are handed out from the longest length down**, not the shortest up, so the canonical assignment a
reader reaches for first decodes nothing.

Three header forms, and which one a file uses is not its four-character code — `HFYU` and `FFVH` both
write all three. One states a bitstream depth and codes 4:2:2 groups along each row, or colour a
pixel at a time bottom row first; one states a sample depth with the chroma subsampling packed into
its low nibble and codes each plane through to its end; the third is the original codec, which states
nothing at all and is refused rather than guessed at.

Eighty streams were decoded here and by ffmpeg: every pixel format its two encoders will write, each
with all three predictors, progressive and interlaced, with the tables in the stream description and
in every frame, at sizes from 2x2 to 352x576. The formats that need no colour conversion — `gray`,
`gbrp`, `gbrap`, `rgb24`, `bgra` — are compared against ffmpeg's frames directly and every frame is
identical. The luminance-and-chrominance formats are compared plane by plane against ffmpeg's decoded
planes, and every sample of every plane is identical: 362 frames in all, none differing anywhere.

What refuses: the original codec; samples deeper than eight bits; a description that states neither
interlaced nor progressive and expects the height to be guessed from; a prediction method that is
none of the three; a Huffman table whose lengths do not describe a complete code; and interlaced
4:2:0 with median prediction, whose row order could not be established against any file — reading it
as the nearest arrangement that is known reproduces five rows and then diverges, which is the one
answer a decoder must not give.

### FFV1

Lossless, intra only, and the codec archives standardised on. No transform and no quantiser: each
sample is predicted from the median of three neighbours and the difference is entropy coded in a
context chosen by five more. What makes it unusual is how much of the coding the stream itself gets
to decide — the context quantisers, the states each context starts at, and even the range coder's
state transition table are all replaceable by a file that says so, and all three are read here.

Both entropy coders. The range coder spends thirty-two adaptive states on each context; Golomb-Rice
spends four running numbers and adds a run mode for the flat areas. Everything else — the
prediction, the contexts, the plane order — is the same either way.

Versions 0, 1 and 3. Where the header lives is the version: 0 and 1 put it inside every keyframe, 3
moves it into a configuration record the container carries, adds slices that can be found and decoded
independently of one another, and protects both with a checksum. Version 2 was never finished and is
refused by name. A frame that is not a keyframe still codes every sample — what it inherits is the
entropy coder's statistics and nothing of the picture.

Eighty-four streams and 379 frames were decoded here and by ffmpeg: every pixel format its encoder
writes at eight bits, both coders, all three versions, one slice and sixteen, with and without slice
checksums, with the coder's own state transition table and with the default one, at sizes from 4x4 to
320x240. The formats that need no colour conversion — `gray`, `ya8`, `bgr0`, `bgra` — are compared
against ffmpeg's frames directly and every frame is identical. The luminance-and-chrominance formats
are compared plane by plane against ffmpeg's decoded planes, and every sample of every plane is
identical. Four of the streams carry an alpha channel that is a gradient rather than the constant a
test pattern produces, so the transparency is measured rather than assumed.

What refuses: samples deeper than eight bits, version 2, a coder type or colour space the
specification does not describe, a configuration record or a slice whose checksum does not come out,
a slice that states a place outside the raster, and a version 0 or 1 stream that opens with a frame
that is not a keyframe.
### MPEG-4 Part 2

Intra, predicted and bidirectionally coded pictures at Advanced Simple Profile, less quarter-sample
motion: the block layer with both coefficient tables and all three escape forms, prediction of an
intra block's DC and first row or column from its neighbours with the scan that goes with the
direction chosen, both inverse quantisation methods with the default and any loaded weighting
matrices, one and four motion vectors per macroblock, vectors that point outside the picture, the
direct prediction mode of a bidirectionally coded macroblock, and video packets. Frames come out in
display order, so an anchor is held until the next one arrives and `Flush` is not empty at the end of
a stream.

A stream in an ISO base media file usually carries its headers in the sample entry rather than in its
packets, so the codec walks the `esds` descriptor to find them — which is the codec's business and
not the container's, and is why the container hands over the sample entry verbatim.

Twenty-seven encoded streams, one thousand and eighty-three frames, were compared with ffmpeg's
decode of the same bitstreams plane by plane and sample by sample — sizes from 64x48 to 352x288,
quantisers 1 to 25, both quantisation methods, one and four vectors per macroblock, up to four
bidirectionally coded pictures between anchors, video packets, and groups of pictures from a single
frame to a hundred. Seventeen of the twenty-seven match on every sample of every frame; the rest
differ in at most sixty samples of a frame out of thirty-eight thousand, by one level. That residual
is the transform's, which Annex A specifies as an accuracy bound rather than as an algorithm.

The long streams are the ones that matter. A group of pictures that starts afresh every few frames
displaces any error before it can be seen, so a wrong reference or a wrong time base looks like
rounding; the streams here that carry one intra picture and a hundred frames after it are what a
bidirectionally coded picture's time base is actually measured against.

Two decisions are worth reading the code for, because both are places where following the standard's
words literally produces a decode that disagrees with every encoder in existence: the mismatch
control of clause 7.4.4.5 is applied to non-intra blocks only, and the inverse transform rounds an
exact half to the even value. Each is measured in the remarks beside it.

What is not implemented refuses and says so, naming the clause: quarter-sample motion vectors,
sprites and global motion compensation, interlaced coding, overlapped block motion compensation, data
partitioning, scalability, non-rectangular shape, samples of any depth but eight, chroma formats
other than 4:2:0, newpred, reduced-resolution pictures and the complexity estimation header.

The vendor four-character codes were measured the same way the pictures were. `XVIX`, `BLZ0`, `DM4V`,
`DXGM`, `HDX4`, `SEDG`, `SMP4` and `WV1F` each name this bitstream in ffmpeg's own AVI tag table, and
each was checked against two elementary streams rather than taken on that word: 176x144 over fifty
frames and 352x288 over a hundred with one intra picture at the front, written into an AVI under each
code in turn so that only the four letters differ. Under every code the decode here is identical to
the decode of the same stream under `XVID` — 3.8 and 30.4 million samples, none differing — and the
difference from ffmpeg's decode of the same file is the same in every case, which is the transform's
residual and not the code's. A code that is only a name costs nothing to take, and refusing it costs
a file every other tool plays.

`DVX3` was checked the same way and is **not** one of them: it names Microsoft's MPEG-4 version 3, so
it is claimed by the version 2 decoder beside this one and refused there by name. Matroska's
`V_MPEG4/MS/V3` is the same bitstream under that container's name and is refused with it.
**Encoding writes I, P and B pictures with searched motion in every predicted one.** Twelve displayed
pictures to a group, two B-VOPs between anchors, and the reference a picture is built on is read back
out of this encoder's own reconstruction rather than taken from the source.

Three rules here are the ones a writer gets wrong, and each of them is invisible until something
exercises it.

**low_delay has to be stated, not left out.** `vol_control_parameters` carries it, and a decoder that
finds no `low_delay` does not treat the question as open — it takes the stream as low-delay, and then
meets a B-VOP it was told could not exist. FFmpeg says so in as many words ("low_delay flag set
incorrectly") and refuses the picture. The block is written because this encoder reorders.

**A B-VOP's vector predictor is the last vector of the same direction**, not a median of neighbours
and not something that restarts each macroblock row. It runs from the start of the video packet, or
of the picture where there are no resync markers, and only a macroblock that actually carries a vector
of that direction moves it: a forward-only macroblock advances the forward predictor and leaves the
backward one alone. The decoder in this package reset both predictors at the head of every macroblock
row until this encoder gave it a B-VOP with real motion in it — a mistake that costs nothing for as
long as every B vector is zero, and then makes every macroblock after the first in a row reconstruct a
vector nobody coded. FFmpeg reading the same stream correctly is what located it.

**A macroblock the following anchor did not code is not in a B-VOP at all.** That is a rule about
where syntax elements are and not only about what they mean, so an encoder that writes one anyway
puts every macroblock after it in the wrong place. It follows `not_coded` in the P-VOP, which is what
makes a predicted picture cheap in the first place — and for that to fire at all the search has to
return a zero vector for a macroblock that did not move, which is why the zero vector is the incumbent
and only a strictly better candidate displaces it.

The chrominance vector is derived from the sum of the macroblock's four luminance vectors through
7.6.2's rounding table — four times the single vector, for a macroblock that carries one — and not by
halving. The two agree on some vectors and not others, and the disagreement is a colour fringe on
moving edges that no luminance comparison sees, so the derivation used here is the decoder's own
routine rather than a restatement of it.

Verification: a twenty-four frame clip of genuinely moving content, crossing a group boundary, is muxed
and decoded by **ffmpeg** with every frame compared. Counting the pictures back proves the reordering
and nothing else — a vector coded against the wrong predictor, folded the wrong way, or halved for
chrominance with the wrong operator still yields the right number of pictures, just not the right ones.

### Apple ProRes

Written from SMPTE RDD 36:2022, which is the published description of the bitstream and is cited by
clause throughout the source. Intra only, so there is no reference handling at all: every frame is a
whole picture, a seek needs nothing decoded before it, and a difference in one frame cannot become a
difference in the next.

One bitstream under six names. The profiles — Proxy, LT, Standard, HQ, 4444 and 4444 XQ — differ in
how hard an encoder quantises and whether it writes 4:2:2 or 4:4:4, both of which a decoder reads out
of the frame rather than off the tag. **There is no sample depth in a ProRes frame at all**: 7.5.1
gives the conversion from the transform's output to samples of any depth and leaves the choice to the
decoder, so the depth taken here is the one the profile is coded for — ten bits for the 4:2:2
profiles and twelve for the 4:4:4 ones.

Coefficients are coded with Golomb-Rice/exponential-Golomb combination codes whose codebook adapts to
the previous symbol, with three adaptations running at once and each reset per component per slice to
a stated non-zero value rather than to nothing. Two details are easy to get wrong and neither fails
loudly: **a DC difference is negated when the one before it was negative**, so the sign is state and
not just the magnitude; and **the four 4:4:4 chroma blocks of a macroblock run top to bottom then
left to right where the four luma blocks run left to right then top to bottom**, which the
specification prints a note of its own about.

Measured against ffmpeg on the planes, at the coded depth, before any reduction to eight bits —
against `-pix_fmt yuv422p10le` and `yuv444p12le` — because this library interpolates chroma where
ffmpeg replicates and a comparison on packed colour measures that disagreement instead of the decode.
Re-measured against ffmpeg 9 over 80 ffmpeg-written 4:2:2 movies — profiles 0 to 3 of both
`prores_ks` and `prores_aw`, two sources, 40x24 to 1280x718, five frames apiece, 200,407,040 samples
of `yuv422p10le`: **every sample is within one level**, 720,615 of them differing and one being the
only difference that ever occurs. That residue is the inverse transform and nothing else — RDD 36
specifies no particular IDCT and requires only the accuracy of its Annex A, so this evaluates the
defining sum in double precision rather than reproducing anyone's fixed-point approximation.
**Alpha is exact**: 8- and 16-bit alpha both decode to ffmpeg's values with no sample differing
anywhere, which it should, since ProRes codes alpha losslessly with no transform in the path.

The clamping bounds are the second of the two 7.5.1 offers — the permissible video levels rather than
the full 0 to 2^b−1 — and the permissible video levels scale with the depth: 4 to 1019 at ten bits and
16 to 4079 at twelve. Taking the wider pair instead puts a scatter of samples exactly four levels
apart at the extremes of a heavily quantised picture and nowhere else, which is how the choice was
found.

**At twelve bits ffmpeg does not scale them, and that is the whole of the 4:4:4 disagreement.** Its
`CLIP_MIN` is the constant 4 at both depths, so it clamps a twelve-bit sample to 4 and 4091 where
RDD 36 asks for 16 and 4079. Over 20 ffmpeg-written `ap4h` and `ap4x` movies, 75,152,640 samples of
`yuv444p12le`: 1,571,468 differ by one — the transform residue again — and **66,133 differ by more,
every single one of them a sample this decoder put at exactly 16 or exactly 4079** and ffmpeg put
somewhere in 4 to 14 or 4081 to 4091, for a largest difference of twelve. There is no third case. So
the "within one level everywhere" that holds for the 4:2:2 profiles does not hold for the 4:4:4 ones
against this decoder, and the difference is a clamping rule rather than a decode: away from the two
extremes of the range the two agree to within one level there as well.

Reducing the samples to the eight bits a `RawImage` holds is folded into the colour conversion so
that a sample is rounded once. It is worth saying why this is not `ChannelScaling`'s reduction:
that one narrows a channel which fills its range, `v * 255 / max`, whereas 7.5.1 fixes black at
`16 * 2^(b-8)` and white at `235 * 2^(b-8)`, so moving a Y′CbCr sample between depths is an exact
power of two. Ten-bit white is 940, and `round(940 * 255 / 1023)` is 234 where the format says 235.
Alpha is the opposite case — 7.5.2 does define it as filling its range — so that one is
`ChannelScaling.Reduce16` exactly. Reducing the planes first and converting afterwards, rather than
folding the two together, moves up to three levels of RGB on a fifth to a third of the samples.

What refuses: a bitstream version later than the two RDD 36 describes; a reserved `chroma_format`,
`interlace_mode` or `alpha_channel_type`; a `quantization_index` outside the permitted 1 to 224; a
packet that is not a compressed frame; any structure whose stated size does not fit inside the one
containing it; and non-zero frame stuffing where RDD 36 permits only zero bytes.

What is read although 6.4 says it should not exist: a bitstream version 0 frame stating 4:4:4 or an
alpha channel. 6.4 fixes both at version 0's values, and this was refused until the read-direction
oracle was pointed at ffmpeg 6.1 and found that every ProRes 4444 frame ffmpeg wrote before it began
stamping version 1 is exactly that — and that ffmpeg's own decoder reads them. Version 1 added no
field to the header and moved none, so the frame is read as the version that does carry the syntax
and `ProResFrameHeader.DeviatesFromItsStatedVersion` records that it was not written by the letter of
the clause. The writer here still stamps version 1 whenever it writes 4:4:4 or alpha.

The same oracle run found the second half of it. Those ffmpeg versions also leave the **last sample of
every alpha slice out of the file**: `encode_alpha_plane` emits the first sample and then
`num_coeffs - 1` more, and ffmpeg's decoder never notices because reading past the end of its bit
reader yields zeroes. This decoder reads zeroes there too, so the sample neither file contains is
reconstructed identically by both and the comparison against ffmpeg stays exact;
`ProResPlanes.TruncatedAlphaSamples` counts them. The zeroes are a fixed small supply rather than an
endless one, because a slice that stops a hundred samples short is damaged and a plane of synthesised
alpha would be exactly the plausible wrong picture the rest of this decoder refuses to produce.

**Writing covers all six profiles and both picture structures the format has.** `apco`, `apcs`,
`apcn` and `apch` are ten-bit 4:2:2; `ap4h` and `ap4x` are twelve-bit 4:4:4. The 4:2:2/no-alpha
combination stays at bitstream version 0, while 4:4:4 or alpha uses version 1 as 6.4 requires. A
32-bit 4444 sample description writes the frame's alpha losslessly, choosing the eight- or sixteen-bit
alpha syntax from the source representation; a 24-bit description writes colour only. Every packet
is still a key frame because ProRes has no P or B pictures and no forward or backward references.

Interlace is two independently coded field pictures, not prediction. An existing QuickTime `fiel`
child selects top-first (`0x0201`) or bottom-first (`0x0206`), which become RDD 36 interlace modes 1
and 2 and select the interlaced coefficient scan. QuickTime's two orders whose coded and displayed
orders disagree (`0x0209` and `0x020E`) are refused: the ProRes frame header has no second field-order
flag with which to preserve that distinction. The writer also refuses an unknown profile tag, a
picture whose size is not the stream's, and a sample entry whose own size cuts off the child atoms it
would otherwise be tempting to parse past.

**The outward check runs in both directions, because one direction is not enough.** Twenty-four
generated frames are muxed and handed to **ffmpeg**: all six profiles progressive, both field orders
in `apcn` and in `ap4h` at a height whose fields are twenty-five rows, a varying matte at both depths
in both 4:4:4 profiles, a binary matte, a wholly opaque one, a 4444 stream that states no alpha at
all, and an interlaced 4444 frame with a matte that changes on every row. Twelve more frames go the
other way: ffmpeg writes them — every profile, `alpha_bits` 16, 8 and 0, both field orders — and this
package reads them beside ffmpeg's own decode of the same file. The comparison is on `yuv422p10le`,
`yuv444p12le` and `yuva444p12le` component planes, and ffmpeg reports no decoding error on any of the
thirty-six.

Three tolerances, each for a different reason. Between the two decoders over one bitstream, **one
coded level** — the inverse-transform residue, and nothing else, once the source is band-limited so
that ringing at a hard edge does not widen it. Between ffmpeg's decode and the *source picture*,
**the quantisation each profile's data rate buys**: 40 levels for Proxy down to 4 for 422 HQ, and 16
at twelve bits for both 4444 profiles. And for alpha, **nothing at all** — it is run-length coded
with no transform and no quantiser, so ffmpeg's plane has to be the matte that went in, sample for
sample.

That middle comparison is the one a round trip cannot replace and a two-decoder comparison cannot
either. An encoder that wrote a field picture with the progressive coefficient scan produces a
perfectly conforming frame of the wrong picture: every decoder reads it with the scan RDD 36 says to,
they all agree with each other, and the detail is scrambled in all of them identically. Measured
against the source that defect misses by 271 levels where the tolerance is 6. The same check catches
a lost field parity at 31, and the alpha check catches a matte replaced by opacity at every sample
that was not already opaque.

Each half of the encoder sits in the file its decoding half sits in, and the tests assert the pairs
are inverses rather than merely plausible: the Golomb-Rice/exponential-Golomb writer beside the
reader in `ProResGolombCode`, the run-and-level coder beside the decoder in `ProResCoefficients`, the
forward transform against the inverse over the same `ProResDctBasis`. The block scan and the block
arrangements of Figures 6 to 8 are not duplicated at all — the encoder calls the decoder's own.

**A profile is a policy, not a bitstream mode.** RDD 36 has one decoding process and no profiles;
every frame carries its own weight matrices and every slice its own quantisation index, so a name
selects two things and both of them on this side. The first is the pair of weight matrices in the
frame header, and those are copied rather than derived — the specification prints none of them,
because a decoder is told them by every frame, so the only written statement of a profile's matrices
is in an encoder. All five distinct tables are FFmpeg's `prores_quant_matrices` in `proresenc_kostya.c`: the four
4:2:2 pairs, 422 HQ's again for ProRes 4444, and entry 5 for 4444 XQ's luma, which `prores_ks` writes
only when it is asked for with `-quant_mat 5`. They are interoperability constants carried in each
frame rather than executable encoder logic, and every one was read back out of a frame header FFmpeg
wrote. Provenance is in `Codecs/ProRes/THIRD-PARTY-NOTICE.FFmpeg.txt`. No oracle can check them —
a frame states the matrix it was written with and every decoder believes it — so they are asserted
against those values directly instead.
The second choice is the data rate, taken from the *Apple ProRes White Paper* and divided by the 8160
macroblocks of 1920x1080 and by 29.97 frames a second. That gives bits per macroblock of 184 for Proxy,
417 for LT, 601 for 422, 900 for 422 HQ, 1349 for 4444 and 2024 for 4444 XQ. The last two use the
white paper's 330 and 495 Mbit/s colour-only figures; current Apple support rounds XQ to approximately
500 Mbit/s. Lossless alpha is outside the colour budget because its size is determined by the matte.

**One quantisation index a picture, bisected against that budget.** The index is the smallest of the
1 to 224 that 6.3.1 permits whose coded slices together fit, and 1 wherever the picture already does,
so a simple frame is coded at the finest quantiser the profile's matrices allow and only a frame that
overruns is coarsened. One index for the picture rather than one per slice is not a simplification —
it was measured against the alternative. Capping each slice at its own share of the budget leaves the
easy slices' unspent share unspent and quantises the busy ones far past what the picture as a whole
could afford: on a detailed 1280x718 frame at 422 that coded to under a third of the profile's
allowance while pushing 79 of its 450 slices off the finest quantiser and the busiest of them to an
index above a hundred. Over the same forty streams the picture-wide index is never worse and is up to
**29.4 dB** better, the gain being largest exactly where the content is busiest.

**Measured by ffmpeg's decoder, on the planes.** 64 streams written here, 272 frames, were decoded by
ffmpeg 9 at `-pix_fmt yuv422p10le` — the ProRes decoder's own output format, so swscale is not in the
path — and compared with this package's decode of the same bytes: 150,087,847 samples, 567,418 of
them differing, **and one level is the largest difference anywhere**, which is the same inverse
transform residue the decoder direction shows. ffmpeg emitted no warning on any of the 64, read back
the frame count written in each, and reported the four-character code, the pixel format and the exact
raster every time. The set is the four profiles over 40x24, 176x144, 320x240, 640x360, 720x480,
1280x718 and 1920x1080 from `testsrc2` and `smptehdbars`, plus geometries ffmpeg's own tools decline
to produce as 4:2:2 planes at all — 7x5, 17x17, 33x18 and 41x25, odd in width, in height or in both.

Against the planes that went in, and beside ffmpeg's own encoder on the same source at the same
profile: over the 40 natural-source streams the mean peak signal-to-noise ratio is **57.2 dB here
against 51.7 dB** for `prores_ks`, higher on 29 of the 40 and 11% more bytes in total. The eleven
where it is lower are all rate control rather than coding, and they share one cause: the allowance is
a flat figure per macroblock taken from a 1920x1080 raster, where Apple's own published rates give a
smaller raster proportionally more. Every one of the eleven is at 40x24, 176x144 or 320x240, seven of
them at 40x24 alone — a picture 68 times smaller in macroblocks than any raster ProRes was defined
for — where the budget binds hard and costs 0.2 to 8.2 dB at two thirds of ffmpeg's size. **At
640x360 and above this one is ahead on all sixteen.**

Two smaller choices are worth stating. The frame header says `matrix_coefficients` 2, unknown, as
ffmpeg's encoders do, and the conversion into the planes uses the same height-based fall-back the
decoder applies to an unlabelled frame — BT.601 up to 576 lines and BT.709 above — so a picture
converted here and displayed there goes through one matrix and its inverse rather than two different
ones. And the slices are eight macroblocks, the largest of the four sizes 6.2.1 permits and what
every ProRes file examined here is written with. Padding to whole macroblocks repeats the last row
and column: those samples are transformed and transmitted like any other and 7.5.3 has the decoder
throw them away, so repeating the edge is both the cheapest and the only choice that cannot bleed an
invented value back into the block it shares a transform with.

### Avid DNxHD and DNxHR

Written from SMPTE ST 2019-1:2016, *VC-3 Picture Compression and Data Stream Format*, cited by clause
throughout the source. Intra only, and independently decodable a macroblock scan line at a time: each
scan line starts at a byte offset the header states and resets the DC prediction, which is the
property an editing codec on shared storage exists for.

Two profiles, one block layer. Header versions 1 and 2 are the HD profile of Table C.1 — fixed
rasters, a 640-byte header, codec tag `AVdn`. Version 3 is the resolution-independent profile of
Table C.2, which Avid sells as **DNxHR** and which tags itself `AVdh`: the raster comes from the
header and the header grows with the picture. Both are read.

**The compression identifier is the one thing a decoder cannot infer.** It is not a bitrate and not a
raster — it names a row of Annex C, and that row picks one of eleven quantisation weighting tables
and one of six groups of code tables. Two frames of the same size and depth under different
identifiers decode to different pictures, so an identifier in neither Table C.1 nor Table C.2 is
refused rather than guessed at.

Three things are easy to get wrong and none fails loudly. **Every block ends with an end-of-block
codeword, including a block that fills all sixty-three AC coefficients** — Figure 29 shows it
unconditionally, while the informative pseudo-code of Figure 47 simply runs out at coefficient 64 and
stops reading. Following the pseudo-code leaves one codeword unread in exactly those blocks: 52 of a
1080-line frame's 68 scan lines then fail outright, and the 16 that survive are the ones that
happened to contain no such block. **Annex D's weights are indexed by raster position, not by
zig-zag position** — indexing by the zig-zag decodes every block and gets every one slightly wrong,
moving samples by up to 49 levels of 255. And **the inverse quantisation adds half the divisor only
where the weight and the divisor differ**, which reads like a typo and is not.

Measured against ffmpeg on the planes, at the coded depth, frame by frame and sample by sample —
against `-pix_fmt yuv422p`, `yuv422p10le` and `yuv444p10le` — because this library interpolates
chroma where ffmpeg replicates and a comparison of packed colour measures that instead. Every
compression identifier ffmpeg's encoder will write, 4:2:2 and 4:4:4, eight and ten bits, and a raster
that is not a whole number of macroblocks: **no sample differs by more than 5 of 255 at eight bits or
11 of 1023 at ten**, with 0.4% of samples differing at eight bits and by one level in the great
majority of those. The residue is the inverse transform and the last rounding of the quantiser; VC-3
specifies no particular IDCT and settles accuracy in its conformance document, SMPTE RP 2019-2, so
this evaluates the defining sum in double precision rather than reproducing a fixed-point
approximation.

One row of Annex C does not match the bitstreams and is worth recording. **Table C.2 sends
compression ID 1271 — DNxHR HQX — to Table D.1; every frame measured is quantised with Table D.4**
and decodes correctly only with that. This is not a coin toss between two readings: sweeping all
eleven weighting tables against the reference decode picks exactly one table per identifier, and for
every other identifier it picks the one Annex C names (1272 picks D.3, 1273 picks D.2, 1270 picks
D.11, and 1235 — which Annex C also sends to D.1 — picks D.1). Only 1271 picks otherwise, and by a
margin that is not arguable: worst sample difference 3 of 1023 with D.4 against 103 with D.1, at
every divisor the standard defines.

What refuses, by name: an unknown compression identifier, a header version outside the three defined,
an undefined sample depth code, an interlaced frame — field-encoded or the adaptive-macroblock mode
of compression ID 1260 — 4:2:0 sampling, a macroblock coded in RGB mode, an alpha channel, a
macroblock whose quantisation scale factor is zero, and any structure whose stated size does not fit
inside the one containing it.

### DNxUncompressed (SMPTE RDD 50)

Avid's uncompressed essence, and the codec here with the least published specification: SMPTE RDD 50
is behind a paywall and was not consulted. The ground truth is the format's own encoded output — the
nine DNxUncompressed films of FFmpeg's FATE suite — and everything in the decoder and encoder was read
from those films and checked against two outside decoders. The two decoders sit at different rungs of
the ladder. FFmpeg's `dnxucdec.c` is LGPL-2.1-or-later, so it could be taken outright, but it was not
converted: it was read as the specification of the packet framing (the size field in front of the
`pack` tag) and the row arithmetic, and the C# here is written fresh against that specification and
against the films, with no FFmpeg code carried across. librempeg's independent `dnxuc` decoder, whose
author checked it against RDD 50, is GPL-3.0-or-later — licence-incompatible with this package's
LGPL-3.0-or-later for code — so it is rung 2 used the way the ladder means it: a third-party oracle
over every FATE sample and over synthetic pictures in all eight layouts, never a source of code. The
constants and bit positions were taken from the FATE files and confirmed against both decoders rather
than derived, because a table somebody works out for themselves is the defect nothing catches until
real files arrive.

**DNxUncompressed has no four-character code.** FFmpeg spells it `dnxuc`, but that is the codec's
*name*, not a tag — `CodecTag.FromCharacters("dnxuc")` throws, because a four-character code is
exactly four characters and `dnxuc` is five. The codec carries `CodecTag.None`, as the other
label-only codecs here do, and is told apart by what the container says about it: in MXF, by its RDD
50 essence container and coding labels. That has a consequence for routing this is worth stating,
because the registry tells code-less codecs apart by their `CodecId` and nothing else. A raw VFW
stream, a v210x stream and an unknown Matroska codec all carry `CodecTag.None` too, so a decoder that
accepted every code-less video stream would steal all of them — which is exactly what an early
revision did, and the suite's uncompressed, v210x and "no code, not uncompressed" tests caught it. The
decoder and encoder therefore match a code-less stream only when its `CodecId` names DNxUncompressed:
the text marker `dnxuc`, the codec's registered name, the RDD 50 coding label's URN, or the URN of the
label the FATE films are authored under.

**The FATE films are authored under a label that is in no codec table.** Their coding label is
`urn:smpte:ul:060e2b34.04010103.0e044101.01010000`, which appears in neither FFmpeg's nor librempeg's
MXF label tables — both identify those films by parsing the `pack` box rather than by the label. This
package's registry has no parser fallback, so it recognises the label by URN to route the vectors at
all. It is *not* the generic uncompressed-picture label (`…04010101.04010202.017f0000`), which is a
different URN and stays with the raw decoder; the two are close enough that the distinction is worth
writing down. A real RDD 50 DNxUC film carries the RDD 50 coding label
`urn:smpte:ul:060e2b34.0401010d.04010202.03070100`, which FFmpeg's MXF table maps to
`AV_CODEC_ID_DNXUC` and which this package recognises too.

**The deep YUV layouts had a byte-offset bug worth recording.** The ten- and twelve-bit YUV 4:2:2
layouts store every sample twice over — an upper plane and a lower-bits plane — and the encoder and
decoder first read and wrote the second pixel of each 4:2:2 pair at the byte offsets a *single*-byte
sample would use (`pair*2+1`, `pair*2+2`) instead of the offsets a 16-bit sample uses
(`pair*4`, `pair*4+2`). For 16-bit samples, sample *k* lives at byte *k·2*, so the second luma of a
pair is at `pair*4+2`, not `pair*2+2`. The symptom was an encoder reading a sample of 0xB00 from a
buffer whose largest value was 0x87 — a value that could not exist in the source. The eight-bit YUV
and all the RGB layouts were unaffected, because the RGB deep layouts index by sample within a row and
the eight-bit YUV is one byte a sample.

**The oracle's own decoder has a linesize defect that bounds where it can be trusted.** librempeg's
unpack functions write each plane as one continuous run of samples and never consult
`frame->linesize`; that is correct only while the frame allocator does not pad the plane's linesize
beyond `width · bytes-per-sample`, which it does for any width whose plane stride is not already a
multiple of the allocator's 64-byte alignment. At those widths the decoder packs the rows tightly
while a harness reading at the padded stride loses everything past the first row. The defect is in the
oracle, not in this encoder — the encoder's `rg10` output is byte-identical to the FATE `cb_rgb_10`
film at 512 wide, a width whose stride is already aligned — so the packet-mode oracle checks the deep
layouts at 64 wide, where the stride is aligned and the oracle is trustworthy, and the bit-packing at
awkward widths is left to the unit tests and the FATE round trip.

What refuses, by name: a packet shorter than the 37-byte header every `pack` box opens with; a box
whose size field claims more than the packet holds, whose tags are not `pack`, `sinf` and `sdat` in
order, whose picture size is not positive, whose stated remaining size does not cover the pixels it
carries, or whose pixels run out before the picture they describe is done; a YUV 4:2:2 layout at an odd
width, which the layout cannot express; and a component tag this package does not read — `y410`/`y412`
(4:4:4), `rg16` (RGB at sixteen bits) and the grey/alpha-only `' y08`/`' a08`/`' y16`/`' a16` exist in
the wild and are named in the refusal rather than decoded as noise. A frame's interlace flag is read
and accepted; the picture decodes the same either way, because the rows are the rows, and `RawImage`
carries no interlace state to put it in.

**Reproducing the oracle.** The runner's FFmpeg lists DNxUncompressed without a decoder, so the oracle
is librempeg's `dnxuc` decoder, built from source at the revision CI pins
(`beab66e933938282803b754aed333016e2c1b076`) and driven by the small harness at
`Tests/Hawkynt.FileFormats.Video.Tests/Tools/dnxuc-dump.c`, which moves bytes and nothing else. Configure
with everything off but what the harness links — the `dnxuc` decoder and parser, the MXF demuxer and the
file protocol — and the hardware backends off too, so the frame allocator's VAAPI/VDPAU/DRM paths are
never compiled in and the harness links against libm and libc alone:

```sh
./configure --disable-everything \
  --enable-decoder=dnxuc --enable-demuxer=mxf --enable-parser=dnxuc --enable-protocol=file \
  --disable-doc --disable-htmlpages --disable-manpages --disable-podpages --disable-txtpages \
  --disable-x86asm --disable-hwaccels --disable-zlib \
  --disable-vaapi --disable-vdpau --disable-libdrm
make -j"$(nproc)"
cc -std=c11 -O2 -Wall -Wextra -I. \
  Tests/Hawkynt.FileFormats.Video.Tests/Tools/dnxuc-dump.c \
  libavformat/libavformat.a libavcodec/libavcodec.a libavutil/libavutil.a \
  -lm -lpthread -ldl -o dnxuc-dump
```

Point `DNXUC_ORACLE` at the resulting `dnxuc-dump` and the librempeg claim in `EncoderOracleTests`
runs it over every layout the encoder writes and over the MXF this package's writer produces; without
the variable the claim reports inconclusive, as the FFmpeg and Hap oracles do when their tools are
absent. The `dnxuc-reference-oracle` job in `.github/workflows/ci.yml` does exactly this on a runner.

### DV (IEC 61834 / SMPTE 314M)

Converted from FFmpeg's LGPL-2.1-or-later DV codec — rung 1 of the sourcing ladder, since
LGPL-2.1-or-later goes into this package's LGPL-3.0-or-later without further argument. Provenance is
in `Codecs/Dv/THIRD-PARTY-NOTICE.FFmpeg.txt`.

**Everything about a DV frame is fixed in advance.** It is a tape format: a frame is a whole number
of 80-byte DIF blocks because that is what fits between two edits, and there are exactly six
standard-definition arrangements. 525/60 at 25 Mbit is 120000 bytes, 720x480, 4:1:1. 625/50 at 25
Mbit is 144000 bytes, 720x576, and either 4:2:0 (IEC 61834) or 4:1:1 (SMPTE 314M) — the same size and
the same signal type, separated only by the track application ID. DVCPRO50 is the same two rasters at
4:2:2 in twice the space and two DIF channels. So the profile is read out of the frame and never
inferred, and a signal type outside the table is refused rather than approximated. The tag in the
container decides nothing: `dvsd` is as likely on a DVCPRO50 file as `dv50` is.

**Blocks are not stored where they are shown, and the shuffle is not derivable.** The five
macroblocks of a video segment come from five widely separated parts of the picture and the segments
walk it in a serpentine, which is a recorder's answer to a tape dropout — a lost DIF block costs five
scattered macroblocks rather than a stripe. Getting the table wrong produces a picture made of the
right blocks in the wrong places, so it is copied exactly and checked by a test that the coordinates
tile every sample of every profile's raster once.

**The three passes are the whole difficulty.** Every block has a fixed bit budget — 112 bits for
luma, 80 for colour — and a block that needs more takes what its neighbours in the macroblock did not
use, then what the other four macroblocks of the segment did not use. A codeword may be cut in half
by one of those boundaries, so an unfinished block carries its dangling bits forward and the first
code of its continuation is read out of the prefix and the new stream together. **That window is
built at the position the continued stream has already reached, not at the start of its buffer** —
reading it from the start instead decodes correctly until a block overruns its budget and then walks
into the `0xff` an encoder pads unused space with. It cost 5% of samples on a detailed frame and
nothing at all on a flat one, which is precisely the shape of bug a smooth test picture will not
find.

**The inverse transform is FFmpeg's `simple_idct`, coefficient for coefficient.** An inverse DCT is
only specified to a tolerance, and two implementations inside that tolerance still differ by a level
here and there; matching one exactly is what makes a sample-for-sample comparison meaningful. Its
row pass has a shortcut for a row whose only non-zero coefficient is the first, and that shortcut is
**not** arithmetically identical to the general path — above 1023 they differ by one, and a DV block's
first coefficient reaches 2044.

Measured against ffmpeg on the planes, frame by frame, sample by sample, at `-pix_fmt yuv411p`,
`yuv420p` and `yuv422p`: **no sample differs anywhere.** All six profiles, both transform modes
(`-flags +ildct`), synthetic frames and real recordings — `pond.dv`, `dvcpro50.avi`,
`codec_fcc_CDVC.avi` and `dv420_misdetected_as_411.mkv` from the FFmpeg sample archive. ffmpeg's own
SIMD and C inverse transforms were checked against each other first, so the comparison is against
one decode and not against a build option.

What refuses, by name: DVCPRO HD — the 100 Mbit 1080i and 720p profiles of SMPTE 370M, whose
macroblocks carry eight blocks rather than six and whose quantiser is a different table; a signal
type no standard defines; a packet shorter than the six DIF blocks a profile is read from or than the
profile it claims; and a frame whose raster is not the one the container described. Error concealment
is deliberately not carried across, so a damaged frame decodes to what its bits say rather than to
the picture ffmpeg repairs.

**Encoding is the same three passes run backwards, and the bit budget is the whole problem.** Five
macroblocks share exactly 2680 bits of coefficients, so the encoder does not choose a quality and see
what it costs — it sizes every block, and if the five overrun, quantises the largest ones harder and
sizes them again until they fit. The size measurement has to be exact rather than conservative, which
is what the linked list over the non-zero coefficients is for: when a coefficient is quantised to
nothing it is spliced out, and the run of whichever coefficient followed it has to be repaired, in
whichever of the four coefficient areas that successor happens to live in.

The class number is the one real judgement, and FFmpeg's is used rather than the standard's. SMPTE
314M Table 22 sends any block whose largest coefficient exceeds 36 to the coarsest class, which is
the right answer for an encoder that cannot predict its own bit consumption and throws away quality
in one that can. Class 2 is used for almost everything and class 3 only where a coefficient exceeds
255 and could not otherwise be written; the rate is then made to fit by the quantiser search.

**Byte for byte what ffmpeg's own DV encoder writes**, on all five profiles the encoder covers —
control blocks, macroblock headers and coefficients alike — when both are handed the same planes and
ffmpeg is run with `-cpuflags 0`. Comparison through `-f avi` rather than `-f dv`, because the raw DV
muxer rewrites the subcode timecode and the recording-date packs afterwards and the AVI muxer stores
the encoder's packets verbatim. With SIMD enabled ffmpeg's own forward transform differs slightly
from its C one — about 5% of video bytes on a detailed frame at no measurable difference in quality —
so the comparison is against the C path, which is the definition.

Round-tripped through ffmpeg's decoder, against the planes that went in, three frames of `testsrc2`
apiece: 525/60 4:1:1 **49.2 to 50.3 dB**, 625/50 4:2:0 **48.2 to 48.6 dB**, 625/50 4:1:1 **51.1 to
51.8 dB**, DVCPRO50 525/60 **51.8 to 53.0 dB**, DVCPRO50 625/50 **53.0 to 53.3 dB**, all planes
together. Worst single sample 39 of 255, mean absolute luma error under 0.12. ffmpeg accepts every
frame, reads back exactly the frame count written, and reports the raster, frame rate and pixel format
of the profile in each case — raw `.dv` and through this package's own AVI writer alike. The one
cosmetic difference is that a raw `.dv` written here carries no timecode, so ffmpeg's DV demuxer says
so; the codec's packets are what a muxer is handed, and a timecode is the muxer's to write.

The picture chooses the profile, exactly as FFmpeg's `av_dv_codec_profile2` chooses it: 4:2:2 planar
is written as DVCPRO50, 4:2:0 at 625/50 as IEC 61834's arrangement, and anything else — the packed
RGB the decoders here hand back included — as 4:1:1 at 525/60 and 4:2:0 at 625/50, which is what a
recorder of each system wrote. There is nothing else in a stream description that could carry the
choice, and the four-character code cannot: every DV decoder reads the profile out of the frame.

What the encoder refuses: a raster that is not one of the two DV defines, a picture that is not the
stream's size, and a stream that would change sampling part way through — the frame size would change
with it, and no container describes a stream whose frames are two different lengths.

### VC-1 / Windows Media Video 9

Intra pictures of the Simple and Main profiles, which is the first rung of SMPTE 421M and where this
stops. What it covers is the whole of clause 8.1: the picture layer, the predicted coded block
pattern, the differentially coded DC with both of its tables, the three-dimensional run-level AC
coding with all eight coding sets and all three escape modes, DC and AC prediction with the scan each
implies, both quantisers, the integer inverse transform of Annex A, and overlap smoothing.

The sequence header is not in the bitstream. Simple and Main profile state it as the thirty-two bit
`STRUCT_C` of Annex J, which the container carries as the stream's private data — so a Windows Media
Video stream cannot be decoded from its packets alone, and the demuxer's habit of handing that data
across untouched is what makes it decodable at all. Four bits of it are reserved and the standard
fixes all four, which is how thirty-two bits with no length, no signature and no checksum can be
recognised as a sequence header rather than something else.

Thirty-five intra pictures of seven files were decoded here and by ffmpeg and compared plane by
plane: Simple and Main profile, picture quantisers from 3 to 13, both the uniform and the nonuniform
quantiser, overlap smoothing on and off, both DC tables, and all four intra and all four inter coding
sets. **Every sample of every plane is identical** — 16.1 million samples, none differing anywhere.
Each picture also consumes its packet to within a byte, which is the cheapest evidence there is that
the bitstream was read the way it was written.

What refuses, by name: predicted, bidirectional and skipped pictures, each as what it is, because
every one of them needs motion compensation against a reference this builds no part of; the Advanced
profile, under its own codes, since it carries a sequence header and entry point inside a byte stream
and shares only its block layer; and multi-resolution coding, range reduction and the in-loop
deblocking filter, where the sequence header signals them.

`WMVA` is one of those codes and not a second name for `WMV3`, which the name invites. It is Windows
Media Video 9 Advanced Profile as it was written before the profile was standardised, and ffmpeg maps
it to VC-1 rather than to WMV3 — so what follows the tag is a markered sequence header and entry
point, not `STRUCT_C`. Reading it as `STRUCT_C` would find a profile and a quantiser in bits that mean
something else, which is why it sits beside `WVC1` and not beside `WMV3`.

One note on the source. The freely circulating committee draft of SMPTE 421M prints its three intra
scan tables twenty-four columns wide on a page that fits twenty-three, so two cells of each fall past
the margin and are absent from the document. Each scan is a permutation of 0 to 63, so which two
values are missing is not in doubt; which position each belongs in follows from the scan's own
geometry, and all three scans are exercised by the frames measured above.

### Microsoft MPEG-4 version 2

The middle of the three variants Microsoft derived from MPEG-4 Part 2 before Windows Media Video, and
the one that turns out to be nearly all standard underneath. Intra and predicted pictures both, which
is the whole format — it has no bidirectionally coded pictures.

There is no start code, no sequence header and no video object layer header anywhere in the
bitstream. A packet is a picture, and the picture header is seven bits — two for its type, five for
the quantiser it uses throughout — plus five more for an intra picture's slice count or one for a
predicted picture's skip flag. Everything ISO/IEC 14496-2 states once per layer is fixed rather than
signalled, so the picture size comes from the container and there is nothing left to refuse.

**The tables are mostly the standard's**, which is the finding that decides the shape of the whole
decoder. The luminance coded block pattern is Table B-8 unaltered. The run-level codes are Table B-16
for an intra luminance block and Table B-17 for an intra chrominance block and for every block of a
predicted macroblock, both unaltered — the split is between the two tables rather than between intra
and predicted macroblocks, which is not something a reader of the standard would guess. The intra DC
size codes are Tables B-13 and B-14 with every bit inverted, so a differential of nought is `100`
where the standard writes `011`. The motion vector difference is Table B-12 with the sign taken out of
the code and read as a bit of its own, which works because the standard's codes for a difference and
its negation differ in nothing but their last bit. Only two small tables are Microsoft's own: the
chrominance pattern of an intra macroblock, and the eight macroblock types of a predicted picture.

What else differs is small and each piece is invisible until it is not. A macroblock has one motion
vector and never four. The quantiser is stated once per picture and the macroblock layer cannot
change it, which is why the alternating current prediction here needs no rescaling. Vectors reach
thirty-one and a half samples either way rather than a range the picture chooses. The intra DC step is
eight at every quantiser, where the standard varies it by a table. The DC gradient test uses `<=`
where the standard uses `<`, and the two disagree exactly where the gradients are equal — which is
everywhere in a flat region. A predicted macroblock states its luminance pattern inverted unless both
of its chrominance bits are set. And the second of the three escape forms adds nothing to the run it
recovers where the standard adds one, which is a single `+ 1` that lands every later coefficient of
the block one position out and still decodes.

Sixty-four encoded streams, four thousand four hundred frames, were decoded here and by ffmpeg and
compared plane by plane on every frame: four sources, sizes from 64x64 to 352x288, quantisers 3, 8, 16
and 25, and groups of pictures of one frame, twelve and a thousand. **Forty-nine of the sixty-four are
identical on every sample of every plane of every frame.** The other fifteen differ by exactly one
level and never by more — 1,910 samples out of some 450 million, at worst 64 samples of a frame of
152,064. That comparison is against ffmpeg's floating-point inverse transform; against its default
integer one the residual is larger and it is the transform's rather than the decode's, which is what
identifies it, since ISO/IEC 14496-2 Annex A specifies the inverse transform as an accuracy bound
rather than as an algorithm. The bit-level reading was checked separately over 2,960 pictures, every
one of which consumed exactly the bits it should, exercising all three escape forms.

What refuses, by name: version 1 and version 3, which are different bitstreams sharing this one's
name.

### Windows Media Video 7

WMV1 is Microsoft MPEG-4 version 3 with differences, and the decoder is the version 3 one taught them
from the WMV1 paths of FFmpeg's `libavcodec/msmpeg4dec.c`, `msmpeg4.c` and `h263dec.c`, with WMV1's DC
steps, scans and inter-intra code from `msmpeg4data.c` and `msmpeg4_vc1_data.c`, all LGPL-2.1-or-later.
The differences: the extension header — frame rate, bit rate, flip-flop rounding — sits inside the intra
picture header rather than after the picture; above 50 kbit/s a picture may say that each coded macroblock
restates its run-level table; below 320x240 at 128 kbit/s or less, an intra macroblock of a predicted
picture states a prediction direction and takes the DC of its first luminance block and of its
chrominance from the mean of the reconstructed samples beside or above it; DC and AC prediction cross
slice boundaries; the gradient test is strict; the second escape's run is one short in intra blocks too;
and the third escape states its level and run lengths at its first use in a picture. A block that runs
past its sixty-fourth coefficient is ended at the sixty-third with the stray coefficient dropped, which
is what FFmpeg does and what real files need. WMV1 is held to FFmpeg's integer `simple_idct`, which is
what FFmpeg decodes it with — the version 1 to 3 decoder keeps the floating-point transform it was
measured with.

Measured against FFmpeg's `yuv420p` planes, decoded with `-flags +bitexact`: 4,216 pictures, every one
identical. 3,886 are `samples.ffmpeg.org/V-codecs/WMV1/Damien.wmv`, an ASF film, about which FFmpeg logs
a block overflow and a damaged macroblock while producing exactly the pictures decoded here. The rest are
seven streams FFmpeg's own `wmv1` encoder wrote, at 64 kbit/s to 1 Mbit/s and quantisers 2 to 20, 160x120
to 352x288 and the odd 200x150, between them covering inter-intra prediction and per-macroblock tables.
The bit-exact flag matters: without it FFmpeg's x86 half-sample averaging without rounding is an
approximation, which put two chrominance samples of one picture a level out and was traced to that
rather than to the decode. The raw-picture comparisons against FFmpeg ask for it now.

The encoder is the Microsoft MPEG-4 one writing WMV1's header, scans, DC steps and third escape, and
reconstructing with `simple_idct`. It states 255 kbit/s in the extension header, which keeps inter-intra
prediction off and per-macroblock tables unused. FFmpeg decodes what it writes, in AVI and Matroska and
with noise pictures that force the escapes, to exactly this decoder's pictures.

### Windows Media Video 8

WMV2 keeps WMV1's block layer — the run-level tables, the three escapes, the DC prediction and steps,
the scans — and the decoder takes it from the WMV1 one unchanged but for the transform. Everything
around it is converted from FFmpeg's `libavcodec/wmv2dec.c`, `wmv2dsp.c`, `intrax8.c`, `intrax8dsp.c`
and the H.263 loop filter in `h263.c` and `h263dsp.c`, with `wmv2data.c`'s scans, `msmpeg4data.c`'s
three predicted-macroblock tables and `intrax8huf.h`'s Huffman tables transcribed by script, all
LGPL-2.1-or-later. The four bytes after the `BITMAPINFOHEADER` say which tools the stream uses:
quarter-sample motion, the loop filter, adaptive transforms, IntraX8 pictures, the chosen vector
predictor, per-macroblock run-level tables, and how many slices a picture has.

What differs from WMV1, and where it bites. Every 8x8 block goes through WMV2's own transform — rows
shifted by eight, columns by fourteen, with a 181/256 rotation for the odd terms — intra and predicted
alike; an adaptively split block goes through FFmpeg's `simple_idct` 8x4 or 4x8 halves instead, and a
half that runs past its thirty-second coefficient lands on the DC, because FFmpeg's 64-entry scans are
zero past the 32 they hold. The predicted macroblock's joint type and pattern comes from one of three
tables picked by the quantiser band and a stated index. The skip map comes ahead of every macroblock in
one of three layouts — a bit each, a bit a row or column then a bit each — and a row or column map that
skips everything makes the picture no picture: FFmpeg returns nothing for it and does not flip the
rounding, so neither does this decoder. The vector predictor is the left neighbour on a slice's first
row and otherwise the median with nought standing in for a neighbour outside the picture, unless the
left and upper neighbours disagree by eight half-samples and the stream lets the macroblock choose.
Quarter-sample motion filters the luminance with (-1, 9, 9, -1)/16 and averages in an extra horizontal
quarter step where the vector is odd; the source position is clipped to sixteen samples outside the
picture's stated, not macroblock-aligned, size and its fraction dropped there, as FFmpeg does. The
deblocking filter is H.263's Annex J one run in FFmpeg's order, a skipped macroblock filtered with a
quantiser of nought. Rounding flips at every predicted picture and is set by every intra one.

IntraX8 is a separate picture coder: 8x8 blocks predicted from the filtered samples above and beside
them in one of twelve directions, chosen by the neighbours' history and a stated correction, with an
AC compensation of the DC's own leakage, an optional quantisation matrix, its own DC, AC and orientation
tables chosen once a picture, a flat-block shortcut, and its own loop filter applied as each block is
placed. Its quirks are FFmpeg's and kept: the run estimate takes the upper-left neighbour into account
wherever x and y share a bit, not only away from the edges.

Measured against FFmpeg's `yuv420p` planes, decoded with `-flags +bitexact`: 30,209 pictures, every one
identical. They are the eight films of `samples.ffmpeg.org/V-codecs/WMV8` and its `j-frames` directory —
320x240, 640x360 and the 294x166 of `703.wmv`, which is not a whole number of macroblocks. Between them
they hold 443 J-frames, 45,000 deblocked pictures, 19,000 with quarter-sample motion, every adaptive
transform at every level it can be chosen at, all four skip-map layouts and both outcomes of the chosen
predictor; FFmpeg's "ignoring overflow" over one of them is the WMV1 block overrun, read the same way here.
What FFmpeg's own `wmv2` encoder writes — which states the quarter-sample, adaptive-transform, J-frame and
per-macroblock-table flags and uses none of them — decodes to FFmpeg's pictures as well, with and without
`+loop`, at sizes that are and are not whole macroblocks.

The encoder is the Microsoft MPEG-4 one writing WMV2's picture header, skip map, macroblock tables and
vector predictor, with every optional tool off in the extension header and one slice. It reconstructs
with WMV2's transform and the alternating rounding the format makes compulsory, and avoids the row and
column skip maps so that a picture of nothing but skipped macroblocks is still a picture. FFmpeg decodes
what it writes, in AVI and Matroska and with noise pictures that force the escapes, to exactly this
decoder's pictures.

### Lagarith

Converted from FFmpeg's `libavcodec/lagarith.c`, `lagarithrac.c` and `lagarithrac.h`, LGPL-2.1-or-later,
with the probability header's variable-length code copied exactly. The probability table is rescaled to
a power of two by FFmpeg's soft-float reciprocal and multiply, which reproduce in integers the x86 floating
point the reference encoder rescaled with, the remainder handed out round the first 128 non-zero entries.
The range decoder reads every byte one bit late, as the reference does. FFmpeg's hash table for finding a
symbol is only a start for a linear search, so a binary search for the first cumulative probability above
the code value gives the same symbol. Zero runs carry across lines and, as in FFmpeg, across planes. RGB
planes run bottom-up, with red and blue coded as differences from green; YUY2 has its own first two rows.

Measured against FFmpeg's planes, decoded with `-flags +bitexact`, over `samples.ffmpeg.org/V-codecs/lagarith/`
and the FATE suite's `lagarith/`: ten films, every picture identical, in RGB24 (306 pictures compared),
RGBA (136), YUY2 (67, up to 1920x1080) and YV12 (113, the comparison's byte budget reached). FATE's
`lagarith-1.3.27-black-frames-and-off-by-ones.avi` is among them. Its empty packets are dropped frames and
give no picture in either decoder. The measure is FFmpeg's decode, which FFmpeg's own tracker once
recorded as not bit-exact with the reference. FATE now carries the sample from that report, but
`lagarith.dll`, the reference decoder beside the samples, was not run.

The encoder is this package's own: each plane is predicted with the decoder's predictors run forwards.
The probability table is its residue counts, halved until the total fits 23 bits. The range encoder
mirrors the decoder at twice its scale, so the decoder's one-bit offset becomes a byte boundary, and it
carries into bytes already written. A plane of one value is coded as solid, and so is a picture of one
colour. A plane the coder would enlarge has its residues stored. A 64x48 gradient codes to 985 bytes of
4,608, and noise to eight bytes over the raw size. FFmpeg decodes what it writes, in all four layouts, in
AVI and Matroska, to exactly the pictures given.

### YUY2 Lossless Codec (YLC)

Converted from FFmpeg's `libavcodec/ylc.c`, LGPL-2.1-or-later, with its four 225-entry residue tables parsed
out mechanically. The Huffman tables are built from 256 counts a table in each packet by `build_vlc`'s own
pairing — the two smallest non-zero counts, the second smallest on the left — and the codes are the
complement of the path to each leaf. That pairing is followed exactly, its edge case included: with fewer than
two non-zero counts the root is leaf 255. Both regions are read from byte-swapped 32-bit words, the picture's
only where a word is whole. A group of four YUYV bytes is a flag and one first-table symbol — one of the
residue quads, or a skip of two to thirty-two unchanged groups that may cross rows — or four literal codes,
the second luminance coded as its sum with the first. Prediction is the gradient, left plus top minus top-left,
with left and top-left carried from one row into the next.

Measured: every one of the 100 pictures of `samples.ffmpeg.org/V-codecs/ylc0.avi` is identical to FFmpeg's
`yuv422p` planes.

The encoder is this package's own, FFmpeg having none. It takes residues from the predictor run forwards,
skips a run of two or more all-zero groups, writes a group the residue tables hold as that symbol and any
other as literals, and builds tables from its own counts through the decoder's construction. Counts are
flattened until no code passes the thirty bits FFmpeg can read. A 320x240 gradient codes to 568 bytes of
153,600. Noise grows by a twenty-fifth, since YLC has no stored form and a flag bit goes with every group.
FFmpeg decodes what it writes to exactly the pictures given.

### 8088flex TMV

Container and codec converted from FFmpeg's `libavformat/tmv.c` and `libavcodec/tmv.c`, with the IBM CGA font
from `libavutil/xga_font_data.c` and the CGA palette from `libavcodec/cga_data.c` parsed out mechanically, all
LGPL-2.1-or-later. The file is a twelve-byte header — `TMAV`, sample rate, sound bytes a frame, compression
method 0, the screen's columns and rows, and feature bits for 512-byte padding and stereo — and then, frame
after frame, a screen of character and attribute bytes and a block of unsigned 8-bit sound. The frame rate
is the sound's. A cell is drawn with the CGA font, the attribute's low nibble the foreground and its high
nibble the background, all sixteen colours of it as FFmpeg draws it rather than blinking. The sound is
handed out as WAVE format 1 with an 8-bit WAVEFORMATEX, so a remux into AVI carries it unchanged.

Measured: all 110 pictures of the FATE suite's `tmv/pop-partial.tmv` — the only sample anywhere, truncated
inside its last frame — are identical to FFmpeg's RGB, and its 40,480 sound bytes are FFmpeg's.

The encoder is this package's own, FFmpeg having none. Each cell's pixels go to their nearest CGA colours.
The two most frequent become background and foreground, and the glyph nearest the resulting mask is
chosen, tried both ways round. A screen drawn from the font comes back exactly; any other picture is
approximated. The writer pads a film with silence, four hundred samples a frame at the video's rate, when
it is given no sound, because a TMV film is paced by its sound. FFmpeg reads both the container and the
codec this writes, to exactly the pictures this decoder produces.

### Chronomaster DFA

Container and codec converted from FFmpeg's `libavformat/dfa.c` and `libavcodec/dfa.c`, LGPL-2.1-or-later.
The film is a 128-byte `DFIA` header — version, frame count, width, height, milliseconds a frame, and 0x80
at byte 16 in every known film — and then frame after frame a run of chunks, each a name, a size and a
type, ended by `EOFR`. A frame is handed to the decoder as FFmpeg's demuxer hands it over: every chunk up
to and including the `EOFR` header. The version travels to the decoder as two bytes of codec private data,
as FFmpeg's extradata.

The decoder keeps one eight-bit picture that each frame's chunks rewrite: `COPY` raw, `TSW1` and `DSW1`
LZ77 over byte pairs (`DSW1` with skips), `BDLT` and `WDLT` line deltas of bytes and of words, `TDLT`
copy-and-skip pairs, `BLCK` a clear, and `DDS1` the LZ77 again with every pixel doubled both ways. The
palette is 6-bit, taken to eight bits by FFmpeg's shift of the whole 24-bit value, carries and all.
Chunks are read through a cursor that yields zero past the end, as FFmpeg's `GetByteContext` does; a back
reference of distance zero copies nothing, as `av_memcpy_backptr` does; and a damaged chunk leaves the
picture as far as it got, so the next frame draws over that, as FFmpeg's does. Version 0x100 films store
four quarter-width columns of lines and are drawn in display order.

One departure. FFmpeg's `DDS1` skip tests `frame - frame_end < v`, which no skip inside the picture can
pass, and a `DDS1` picture cannot be drawn without skips, so FFmpeg refuses all of them: the last 56
frames of `0000.dfa` never appear. This decoder tests `frame_end - frame < v`. Its oracle for those frames is
FFmpeg n9.1's own chunk decoders, compiled on their own behind a stand-in for `GetByteContext`: left as
they are, they reproduce FFmpeg's output for all four films byte for byte, and with the one comparison
turned round they draw every `DDS1` frame.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 553 pictures it draws of `0000.dfa`, `0001.dfa`,
`0002.dfa` and `LOGOS.DFA` are identical to this decoder's, and all 609 pictures of the four films are
identical to the corrected chunk decoders'. The test keeps that build's SHA-256 for each film.

The encoder is this package's own, FFmpeg having none. Each frame is a `PAL1` chunk when the palette
changes, then the smallest of `COPY`, `BLCK`, `TSW1` from the first changed byte, and `DSW1`, which skips
unchanged runs and otherwise copies back or writes pairs, both matching at even distances within
`TSW1`'s reach of 16,382 bytes. Only the first picture is written whole, since DFA has no index to seek by.
An `Indexed8` picture keeps its indices, its palette taken to six bits a component; anything else goes to
a fixed six-seven-six colour cube. Re-encoding the decoded real films gives every picture back exactly, in
803,442 bytes against `0001.dfa`'s 815,704, 973,210 against `0002.dfa`'s 958,832, and 3,905,854 against
`LOGOS.DFA`'s 5,082,797. FFmpeg reads the container and the codec this writes, to exactly this decoder's
pictures.

### Deluxe Paint Animation

Container and codec converted from FFmpeg's `libavformat/anm.c` and `libavcodec/anm.c`, LGPL-2.1-or-later.
The film is Electronic Arts' large-page file: a 128-byte `LPF ` header naming `ANIM`, the picture size, the
record count, the frame rate and a flag for a looping last delta; 128 bytes of colour-cycling ranges; a
palette of 256 little-endian `0x00RRGGBB` entries; a table of 256 pages; and the pages, 64 KiB apart, each
stating the first record it holds, how many and their bytes, then their sizes and the records. The cycling
ranges and palette reach the decoder as codec private data, as FFmpeg's extradata.

FFmpeg's demuxer is followed exactly where it is particular. A page is found by the number of the record
after the last page's, so pages need not lie in order, and every record a page lists is read from its
first. The header's record count, one less where there is a last delta, is consulted only when the next
page is looked for, so a last delta is left out only where it opens a page of its own: `Vrs.anm` has one
page and all 26 of its records are read.

A record is `0x42`, a zero, two bytes nobody reads and RunSkipDump operations on one persistent picture: a
count byte dumps or, with its top bit, skips; a zero byte is followed by a count and a pixel to fill; and
`0x80` is followed by a word whose top two bits choose a skip, a skip of 0x4000 more, a dump or a fill, a
zero count with type zero ending the record. Operations run line by line, and one that passes the end of
the picture, or a dump the record cannot supply, ends the record where it stands. An empty record holds
the last picture; FFmpeg yields no picture for it, and neither does this decoder. `Hyytel__in_space_by_MukaSmarts.anm` has
2,194 of them among its 4,696 records.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 2,848 pictures of `CINEOV2.ANM`, `INTRO1.ANM`,
`SW.ANM`, `Vrs.anm` and `Hyytel__in_space_by_MukaSmarts.anm` are identical.

The encoder is this package's own, FFmpeg having none. The film has one palette, in its header: the first
picture's when that is `Indexed8`, a six-seven-six colour cube otherwise, and a later picture in other
colours is taken to the nearest in it. The stream's description carries the palette once the first
picture is encoded, which is when the Viewer and the tests ask for it. The first record writes every pixel;
later ones skip what has not changed, fill runs of three or more and dump the rest. The writer packs the
records in order into pages, padding every page but the last to its 64 KiB as Deluxe Paint does, and a
record must fit one page, which bounds a picture at about 65,000 pixels. Re-encoding the decoded real
films, picture for picture, gives every picture back exactly and comes out smaller than every original:
642,724 bytes against `CINEOV2.ANM`'s 655,497, 428,293 against `INTRO1.ANM`'s 452,911, 411,361 against
`SW.ANM`'s 418,832 and 27,233 against `Vrs.anm`'s 32,498. FFmpeg reads the container and the codec this
writes, to exactly this decoder's pictures, a film of several pages included.

### TechSmith Screen Codec 2

Converted from FFmpeg's `libavcodec/tscc2.c`, LGPL-2.1-or-later, with the quantisers and the DC, count
and AC code tables transcribed mechanically from `tscc2data.h` by a script that parsed the C initialisers.
Codes are canonical, assigned from their lengths in listed order as `ff_vlc_init_from_lengths` assigns them,
and read least-significant bit first, so the first bit read is a code's first bit.

A frame is a type byte — 0 repeats the last frame and yields no picture, as in FFmpeg — two quantisers
from 2 to 14, a byte nobody reads, a run-length map giving each sixteen-by-eight macroblock one of four
properties (0 and 3 skip it; 1 and 2 choose a quantiser), and a row of macroblocks at a time, each row's
length in one odd byte or a doubled 32-bit word. A coded macroblock carries each of its three full-size
planes as a fill, 128 raw samples, or eight four-by-four blocks: a DC, the first raw and the rest
differences, a count of AC coefficients, and run-and-level codes in zigzag order, each with an escape to
raw bits. The inverse transform is FFmpeg's integer one, and it stores each sample's low eight bits
without clamping, as FFmpeg's does.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 24 whole pictures of the FATE suite's
`tscc/tsc2_16bpp.avi`, the only sample found anywhere, are identical in `yuv444p`. The file is cut off at a
million bytes inside the 25th, which both decoders refuse.

The encoder is this package's own, FFmpeg having none, and lossless. A macroblock that has not changed is
skipped. Each plane of the rest is the smallest of a fill, the transform, and raw samples, the transform
taken only where it reproduces every sample: the coefficients are found by inverting the transform's
integer matrix about the block, rounding to quantiser 2, the finest, and decoding to check. Re-encoding
the sample's 24 pictures gives each back exactly in 884,465 bytes against TechSmith's 880,934. FFmpeg
decodes what it writes to exactly this decoder's pictures.

### Dxtory

Converted from FFmpeg's `libavcodec/dxtory.c`, LGPL-2.1-or-later. A frame opens with sixteen bytes whose
first four, big-endian, name the layout — BGR24, 4:2:0, 4:1:0 or 4:4:4 YUV, RGB565 or RGB555 —
whether it is uncompressed (version 1) or coded (version 2), and in bit 0x20 whether it is stored bottom up.
Version 1 is the samples in a fixed order, chroma offset by 0x80. Version 2 is a table of slices, each
sixteen bytes of header and then symbols read least-significant bit first: per channel a list of eight
recent values, a run of ones naming an entry and moving it to the front, or a zero and a new value pushing
the list along. The 5- and 6-bit layouts keep shorter lists and widen each value to eight bits.

The odd-size paths are FFmpeg's, and three of them are worth knowing. Version 2's margins read a symbol or
two for samples past the right edge; they are decoded into padding, so the symbols line up and nothing
shows. Version 1's 4:1:0 frame odd both ways copies its bottom-right samples to the start of the rows, and
that is reproduced. Version 1's 4:2:0 frame of odd width stores each pair of rows' last luma sample one place
past the edge and never fills the last column; FFmpeg's picture holds whatever its buffer held there, and
this decoder stores the sample in the last column instead. Version 2's 4:2:0 frame of odd height reads only
every other luma sample of its last row, so no encoder can carry the rest; FFmpeg leaves them unset and so
does this decoder.

Measured against FFmpeg n9.1 with `-flags +bitexact`: the FATE suite's `dxtory/dxtory_mic.avi`, the only
sample found, is cut off after its first 4:2:0 picture, which is identical. Frames crafted from noise in every
version 1 layout, upright and flipped, at even and odd sizes FFmpeg fills completely, and version 2 frames
of the 5- and 6-bit layouts made of random symbols, all decode as FFmpeg decodes them.

The encoder is this package's own, FFmpeg having none, and lossless: one slice of symbols a frame, each
sample the list entry that holds it or a new value. A 4:2:0, 4:4:4 or 4:1:0 picture keeps its layout and
anything else goes as BGR; the first picture decides for the film. A 4:2:0 picture of odd height goes as
4:4:4, each chroma sample repeated over its block, because of the last row above. FFmpeg decodes what it
writes, at even and odd sizes in every layout, to exactly this decoder's pictures.

### FM Screen Capture

Converted from FFmpeg's `libavcodec/fmvc.c`, LGPL-2.1-or-later. The picture is a bottom-up buffer of rows
padded to 32-bit words, divided into blocks of 84 words by 112 rows, a remainder under 37 words or 49 rows
joining the block before it and a larger one standing alone. A key frame unpacks a whole new buffer; any
other frame lists the blocks it changes and unpacks each one's XOR. Two packers: type 2 is LZO1X, and type 1
is FM Screen Capture's own LZ77, whose literal runs must each be followed by a back reference, whose raw
blocks of 280 bytes or a power of two are reached only between back references, and whose long back
reference of distance zero ends the stream. Both decompressors keep FFmpeg's control flow exactly, because
they depend on exactly where a read past the end yields zero and where a back reference is clamped to the
buffer's start. As in FFmpeg, block deltas are unpacked in the order a frame lists them and applied in
block order.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 718 pictures of the FATE suite's two films and
`samples.ffmpeg.org`'s two, between them both packers, are identical.

The encoder is this package's own, FFmpeg having none, and lossless at 24 bits a pixel: a key frame first,
then only the blocks that changed, as XOR, all packed by type 1 with a hash-chain match finder. An unchanged
frame is eight bytes. FFmpeg's block layout leaves a picture under 49 rows, or under 37 words a row, with no
block at all, and it refuses such a stream; so does this encoder. Re-encoding the real films gives every
picture back exactly, in 1,421,428 bytes against `6-methyl-5-hepten-2-one-CC-db.avi`'s 1,786,965 and
1,646,987 against `skrzyzowanie4.avi`'s 2,227,139, but 154,474 against the LZO-packed
`fmvcVirtualDub_small.avi`'s 131,694. FFmpeg decodes what it writes to exactly this decoder's pictures.

### Brooktree ProSumer

Converted from FFmpeg's `libavcodec/prosumer.c`, LGPL-2.1-or-later, its code table copied exactly. A frame is
a 32-byte header — `BTIC`, a version of 2, and at byte 28 the payload's length — and a stream of nibbles,
read from the top of each little-endian 32-bit word. The nibbles form a prefix code of one to three nibbles
for pairs of residual bytes and for runs of zero words; two zero nibbles escape to a literal pair. FFmpeg
decodes through a table of twelve-bit look-aheads that may hold up to three codes at once, and this decoder
builds the same table the same way. The residuals predict each 32-bit word from the one above as
`(((above >> 3) + (residual & 0x3F3F3F3F)) << 3) & 0xFCFCFCFC`, the shift carrying bits between bytes, the
first row from a row of 0x80. The result is 4:1:1 YUV — each eight pixels U Y V Y U Y V Y Y Y Y Y — of six
bits a sample, stored bottom up.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 472 pictures of `samples.ffmpeg.org`'s `cnn1.avi`
and `test7.avi` are identical.

The encoder is this package's own, FFmpeg having none. ProSumer keeps six bits a sample, and because the
predictor carries bits across a word's bytes not every combination of samples is reachable, so each residual
byte is chosen in turn, from the lowest, to land its own sample and the next one's lowest bit as near as
possible. Pairs the table holds take their code, runs of zero words take theirs, and the rest are escaped.
FFmpeg decodes what it writes to exactly this decoder's pictures. Lossy, because ProSumer is.

### Canopus HQ and HQA

Converted from FFmpeg's `libavcodec/hq_hqa.c` and `hq_hqadsp.c`, LGPL-2.1-or-later, with the quantiser
matrices, the quantiser map, the AC code, the 22 profiles and their macroblock orders of `hq_hqadata.h`
transcribed mechanically by a script that parsed the C initialisers; the coded-block-pattern code is HQX's.
An HQ frame is `UVC` and a profile number — a fixed size, a slice count and a table of macroblock positions —
and the slices' offsets; each slice decodes its share of the table in order, a 16x16 macroblock at a time:
a quantiser group, an interlace flag, and eight blocks, each a nine-bit DC, one of the group's four matrices
for its plane, and run-and-level codes scaled by the matrix entry at their zigzag position. An HQA frame is
`HQA1`, any size, one quantiser group, and eight slices, each taking every eighth macroblock along a
diagonal; a macroblock opens with a coded-block pattern over alpha, luma and chroma, and reads its matrix
choice before its DC. The inverse transform is FFmpeg's: rows then columns, products wrapping as unsigned
32-bit values, sixteen-bit intermediates. A profile number past the table falls back to profile 0, and a
slice that cannot be placed ends the frame there, as in FFmpeg.

Measured against FFmpeg n9.1 with `-flags +bitexact`: the FATE suite's `canopus/hq.avi` (8 pictures, 720x576),
the interlaced `hq25i.avi` (1920x1080) and `hqa.avi` (1920x1080, alpha) are identical in every plane.

The encoder is this package's own, FFmpeg having none. HQ for a picture of a profile's size, HQA for any
other or for a picture with alpha; progressive, quantiser group 0, the forward transform a projection onto
the decoder's own basis, and each block at the finest of its four matrices that keeps every level within the
code's 255. An HQA slice with no macroblock still gets a byte, because FFmpeg stops at an empty slice.
FFmpeg decodes what it writes, HQ at two profiles and HQA at odd sizes, to exactly this decoder's planes.

### Canopus HQX

Converted from FFmpeg's `libavcodec/hqx.c` and `hqxdsp.c`, LGPL-2.1-or-later, with the DC, AC and
coded-block-pattern code tables of `hqxvlc.h` and `hq_common.c` and the quantiser tables of `hqx.c`
transcribed mechanically by a script that parsed the C initialisers. The DC codes are given outright; the
AC codes are canonical from their lengths, assigned in listed order as `ff_vlc_init_from_lengths` assigns
them, each symbol a level and a run.

A frame is `HQ`, a byte naming the layout — 4:2:2 or 4:4:4, with or without alpha — and whether it is
interlaced, the DC precision of 9, 10 or 11 bits, the size, and seventeen offsets bounding sixteen slices.
Each slice holds a share of the 16x16 macroblocks dealt out tile by tile in a shuffled order, which this
decoder follows exactly; every macroblock is visited once. A macroblock chooses one of sixteen sets of four
quantisers, and each eight-by-eight block one of those four and so one of six AC tables. Alpha layouts open
each macroblock with a coded-block pattern, and an uncoded block is transparent. The inverse transform is
FFmpeg's: its column-pass products wrap as unsigned 32-bit values, both passes store sixteen-bit
intermediates, and the twelve-bit result is widened to sixteen as `(v << 4) | (v >> 8)`. A slice whose
offsets are out of order is skipped, as FFmpeg skips it.

Measured against FFmpeg n9.1 with `-flags +bitexact`: the FATE suite's `canopus/hqx422.avi` (4:2:2, 720x576)
and `hqx422a.avi` (4:2:2 with alpha, 1920x1080) are identical to FFmpeg's in every plane, alpha included.

The encoder is this package's own, FFmpeg having none. The first picture chooses the layout: 4:2:2 YUV stays
4:2:2, anything else goes as 4:4:4, with alpha where the picture has it; the 4:2:2-with-alpha layout is
written too, though no input format chooses it. Progressive, 11-bit DC precision, quantiser set 2. The forward
transform is a projection onto the basis of the decoder's own inverse transform, measured by running it on
one coefficient at a time, and each block takes the finest of its four quantisers that keeps every level
within the tables' 255. A run or level a table lacks is reached through its level-zero codes. A small picture
leaves some slices no macroblock; FFmpeg complains of a slice with no bytes, so each gets one. FFmpeg decodes
what it writes in all four layouts to exactly this decoder's planes.

### Electronic Arts TQI, TGQ, Madcow and TGV

Converted from FFmpeg's `libavcodec/eatqi.c`, `eatgq.c`, `eamad.c`, `eatgv.c` and the inverse DCT the first
three share in `eaidct.c`, all LGPL-2.1-or-later, with `ff_inv_aanscales`, the MPEG-1 default intra matrix
and the zigzag copied exactly. The container learned the chunks each arrives in from
`libavformat/electronicarts.c`: `pIQT` for TQI, `TGQs`/`pQGT` for TGQ, `MADk`/`MADm`/`MADe` for MAD and
`kVGT`/`fVGT` for TGV. A chunk's size may be big-endian, which is detected as FFmpeg does, by the size
being larger than its own byte swap. After `1SNe`, `SCEl`, `SEND` or `SEEN` the reader skips to the next
header chunk, as FFmpeg does, which is what makes the films that carry several sound headers read through to
the end. TQI pictures are handed out without their chunk header, as FFmpeg's demuxer hands them to its
decoder; the others keep theirs.

TQI is MPEG-1 intra coding under a matrix derived from the chunk's quality byte, its bitstream byte-swapped
in thirty-two-bit words. The DC sizes are read with the MPEG-2 tables, a superset of MPEG-1's. TGQ has a
coefficient code of its own, read least-significant bit first, and a macroblock is a full block set, a
DC-only one, or a copy from the last picture. MAD's bitstream is byte-swapped in sixteen-bit words, and its
quantiser matrix, stored as sixteen-bit unsigned values, is read through a signed sixteen-bit pointer: an
entry the header's scale takes past 32767 acts negative, and the real films depend on that. TGV's key
pictures are packed by an LZ77 variant and its predicted pictures are four-by-four cells from a
per-picture codebook or copied with motion from the last picture, the bitstream again
least-significant bit first.

Measured against FFmpeg n9.1 with `-flags +bitexact`: TQI, all 1,142 pictures of the real films found; TGQ,
all 278; MAD, all 4,832 pictures of seven films; TGV, all 2,309 pictures of five films as RGB.

The four encoders are this package's own, FFmpeg having none. The forward transform is a projection onto
the basis of EA's own inverse DCT, so what the encoder rounds toward is what the decoder reconstructs. TQI
writes every picture intra at quality 90. TGQ writes quality 90, a key picture every twelfth, copies
macroblocks that have not changed, and writes a macroblock too busy for its one-byte length as its DC values
alone. MAD writes quantiser scale 4, below which its matrix stays inside the sixteen bits FFmpeg reads it
through, and codes a predicted macroblock as a copy with a DC offset where that is close and as intra
where it is not. TGV keeps an `Indexed8` picture's own palette, a new palette starting a key picture, and
takes anything else to a fixed six-seven-six colour cube; it copies unchanged cells and writes the rest raw,
so a picture already in its palette comes back exactly. Each encoder's reference is its decoder's reading
of the packet just written.

The writer opens a silent TGQ or TQI film with an `SCHl` header that declares no sound and states the frame
rate, without which FFmpeg's probe does not recognise the film. FFmpeg's header search reads up to five
chunks for both a sound and a picture header, so a silent film shorter than five chunks is padded with
`SCEl` end chunks, which it steps over. FFmpeg decodes what all four write to exactly the pictures this
package's decoders produce.

### Ut Video

Lossless and intra only, and the capture codec of the three here that is still in active use. A
sample is predicted from its neighbours, the difference is Huffman coded with one table a plane, and
the plane is cut into horizontal bands that share the table but nothing else — which is what lets a
decoder with four cores use them, and is the reason the codec exists.

Six colour spaces in eight codes. `ULRG` and `ULRA` are full-range colour, with and without
transparency; the digit in `ULY0`, `ULY2` and `ULY4` is the chroma subsampling and `ULH0`, `ULH2` and
`ULH4` are the same bits against BT.709's primaries rather than BT.601's. All four prediction methods
are read: none, left, the gradient, and the median of the two and the plane through them.

**Almost none of the coding is written down.** The author publishes the codes and their colour
spaces; the community write-up adds the sixteen bytes of stream description, the order of a plane's
parts, that a slice starts at `height * index / slices`, and that codes run from the longest length
down. Everything else was established here by measurement, and each piece is recorded in the code
beside what reading it the other way does to a picture:

  - **The bits are in little-endian words**, as HuffYUV's are, so every four bytes of a slice have to
    be turned round. Read in file order a plane decodes for a dozen samples and then wanders.
  - **Within one code length the symbols run from the highest down.** Ascending order — what every
    other Huffman format here uses — decodes a plane's short codes correctly and every long one
    wrongly.
  - **Prediction starts a slice at 128, not nought.** It is a running sum, so the starting value never
    leaves it: nought is wrong by exactly that on every sample of every plane.
  - **The median runs on past the end of a row** — the sample left of column zero is the last sample
    of the row above. The gradient does not: it starts every row from the sample above it. The two
    differ nowhere else, and the median's rule usually chooses the sample above anyway, so reading it
    the simple way gets four rows of a forty-eight-row frame wrong and the rest right.
  - **Blue and red are carried as their distance from green plus 128.** The write-up mentions the
    difference and not the 128; without it both planes are out by exactly that, which is a picture
    with its blues and reds inverted rather than one that looks broken. The same write-up gives the
    plane order as green, red, blue, where every file measured here has blue second and red third.
  - **A 4:2:0 frame is cut on whole chrominance rows.** Dividing each plane on its own height instead
    agrees on every frame whose boundaries already land on even rows, and puts the two planes on
    different bands of picture as soon as the slice count does not divide the height.
  - **A plane in which one symbol occurs gives it a length of nought and carries no bits at all.** A
    flat alpha channel produces one on every frame.

163 streams and 883 frames were decoded here and by ffmpeg and compared **plane by plane against
ffmpeg's own planes** — no colour conversion in the comparison, so the chroma siting of the
subsampled formats cannot hide anything — and every sample of every plane of every frame is
identical. That covers every pixel format ffmpeg's encoder writes, both colour-space spellings, slice
counts of one, two, three, four, five and eight, and sizes from 16x16 to 320x240 including several
where the slice count does not divide the height.

ffmpeg's encoder will not write the gradient predictor, so 36 of those streams were coded here and
handed to ffmpeg's decoder instead, which reproduces the picture that went in exactly. That is the
only way that predictor could be measured against anything, and it also puts the rest of the reading
— the code assignment, the word order, the slice division, the decorrelation — under ffmpeg's
judgement rather than this decoder's own.

What refuses, by name: the ten-bit Pro codes and the T2 codes, both different bitstreams sharing the
name and neither published; a frame coded with finite state entropy coding rather than Huffman, which
is the mode version 23 of the codec added and which the stream description flags; an interlaced
stream, since nothing states what the flag does to a frame's rows and no encoder reachable here
writes one to measure against; a code-length table that does not describe a complete code; and a
frame whose parts do not add up to its length.

One note on the source, because it is why this job is shaped the way it is. Microsoft published no
specification for any of the three. The Open Specifications programme documents Microsoft's protocols
and containers, not its codec bitstreams; SMPTE ST 421 standardised Windows Media Video 9 and says
nothing of the three before it; and the one Microsoft document that reaches a nearby codec specifies
motion compensation and deblocking for Windows Media Video 8 while leaving entropy decoding to the
host. The only public description of the bitstream is Michael Niedermayer's *DIVX3 / MS-MPEG4v1-v3 /
WMV7-8* (0.07, 2003, GNU Free Documentation Licence), which gives the syntax in full and then refers
the reader to a reverse-engineered decoder's source for every large table. The syntax here follows
that document; the tables were derived from the bitstream, by building pictures whose content was
known and reading back the codeword that had to stand for it, and — for the four macroblock types no
encoder emits — by writing streams that use a codeword and asking a reference decoder what it made of
them.

Version 3 is out of reach on the same evidence. Each of its pictures chooses which of six run-level
tables, which of two DC tables and which of two motion vector tables it was coded with, and all ten
are Microsoft's own with nothing published anywhere. The motion vector tables pair one code with a
whole vector across some eleven hundred entries, which no encoder can be driven to emit in full, so a
decoder derived from observation would be complete only where somebody happened to look. Version 1 has
no encoder in existence to derive its two macroblock tables from or to check a guess against.

### Theora

Xiph's free specification, and all of it: the three setup headers with their loop filter limits,
interpolated quantisation matrices and eighty Huffman codes; the run-length coded block flags; all
eight macro block coding modes under all eight mode-coding schemes; motion vectors in both of their
codings, with a vector per luma block and the chroma vectors averaged from them; block-level
quantisation indices; the 32-token coefficient alphabet; DC prediction across the four
reference-frame classes; the normative integer inverse transform; whole- and half-pixel prediction
from either reference frame; and the in-loop deblocking filter. All three pixel formats — 4:2:0,
4:2:2 and 4:4:4 — decode.

Theora is On2's VP3 with a specification written for it, and the descent shows in the parts a decoder
has to get exactly right. Its coordinate system is right-handed, so the origin is the bottom-left
corner and every position in the format counts upwards. Blocks are walked in a coded order that is a
Hilbert curve inside each 4x4 super block, with any block past the edge of a plane simply left out —
while DC prediction and the loop filter walk the same blocks in raster order, so both mappings have
to exist. The coefficients are grouped by frequency rather than by block: every block's DC token,
then every block's first AC token, and so on for all 64 positions, with a single end-of-block run
able to finish blocks scattered across the frame and then carry on into the next pass. And the DC
predictor extrapolates a gradient from three neighbours with weights of 29, −26 and 29 over 32, then
checks whether it has run away from any of them by more than 128 and falls back on that neighbour's
own value if it has.

Two rules are easy to read past and change every sample if missed. The inverse transform is normative
to the bit — its intermediate truncations to sixteen bits are part of the specification and not an
artefact of a narrow register, so a decoder with wider ones has to reproduce them deliberately. And a
block whose coefficient count is under two takes a direct-current shortcut that is *not* equivalent
to running the full transform, because it skips those truncations; whether it applies is decided by
the count the token layer kept, not by looking to see whether the other coefficients happen to be
zero.

Twenty-five encoded streams — 1,925 coded frames, 1,717 of them carrying coded blocks — were compared
with ffmpeg's decode of the same bitstreams plane by plane and sample by sample. Every plane of every
frame is identical: not close, not on average, the same bytes. The streams cover all three pixel
formats, quality settings from the lowest to the highest, rate-controlled encodes, a scene change,
heavy motion, still scenes that are almost entirely uncoded, per-pixel noise that is almost entirely
coded, a 250-frame group of pictures, picture sizes that are not a whole number of macro blocks in
either direction, and frames from 100x70 to 1920x1080.

Two notes on measuring it. ffmpeg's Theora decoder emits no picture at all for a zero-length packet,
where section 7.11 defines one as an inter frame with nothing coded — a duplicate frame — so those
208 packets are decoded here and produce the previous picture again; they are excluded from the
comparison, since by construction they are the frame before. And ffmpeg's frame-threaded decode of
this codec is not deterministic on large frames: on four of the streams it left bands of chroma at
zero, differently on each run, and every one of those differences went away under `-threads 1`.

What refuses, by name: a bitstream version other than 3.2, the pixel format Table 6.4 reserves, a
reserved bit that is set in either the identification header or a frame header, a stream that begins
at an inter frame or a duplicate one, a packet that ends part way through its coded data, a Huffman
table with more than 32 entries or a code longer than 32 bits, quant ranges that do not cover the
quantisation scale exactly, and a stream whose container carried no setup headers. There is no
`catch` anywhere that hands back a blank frame or repeats the last one.

### FLIC

Autodesk Animator's format, and the one container here with no demuxer underneath it at all: a file
is its own codec's bitstream, a 128-byte header and then a run of frame chunks with nothing else
between them. Splitting it into the same four contracts as every other format here still asks two
different questions of the same bytes. `FliContainer` answers the first — where a frame begins and
ends, and nothing about what is in it — from a single field, each frame chunk's own four-byte size;
`FlicVideoDecoder` answers the second, walking every palette packet and delta opcode the container
never touches. What a `CodedPacket` carries out of this container is a frame chunk's sub-chunks
verbatim, exactly what a JPEG carries out of a raw Motion JPEG stream: the codec's own bitstream
syntax, not container framing.

One piece of container-shaped judgement still belongs on the demux side: whether a frame carries a
whole-frame picture chunk (`BLACK`, `BRUN` or `COPY`) is what decides `IsKeyFrame`, and that is a
structural fact about which sub-chunk types are present — the same kind of fact an MP4 sample flag or
an ASF key-frame bit states outright — read by scanning six-byte sub-chunk headers rather than by
decoding any of them.

Palette updates (`FLI_COLOR64`, `FLI_COLOR256`), delta-coded frames (`FLI_LC`, the original Animator's
byte-oriented coding, and `FLI_SS2`, Animator Pro's word-oriented one), whole frames (`FLI_BRUN`
byte-run and `FLI_COPY` uncompressed), `FLI_BLACK`, and `PSTAMP` — a postage-stamp thumbnail for a file
requestor, skipped rather than decoded into the canvas. Both magic numbers are read, `0xAF11` (`.fli`)
and `0xAF12` (`.flc`, and an eight-bit `.flx`); every other FLIC-family magic — Huffman/BWT compression,
frame-shift compression, and DTA's non-eight-bit form — is a different, undocumented bitstream sharing
only a file extension, and is refused by name rather than guessed at.

Two places this is quietly wrong to get slightly wrong. A palette packet's skip and change counts are
in palette *entries*, not bytes — a two-byte packet header in front of up to 256 three-byte colours,
and a change count of zero means all 256 rather than none. And `FLI_COLOR64` packs each component in
six bits rather than eight, widened here by repeating the top two bits into the bottom
(`ChannelScaling.Expand6`) rather than by a plain shift, the same rule this library's other six-bit
channels use — measured against ffmpeg's decode of every `.fli` sample that carries the chunk, where a
plain `<< 2` disagrees on every colour but black and white.

The third: a `.fli`'s last frame chunk is not a picture of the film. It is the ring frame — a delta
back to frame one, written only so a player can loop without paying to re-decode the run-length-coded
first frame — and every clean file pulled from ffmpeg's own sample corpus carries exactly one more
frame chunk than its header's `frames` field states, with the file ending exactly there. `FliContainer`
stops after exactly `frames` packets, so the ring frame is never handed out as an ordinary extra frame;
ffmpeg's own frame count is one higher, which is not a difference to match; the header's own count is
what a caller asking for the pictures of the film is asking for.

`.flc`'s `oframe1` field is trusted over the assumption that frame one sits directly behind the header.
One sample — `2422.FLC`, from ffmpeg's own corpus — needs it: a 2778-byte `PREFIX_TYPE` chunk of
undocumented Animator Pro settings sits between the header and frame one, and `oframe1` is the only
thing in the file that says where frame one actually is. `.fli`'s header has no such field, and its
frame one always sits at byte 128 — the format states no other possibility.

**The coding is lossless**, so the target is exact agreement and there is no rounding excuse. Twelve
files pulled from `samples.ffmpeg.org/fli-flc`, including its `fli-bugs` subdirectory — ffmpeg has no
FLIC encoder, only a decoder, so ffmpeg served as a decoding oracle rather than as the source of a
built corpus — were compared against ffmpeg's own decode frame by frame: 320x200 up to 720x360, both
magic numbers, chains from 6 frames to 384 with no drift anywhere along the longest of them, and every
sample of every one of 1,418 frames identical. Chunk types exercised by those files: `FLI_COLOR64`,
`FLI_COLOR256`, `FLI_LC`, `FLI_SS2`, `FLI_BRUN`, and `PSTAMP` — `2422.FLC` carries a genuine 100x63
byte-run thumbnail on its first frame, behind the `oframe1` prefix chunk above. `FLI_COPY` and
`FLI_BLACK` are not reachable in any sample this was built against or could be fetched — ffmpeg's own
demuxer only decodes the format, and every sample found opens with a byte-run first frame — so both
are covered by hand-built fixtures instead, checked against the specification's stated behaviour
rather than against a third-party decode.

One sample in ffmpeg's `fli-flc/fli-bugs` directory, `malev2.fli`, is genuinely corrupted: its
twenty-first frame chunk states magic `0xF5FA` where every other frame in every file states `0xF1FA`,
a single corrupted nibble. This is refused by name, citing the frame index and the byte the magic was
found at, rather than resynchronised or skipped — and ffmpeg's own decode of the same file is why.
Decoded and compared frame by frame against itself, ffmpeg's output is correct for the first eighty-odd
frames and then, without erroring, repeats its very first frame byte-for-byte for the last sixteen of
its 102 — a `catch` somewhere silently handing back a blank canvas or the frame it already had, exactly
the failure mode this project's decoders are built not to produce. Matching that would mean matching a
masked failure rather than a decode.

What refuses, by name: a magic outside `{0xAF11, 0xAF12}`; a depth other than eight bits; a picture of
zero width or height; a frame chunk whose magic is not `0xF1FA`; a frame stating a picture-size
override, which no sample here uses and which nothing states how to apply mid-stream; a sub-chunk type
outside the eight this reads; a palette write reaching past the 256th entry; a delta chunk naming lines
past the picture's height; an opcode writing pixels past a row's width; an opcode wanting more bytes
than the packet holds; and a `FLI_BRUN` packet whose count is zero, which is a no-op under one sign
reading and a single ambiguous byte under the format's own reversed convention for `FLI_LC` — the two
disagree about everything that follows and no encoder has a reason to write one. There is no `catch`
anywhere that hands back a blank frame or repeats the last one.

### Zip Motion Blocks Video

Lossless, and built entirely out of zlib: DOSBox's screen-capture codec spends no bits of its own on
entropy coding, only on saying which rectangular block of the picture changed and how. A block is
either copied whole from wherever a motion vector in the frame before it points, or copied and then
corrected with an XOR'ed difference — the whole of the format is that choice, repeated once a block,
laid end to end and handed to DEFLATE.

**The trap is not the block arithmetic, it is the zlib stream.** ZMBV's own description says to reset
zlib for an intraframe and nothing about doing so for any other kind, which means every interframe's
compressed bytes are a continuation of the same stream the intraframe opened — meaningless read on
their own, since a block's copied bytes and an intraframe's raw picture both sit in the same 32
kilobyte window a decoder's dictionary is supposed to carry forward. A decoder that opened a fresh
zlib stream per packet would decode an intraframe correctly, since a lone one carries a complete
stream of its own, and then diverge on the interframe straight after it — silently, with no packet
ever failing to decompress, which is what makes it the trap rather than an ordinary bug. See
`ZmbvInflater`, which holds one zlib stream open for as long as intraframes let it and only ever
changes which bytes it is fed next.

Both of the format's other pieces of state live for exactly as long as the dictionary does: the
picture a block's motion vector is copied out of, and — in the one pixel layout that carries one — the
palette. An intraframe states a palette outright; an interframe with the palette-change bit set states
768 bytes to XOR into the one already held. There is no palette anywhere in the container for this
codec: `MediaStreamInfo.CodecPrivateData` is not read at all, because the stream carries its own.

**Measured against ffmpeg's own encoder**, one of the few codecs in this package that has one. Six
streams and 460 frames — 8-bit palettised, 15-, 16- and 32-bit pixel layouts, a picture that is not a
whole number of blocks in either direction so a block's copy and its XOR correction are both clipped
at the picture's edge rather than padded to a hidden grid, a stream carrying more than one intraframe,
and a 150-frame run long enough that a dictionary carried wrongly across even one packet would have
shown up in the frame right after it. **Every sample of every frame is identical** — these are RGB and
palette-index native pixel layouts, so a direct sample comparison is the right one and not the
convention this package otherwise has to work around for 4:2:0 codecs. The one piece of the format no
encoder here will write — a palette-change interframe — was checked the other way round, against a
hand-built stream ffmpeg decodes the same way this does.

What refuses, by name: a stream that opens on an interframe, which has no picture to predict from and
no zlib stream to continue; a version other than the only one the format defines, 0.1; a block width or
height of zero; a pixel layout the format defines but no encoder writes — 1, 2 and 4 bits a pixel
palettised, and 24 bits a pixel — since there is nothing to measure a guess at their byte packing
against; and a packet whose compressed data runs out before its frame does.
### MagicYUV

Lossless and intra only, and the codec of the three lossless ones here whose format is least
described. Huffman coding over a spatial prediction, with the frame cut into slices that decode
independently. Seven codes: `M8RG` and `M8RA` for colour with and without transparency, `M8Y0`,
`M8Y2`, `M8Y4` and `M8YA` for the subsamplings, and `M8G0` for grey.

**Almost nothing about the bitstream is published.** It is a commercial codec with no specification
and no format note. Public are: a list of the four-character codes and their pixel formats, from the
codec's author; that it is intra only and cut into slices, also from him; and the rule by which its
Huffman codes are built from the transmitted lengths, which is stated in ffmpeg's commit messages
rather than in its source. That is the whole of the record. Everything else here was established by
measuring frames against the pictures they were made from, and each piece is recorded in the code
beside what reading it the other way does:

  - **The frame carries its own header** — signature, size, slice height, tables and all — and the
    sixteen bytes an AVI holds behind the `BITMAPINFOHEADER` are a copy of it, so the container
    contributes nothing but the picture size.
  - **The offsets are a permutation, and it runs the other way from the obvious one.** The map's
    k-th entry names the piece the k-th offset belongs to, not the offset the k-th piece uses. On a
    frame of one slice the two readings are the same permutation, so a single-slice frame decodes
    perfectly either way and every other frame comes apart — which is how it was found.
  - **The bits are plain bytes, most significant first.** No little-endian word swapping, which both
    HuffYUV and Ut Video need and which decodes nothing here.
  - **Within one code length the symbols run ascending**, where Ut Video's otherwise identical
    construction runs them descending.
  - **Every row starts again from the sample above it**, not from the end of the row before. Reading
    it the other way — the way HuffYUV and Ut Video work — decodes the first row of a plane exactly
    and puts every row after it out, which is how it was found: a plane that agreed for exactly its
    first 64 samples and disagreed from the 65th.
  - **A slice may carry its differences as plain bytes** rather than coded, and says so in its first
    byte. The prediction still applies. Sixty-four streams of the corpus contain one, so it is not an
    edge case — a frame too small for a table to pay for itself produces them, and so does noise.
  - **The colour planes are blue, green, red**, with green carried plainly and the other two as their
    distance from it — with no offset, where Ut Video's otherwise identical decorrelation adds 128.

309 streams and 1,446 frames were decoded and compared plane by plane, every sample of every plane of
every frame identical. **The oracle here is not another decoder.** The ffmpeg built on this machine
has MagicYUV's encoder but not its decoder, so what the decode is measured against is the rawvideo
that went into the encoder — which for a lossless codec is the stronger of the two, being the ground
truth rather than a second opinion. The corpus covers all seven pixel formats its encoder writes, all
three predictors, slice counts of one to eight, and sizes from 1x1 to 320x240 including odd widths and
heights and slice counts larger than the number of rows.

One thing is assumed rather than measured, and is called out where it happens: the conversion from
luminance and chrominance to pixels uses BT.601. The codec's author has said publicly that which set
of primaries a file uses is carried inside the stream, but no field of the header changes when the
encoder here is asked for BT.709 — it simply never writes one — so there is no file against which a
reading of that field could be found. It affects only the pixels handed back and none of the samples
the codec codes, which is why the comparison above is made on the planes.

What refuses, by name: the codes for samples deeper than eight bits, `MAGY` from before each format
had a code of its own, grey with an alpha channel, a frame whose header size or version byte is not
the one measured, a frame without its signature or stating a size other than the stream's, a
code-length table that does not describe a complete code or holds a code longer than the frame says
it uses, a slice height that does not divide by the chrominance block, a slice map that names a piece
twice, and a slice whose first byte is neither of the two values that mean anything. There is no
`catch` anywhere that hands back a blank frame or repeats the last one.

### TechSmith Screen Capture

Lossless, and built from a document rather than a guess: "Description of the TechSmith Screen Capture
Codec (TSCC)" by Mike Melanson and Konstantin Shishkov gives the whole of the coding. It is zlib
wrapped around a run-length coding that is Microsoft's own in every particular but the width of a
pixel — a count and a colour repeated, or one of three escapes that move the pen instead of painting
with it — walked onto the picture from the bottom row up, at eight bits a pixel through a palette or
at sixteen, twenty-four or thirty-two directly.

**Not every packet carries a picture.** A screen-capture video spends most of its frames on content
that has not changed at all, and this codec's answer to a completely unchanged frame is not to
compress an empty delta — compressing nothing costs more bytes than it saves — but to write a few
bytes that are not zlib data at all and carry no picture. Measured directly: on one sample, 348 of 849
packets open with a valid zlib header, and ffprobe's own frame count for the same file is 348 exactly.
The other 501 are read off the bytes rather than a flag the format states nowhere — a valid zlib
stream's header carries a checksum property, `(CMF × 256 + FLG) mod 31 = 0`, that essentially never
holds by accident — and a packet that fails it produces no frame at all, the same "not yet" this
package's decoder interface already has a word for.

**Measured against ffmpeg**, at every depth a real sample was found at. Four files and 2,240 frames —
16-bit (555), 24-bit and 32-bit pixel layouts, one of them truncated to a fraction of its stated length
by the mirror it was fetched from and read for whatever whole frames that leaves — decoded here and
compared against ffmpeg's own decode of the same packets. **Every sample of every frame is identical.**
The palettised 8-bit path, which none of the four samples happens to use, was checked the other way
round: a hand-built stream exercising a run, an absolute copy, a position-change escape and an
unchanged-frame packet, decoded here and by ffmpeg, agreeing on every index and every palette entry.

What refuses: a depth the format does not define; a palettised stream with no palette to decode its
indices to, since the palette is the container's business — TSCC's own document says so — and never
carried in a frame; and any opcode that runs off the picture or off the end of the decompressed data.

### H.265 / HEVC

Intra pictures, decoded from ITU-T H.265 itself rather than from anybody's implementation: NAL and
Annex B parsing with emulation prevention, the video, sequence and picture parameter sets, the CABAC
engine with its contexts entered from the normative initialisation tables, the coding tree quadtree,
all thirty-five intra prediction modes with reference substitution and both smoothing filters, four
transform sizes including the 4x4 sine transform the smallest luma blocks use, dequantisation with
scaling lists, residual coding with sign data hiding, per-unit quantiser derivation, wavefront
entropy synchronisation, the deblocking filter, the sample adaptive offset, and Annex C output
bumping.

Forty-two intra streams were compared plane by plane against ffmpeg on every frame — sizes from 34x18
to 640x360, every x265 preset from ultrafast to placebo, coding tree units of 16, 32 and 64, quantiser
groups of 8 to 64, transform depths 1 and 4, the sample adaptive offset and deblocking and sign data
hiding each on and off, transform skip, lossless, quantisers 4, 32 and 48, and runs of 100 and 200
frames. **Every sample of every plane of every frame is identical**, against ffmpeg's default integer
transform and against `-idct faani` alike.

**Predicted and bidirectional slices are refused, and the reason is the interesting part.** The inter
path is written and mostly works: reference picture sets, list construction, merge and advanced motion
vector prediction, temporal candidates, the eight-tap luma and four-tap chroma interpolation, weighted
prediction. Forty-four of fifty measured predicted-slice streams are bit-exact, including long-GOP
runs. The other six build the motion candidate list differently from the reference for certain coding
structures, differing in a tenth of a percent to one percent of samples. A codec here is exact or it
is refused, so it refuses — naming `slice_type` and Table 7-7, and saying that intra pictures are
exact. The code stays in the tree, unreachable, with the reason recorded against it, because the
distance left to run is small and throwing it away would mean finding it again.

Also refused by name: tiles, dependent slice segments, 4:2:2, 4:4:4, monochrome, more than eight bits
a sample, separate colour planes, and the range, screen content, multilayer and three-dimensional
extensions. There is no `catch` anywhere that returns a blank, a copied or a partial frame.

Coding units coded as raw samples used to be refused there too and are now read. A `pcm_flag` means
leaving the arithmetic decoder where it stands, taking the luma and chroma samples as raw bits at the
sequence's own PCM depths, shifting them up to the reconstructed depth, and restarting the arithmetic
decoder at the byte after them — **keeping the probability contexts it had adapted**, because
`pcm_sample()` restarts the registers and nothing else. Reinitialising them is the mistake that a
round trip cannot see: this package's own decoder would be the only decoder reading the stream that
way, and the `split_cu_flag` in front of the next coding unit is context coded, so every other decoder
would diverge immediately. The check is therefore ffmpeg's decode of the same slice, required to be
identical to this decoder's.

**Encoding writes a group of twelve: one IDR picture, then eleven predicted ones.** The IDR is made
of PCM coding units, which store their samples exactly and need no transform, quantiser or residual
syntax. The eleven after it are ordinary inter coding units, and getting there meant building the
half of the coder that was missing.

The CABAC engine used to **decode only**. Writing a prediction unit, a motion vector difference or a
quantised coefficient means producing arbitrary bins, so the arithmetic *encoder* came first, sharing
its probability tables with the decoder so the two cannot hold different numbers. Carry propagation
is the part the decode direction has no counterpart for: adding to the low end of the interval can
reach bits decided thousands of bins ago, so a byte of all ones is held back until a byte that can
absorb a carry settles it. On top of that sit the residual writer — a mirror of the reader, pass for
pass and context for context, because the contexts are derived from what has already been coded — and
the forward transform and quantiser, which are the inverses of the normative ones.

**A motion vector is never sent whole**, and that decided the shape of the encoder. What the
bitstream carries is a merge index, or a difference against a predictor, and both are derived from
the neighbouring blocks. An encoder cannot say what to write until it knows what the decoder will
predict, and the only safe way to know is to run the decoder's own derivation — a second copy of
clause 8.5.3.2 would produce a stream that decodes cleanly to the wrong samples whenever the two
disagreed, with nothing in the stream to say so. So `H265MotionPrediction` and
`H265MotionCompensation` now run against an interface the frame decoder and the picture encoder both
implement, and the encoder predicts with the decoder's own code.

The reconstruction is built as the picture is coded, because the next picture predicts from what a
decoder will have rather than from the source. Deblocking and sample-adaptive offset are switched off
in the parameter sets, which costs a little quality at block edges and means the encoder does not
have to run the filters to stay in step.

**Reference index, prediction unit shape and coding unit size are now chosen rather than fixed.**
Motion is searched to quarter-sample precision against every active reference, by running the
decoder's own interpolation and measuring what it leaves behind, so the search cannot disagree with
the decoder about filter rounding or edge extension. Square, horizontal-half and vertical-half
prediction units compete, as do 32x32 and 16x16 coding units, on distortion plus a quantiser-derived
estimate of what the syntax costs. It is a bounded search rather than HM's exhaustive one: the rate
term estimates bins instead of trial-encoding each candidate through a cloned CABAC state.

Half prediction units are only offered where the sequence allows the root transform to stay unsplit.
Clause 7.4.9.8 infers a transform split for an inter coding unit whose partition is not 2Nx2N when
`max_transform_hierarchy_depth_inter` is zero, and this writer emits one transform leaf per coding
unit, so the video sequence parameter set advertises one level of inter transform hierarchy and the
still-picture one does not offer the shapes it could not write.

**The vertical split is where the shared derivation turned out to be wrong.** Clause 6.4.2 asks first
whether a neighbour lies inside the coding block being decoded: one that does is available outright,
and only one that does not is put to the z-scan availability of clause 6.4.1. This package ran
everything through the z-scan. Prediction blocks are decoded in partition order, which is not the
z-scan order of the minimum blocks they cover, and for the right-hand block of an `Nx2N` split the two
disagree — the z-scan places the left neighbour, the bottom of the block decoded immediately before,
*after* the current block and calls it unavailable. So the A1 candidate vanished from motion vector
prediction, the written difference was a difference from a predictor no conforming decoder derives,
and the block came back from somewhere else entirely. A `2NxN` split orders the same way as the
z-scan and was unaffected, which is why horizontal halves were exact and vertical ones were not.

It was invisible until the encoder emitted the shape: nothing in the decoder's corpus needed the rule,
and once the encoder did, encoder and decoder read the same wrong derivation and agreed with each other
perfectly. ffmpeg did not, and drift accumulated down each group of pictures — a mean absolute error
per frame climbing from nothing to twenty-five while every round trip in this package stayed green.

What the writer still does not do: asymmetric motion partitions, quartered prediction units, and
trial-encoding candidates through a cloned CABAC state. Each costs compression; none costs
conformance.

What the writer does produce is ordinary Main profile, not Main Still Picture — the still profile
permits one picture and a video track is not one picture — with VPS, SPS and PPS carried in an
`HEVCDecoderConfigurationRecord` and length-prefixed samples, so a Matroska or ISO-media container
needs nothing out of band. Because PCM samples are exact, the only difference a correct decode can
show is the 4:2:0 conversion an RGB source went through; a 4:2:0 source comes back unchanged. Odd
dimensions are refused rather than quietly rounded, because rounding them changes the display
geometry the caller asked for.

Verification runs outward as well as in a circle. The arithmetic encoder and the residual writer are
held against the reader they have to agree with — over blocks that reach the corners of the syntax,
and asserting that both directions end with the same context states, not merely the same values,
because a coder that agreed on the bins but diverged on the states would pass a shorter test and fail
on the first slice long enough to matter. A predicted and a bidirectional picture are then
coded and handed to **this package's own decoder**, whose reconstruction has to match the encoder's
sample for sample -- not closely, exactly, because the encoder predicts the next picture from its
reconstruction and the decoder from theirs, and a difference of one sample is drift. Finally a
twenty-four-picture clip crossing two group boundaries goes to **ffmpeg** as a raw byte stream and
every frame is compared in display order. The two checks answer different questions: ours says the
two halves of this package agree, ffmpeg's says they are both right -- which is what caught the
Table 9-30 transcription above. Displacing one written vector by a single sample fails either.

Twice now the round trip has been the check that passed while the stream was wrong, so the outward
one was made exact rather than approximate. Each shape the writer can emit -- a horizontal half, a
vertical half, a split coding unit, a second reference index, a bidirectional picture whose two halves
predict from different lists -- is coded on its own, handed to ffmpeg, and **required to come back
identical to the encoder's own reconstruction, sample for sample in all three planes**. Decoding HEVC
is normative, so the encoder's reconstruction is a prediction about what every decoder will do, and
ffmpeg either confirms it exactly or the stream does not conform. A tolerance would measure quality;
the question here is agreement. Reinstating the clause 6.4.2 mistake fails three of those cases and
the twenty-four-picture clip; writing every reference index as zero fails the multi-reference one;
wiping the CABAC contexts at a PCM restart fails the PCM one.

### CamStudio Screen Codec

Lossless, and the MultimediaWiki page names the whole of the coding in five lines: a header byte whose
top seven bits choose LZO or zlib and whose bottom bit says whether this is a key frame, a reserved
byte, and the compressed data. A key frame is a whole picture; a delta frame is the same compression
around a difference added onto the frame before it.

Two things the page does not say, and this reads off real files rather than guesses at. **Which
compression a header value actually means** — the page's two-case switch, 0 for LZO and 1 for zlib,
never once appears as literally 1 in a real file; every zlib stream measured states some other nonzero
value instead, so nonzero is the rule read off the bytes here rather than the documented case. And
**what "add deltas to previous frame" means at the byte level** — unsigned addition with the result
wrapped modulo 256, settled by reconstructing a real captured frame both ways and finding addition
matches ffmpeg's decode exactly where the same byte-wise XOR a natural first guess would reach for
differs in 67,144 of 1,572,864 bytes on the same frame.

**A coded row is a whole four-byte word**, the convention every Windows bitmap this format is built
around uses and which nothing in the wiki page states. A 239-pixel-wide, 24-bit picture is 717 bytes
of pixels and 720 bytes of picture, and a delta read against the packed width alone lands three bytes
out of step on every row after the first — silent corruption, not a refusal. It was found by a match
instruction inside a real file whose distance was consistently the padded stride and made no sense as
the packed one.

**There is no 8-bit palettised mode**, despite the format otherwise mirroring TSCC closely enough that
assuming one seemed reasonable. Building a stream that stated one and handing it to ffmpeg settled it:
ffmpeg's own decoder refuses a depth of 8 bits a pixel by name, "invalid depth 8 bpp", so this refuses
it the same way instead of inventing a palette layout nothing exercises.

The LZO compression the header can choose is CamStudio's, and the MultimediaWiki page for it says
outright that no specification exists. "LZO stream format as understood by Linux's LZO decompressor"
(Willy Tarreau, 2014; updated by Dave Rodgman, 2018) is the closest thing to one, and even it disagrees
with itself in one place: its bit diagram for the sixteen-bit word that carries a match's distance and
the literals to copy after it can be read two ways, and the two disagree about which bits are which.
The `lzop` command-line tool's own encoder, used to build streams of known content, settles it — the
state is the low two bits of the word and the distance is everything above them.

**Measured against ffmpeg**, at every depth and every compression a real file was found at. Four
streams and 6,309 frames — 16-bit (555), 24-bit and 32-bit pixel layouts, both compressions the header
names, and a picture whose row is not a whole number of four-byte words. **Every sample of every frame
is identical.**

What refuses: 8 bits a pixel, which ffmpeg's own decoder refuses as well, and any depth besides that
and 16, 24 and 32; an LZO stream whose instructions run off the end of the compressed data or whose
match reaches before the start of the picture; and a zlib stream that does not decompress to exactly
the bytes a frame of this picture needs.

### Flash Screen Video

Lossless, and simpler than either TSCC or CSCD: a grid of blocks, each block either unchanged since the
frame before it or its own independent zlib stream, and nothing else — no run-length layer, no delta
arithmetic, no palette. Read from the SWF File Format Specification's own appendix rather than from any
decoder's source, since Adobe published Screen Video's bitstream in full once the format's licensing
restrictions lifted.

**Nothing about the picture's size comes from the container.** A Flash Video file states no width or
height for this codec at all unless a script tag happens to carry one, and this format does not need
one: every packet opens with a four-byte header stating both the block grid's cell size and the
picture's own size, packed as four bit fields — `BlockWidth` and `BlockHeight` as `(actual / 16) - 1`,
so a cell is a multiple of sixteen up to 256, and `ImageWidth` and `ImageHeight` as twelve-bit pixel
counts — the whole thirty-two bits big-endian with no byte swap. The geometry a decoder needs is
therefore read fresh from the bitstream and held, the same shape this package already uses for Sorenson
Spark, which states its own picture size the same way.

**The grid, and which blocks are partial.** Cells are counted by dividing the picture's width and
height by the cell's own and rounding up, so a remainder becomes one partial column and one partial row
rather than being dropped — exactly the last column and the last row, the two edges furthest from where
counting starts. Blocks are ordered bottom row first, left to right within a row, upward to the top,
stated plainly in the specification; the pixels inside a block are ordered the same way, so a block's
first decompressed row is its own bottom row and copies straight across into a canvas built the same
way round.

**A block's two-byte length is the whole of the inter-frame coding.** There is no difference operation
here at all, unlike CSCD's byte-wise addition — a length of zero means this block is exactly what the
canvas already holds, and a nonzero length means a complete, self-terminating zlib stream for exactly
that cell's pixels, decompressing to precisely the width and height its grid position implies and never
a length the format states anywhere else. That makes the canvas the entire state a decoder carries
between packets: an unchanged block costs nothing to honour because there is nothing to do to it.

Pixels are three bytes, B, G, R, which the specification states directly and which is this package's
own `Bgr24` layout byte for byte, so no channel reordering happens anywhere in this decoder.

**Measured against ffmpeg**, built with its own flashsv encoder since no real-world corpus of this
format was needed to reach every path — five streams, 106 frames, sizes that are and are not a whole
number of the encoder's 64x64 blocks in either direction, down to a 20x14 picture that is one partial
block covering the whole thing, and a mostly static capture whose interframes leave most of the grid at
zero length. **Every sample of every frame is identical**, RGB-native so the comparison is a direct one
rather than a plane-by-plane approximation of anything subsampled.

What refuses: a packet shorter than its own four-byte grid header; a picture the header states as zero
pixels in either direction; a block whose two-byte length runs past the packet's own end; a zlib stream
that does not decompress to exactly the byte count its position in the grid implies; and a packet whose
header states a different picture size or cell size than the one this decoder has already built its
canvas against, since every unchanged block from that point on would be read against a canvas the new
geometry does not describe.

### v210

Not a codec in the sense any other entry in this file is — a packing rule, and the whole of it fits
in one paragraph. Ten-bit 4:2:2 YUV, three components a word: six luma samples and three chroma pairs
sit in four little-endian 32-bit words, ten bits a component in bits 0-9, 10-19 and 20-29, the top two
bits of every one left unused. A row is padded out to a whole 128 bytes — eight such groups, forty-eight
luma samples — and a picture whose width is not a multiple of six still codes a whole group for its
last few columns, with the samples that fall past the picture's own edge read and discarded rather
than assumed absent.

Verified on the planes and not on packed colour, because this is a lossless repacking of the ten-bit
samples themselves and the planes are what that claim is about. Three geometries and 120 frames of
ffmpeg's `testsrc2` — 22x18 and 98x60, both needing row padding, and 48x32, exactly eight groups and
needing none — carried through v210 and decoded here, compared sample for sample against ffmpeg's own
raw `yuv422p10le` output of the same content before it was packed: every sample of every plane of
every frame is identical, because nothing in a fixed packing rule with no prediction and no entropy
coding underneath it is capable of losing one.

The packed colour a caller gets back is a display convention on top of that and not part of the
claim above — ITU-R BT.601 with studio swing, ten bits reduced to eight by a plain shift of two, and
each chroma pair repeated across the two luma columns it covers rather than interpolated between
neighbours, the same choice this package's HuffYUV decoder made and for the same reason: it is what
the reference decoder's own conversion does.

What refuses: a picture with no pixels, and a packet shorter than its padded stride times its height.

### r210

Another packing rule rather than a codec proper: 10-bit RGB, one 32-bit big-endian word a pixel, a row
padded out to a whole 256 bytes. MultimediaWiki's page for the format writes the bit string with red
in the high ten bits after two unused ones, green in the middle and blue in the low ten — and measured
against a real encoder that is backwards. Red sits in the word's low ten bits, green in the middle and
blue in the high ten, found by sweeping every reading of which component owns which bit range against
ffmpeg's own r210 encoder fed a picture of known samples, where exactly one reading reproduces the
source for every pixel of every geometry tried.

Decoded straight into `PixelFormat.Rgb30` and nothing is lost doing it. That format's own layout — red
in bits 0-9, green in 10-19, blue in 20-29, little-endian — is exactly what falls out of reading r210's
big-endian word and writing the same bits back little-endian, so there is no eight-bit reduction and no
display convention between the coded samples and what a caller receives. The two bits this format
leaves unused become the alpha field `Rgb30` reserves in the same position, set to fully opaque because
that is what ffmpeg's own decoder writes there — carrying a stream through it and back out to
`x2rgb10le`, the same 30 bits in the same arrangement this format owns, reproduces every sample of
every frame exactly, alpha included.

Three geometries and 90 frames of ffmpeg's `rgbtestsrc` — 8x2 and 64x40, a whole number of 256-byte
rows, and 33x25, which needs the padding — carried through r210 and decoded here, compared word for
word against the `x2rgb10le` samples that went into the encoder: **every one identical.**

What refuses: a picture with no pixels, and a packet shorter than its padded stride times its height.

### r10k

AJA's Kona 10-bit RGB layout, and a close relative of r210 rather than the same format under a second
name — the two differ in where the ten-bit fields and the two unused bits sit inside the word, and in
whether a row carries any padding at all. Neither is written down anywhere this project found; both
were recovered the same way, by sweeping every reading of which component owns which bit range against
ffmpeg's own encoder fed a picture of known samples and keeping the one that reproduces the source for
every pixel.

Red sits in the high ten bits of the big-endian word, bits 22-31; green in the middle ten, bits 12-21;
blue in the next ten down, bits 2-11; and the two unused bits are the *low* two of the word rather than
the high two r210 leaves spare. **There is no row padding at all** — a row is exactly `width` times
four bytes, measured against three geometries including one whose unpadded row is not a multiple of
any alignment r210's family uses, and ffmpeg's own encoder never writes a byte beyond it.

Decoded straight into `Rgb30`, as r210 is — but unlike r210 this is a real repacking and not a plain
byte reversal, since r10k's own bit arrangement is not `Rgb30`'s: each component is pulled out of its
own position in the big-endian word and written back into the little-endian one. The two bits this
format leaves unused become that format's alpha field, set to fully opaque, which is what carrying a
stream through ffmpeg's own decoder and back out to `gbrp10le` shows those two bits are worth.

Three geometries and 90 frames of ffmpeg's `rgbtestsrc` — 8x2, 33x25 and 64x40 — carried through r10k
and decoded here, compared word for word against the `gbrp10le` planes that went into the encoder:
**every one identical**, with no row padding found at any of the three widths.

What refuses: a picture with no pixels, and a packet shorter than its stride times its height.

### y41p

4:1:1 YUV with nothing compressed at all, twelve bytes packing eight luma samples and the two chroma
pairs that cover them. There is no MultimediaWiki page for this one, so the layout was recovered rather
than read: synthetic pseudo-random frames were carried through ffmpeg's own y41p encoder and swept
against every placement of which byte holds which sample. One group of twelve bytes is

```
U(0,1,2,3)  Y(0)  V(0,1,2,3)  Y(1)  U(4,5,6,7)  Y(2)  V(4,5,6,7)  Y(3)  Y(4)  Y(5)  Y(6)  Y(7)
```

— the first chroma pair ahead of the first two luma samples, the second ahead of the next two, and the
last four luma samples running on with no chroma among them. A row is exactly `width` times one and a
half bytes and there is no padding: ffmpeg's own encoder refuses a width that is not a whole number of
eight-pixel groups outright, so this refuses the same width for the same reason.

**Rows are coded bottom row first** — the same convention every Windows bitmap this format was built
around uses, and the reason the first sweep against real content found no placement that fit at all:
every byte looked plausible and none of them were right, because the row being compared against was
the wrong row entirely. Comparing each coded row against the picture's rows in reverse turned a match
rate indistinguishable from noise into an exact one.

Verified on the planes and not on packed colour, because this is a lossless packing of the eight-bit
samples themselves. Three geometries and 90 frames of pseudo-random content — 64x8, 96x40 and 128x33,
all a whole number of eight-pixel groups since ffmpeg's encoder accepts no other — carried through
y41p and decoded here, compared sample for sample against ffmpeg's own raw `yuv411p` output of the
same content before it was packed: every sample of every plane of every frame is identical.

The packed colour a caller gets back is a display convention on top of that, as with v210 — ITU-R
BT.601 with studio swing and each chroma pair repeated across the four luma columns it covers.

What refuses: a picture with no pixels, a width that is not a multiple of eight, and a packet shorter
than its stride times its height.

### CLJR

Cirrus Logic AccuPak — the one lossy entry among these packing rules, four pixels of 4:1:1 YUV
quantised into one 32-bit word rather than repacked whole. The loss is the encoder's; a decoder reading
the coded bits back has nothing left to round, which is what makes exact equality the right bar for a
lossy format here.

The word, read big-endian: bits 27-31 are the fourth luma sample, bits 22-26 the third, bits 17-21 the
second and bits 12-16 the first — the four columns in *reverse* order — then bits 6-11 are the shared
chroma blue difference and bits 0-5 the shared red difference. Recovered by quantising pseudo-random
content through ffmpeg's own encoder with dithering held to one fixed algorithm and sweeping every
placement of five- and six-bit fields against ffmpeg's own decode of what it wrote — the oracle this
format needs, because dithering carries a sample's rounding error into the columns after it, so a coded
word is not a plain quantisation of the source and only another decoder's reading of the bits is a fact
the encoder can be checked against.

**Two different rules turn five and six bits back into eight, and they are not the same rule at two
widths.** Luma replicates its own top three bits into the three it does not carry, the usual way of
filling a narrower channel without landing short of white. Chroma does not — a coded value of 41 decodes
to 164, which is `41 << 2` exactly, and not the 166 the same replication would give. Rows run top to
bottom, unlike y41p's, checked the same way that format's row order was found and getting the opposite
answer.

Three geometries and sixty frames of pseudo-random `yuv411p` content, quantised through CLJR and decoded
both here and by ffmpeg: **every sample of every plane of every frame identical.**

What refuses: a picture with no pixels, a width that is not a multiple of four — ffmpeg's own encoder
refuses the same width — and a packet shorter than its stride times its height.

### avui

Avid Meridien's uncompressed 4:2:2 packing, and the only member of this family whose geometry is not
free: ffmpeg's own encoder accepts exactly two sizes, 720x486 and 720x576, and refuses everything else
outright — the two standard-definition NTSC and PAL rasters the Meridien board switched between, with
no high-definition mode at all. There is no MultimediaWiki page for this one either, so what follows was
recovered the same way v210 and y41p were: pseudo-random `uyvy422` content carried through ffmpeg's own
avui encoder and swept against every placement of a header ahead of, inside and behind the picture data.

**A fixed run of blank lines opens every packet**, ahead of an otherwise perfectly ordinary `uyvy422`
row of the picture — ten lines' worth at the NTSC geometry, 14,400 bytes, and sixteen at PAL, 23,040.
Nothing about the count scales with either dimension the way a picture row does; it is a flat number of
lines tied to which of the two standards a stream is, not a formula computed from the width or the
height. Once past it, a row is `Cb(0), Y(0), Cr(0), Y(1)`, repeating, with no padding of its own.

Verified on the planes and not on packed colour, because this is a lossless packing of the eight-bit
samples themselves. Both geometries and fifty frames of pseudo-random content each — the only two sizes
ffmpeg's encoder will write — carried through avui and decoded here, compared sample for sample against
ffmpeg's own raw `uyvy422` output of the same content: every sample of every plane of every frame is
identical, and the header bytes ahead of the picture are all zero in every one of the hundred frames
measured, which is what a decoder that only ever skips them rather than interpreting them needs to be
true.

The packed colour a caller gets back is a display convention on top of that, as with v210 and y41p —
ITU-R BT.601 with studio swing and each chroma pair repeated across the two luma columns it covers.

What refuses: a picture whose width and height are not one of the two geometries avui's own encoder
ever writes, and a packet shorter than its header plus its picture's stride times its height.

### v308

4:4:4 YUV with nothing compressed at all, three bytes a pixel and no subsampling in either direction
for a decoder to interpolate around. There is no MultimediaWiki page for this one and no dedicated
ffmpeg decoder to ask about it — it is one of the raw layouts ffmpeg's own container demuxers map
straight onto a pixel format rather than routing through a codec of its own, the same shape as
`rawvideo` itself. So the layout was recovered the same way v210's and y41p's were: pseudo-random
content, built at the pixel format ffmpeg's own QuickTime demuxer names for this tag, carried through
its generic uncompressed muxer with the tag forced to `v308` and swept against every placement of a
header ahead of, inside and behind the picture data.

Three bytes a pixel and nothing else — V, then Y, then U, repeating across a row with no padding of
any kind. A row is exactly `width` times three bytes, measured against a width that is not a multiple
of four in either direction, and there is no header ahead of the picture the way avui's SD-only
relatives carry one.

Packed-YUV format, and a direct sample comparison is what settles it — 4:4:4 carries no subsampling at
all, so every pixel states its own chroma and there is no interpolation convention for a comparison to
disagree about the way there is for anything at 4:2:2 or 4:2:0. Fifty frames of pseudo-random content
at 17x9 — not a whole number of any alignment this format's neighbours use — carried through this
packing and decoded here, compared byte for byte against ffmpeg's own raw output of the same content
before it was packed: every sample of every plane of every frame identical.

### v408

4:4:4 YUV with alpha and nothing compressed at all, four bytes a pixel and no chroma subsampling to
interpolate around. Like v308 there is no MultimediaWiki page and no dedicated ffmpeg decoder for it —
it is one of the raw layouts ffmpeg's own container demuxers map straight onto a pixel format rather
than routing through a codec of its own. The layout was recovered the same way: pseudo-random content,
built at the pixel format ffmpeg's own QuickTime demuxer names for this tag, carried through its
generic uncompressed muxer with the tag forced to `v408` and swept against every placement of a header
ahead of, inside and behind the picture data.

Four bytes a pixel — U, then Y, then V, then alpha, repeating across a row with no padding of any
kind. A row is exactly `width` times four bytes, and there is no header ahead of the picture at all.

### ayuv

4:4:4:4 YUV with alpha and nothing compressed at all, four bytes a pixel and no chroma subsampling to
interpolate around — the DirectShow relative of v308 and v408 rather than a third spelling of the same
layout. Where those two are QuickTime tags ffmpeg's demuxer only recognises inside a MOV, this one is
recognised inside an AVI, and the two containers do not agree on what a fourth byte of alpha does to
the order of the first three. There is no MultimediaWiki page and no dedicated ffmpeg decoder for it
either, so the layout was recovered the same way: pseudo-random content, built at the pixel format
ffmpeg's own AVI demuxer names for this tag, carried through its generic uncompressed muxer with the
tag forced to `AYUV`, and swept against every placement of a header ahead of, inside and behind the
picture data.

Four bytes a pixel — V, then U, then Y, then alpha — which is the *reverse* of what the name spells and
not the order v408 uses for its own three letters plus alpha. A naive first measurement, generated and
checked against a mismatched pixel convention on the two sides of the comparison, appeared to show the
name's own order; regenerating both sides from the one ffmpeg itself uses for a real `AYUV`-tagged AVI
settled it the other way, and only a comparison against every byte of a real packet — not a single
flat-coloured frame, where a reversed and a forward reading of a symmetric value can coincide — ruled
the first reading out for good. A row is exactly `width` times four bytes, with no padding of any kind.

Packed-YUV format carrying alpha, and a direct sample comparison is what settles it — 4:4:4 carries no
subsampling, so every pixel states its own chroma and there is no interpolation convention to disagree
about. Fifty frames of pseudo-random content at 17x9 — not a whole number of any alignment this
format's neighbours use — carried through this packing and decoded here, compared byte for byte
against ffmpeg's own raw output of the same content before it was packed: every sample of every plane
of every frame identical, alpha included.

The alpha channel is carried through unchanged rather than composited or assumed opaque — PPM carries
no alpha, and comparing this format through it would invent a value the coding states exactly.

The alpha channel is carried through unchanged rather than composited or assumed opaque, for the same
reason v408's is.

### The ten raw pixel layouts — YUY2, YVYU, UYVY, VYUY, YV12, I420, IYUV, NV12, NV21, Y800

Not codecs at all: ten four-character codes each naming a pixel layout, with nothing compressed, no
header ahead of the picture and no padding anywhere. Four pack 4:2:2 into two-pixel macropixels of
four bytes, three lay 4:2:0 out as separate planes, two fold its chroma into one interleaved plane,
and one carries luma alone. What separates them is only the order of the bytes — which is exactly why
getting one wrong does not fail: the picture still decodes and its reds and blues are exchanged.

Every one of them was measured against ffmpeg in both directions and at three geometries apiece, five
frames each. Files ffmpeg wrote as `rawvideo` at the matching `-pix_fmt` with the tag forced were
decoded here and compared sample for sample against ffmpeg's own planar decode of the very same files;
then packets written here were muxed into an AVI and read back through ffmpeg the same way. Every
sample of every plane of every frame is identical in both directions, and — for eight of the ten — the
packets written here are byte for byte the ones ffmpeg's own encoder wrote for the same pictures.

| Code | Layout | ffmpeg `-pix_fmt` | Geometries | Samples compared |
| --- | --- | --- | --- | --- |
| `YUY2` | Y0 Cb Y1 Cr | `yuyv422` | 16x8, 34x18, 8x5 | 7,800 each way |
| `YVYU` | Y0 Cr Y1 Cb | `yvyu422` | 16x8, 34x18, 8x5 | 7,800 each way |
| `UYVY` | Cb Y0 Cr Y1 | `uyvy422` | 16x8, 34x18, 8x5 | 7,800 each way |
| `VYUY` | Cr Y0 Cb Y1 | none — see below | 16x8, 34x18, 8x5 | 7,800 each way |
| `YV12` | Y, Cr plane, Cb plane | `yuv420p` | 16x8, 34x18, 8x6 | 5,910 each way |
| `I420` | Y, Cb plane, Cr plane | `yuv420p` | 16x8, 34x18, 8x6 | 5,910 each way |
| `IYUV` | I420 under a second name | `yuv420p` | 16x8, 34x18, 8x6 | 5,910 each way |
| `NV12` | Y, then Cb Cr interleaved | `nv12` | 16x8, 34x18, 8x6 | 5,910 each way |
| `NV21` | Y, then Cr Cb interleaved | `nv21` | 16x8, 34x18, 8x6 | 5,910 each way |
| `Y800` | Y alone, one byte a pixel | `gray` | 16x8, 17x9, 7x5 | 1,580 each way |

**Two of the ten disagree with ffmpeg, and both disagreements are ffmpeg's.**

`VYUY` is the one ffmpeg cannot answer for: its raw-video tag table maps that code onto `yuyv422`, so
it reads and writes YUY2's ordering under it. Comparing against its decode would have confirmed the
wrong layout — its reading of the files measured here differs from this one in 7,775 of 7,800 samples.
The order used instead is the one the Linux kernel's V4L2 documentation prints for
`V4L2_PIX_FMT_VYUY` — Cr0, Y'0, Cb0, Y'1 — and the one Microsoft's note on 8-bit YUV formats states by
describing VYUY as UYVY with the chroma samples exchanged. It is still checked against ffmpeg, by the
one detour that works: VYUY's bytes are UYVY's packing of the same picture with its two chroma planes
exchanged, so ffmpeg's `uyvy422` writing of the exchanged picture *is* a VYUY frame, and decoding it
here returns the picture before the exchange exactly.

`YV12` is where ffmpeg's own writer and its own reader disagree. Asked for `-vtag YV12` its raw-video
encoder writes I420's plane order and leaves the tag to say otherwise; its decoder does exchange the
two chroma planes for that tag. Both readers therefore arrive at the same picture and the asymmetry
never shows in a decode comparison — which is what makes that comparison worth something here, since a
decoder that did not exchange the planes would have disagreed on every one of the 1,970 chroma samples.
What is written here is what the code states, so over the same pictures these packets differ from
ffmpeg's in all 1,970 chroma bytes and in none of the 3,940 luma ones, and are exactly its packets with
the two chroma planes exchanged.

**Odd geometries are refused rather than guessed at.** A 4:2:2 macropixel is two pixels, so an odd
width would end a row in two bytes stating one luma sample and one of the two chroma samples that pixel
needs; ffmpeg writes no such frame either, rounding an odd width up to the next even one. 4:2:0 states
one chroma pair per two-by-two block, so an odd width or height leaves a partial block. ffmpeg *will*
write that one — it rounds each chroma plane's dimensions up, so a 7x5 frame carries 35 luma bytes and
two 4x3 chroma planes — but that is its own convention rather than anything the four-character code
states, and no VfW or DirectShow renderer of these codes accepts an odd dimension at all. Y800 has no
chroma grid to divide and so takes any size, odd in both directions included, which is what the 7x5 and
17x9 measurements above are for.

**What comes out is the samples, not colour.** Unpacking any of the ten is a rearrangement of eight-bit
bytes, so each hands back the pixel format that says exactly that — `Yuv422P8`, `Yuv420P8` or `Gray8` —
rather than converting to RGB on the way out and stating a display convention the code does not.
Y800's luma is nominally studio swing and is handed over unscaled, which is what ffmpeg's own decode of
the tag does as well.

### Forward Uncompressed (FRWU)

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

### avrp

Avid's own "1:1" RGB packer, and a close relative of r10k rather than the same word under a second
byte order — the two share exactly the same bit arrangement, red in the high ten bits, green in the
middle ten and blue in the next ten down with the low two left spare, but r10k's word is big-endian and
this one is little-endian, and r10k pads no row at all where this one pads every row out to a whole
number of sixty-four-pixel blocks. Neither the word nor the padding is written down anywhere this
project found; both were recovered by feeding known and pseudo-random samples through ffmpeg's own
encoder and sweeping every reading of which component owns which bit range and where a row's padding
begins against what came out.

The word, little-endian: red in bits 22-31, green in bits 12-21, blue in bits 2-11, and the low two
bits always zero across every pixel measured — the same reading r10k uses, off a little-endian rather
than a big-endian word. The padding: a row is `width` rounded up to the next whole multiple of
sixty-four pixels, times four bytes — measured directly against ffmpeg's own encoder at eight
geometries from 8x2 up to 100x30, where the coded row is 64, 64, 128 and 64 pixels respectively for
source widths of 8, 33, 100 and 64. There is no padding in the vertical direction at all: height scales
the coded size exactly linearly at every width tried. The padding columns themselves are read and
thrown away rather than assumed to hold anything in particular.

Decoded straight into `Rgb30`, as r10k is, since the two share a bit arrangement and both need the
same repacking into that format's own little-endian layout. The two bits this format leaves unused
become that format's alpha field, set to fully opaque.

Four geometries and twenty frames of ffmpeg's own `rgbtestsrc` — 8x2, 64x40, 100x30 and 33x25,
covering a width under one block, exactly one block, more than one block and one that pads by less
than half a block — carried through avrp and decoded here, compared word for word against the
`gbrp10le` planes that went into the encoder: **every one identical**, with the low two bits of every
word zero throughout.

What refuses: a picture with no pixels, and a packet shorter than its stride times its height.

### H.261

The codec H.263 grew out of, and the ancestor that makes H.263's own section above worth reading first:
the two share the macroblock, block and quantisation shape closely enough that this decoder reuses
H.263's picture buffer, colour conversion, coefficient dequantisation, zig-zag scan and inverse
transform outright — the arithmetic was checked term for term against ITU-T Recommendation H.261
(03/93) rather than assumed, and it is the same formula in both Recommendations, which is recorded in
the doc comments of `H261BlockDecoder` alongside the clause numbers on both sides. Everything else is
H.261's own, because everything else differs.

Two picture sizes only, QCIF and CIF, chosen by one bit of PTYPE (clause 3.1) — no source-format field
and no extended header. **No picture-level intra/inter flag at all**: every macroblock states its own
prediction mode in MTYPE (Table 2), so one picture may freely mix intra- and inter-coded macroblocks,
and only the very first picture of a stream is constrained, by having nothing yet to predict from.
Motion vectors are **whole-pixel**, not half-pixel — clause 3.2.2 gives them integer components not
exceeding ±15 — so there is no bilinear interpolation, and the chrominance vector is derived by
truncating towards zero rather than H.263's Table 18 rounding. A macroblock's address is coded as the
**difference from the last transmitted one** (clause 4.2.3.1), and a gap greater than one means the
macroblocks in between carry no bits at all: not coded with a zero residual, simply never visited, which
this decoder implements by seeding every predicted picture's canvas with a copy of the reference before
a single macroblock of it is read, so an address nothing ever mentions comes out exactly as the
reference left it. Table 5's coefficient coding is not H.263's single self-terminating table: an
explicit end-of-block symbol exists and cannot be a block's first thing, so the first coefficient of a
coded block and every one after it are read from two different tables.

**The loop filter is part of prediction, not a post-decode step.** Clause 3.2.3's optional two-dimensional
spatial filter — nominally 1/4, 1/2, 1/4 in each direction, degenerating to 0, 1, 0 at a block edge
rather than reading past it, full precision kept between the horizontal and vertical passes and a
fractional half rounded up — runs on the motion-compensated prediction *before* the residual is added
to it, when a macroblock's MTYPE asks for it ("Inter + MC + FIL", which Table 2's own second note says
may be requested with a zero vector). That is a different place in the pipeline from every other filter
this package reads: H.263 baseline has none at all, and VP8's and VP9's both run on the finished,
reconstructed picture after the residual, so what a later picture predicts from is the filtered result.
Getting H.261's ordering backwards — add the residual, then filter — reads the wrong samples through
the filter and desyncs from the encoder by an amount that compounds every predicted picture after it,
which a single still frame cannot show; it is verified here by a hand-built stream whose filtered block
is column-invariant, so the two-dimensional filter reduces to one dimension and every value can be
worked out by hand, including the one column where clause 3.2.3's "round a fractional half up" rule is
the only thing standing between two adjacent integers.

**Measured against ffmpeg.** Two streams — a QCIF and a CIF clip, sixty frames each, one intra picture
anchoring the whole chain (`-g 1000`, which the encoder itself clips to six hundred) — were decoded
here and by ffmpeg and compared plane by plane, sample by sample, every frame. Against `-idct faani`,
the QCIF stream differs in 518 samples of 2,280,960 and the CIF stream in 1,022 of 9,123,840, both
capped at one level — 0.02% and 0.01% of the samples measured, the residual Annex A's accuracy bound
exists to allow and not a disagreement about the bitstream. Against ffmpeg's default integer transform
the difference is larger — up to four levels on a few hundred thousand samples a frame — which is the
same size as the gap between ffmpeg's own two transforms on the same streams. Across the two corpora,
1,883 and 1,642 macroblock addresses respectively are gaps the decoder never visits, matched exactly
against ffmpeg's own reference handling, and thousands more are motion-compensated with and without a
coded residual — real content that exercises the address-difference and skip machinery thoroughly.

What real content does not reach: ffmpeg's own H.261 encoder was measured never to emit the loop
filter, a quantiser change in the middle of a group, or the bit-stuffing codeword, so those three are
verified instead by hand-built streams under `Tests/Hawkynt.FileFormats.Video.Tests/Codecs/H261`,
worked out from the Recommendation's own arithmetic rather than recorded from a run.

What is not implemented refuses and says so, naming the clause: the still image transmission of Annex
D, which reassembles four ordinary pictures into one at four times the resolution and is signalled by a
bit this decoder reads and rejects rather than silently ignoring; a picture size that changes mid-stream
while a picture predicted from the old size is still held as the reference; and, as in every codec here,
there is no `catch` anywhere that hands back a blank, a copied or a zero-filled picture.

**Encoding is the decoder's own walk run backwards, and the decisions are the test model's.** The same
group numbering off Figure 6, the same macroblock geometry off Figures 8 and 10, the same vector
predictor of 4.2.3.4 and the same loop filter in the same place in the pipeline; where the decoder reads
a field the encoder writes one. Every codeword comes out of the very tables `H261VlcTables` decodes
with, inverted rather than transcribed a second time — a table typed twice can disagree with itself, and
that disagreement is precisely the failure a round trip through this library alone cannot see, because
both halves would be wrong in the same way. What H.261 leaves open is chosen the way the ITU's own test
model chooses it: the vector by a logarithmic search of the reference over the ±15 whole pixels clause
3.2.2 allows, narrowed so every referenced pel lies inside the coded picture; whether to spend a vector
at all by the model's bias of 100 towards standing still; whether the macroblock is better coded on its
own by the model's comparison of the prediction error against the source macroblock's spread about its
own mean, less 500; and the quantiser by `|LEVEL| = |COF| / (2 × QUANT)` truncated towards zero, which
never overshoots, so a residual coded this way cannot amplify itself through a run of predicted
pictures. A macroblock whose residual quantises away entirely and whose prediction is the co-located one
is simply not transmitted, which is the whole of H.261's skip machinery — the Recommendation has no
"coded with nothing" macroblock and no picture-level skip either.

**The loop filter is written, which nothing else here writes.** ffmpeg's own H.261 encoder was measured
never to emit it, so a stream that uses it exercises a path in ffmpeg's decoder that no ffmpeg-written
file reaches. Across the corpus below, 9,411 of 23,624 transmitted macroblocks carry one of the two
filtered macroblock types, and ffmpeg decodes every one of them to the same samples this library
reconstructs — which is what turns clause 3.2.3's ordering, filter the prediction *then* add the
residual, from a reading of the text into a measured fact in both directions.

**Measured, in both directions and on the 4:2:0 planes rather than after a colour conversion.** The
first direction calibrates the oracle: **two streams written by ffmpeg's own H.261 encoder**, a QCIF and
a CIF clip of sixty frames each, decoded here and by ffmpeg and compared sample by sample. Against
`-idct faani` the QCIF stream differs in **5 samples of 2,280,960** and the CIF stream in **31 of
9,123,840**, every one of them by exactly one level; against ffmpeg's default integer transform the
figures are 43,423 and 57,652 capped at two levels, which is the same size as the gap between ffmpeg's
own two transforms and is Annex A's accuracy bound rather than a disagreement about the bitstream.

The second direction is the one that matters. **Six streams written here** — `testsrc2` at QCIF and CIF
of sixty frames each, and `smptebars` QCIF, `life` QCIF, `mandelbrot` CIF and `rgbtestsrc` CIF of thirty
each, 240 pictures and 22,809,600 samples in all — were handed to ffmpeg's own H.261 decoder, which
accepted every picture of every one without a warning and produced the frame count written. Compared
against this encoder's own reconstruction, plane by plane and again against `-idct faani`: **79
differing samples of 22,809,600, none by more than one level**, and two of the six streams identical on
every sample. Against ffmpeg's default integer transform the same QCIF stream differs in 33,835 samples
capped at two levels — the same signature, and the same size, as the gap measured above between this
decoder and ffmpeg over ffmpeg's own encoded streams. Per stream, ffmpeg's decode against our
reconstruction and against the source planes:

| Stream | Coded | ffmpeg vs our reconstruction | ffmpeg vs the source planes |
| --- | ---: | ---: | ---: |
| `testsrc2` QCIF, 60 frames | 117,934 B | 13 of 2,280,960, all ±1 | 36.17 dB |
| `testsrc2` CIF, 60 frames | 253,381 B | 4 of 9,123,840, all ±1 | 39.48 dB |
| `smptebars` QCIF, 30 frames | 6,543 B | none of 1,140,480 | 45.32 dB |
| `life` QCIF, 30 frames | 119,805 B | 12 of 1,140,480, all ±1 | 31.70 dB |
| `mandelbrot` CIF, 30 frames | 167,802 B | 50 of 4,561,920, all ±1 | 37.59 dB |
| `rgbtestsrc` CIF, 30 frames | 10,944 B | none of 4,561,920 | 48.04 dB |

Those 240 pictures transmit 23,624 macroblocks and leave 35,776 untransmitted, spend 8,752 non-zero
motion vectors, and escape 13,461 coefficients out of Table 5 — so the address-difference layer, the
vector layer and clause 4.2.4.1's escape are each exercised thousands of times over rather than argued
about. The one like-for-like quality comparison the corpus allows is the QCIF `testsrc2` clip, where
ffmpeg's own encoder produced 117,929 bytes from the same sixty pictures against this encoder's 117,934:
**35.14 dB there against 36.17 dB here**, so the mode decisions are at least not costing anything.

What the encoder refuses, by name: any picture size other than QCIF and CIF, because clause 3.1 defines
exactly those two and 4.2.1.3 names one of them in a single bit — a 320x240 picture written as CIF would
decode, and would be the wrong picture — a stream that is not video, and a picture whose size is not the
stream's. What it never writes: the four macroblock types carrying MQUANT (Table 2 rows 2, 4, 7 and 10),
since there is no rate control here for a mid-group quantiser change to serve and a fixed step is what
makes the same picture code to the same bytes; the bit-stuffing codeword of 4.2.3.1, which exists to
fill a channel this encoder is not driving; and Annex D, which the decoder beside it will not read.

**Freeze Picture Release is the only entry point a stream has, and a warning about entry points that
means nothing.** Two things about H.261 and key frames that cost an investigation each and are easy to
run into again in the same hour, because one looks like evidence for the other and is not.

The first: with no picture-level intra/inter flag anywhere in the syntax, the nearest thing to "you may
start decoding here" is PTYPE bit 3, Freeze Picture Release — nominally an encoder's answer to a fast
update request, telling a decoder it may leave freeze picture mode and show what it decodes from now
on. ffmpeg's own encoder writes it for exactly its intra pictures, and ffmpeg's decoder reads it back
as the decoded frame's key-frame flag; nothing else in the picture layer can carry that. Written clear
on every picture, as this encoder did until it was measured, a clip is well-formed, decodes sample for
sample, and reports **no key frame at all** — `ffprobe -show_entries frame=key_frame` answers `0` for
every picture of it against `1,I` for the first picture of ffmpeg's own — so anything that seeks, or
selects on `AVDISCARD_NONKEY`, discards the whole clip. The packet's own `IsKeyFrame` said one thing
and the bytes it carried said another, which is the kind of disagreement no round trip through this
library can see, both halves ignoring the bit.

The second, and it is *not* the first showing itself: ffmpeg before 8.1 prints `[h261 @ …] warning:
first frame is no keyframe` — twice, once per decoder it opened — for **every H.261 stream in
existence**, its own encoder's output included, with or without Freeze Picture Release set. H.261 has
no I picture for ffmpeg's decoder to report, so it enters every picture as `AV_PICTURE_TYPE_P` and
mpegvideo's complaint fires on the first one. ffmpeg silenced it itself in 8.1
(`s->codec_id != AV_CODEC_ID_H261 /* H.261 has no keyframes */` in `ff_mpv_alloc_dummy_frames`), which
is why the line appears and disappears with the ffmpeg on the machine rather than with the bytes handed
to it. Measured on 4.2.2 and 8.1 in both directions before either half of this was touched. The
executable Oracle column treats any line on ffmpeg's error channel as a failure, correctly, and this one
line is exempted there by decoder tag as well as by text; the exemption is in `FFmpegOracle` with the
measurement beside it. Setting Freeze Picture Release does not silence it and was never going to — the
warning is about a picture type H.261 does not have, not about a bit it does.

### id RoQ

The FMV format Graeme Devine wrote for The 11th Hour, carried into Quake III and Return to Castle
Wolfenstein's engine and named, according to Devine's own development diary, after his newborn
daughter Roqee. Like FLIC it is a container with nothing beneath it: a file is a flat run of
self-delimiting chunks — id, a length that is the chunk's own payload, an argument, and the payload —
and `RoqContainer` answers only where each chunk begins and ends and which of picture, sound or
housekeeping it is; `RoqVideoDecoder` is the only thing here that reads a codebook entry or a motion
byte. A picture is not one chunk the way a Cinepak frame is: `RoQ_INFO` states the picture size once,
wherever in the file it happens to sit rather than at a fixed offset, and only `RoQ_QUAD_VQ` ever
produces one.

The coding is vector quantisation with motion compensation over a quadtree: a picture is 16-pixel
macroblocks, each four 8x8 quadrants, each either skipped, motion-compensated from the picture before,
painted from one 4x4 codebook cell doubled to fill it, or subdivided into four 4x4 blocks that repeat
the same choice one level down — where a 4x4 cell is now used at its own size rather than doubled, and
subdividing again is the walk's one terminal case, four raw 2x2 cell indices with no code of their own.
A codebook chunk restates both tables outright whenever either changes; long runs of frames between
restatements carry none at all.

Two things about it are not written down anywhere published and were recovered by measurement.

**Skipping reaches back two pictures, not one.** Every description of RoQ agrees a skipped block costs
no argument byte and "leaves the block unchanged" — both true, and neither says unchanged *from what*.
Reading it as "the picture immediately before" reproduces two real files' first two pictures exactly
and then drifts, worse wherever a chunk states a nonzero mean motion vector, healing only when a later
picture happens to recode the same area from a fresh codebook cell. Bisecting one wrong block against
ffmpeg's own decode of the picture before it — the technique that settles a token tree gone one bit
sideways — found the true source of those sixteen samples sitting two pictures back, not one: a RoQ
encoder keeps two picture buffers and alternates which one it is currently building, and a skipped block
is a block the encoder wrote nothing for, so the decoder has to write nothing for it either and let the
buffer's own two-pictures-stale content show through. Motion compensation and every codebook paint
write into the buffer being built and read the *other* one, the most recently completed picture — the
ordinary reference every other block type here uses; skipping is the one code that reaches further back
because it is the one code that writes nothing at all. The first picture has no second buffer to have
been building into two pictures ago, so its result is copied into both buffer slots once it is painted,
the same way a freshly built decoder's canvas is already what a skip opcode states for the block-vector
codecs elsewhere in this package.

**Chroma ends up at full resolution, not the half its codebook cells state.** A 2x2 codebook cell holds
one Cb and one Cr for its whole area — 4:2:0 on paper — but motion compensation moves whatever a block
already holds, chroma included, at the same pixel precision as luma, and a picture a few frames past its
last codebook repaint routinely has chroma that lines up with no 2x2 grid at all. This is not a rounding
approximation on this decoder's part; it is what the format's own history of blocks moving at whole-pixel
precision leaves the picture holding, and it is confirmed independently by ffmpeg's own decoder, whose
native output for RoQ is `yuvj444p` — full-resolution chroma throughout — and not `yuvj420p`.

**Measured.** Three files from `samples.ffmpeg.org/game-formats/idroq/` — 512x256 to 512x512, 210 to
802 pictures, 1,338 in all, one of them (`jk02.roq`, from Jedi Knight II) shipped with the sample's own
accompanying note naming motion compensation with a nonzero mean vector as "the last problem in the
native roq decoder" for chrominance addressing — were decoded here and by ffmpeg and compared sample
for sample against ffmpeg's own `yuvj444p` output, plane by plane rather than through any RGB
conversion: **every plane of every picture in all three files is identical**, ffmpeg's decode included
on the file whose own author flags it as exercising the addressing bug. RGB output is verified too, and
almost everywhere agrees exactly — the exceptions, a few dozen pixels across two of the three files,
were run down to ffmpeg's own `swscale` disagreeing with a plain reading of its own decoded planes
rather than with anything this decoder reconstructed, by reproducing the identical handful of pixels at
the identical positions with no decoder of ours involved at all. This is genuinely lossless-at-decode
territory — the quantisation is the encoder's, and a decoder reading the same bitstream has nothing
left to round — so exact agreement on the planes is the only acceptable result, not a residual within
some accuracy bound the way a DCT-based codec's is.

What is not implemented refuses and says so: `RoQ_JPEG`, the 11th Hour and Clandestiny superset of the
format where a keyframe may be a plain JFIF file in place of a quadtree-coded one — no sample this was
measured against carries one; a picture size that is not a whole number of 16-pixel macroblocks, and
one that changes part way through a stream; a codebook cell named before any codebook chunk has stated
one; and a motion vector reaching outside the picture, which nothing measured this against exercises.
Sound (`RoQ_SOUND_MONO`, `RoQ_SOUND_STEREO`) is demuxed onto its own stream, DPCM-coded and unread past
that — decoding it is future work.

**Writing it.** The encoder is written against the decoder above rather than against anybody else's
encoder: every code it emits is one that walk reads, in the order that walk reads it, and the picture it
paints into its own buffers is the picture that walk paints. That is worth stating because the walk was
not read out of a description — it was settled sample for sample against ffmpeg over 1338 pictures — so
it is the strongest statement of this format available here.

A picture is more than one chunk, which is the one place this codec does not fit the shape the rest of
the package uses. Cinepak's frame is one chunk and Microsoft Video 1's is one packet; a RoQ picture is a
`QUAD_VQ` chunk, the `QUAD_CODEBOOK` chunk it needs wherever the cells it names have changed, and — once,
at the head of the film — an `INFO` chunk stating the size. `TryEncode` hands back one packet a picture,
so a packet here carries that whole run of chunks, headers and all, exactly as they are to appear in the
file; `RoqWriter` walks the run rather than trusting the first header for the whole of it, and reading the
file back splits it into one packet a chunk again, which is what the demuxer always did.

**The decision.** Every 8x8 quadrant is priced at a skip, a motion vector, one 4x4 cell doubled to fill
it, and subdivision; every 4x4 block below a subdivision at a skip, a motion vector, one 4x4 cell at its
own size, and four raw 2x2 cells. The price is the squared error the coding leaves over the block's own
samples — luminance and both chrominances at full resolution, since that is where this format's motion
compensation leaves them — plus two units of that error for every bit it costs, the codebook cells it
newly refers to included. Two was picked by measurement. Swept at 2, 4, 8, 16 and 32 over five sequences,
every value writes fewer bytes than ffmpeg's own encoder does on all five, so the choice is not between
being smaller and not; it is how much quality to give up for the rest of the saving, and past two the
answer is too much. On a 128x96 colour grid, two gives 54.51 dB in 3018 bytes against ffmpeg's 53.19 in
3244; four gives 50.60 in 2412, already 2.6 dB below ffmpeg for a fifth fewer bytes; sixteen gives 47.39
in 1568, 5.8 dB below for half.

**A skip has to be priced against the right picture.** The two-buffer finding above is not a decoder
detail an encoder can ignore: what a `MOT` block leaves showing is the target buffer's own stale content,
two pictures back and not one. An encoder modelling a single buffer would price a skip against the picture
immediately before and be wrong about it on every other frame — and, worse, would be wrong in a way its
own decoder would agree with. So the alternation is performed here too, and the price of a skip is read
out of the buffer being built.

**Sizing the codebook.** 256 2x2 cells and 256 4x4 ones cost 2560 bytes, which is more than a whole 64x64
picture is worth, so the size has to be chosen rather than assumed. The farthest-point seeding is nested —
the first *k* seeds of a 256-seed run are the seeds a *k*-seed run would have picked — so one seeding
gives every size worth trying at no extra cost, and the picture is priced at 2, 8, 32, 128 and 256. Only
the winner is then refined by Lloyd's rule, twelve rounds rather than the four Cinepak's quantiser here
settles for, because a RoQ codebook is worked much harder: it serves a whole picture rather than one strip
of one, and serves it at two sizes at once. On a 320x240 fractal the twelfth round is worth 0.31 dB and 3
per cent fewer bytes against the fourth, and the twentieth another 0.07 dB for 2 per cent more. The
refinement is kept only where it prices better, since a codebook fitting its training set more closely
leaves the blocks free to choose again.

**An exact error, cheaply.** A 2x2 cell painted over a 4x4 or an 8x8 square spreads each of its six
numbers over an area of pixels, so what it leaves is `Σ(pixel − sample)²` over that area, which expands to
`n·sample² − 2·sample·Σpixel + Σpixel²`. Only the first two terms depend on the cell, so a whole codebook
is priced against a block from six sums rather than from its pixels — the same number the pixels would
give, at a twentieth of the arithmetic, and an exact integer either way rather than a sampled
approximation.

**Measured, and measured on both sides separately.** ffmpeg 9.0.1 has both a `roqvideo` encoder and a RoQ
decoder, so the two halves are measured against different things and the counts are kept apart.

*What ffmpeg wrote.* Ten RoQ files written by ffmpeg's own `roqvideo` encoder — 64x48 to 512x512, 108
pictures — were decoded here and by ffmpeg and compared plane by plane against ffmpeg's own `yuvj444p`
output: all 17246208 samples identical, no differing plane on any picture of any file. An eleventh file
ffmpeg wrote, from a wholly static 176x144 sequence, is corrupt — after its first picture chunk the file
is no longer chunk-structured at all, and ffmpeg's own demuxer rejects it with "unknown RoQ chunk (020A)".
This decoder refuses it too, one chunk earlier, because that first picture's `QUAD_VQ` chunk already ends
where a block's own argument byte should be. Reproducible; it is ffmpeg's file, not a reading of it, and
the same sequence encoded here reads back in ffmpeg with no complaint.

*What this encoder wrote.* Eleven sequences — 64x48 to 512x512, 118 pictures, covering flat colour, test
patterns, a fractal, a pan, a still, cellular automata, a repeating cell pattern and genuine per-pixel
noise — were encoded here, written into RoQ files, and decoded by ffmpeg. It accepted every picture of
every file and its `yuvj444p` planes are identical to this package's own decode of the same files, sample
for sample: 0 differing of 18006528. The comparison is on the planes rather than on colour, deliberately:
RGB would compare two chroma paths and two colour matrices as much as two codecs, and this package has
been caught out by exactly that before.

*Against ffmpeg's own encoder*, from the same source planes, ten of the eleven can be compared at all —
the static one cannot, ffmpeg's file for it being the corrupt one above. On those ten this encoder writes
fewer bytes on eight, the same on one and more on one, and is closer to the source on five, level on one
and behind on four. The two 320x240 sequences: `testsrc2` 67168 bytes at 34.90 dB against ffmpeg's 72451
at 34.49, and `mandelbrot` 84946 at 28.29 against 110983 at 28.45. The one it loses on size is cellular
automata at 160x112, 44467 against 43067, where it is 0.24 dB ahead; the four it is behind on in quality
are 0.01 dB (colour bars), 0.16 (the fractal), 0.27 (512x512 test pattern) and 2.22 (flat grey) — and the
last of those is the source's own chroma fringe rather than the picture, ffmpeg spending the extra third
of its bytes to state a two-pixel border its own conversion invented. Encoding costs six to fourteen
times what ffmpeg's encoder costs, measured against its best of three runs on four sequences.

ffmpeg's figures move a little from run to run, which is worth saying since these are quoted to the byte:
its quantiser is ELBG seeded from a pseudo-random generator, so the same source need not produce the same
file twice — the cellular-automata sequence came out 43359 bytes at 23.79 dB on one run and 43067 at 24.26
on the next. This encoder has no random state and writes the same bytes for the same pictures every time.

**What is lossy about it, precisely.** RoQ has no lossless form and nothing here pretends otherwise. Only
a picture the codebook can hold outright — at most 256 distinct 2x2 cells, arranged so that no coarser
coding prices better than an exact one — comes back sample for sample. A flat picture does, and so does a
picture built of whole 8x8 or whole 4x4 squares of a few dozen levels; both are asserted in
`RoqVideoEncoderTests`. Anything richer is quantised, which is the format.

**What it refuses, by name.** A picture whose sides are not a whole number of 16-pixel macroblocks — the
same size this package's own decoder and ffmpeg's own muxer refuse; a picture larger than the two bytes
`INFO` states each side in; a picture size that changes part way through a stream, the buffer a skipped
block leaves showing being the size it was; and a non-video stream. Motion vectors whose source would
leave the picture are never searched, because the decoder refuses those rather than clamping and an
encoder writing one would be writing a file it cannot read back.

### Flash Screen Video 2

Lossless, and despite the name a genuinely different bitstream from FSV1 rather than a variant of it —
nothing below the four-byte grid header is shared. The grid gains one more flags byte, every block gains
a format byte of its own, a pixel is one byte or two depending on its own top bit, and "unchanged" is no
longer the only inter-frame trick a block can play.

**The hybrid colourspace is a per-pixel choice.** Behind the block format byte's two-bit `ColorDepth`
— 24-bit RGB, or, on every stream measured, the 15/7-bit hybrid — a byte with its high bit clear is a
seven-bit index into a 128-entry palette; a byte with it set is the first half of a fifteen-bit colour,
its own low seven bits over bits 14-8 and the next byte whole over bits 7-0, widened to 24 bits the same
way this package's other 5-5-5 formats already are. That makes a block's decompressed length unknowable
in advance, so it is decompressed whole and then walked pixel by pixel until the grid position's own
pixel count is reached. The 128-entry default table is transcribed from the specification's Appendix C,
"Screen Video v2 Palette" — a stream is free to carry a table of its own instead, a v1-shaped block of
384 bytes, three a colour, decompressed the same way FSV1 already reads one.

**A diff block's two extra header bytes name a run of rows**, not the whole cell: a row and a count,
both counted from the cell's own bottom exactly as every row in this family already is. The decompressed
pixel count follows the count and not the cell's height.

**"Priming" is a DEFLATE preset dictionary keyed to the container's own key frames, and nothing about
that sentence was obvious going in.** The first reading tried was this package's own ZMBV decoder's
trick — one zlib stream held open across packets — and it is wrong: a block that does not claim to be
primed decompresses alone as a complete, checksummed zlib stream, which a stream ZMBV-style continuation
would have to *not* be. Feeding a primed block's raw bytes to an ordinary DEFLATE decoder with no history
at all fails outright with a match reaching before the start of the data — the exact diagnostic a genuine
preset dictionary produces and nothing else does. What the dictionary actually is took longer: not the
previous frame's content for that cell, and not the immediately preceding block's own decode, but the
exact byte sequence — in this format's coded form, one or two bytes a pixel, not the colour it means —
that cell held the last time the *container* stated a key frame. Two consecutive full, unprimed blocks
sent on ordinary interframes decode correctly on their own, each checked against ffmpeg's decoded
picture, but the block after them primes against neither; it primes against the key frame twelve frames
earlier, found by testing every candidate dictionary a plausible reading suggested until the decompressed
byte count exactly consumed the compressed data with nothing left over and every resulting pixel matched
ffmpeg's. Since neither .NET's zlib wrapper nor its `DeflateStream` exposes a preset dictionary, decoding
this needed RFC 1951 read directly rather than asked of either — Huffman decoding, LZ77, and a sliding
window seeded from the dictionary before the first bit of the compressed data is read, checked
independently of anything Screen Video v2 needs by running it with an empty dictionary over an ordinary
zlib payload's own raw DEFLATE bytes and comparing byte for byte against `ZLibStream`'s decode of the
same input before it was trusted for the case `ZLibStream` cannot do at all.

**Every block composes onto that reference, not onto the frame before it.** Before a block's own rows are
written, the whole cell is repainted from the reference the last key frame established; only afterwards
does the block's own decoded rows go on top. A block whose row count is zero and carries no data at all
is not empty — it still repaints the cell from the reference, which is how three bytes put a cell that
drifted across several interframes back where the last key frame left it.

`ZlibPrimeCompressCurrent` — priming against a *different* cell's data, named by an explicit position the
header would carry in that case — never appears in anything measured and refuses by name, as does a grid
header setting `HasIFrameImage`, whose second list of blocks the specification describes only as
interblocks "that must be combined with the previous keyblocks", without saying how.

**Measured against ffmpeg**, built with its own flashsv2 encoder — five streams, 122 frames, sizes that
are and are not a whole number of 64x64 blocks in either direction, multiple key frames a stream, and
interframes mixing fresh, primed, whole-cell and partial-row blocks in every combination the encoder
produced. **Every sample of every frame is identical**, RGB-native so the comparison is a direct one and
not a plane-by-plane approximation of anything subsampled.

What refuses: everything FSV1 already refuses, at the same points; `HasIFrameImage`; a block format byte
naming a colour depth the specification does not define, or setting `ZlibPrimeCompressCurrent`; a diff
block whose row range reaches outside its own cell; a key frame block that does not cover its whole cell,
since nothing measured exercises what a partial reference would mean; a primed block whose cell has no
reference to prime against; and a decompressed pixel stream that runs out before the pixel count a
block's position in the grid calls for.


**Encoding writes lossless 24-bit keyblocks and interblocks.** The writer uses 64x64 cells and starts a new key frame every twelve pictures. On an interframe a cell identical to the previous displayed picture is the format's zero-sized unchanged block; otherwise the writer sends the smallest contiguous row range that differs from the last key frame. A cell that changed on an earlier interframe and then returns completely to the key-frame image is therefore a zero-height diff block rather than an unchanged block. Each payload is an independent zlib stream: previous-block priming is an optional compression mode, not required syntax, and the writer does not invent the underspecified current-block priming or I-frame-image forms. Flash Screen Video 2 has no B-picture or backward-reference syntax.

The write path is checked outside its own decoder: a dedicated FFmpeg oracle muxes fourteen pictures through FLV, crosses both interframe chains and a key-frame boundary, decodes every picture as BGR24 with FFmpeg, and requires every byte to match the source. Malformed input is kept separate from unsupported syntax: a key frame may not use a zero-sized block because it must establish every cell's reference, and a custom palette must inflate to exactly 128 three-byte entries.

### ZeroCodec

ZeroCodec (`ZECO`) carries one complete zlib stream per picture. In the independently implemented
layout available for comparison, inflating a packet produces exactly `width * height * 2` bytes of
packed UYVY 4:2:2, with rows stored bottom first. FFmpeg fixes its ZeroCodec output to that layout.
The original VFW codec advertised RGB, UYVY and YUY2 application-facing input/output and said it
converted internally through RGB24, but no independently described or sampled ZECO wire layout for
a non-16-bit stream was found. Those container depths remain refused rather than being guessed as
UYVY.

The packet key flag is part of the coding. A key packet is an I-picture and every inflated byte is
literal, including zero. Every other packet is a P-picture against the immediately preceding decoded
picture: an inflated zero copies the byte at the same position from that reference, while a nonzero
byte replaces it. A P-picture before a reference exists is invalid. The format has no B-picture,
future reference or display/decode reordering; the original author's observation that its deliberately
simple difference processing is weak for reverse playback is consistent with that one-picture chain.

That I/P distinction matters. Treating zero as "unchanged" on every packet, as the first decoder here
did, corrupts a later key picture that legitimately writes zero over a nonzero reference. The decoder
now follows the container key flag and returns native `Yuv422P8` samples instead of baking an
unadvertised YUV-to-RGB matrix into a lossless codec.

**Writer.** The first picture is an I-picture. Later pictures use the P representation whenever it is
lossless: bytes equal to the previous picture become zero and changed nonzero bytes are literal. A
byte changing from nonzero to zero cannot be represented by that syntax because zero means
"unchanged", so the writer emits an I-picture for that picture instead of retaining the old sample.
Each coded picture is zlib-compressed independently. AVI carries the I/P distinction in its ordinary
key-frame index flag, which this package maps to `CodedPacket.IsKeyFrame`.

**Reference and oracle.** The wire rules are checked against FFmpeg's
[`libavcodec/zerocodec.c`](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/zerocodec.c), whose
file header grants permissive use/copy/modify/distribute rights compatible with this package's
LGPL-3.0-or-later. The implementation here expresses the small bitstream rules through the package's
own packet and packed-YUV abstractions rather than translating FFmpeg's C structure. The original
codec author's release description is preserved through
[GIGAZINE's contemporary report](https://gigazine.net/gsc_news/en/20090709_zerocodec/). The writer is
marked `[VerifiedBy(FFmpeg)]`, so the common encoder oracle writes a multi-picture clip through this
package's AVI muxer and requires FFmpeg to decode it; the package's own decoder is not accepted as
independent evidence.

### Interplay Video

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

### Lossless Codec Library (ZLIB)

Lossless, and the simplest coding this family has: a picture converted to a target colour space and
handed straight to zlib's DEFLATE, with the compressor reset fresh for every frame, so a packet decodes
on its own with nothing carried from the one before it. Built from a real specification, unusually for
this family — "Description of the LCL codecs (MSZH and ZLIB)" by Roberto Togni, published as
`multimedia.cx/lcl.txt` under the GNU FDL — though its own author calls it "random notes... while
building a decoder" and leaves several fields as unfilled placeholders. Codec identity, the eight-byte
trailer LCL appends to a standard `BITMAPINFOHEADER`, and the zlib compression itself are exactly as
that document states. Only the RGB24 colour space is read: every YUV form the format defines has its
byte order left as one of the document's unfilled placeholders, and neither ffmpeg's encoder nor any of
seven real recordings from samples.ffmpeg.org write anything else.

**A coded row is sometimes a whole four-byte word, and which is a property of the file rather than of
the format.** One real recording, 1246 pixels wide — the one width among any sample here not already a
multiple of four — decompresses two bytes longer a row than the picture packs to, confirmed against the
file's own `biSizeImage`. A stream built here with ffmpeg's own encoder at an equally unaligned width
decompresses to exactly the packed byte count instead, and ffmpeg's own decoder logs a size mismatch
against the padded figure it expects and proceeds regardless. The two encoders disagree about whether
the padding the document never mentions is written, so nothing here assumes either answer: the row
stride is read off however many bytes the zlib stream actually produced, taken as whichever of the
packed or the padded byte count that total equals.

The picture is stored bottom row first, matching every AVI codec in this package.

**Measured against ffmpeg** two ways at once, because ZLIB is one of the few codecs in this family with
a real encoder. Round-tripped through it — four streams built and encoded here, 2x2 to 322x240,
including widths that leave a row unaligned and ones that do not — every decoded frame is identical to
the source frame that was encoded, the stronger of the two comparisons this package usually has to
choose between since it is the ground truth itself rather than a second decoder's opinion. And measured
against seven real files from samples.ffmpeg.org, 282 frames from 64x48 to 1246x992 — every sample of
every frame is identical across all 307 frames measured either way, RGB-native so the comparison is a
direct one and not a plane-by-plane approximation of anything subsampled.

What refuses: an image type other than RGB24, for want of anything to measure a YUV byte layout
against; the multithread flag, whose split's own length and offset fields the specification never
states; the PNG filter flag, whose per-colour-space structure is another of the specification's unfilled
placeholders and whose own author states his RGB24 implementation of it does not work correctly; and a
packet whose zlib stream is truncated, corrupt, or inflates to neither the picture's packed nor its
padded byte count.

### Vidvox Hap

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

### id Cinematic Video

Quake II's cutscene codec, `.cin`, a third self-contained container in the same family as RoQ and
Interplay MVE — a twenty-byte header and then a flat run of frame commands, video and (where the header
states a sample rate at all) raw PCM audio alternating one for one. Header layout, the Huffman table
size and the per-frame command values are all stated in Tim Ferguson's format description, mirrored at
`multimedia.cx/mirror/idcin.html` and the page MultimediaWiki's own CIN entry points to. Unlike either
sibling container, the format carries no signature of any kind: `IdcinContainer.MatchesSignature` runs a
plausibility heuristic of its own instead, checking the header states a plausible picture size and,
where it states audio, a plausible sample width and channel count. `IdcinReader` answers where each
frame command is and which stream it belongs to; `IdcinVideoDecoder` is the only thing here that reads a
Huffman code.

Two of the frame layout's own fields are named by Ferguson's page without their arithmetic being
stated: "Huffman count" and "Decode count", four bytes each, right before the coded picture. **Whether a
picture's own bytes number "Huffman count" or "Huffman count minus four" was settled by measurement**,
not read anywhere: the former runs both real files out of data after two pictures each, and the latter —
treating "Huffman count" as covering "Decode count" and the picture together — is the one reading, among
five combinations of bit order and tie-breaking tried against this question and the two below, that
reaches every picture of both real files, forty-eight and eighty-two. "Decode count" itself is never
read back: on every picture of both real files it equals width times height exactly, which this decoder
already knows before a picture is reached.

The coding itself is unrelated to either sibling: an order-1 static Huffman code straight over the
already-paletted index buffer, with no motion compensation and no block structure of any kind. The
header's own sixty-four kilobytes are 256 histograms of 256 byte counts, one histogram per value the
previous pixel might hold; a decoder builds 256 canonical Huffman trees from them once, using the
standard construction — repeatedly pair the two lowest-count nodes not yet paired — and then walks one
for every pixel, switching to the tree named by whichever pixel it just produced. Ferguson's page states
that a dictionary is built from the histogram and explicitly leaves the construction itself to "look
elsewhere for a more in depth discussion on Huffman coding" — general knowledge of the algorithm, not a
fact this format states — so **which of several equal-count nodes is paired first was also settled by
measurement**: breaking a tie toward the lowest index is the only rule, among every combination tried,
that reaches every picture of both real files: breaking toward the highest index fails a first picture
outright or manages two before running out of bits it should not have. **Bits are read least significant
bit first**, the same way: reading most significant bit first fails a first picture on both real files,
where least significant bit first reaches every picture of both.

**A histogram with at most one nonzero count builds no internal node at all, and decodes to node 255
regardless of which symbol (if any) actually held that count.** Nothing pairs with nothing, so the
construction's own loop stops before writing anything above the 256 leaves, and the sentinel value the
construction is left holding happens to be the top of that leaf range rather than the symbol that was
actually starved of company. This is not a separate fact to confirm — it falls straight out of the
construction above once that construction is fixed by measurement — and a context this starved of data
cannot arise from a real picture without every other byte in it being outside this tree's alphabet too.

Palette entries are six-bit VGA precision, widened the same way this project's other six-bit channels
are — by repeating the top two bits into the bottom — unless any of the 768 bytes in a given palette
command exceeds 63, in which case none of it is touched: some of the tools that built these files wrote
full eight-bit RGB instead, and nothing in a palette command states which convention a given file uses.
A frame command that states no palette at all means exactly "the previous one still applies", not "there
is none" — the same carry-forward RoQ's own codebooks need across a skip.

**Measured.** Two files from `samples.ffmpeg.org/game-formats/idcin/` — 320x200 and 320x240, 48 and 82
pictures, 130 in all — were decoded here and by ffmpeg and compared sample for sample against ffmpeg's
own `rgb24` output, index looked up through the installed palette both ways: every picture is identical,
maximum delta nought. This is paletted throughout, so the comparison is direct with no chroma-siting
convention to get wrong. `quake.cin` runs out of file mid-picture with no end-of-file command anywhere
in it; ffmpeg's own decode stops at the same forty-eighth picture this reader does, which is what
"measured against ffmpeg" means for a file that is not, itself, complete. A frame command or a chunk
that does not fully fit in what remains of the file is therefore read as far as it goes and no further,
not refused outright. The audio chunk size is Ferguson's page's own formula — sample width times channel
count times sample rate divided by fourteen — applied with no remainder redistribution of any kind:
neither real file exercises a sample rate that does not divide fourteen evenly, so nothing beyond the
documented formula is claimed.

### Westwood VQA Video

The FMV codec behind Command & Conquer, Red Alert and most of Westwood's DOS-and-Windows-era catalogue,
carried in `.vqa`'s own RIFF-style container — a `FORM` chunk naming its type `WVQA`, then a flat run of
four-character-ID-and-size chunks, the size big-endian where ordinary RIFF's own chunks are
little-endian. Published in full in Gordan Ugarkovic's VQA format description, mirrored at
`multimedia.cx/vqa_overview.htm`. `VqaReader` answers where each chunk is and which stream it belongs
to; `VqaVideoDecoder` is the only thing here that reads a codebook entry or an index byte.
**`FORM`'s own stated size is not trustworthy** — measured directly: one real file's covers only its
header chunks and the real file runs on for megabytes past it — so this reader walks chunks by their
own sizes to the end of the file rather than to where `FORM` says it ends.

The coding is vector quantisation over an 8-bit palettised picture: a codebook of small pixel blocks —
four by two pixels in every sample this was measured against — and, for every block of a picture, an
index table naming either a codebook entry to copy or a single colour to fill the block with outright.
Any of a picture's codebook, palette or index-table chunks may be compressed with Westwood's own
run-length scheme, "format80", published in the same document down to the bit pattern of each of its
five commands — see `VqaFormat80` for the construction, and its own remarks for the one real distinction
its tests draw out: a short back-reference may overlap what it is still writing, which is what lets two
bytes encode a run of one repeated byte.

**A codebook is rationed across eight pictures, not delivered whole.** The first picture's codebook
chunk is complete; every eighth picture after that is preceded by seven more, each carrying an eighth of
the *next* codebook, which only becomes a real codebook once all eight pieces are concatenated in
picture order and decompressed together — the format's own description states plainly that decompressing
one piece alone is not the same data. **That assembled codebook becomes current starting with the
picture after the one whose eighth piece completed it, not the picture that delivered that final
piece** — measured directly against a real 85-picture file: applying it to the delivering picture too
reads every eighth picture wrong, and holding it back one picture reads every one of the eighty-five
correctly.

**An index table is two byte-arrays end to end, not one array of pairs.** For a block at column `bx`,
row `by` in block units, the format's own description gives `topVal = table[by*blocksWide+bx]` and
`lowVal = table[blocksWide*blocksHigh + by*blocksWide+bx]` — a value from the first half of the table
and the corresponding one from the second, not two neighbouring bytes. `lowVal == 0x0f` means "fill this
block with colour `topVal`" outright; any other `lowVal` means "copy codebook entry `lowVal*256+topVal`".

Palette entries are six-bit VGA precision, widened the same way this project's other six-bit channels
are — by repeating the top two bits into the bottom. **A palette chunk is not always the full 768
bytes.** All four files from the original Command & Conquer demo carry a 753-byte palette chunk — 251
colours, not 256 — and nothing past what a chunk actually states is touched; whatever a colour already
held (black, on the first picture) stands for any index a chunk leaves unnamed. Assuming the full 768
bytes always arrive is what an early build of this decoder did, and it read as a bare, unnamed range
exception on exactly those four files — the one thing this project's own standard does not allow a
decoder to do, refusal or not.

**Measured.** Six files from `samples.ffmpeg.org/game-formats/vqa/` — two from the Red Alert set and
all four of the original Command & Conquer demo set, 320x156 and 320x200, 2,046 pictures in all — were
decoded here and by ffmpeg and compared sample for sample against ffmpeg's own `rgb24` output: every
picture of all six files is identical. Three of the four demo files run past a point where ffmpeg's own
demuxer logs a chunk-size or corruption warning near the very end; every picture either decoder actually
produces past that point still agrees with the other exactly, which is what "measured against ffmpeg"
means for a file whose last few bytes are not itself clean. This is paletted throughout, so the
comparison is direct with no chroma-siting convention to get wrong.

**Only version 2, standard colour, is decoded.** The header states a version — `1`, from the format's
original use in Legend of Kyrandia III, and `2`, the far more common form every sample above uses — and
a flag byte that separately marks a fifteen-bit-colour form. Version 1's own index table does not decode
under the reading above: measured against a real version-1 file, the two-half split every version-2 file
decodes exactly under instead produces implausible, structureless indices, and nothing in the format's
own published description states what version 1 uses in its place. Version 1 and the separate
fifteen-bit-colour form both refuse by name rather than guess.

### Electronic Arts CMV

The block-replacement codec behind NHL 95's own cinematics, over the chunked container the whole
Electronic Arts family shares — see the container prose above. A picture is a plain grid of 4x4 pixel
blocks: an intra picture states every one of them as a raw raster of palette indices, and an inter
picture states each block as a motion vector, a raw replacement, or an escape.

**Motion compensation reaches back either one picture or two, and which is which is stated by the
escape byte rather than by the block's own position.** A block whose motion byte is not `0xFF` copies
from the picture immediately before it. `0xFF` reads a second byte: if that byte is itself not `0xFF`,
the block copies from the picture *before that one* — "the second-last decoded frame," in the format's
own words — and only a doubled `0xFF` means the sixteen bytes that follow are raw pixels rather than
another motion byte. Reaching two pictures back needs a decoder that keeps the two most recently
completed pictures apart rather than one held frame and a copy, the same shape this package's RoQ and
Interplay Video decoders already need for their own skip opcodes — except CMV's second reference is
never a no-op the way a skip is: every block, all three ways, writes real pixels. The first intra
picture has no second-last frame to have completed before it, so its result is copied into both
reference slots once it is painted, the same bootstrap RoQ's and MVE's decoders use.

**The palette is plain eight-bit RGB, not the six-bit VGA precision or the component order the format's
own published description states.** The header's own text gives the three palette bytes as red, blue,
green; reading them that way, at either full precision or widened as this package's other six-bit
channels are, disagrees with tens of thousands of ffmpeg's own decoded samples. Reading them as red,
green, blue at full eight-bit precision — the plain reading the text does not give — reproduces the
intra picture exactly, all 40 000 samples of it.

**Measured.** The one sample known to exist for this codec, `TITLE.CMV` from
`samples.ffmpeg.org/game-formats/ea-cmv/` — 200x200, 194 pictures across the two runs the container
section above describes — was decoded here and by ffmpeg and compared sample for sample against
ffmpeg's own `rgb24` output: every picture is identical, including every one past the mid-file palette
restatement. This is paletted throughout, so a direct sample comparison — no RGB conversion beyond
looking a decoded index up in the picture's own palette, no chroma-siting convention — is exactly what
settles it.

What is not implemented refuses and says so: a picture whose size is not a whole number of 4-pixel
blocks in either direction, and a picture size that changes part way through a stream; nothing this was
measured against carries either. A motion vector reaching outside the picture reads as zero, as the
format's own description states, though no block in the one file this was measured against ever names
one.

### 8BPS

Apple's own Planar RGB, QuickTime's lossless codec for capturing true-colour frames whole — red,
green and blue as three complete planes, and a fourth of alpha where the picture carries one, each
run-length coded a line at a time rather than block by block. Read from "Description of the Planar
RGB (8BPS) Codec" by Roberto Togni, v1.0, October 2003, published at `multimedia.cx/8bps.txt` under
the GNU Free Documentation Licence and mirrored on MultimediaWiki's own `8BPS` page — a standalone
technical write-up citing XAnim as its own source, predating rather than following the codec's
inclusion in any tool this project treats as an oracle, and not a paraphrase of anybody's own
decoder.

A frame is two sections: for every plane in turn, one 16-bit big-endian compressed length a row, top
row first; then, in the same order, the compressed rows themselves. Which colourspace decides plane
count — one plane of palette indices at eight bits, three planes of red, green and blue at
twenty-four, four with alpha at thirty-two — and nothing about the line coding differs between them.

Line decompression is PackBits, and the one place the document's own prose does not match a real
file is the literal run's length. It states the control byte itself is the count; every file measured
disagrees. Decoding a real frame both ways and comparing against ffmpeg's own decode of the same file
settles it: reading the control byte as the count leaves the row short and every pixel after it
wrong, where reading it as **control plus one** — ordinary PackBits — reproduces the row exactly and
every row after it for the rest of the file.

The indexed depth's colour table sits exactly where QuickTime Animation's own indexed depths keep
one, in the sample description behind the depth field, and a table identifier of zero — the value
every real file measured here carries — states that a custom table follows rather than naming a
system colour resource. Each entry gives red, green and blue at sixteen bits; only the high byte of
each survives, which is not documented anywhere but is what a real file's embedded table and ffmpeg's
own decoded palette agree on entry for entry across all 256 of them.

No inter-frame coding is implemented. The format's own document is unsure whether a row shorter than
the picture — leaving the rest as whatever the previous frame drew — was ever used by a real encoder,
since none of its own samples used it either; none of the three real files measured here do, so a row
that cannot be filled to the picture's width from its own compressed bytes is refused rather than
patched in from a frame this decoder does not keep between packets.

**Measured against ffmpeg's own decode, exactly, on real files** — RGB-native throughout, so a direct
sample comparison is valid and there is no chroma-siting convention to disagree about. Three streams
from `samples.ffmpeg.org/V-codecs/8BPS-PlanarRGB/`, one at each depth this codec reads: 34 frames of
160x120 at twenty-four bits, 150 frames of 320x213 at thirty-two bits with a real alpha channel, and
169 frames of 360x240 at eight bits through an embedded colour table — 353 frames in all, every plane
of every one identical to ffmpeg's decode of the same file, alpha and palette entries included.

What refuses, by name: a depth that is none of eight, twenty-four or thirty-two; an indexed picture
whose colour table identifier is not the custom-table value every sample measured here uses, or whose
table names an index outside its own stated size; a packet too short for the line-length tables its
plane count and picture height require; a row whose control bytes run past the compressed length its
own table entry states, fall short of the picture's width without doing so, or overrun it; and a
plane's worth of rows that does not end exactly where its table entry said it would.

### GoPro CineForm

Written from SMPTE ST 2073-1:2017, the VC-5 elementary bitstream standard — free, fifty-two pages, and
GoPro's own SDK documentation calls VC-5 a "superset" of the original CineForm engine, standardised and
better defined. That description holds up: the tag-value and chunk framing (clause 8), the inverse
wavelet transform (Annex A, normative), the two-hundred-and-sixty-four-entry entropy codebook (Annex C,
transcribed in full and checked entry by entry against the standard's own printed table) and the
dequantisation formula (Annex F) are all stated completely, and nothing here reads GoPro's SDK source
or ffmpeg's `cfhd` decoder — both are used, where at all, only as a black-box oracle on their output.

**What the free standard does not state, and what a real file carries beyond it.** A frame from
ffmpeg's own `cfhd` encoder opens with none of the standard's own start marker and threads its
tag-value header through with dozens of tag numbers Table B.2 does not define — GoPro's own encoder
predates the standard it was later folded into. None of that matters to a decoder, because clause 8.3.1
makes every tag-value pair exactly one segment whatever its tag: an unrecognised tag costs four bytes
and nothing more. What is not skippable — where a channel's lowpass and each of its nine highpass
codeblocks begin, which physical channel carries which colour, and the prescale shifts a real encoder
actually applies — was recovered by building a corpus with that same encoder and measuring. A highpass
row whose stated width is not already a whole multiple of eight is coded padded out to the next one,
the padding always zero, on any channel at any wavelet level, not only the horizontally-subsampled
chroma channels where it happens most often; `yuv422p10le` codes channel 0 as luma, channel 1 as **V**
and channel 2 as **U**, and `gbrp12le`/`gbrap12le` code channel 0 as green, channel 1 as red and
channel 2 as blue, matching neither ffmpeg's own plane order nor a guess. And Annex E.1's own table of
prescale shifts — informative, something an encoder "can benefit from" rather than must state — turns
out to be wrong for the case that matters most: at ten bits it states shifts of (0,0,2) for wavelet
levels 1 through 3, and reconstructing with that leaves the middle level's highpass four times too
large while the other two already agree, discovered by forward-transforming ffmpeg's own decoded
reference through the same three levels and comparing every subband's coefficients against what this
decoder read back. Moving that one shift from level 3 to level 2 — (0,2,0) — is what the real encoder
actually does, and it is what the arithmetic in `CineFormPrescale` states along with the measurement
behind it. Twelve bits needed no such correction: Annex E.1 states the same shift at both of those
levels, so nothing distinguishes them either way.

**Scope.** ffmpeg's own `cfhd` encoder writes exactly three pixel formats — `yuv422p10le`, `gbrp12le`
and `gbrap12le` — and this decoder reads the two of them without alpha: ten-bit 4:2:2 and twelve-bit
RGB, three channels each. A frame stating any other channel count, the alpha-bearing `gbrap12le`
layout included, is refused by name: alpha's channel position was never measured against a real file,
and guessing at it risks exactly the wrong-picture-that-looks-right failure this library refuses to
ship. Intra only, like every other codec of this shape here — no reference handling, no state carried
between packets beyond the stream's declared dimensions.

**A reconstructed sample is clamped to the depth it is coded at, and the free standard never says so.**
The wavelet transform's ordinary overshoot near a hard edge — the same ringing every linear transform
codec has — puts a reconstructed channel sample a few levels below zero or above the coded maximum now
and again; nothing in Annex A forbids it, and nothing states a decoder must undo it. ffmpeg's own
decode cannot even show the alternative, because `yuv422p10le` and `gbrp12le` are unsigned formats:
whatever it reconstructs internally is clamped before it can be written out at all. Left unclamped,
that overshoot survives as a plausible small difference on the channels themselves — a handful of
levels, indistinguishable from ordinary quantisation noise — but explodes once it is narrowed to eight
bits: `ChannelScaling.Reduce16` narrows a value that fills its declared range, and a `byte` cast on one
that does not wraps rather than saturates. A sample of −15 shifts to −240 and reduces to 255 instead of
0; a sample of 4108 reduces to 0 instead of 255 — the coded picture's own edges turning into the exact
opposite extreme of the eight-bit range, at whichever pixels the overshoot happens to reach. A 256x192
`gbrp12le` frame at default quality carried twenty-three thousand seven hundred and one such pixels
across twenty frames, eighty of them in its own first row alone, every one wrong by up to the full
scale of the format; a heavier quantiser setting on the same frame carried ten times as many. Clamping
every reconstructed sample to its coded depth, once, at the end of channel reconstruction, removes it
entirely — the same corpus reads zero such pixels afterwards — and is also what makes the "compare the
channels themselves" measurement below mean what it says: an unclamped decode compared against
ffmpeg's own clamped one was reading two different things at exactly the pixels this overshoot reaches,
not two decodes of the same bitstream.

**Measured against ffmpeg, on the channels, before any narrowing or colour conversion** — this library
interpolates chroma where ffmpeg replicates, exactly the reason every other subsampled codec here is
compared on planes and not on packed colour. Thirteen streams built with ffmpeg's own encoder, a
hundred and forty-one frames in all: 4:2:2 at 64x48, 80x64, 96x50, 96x84 and 256x192 — sizes that are
and are not a whole multiple of sixty-four wide, exercising the row padding above on every wavelet
level rather than only the coarsest — a synthetic test pattern, colour bars and a Mandelbrot zoom, at
default and at a heavier quantiser setting; and 12-bit RGB at the same sizes and settings. Every frame
of every stream, sampled with `-threads 1 -fps_mode passthrough` and cross-checked against
`ffprobe -count_frames`: at ten bits the largest difference on any sample of any plane is 9 of 1023,
the mean under one level on every stream; at twelve bits the largest is 49 of 4095, reached only at the
heavier quantiser setting, the mean under three on every stream. CineForm is visually lossless and
mathematically lossy, and that is what these numbers say — a small, flat residual from the codebook's
own quantisation, not a defect that grows or resets with content.

What refuses, by name: a channel count other than three; a highpass codeblock that does not
entropy-decode cleanly to Annex C.2's band end marker at its stated row width or at the next multiple
of eight; and a channel that ends before its lowpass band was ever coded. There is no `catch` here
returning a blank, a copied or a repeated frame.

### Commodore CDXL Video

The Amiga CDTV's own motion-video format, uncompressed and streamed straight off a single-speed
CD-ROM at whatever bit rate the disc could sustain — see `CdxlContainer`'s own remarks for the chunk
framing this decoder's packets carry whole, header and all, because a later chunk is documented as
free to restate its picture size and bitplane count rather than hold them fixed for the file.

Bit planar pixel bytes are plane-major: all of bitplane zero top to bottom, then all of bitplane one,
and so on, each row `ceil(width / 8)` bytes with the leftmost pixel the most significant bit of the
first byte, plane zero contributing bit zero of the combined pixel value. The twelve-bit palette —
four bits a channel in a big-endian word's low twelve bits — widens to eight by repeating the nibble,
the same construction this library's IFF ILBM reader uses for the same Amiga colour words.

RGB mode reads a pixel's combined bitplane value as a palette index outright. Hold-And-Modify reads
the top two bits as a choice — a fresh palette lookup through the low bits, or hold the pixel before it
and overwrite one channel with the low bits widened the same way the palette is, by repeating the
nibble. **Only HAM6 — six bitplanes, a four-bit index and four-bit modify value — reaches this
decoder's own bar.** A row's very first pixel starts from the palette's own first entry rather than
black: an Amiga display carries its border colour into the pixels before anything modifies them, and a
real file's HAM6 frames disagreed with ffmpeg by a small, constant amount in exactly the rows whose
first coded pixel is a modify opcode until this was corrected.

**HAM8 does not reach the same bar and is refused rather than shipped.** Scaled the same way — two
control bits, six modify bits widened by plain shift rather than HAM6's nibble replication, confirmed
separately since blue and green already agree exactly without any replication — a real HAM8 file's
blue and green channels decode exactly, and its red channel does not: one to three levels of error on
about a third of its modify opcodes, with the same modify value producing a different error at
different positions in the picture, which is not the shape a scaling mistake takes. Whether that is a
rule this investigation did not find or an inconsistency in the oracle's own red channel was not
settled, so HAM8 is refused by name rather than shipped with an unexplained wrong channel.

**Measured.** Four files from `samples.ffmpeg.org/cdxl/` — `cat.cdxl` (160x120, six planes, HAM),
`fruit.cdxl` (128x80, four planes, RGB), `maku.cdxl` (176x128, eight planes, RGB) and `mirage.cdxl`
(176x128, eight planes, HAM) — were decoded here and by ffmpeg and compared sample for sample against
ffmpeg's own `rgb24` output, RGB-native so there is no chroma-siting convention to disagree about.
Every frame of the RGB files and every frame of the HAM6 file — seventy-three frames across three
files — is identical, maximum delta nought. `mirage.cdxl`'s HAM8 frames are refused rather than
compared, for the reason above.

What refuses, by name: a plane arrangement other than bit planar; the YUV and AVM/DCTV video
encodings CDXL's own documentation names but no measured file uses; HAM at any plane count other than
six; a packet shorter than its own stated palette and pixel bytes; and a coded pixel naming a palette
index the stated palette does not have.

### IFF ANIM Video

The Amiga's own CEL animation format, and the same two pixel encodings this library's CDXL decoder
already reads — a picture read straight through a palette, or through Hold-And-Modify — laid over IFF
ILBM's plane-major bit planar pictures rather than CDXL's own. Only compression method 5, Byte Vertical
Delta, is decoded: the original ANIM specification names four other frame-to-frame methods and says of
them, in its own words, that "the only one currently being placed in new code is the vertical run
length encoded byte encoding developed by Jim Kent" — method 5 — and every real file measured bears
that out.

The first frame is an ordinary IFF ILBM picture; what a delta frame modifies is not it, exactly. ANIM
was built for hardware double-buffering, so this decoder keeps two plane-major picture buffers and an
animation header's `interleave` field says which one a delta lands on — zero, its default, meaning the
one that was hidden two frames ago, and one meaning the buffer just shown. Applying delta data to a
buffer in IFF's own interleaved, per-scanline layout — the shape the first frame's `BODY` chunk
actually arrives in — reproduces roughly two thirds of a frame correctly and nothing resembling the
rest, since the delta coding was designed for the Amiga's own in-memory bitmap, whose planes are
separate contiguous arrays. This decoder transposes a keyframe's interleaved picture to that plane-major
layout once, immediately after unpacking it, and every delta and every read-out afterwards works in
that layout, the same arithmetic CDXL's own bit-planar pictures already use.

Hold-And-Modify's modify values, four bits at six bitplanes and six at eight, both widen to eight bits
by repeating their own low bits — the rule CDXL's HAM6 needs and its HAM8 does not, where the red
channel disagrees with the oracle under either widening and is refused outright. Here the same rule
reaches exact equality on every channel at both depths, which says CDXL's HAM8 discrepancy belongs to
that format or that oracle rather than to Hold-And-Modify as such.

**Measured.** Four files from `samples.ffmpeg.org/anim/` — one bitplane, eight bitplanes, HAM6 and
HAM8, all 160x120 and 123 frames — were decoded here and by ffmpeg and compared sample for sample
against ffmpeg's own `rgb24` output: all 492 frames are identical, maximum delta nought.

What refuses, by name: any compression method other than 0 (a whole picture stated again) and 5;
method 74 ("J", Eric Graham's compression), whose own specification says only "details to be released
later" and never gives them; an interleave other than zero or one; any of method 5's option bits set,
since no measured file sets one and the only documented use of them is its own author's stated
extension rather than the specification's; more than eight bitplanes, the limit the delta chunk's own
pointer table states; and a coded pixel naming a palette index the stated palette does not have.

### Sierra VMD Video

The FMV codec behind Phantasmagoria, Gabriel Knight 2 and Sierra's other CD-ROM adventures: an LZSS
variant compressing a run-length row coding, painted a rectangle at a time onto a picture that persists
between frames rather than a whole frame at once — see `VmdContainer`'s own remarks for the table of
contents that states each rectangle and carries it in front of the compressed bytes, and for the one
finding forced by a real file rather than by the published description, that a picture's timestamp is
which block of the container it belongs to rather than a running count of pictures.

A skip in the row coding needs no second picture buffer to reach back into the way Interplay MVE's or
id RoQ's own skip opcodes do. "Copy the same position from the previous frame" and "leave this byte
alone" are the same instruction in the order both of this codec's rendering methods paint in — nothing
still being painted has touched a skipped byte yet — so a skip is a genuine no-op against one persistent
canvas rather than a read out of a second buffer.

**Only the LZ form carrying its preload marker is decoded.** Sierra's own published description of the
LZSS variant this codec uses gives two initialisations for the ring buffer it decompresses through — a
four-byte marker that seeds it with a fixed dictionary and turns on an escape for a longer match, and,
when the marker is absent, an empty buffer with no escape — and states both as the same otherwise
identical algorithm. Measured against a real interframe whose first several decompressed bytes are
provably wrong under the marker-absent reading — the picture they paint does not match ffmpeg's decode,
even though the row coding built on top of them consumes every byte cleanly and never runs off the end
of anything — no reading tried recovers it: different starting positions for the ring buffer, treating
the four bytes after the output length as always consumed whether or not they are the marker, and
combinations of both, each checked against the same real bytes, come closer without reaching exact.
Nothing published states a third possibility, so a marker-absent chunk is refused by name.

**Measured.** Four real files from `samples.ffmpeg.org/game-formats/sierra-vmd/` — three Sierra SWAT
recordings and one Lighthouse, 280x218 and 500x150, 36 to 78 pictures apiece, 197 pictures in all,
between them exercising every path this decoder reads — were decoded here and by ffmpeg and compared
sample for sample against ffmpeg's own `pal8` output, index and installed palette both: every picture
of all four is identical. This is paletted throughout, so a direct sample comparison — no RGB
conversion, no chroma-siting convention — is exactly what settles it.

A fifth SWAT recording is corrupted partway through rather than refused outright: this decoder and
ffmpeg's own both read its first thirty-three pictures identically and then both fail — this one with
the row coding overrunning its own rectangle, ffmpeg's own with "Invalid data found when processing
input" — on the thirty-fourth, which is the sample at fault rather than either decoder. A sixth file,
one Leisure Suit Larry 7 recording, is not part of the measured set at all: over a third of its
interframes are LZ-compressed without the preload marker, reached on this file's second picture
already, and every one is refused by name rather than decoded wrong.

What refuses, by name: a codec version other than 1, the eight-bit palettised form — sixteen-bit,
twenty-four-bit and Indeo-3-compressed VMD video are none of them implemented; render method 3, which
no sample measured against this decoder uses; a picture stating a new palette mid-stream, since no
sample sets that flag either and the 770-byte layout the published description gives it is exactly the
kind of unmeasured claim this project does not ship; and an LZ-compressed rectangle lacking the preload
marker, for the reason above.

### Brute Force & Ignorance Video

Tsunami Media's own FMV format, named — in the words of *Flash Traffic: City of Angels*' own README —
because "we don't think you should *have* to buy a brand new 100Mz PCI bus Pentium machine ... just to
play a computer game." Every picture is palettised eight-bit, one palette for the whole file, coded with
a small mix of LZ and RLE: a control byte's top two bits choose one of four operations and its low six
bits are a length, extended through a following sixteen-bit value when they read zero.

A literal run copies that many bytes from the input outright. A back-reference copies that many
**dwords** — four bytes each, one byte at a time — from earlier in the same picture, which is what a
run shorter than its own offset needs: each byte it copies may itself have been written moments before
by the same operation, so a block copy would read the wrong thing. An unchanged run leaves that many
bytes exactly as the frame before left them, which is what makes decoding a frame start from a copy of
the one before it rather than a blank canvas — and an unchanged run whose extended length reads zero is
not a run of nothing, it is the stream's own stop code. A fill run writes that many **words** — two
bytes each — of one flat value repeated. The palette is six-bit VGA precision, widened to eight bits by
repeating the value's own low bits, the same construction this library already uses for CDXL's and IFF
ANIM's Hold-And-Modify channels.

**Measured.** Three files from `samples.ffmpeg.org/game-formats/bfi/` — `2287.bfi`, `5081.bfi` and
`5082.bfi`, all 320x140, fifty-seven, forty-three and thirty-eight frames — were decoded here and by
ffmpeg and compared sample for sample against ffmpeg's own `rgb24` output: all 138 frames are identical,
maximum delta nought.

What refuses, by name: a chunk not opening with the four bytes `IVAS`; a compressed stream whose codes
read past the end of the input or write past the frame's own stated size; and a back-reference whose
offset reaches before the start of the picture.

### Q-Team QPEG

Palettised eight-bit pictures, coded bottom row first, read from "Description of the QPEG Video Codec"
by Mike Melanson and Konstantin Shishkov — the same named, independent write-up this library's Apple
Graphics decoder already reads from. An intraframe is a basic run-length scheme with three sizes of
literal run and three of copy-from-the-coded-data; an interframe adds skip codes — the frame is
predicted from the one before it, so most of a picture is usually just left alone — a per-frame 128-byte
table for cheap flat fills, and, where the frame states it, variable-sized block motion compensation
with vectors from -8 to 7 in each direction.

**Two of the document's own interframe run-length formulas are one short.** Its short literal run and
its short copy both state their length as a control byte's low bits with nothing added; against three
real files, both need one added before the byte following a run lands on the next real opcode rather
than one byte into what the run should already have consumed. Every other run and skip formula in the
document, on both frame kinds, is exact as written — the intraframe algorithm's own three run forms
already carry a stated `+1` or `+2` and needed no correction. **Motion compensation reads its source
block from the previous frame, not from the picture being built** — the document says so in prose, and
it matters because a block's source and destination can overlap within one frame, which reading from the
partially-decoded output gets wrong on exactly the overlapping pixels.

**Measured.** Three files from `samples.ffmpeg.org/V-codecs/QPEG/` — `qpeg-test.avi` (80x60, fifteen
frames exercising every frame type), `Clock.avi` and `Space.avi` (320x240, one hundred and one hundred
ninety-nine frames) — were decoded here and by ffmpeg and compared sample for sample against ffmpeg's own
`rgb24` output: all 314 frames are identical, maximum delta nought.

What refuses, by name: a frame shorter than the 134-byte header every frame opens with; the byte the
document calls unknown, at offset 132, stating anything other than the `0xE0` every measured file states
there; and any run, copy, skip or motion block that would read past the end of the coded data or write
past the picture's own size.

### Autodesk Animator Codec

A run-length coding over twenty-four-bit BGR pictures, coded bottom row first, with the same shape of
escapes Microsoft RLE uses at eight bits a pixel — end of row, end of frame and a delta that moves the
pen without painting. Read from MultimediaWiki's "Autodesk Animator Codec" page, whose only citation is
itself and whose prose calls the format "similar to Microsoft RLE" without saying where the two differ.

**The picture is walked one byte at a time, not one pixel at a time.** A twenty-four-bit frame is a
picture `width * 3` bytes wide, and every run, literal run and reposition the wiki's prose states is
counted in bytes of that wider row rather than in pixels of the true one — "pixel" in its text is just
its word for "byte". A repeat opcode's run value is one byte, not three, filled straight across the row
rather than broadcast into three channels of a colour; what makes the picture come out in colour at all
is that the row itself interleaves blue, green and red bytes in that order, and a run or a reposition
can start and stop mid-triple exactly as it pleases. Reading a repeat's value as a three-byte colour
instead paints a solid-black reference frame with bright, saturated noise, because the real byte values
— repeated hundreds of times a row to fill a row three times the true picture's width — are never once
aligned enough to read as plausible small BGR triples.

**Every frame's coded data opens on a row that does not exist.** The row cursor starts one past the
bottom row a picture actually has, and the very first opcode of every measured frame, keyframe and delta
alike, targets that row and is silently discarded before the frame's first end-of-row or reposition
escape brings the cursor onto the picture's real bottom row, which the coding then walks upward from.
Starting the cursor at the real bottom row instead decodes twelve black frames of the one sample this
was checked against correctly regardless, since black hides the difference — the first frame with real
content is where it shows: its opening reposition states a sixty-row move that only lands on the row its
own five painted pixels belong to when the frame began one row higher than that reposition's target.

**Measured.** The one sample found for this codec, `AASC.AVI` from `samples.mplayerhq.hu/V-codecs/AASC/`
(also mirrored at `samples.ffmpeg.org`) — 320x175, 113 frames, twelve of them solid black and coded as
such — was decoded here and by ffmpeg and compared sample for sample against ffmpeg's own `bgr24` output,
RGB-native so there is no chroma-siting convention to disagree about: all 113 frames are identical,
maximum delta nought.

What refuses, by name: a stream that does not state twenty-four bits a pixel; one storing its rows top
down rather than bottom up; coded data that runs out before a frame signals its own end; and any run,
literal run or reposition addressing a row outside the picture or a column running past the end of its
row — the sentinel row every frame opens on excepted, since a run addressing it is not malformed, it is
what every measured frame's first opcode does.

### ASUS V1

An intra-only DCT codec ASUSTeK wrote for its own TV tuner cards, read from Michael Niedermayer's
"ASUS V1/V2 Codecs" (asv1.txt, 2003–2016, GNU FDL/GPL) — a real bitstream specification and not a
paraphrase of anyone's decoder: every field width, both variable-length code tables and the
dequantisation formula are printed in full, with a six-entry changelog naming two authors and a worked
example decoder whose own description of the coefficient-group loop is exactly how a reader independent
of the document's prose confirms it was read correctly. Every picture is coded on its own — there is no
motion compensation and no prediction between pictures of any kind — so a packet always decodes to
exactly one picture and nothing is ever held back.

A macroblock is 16x16 luma as four 8x8 blocks and one 8x8 block each of Cb and Cr, the same 4:2:0 shape
and the same top-left/top-right/bottom-left/bottom-right quadrant order ITU-T H.263 uses, so this reuses
that codec's picture buffer, inverse transform and studio-range colour conversion rather than writing new
copies of them. What is ASV1's own: a single quantisation parameter carried once in the stream's
codec-private data rather than in every packet; coefficients dequantised against ISO/IEC 11172-2's own
intra matrix, scaled by a factor of sixty-four and floor-divided by that one quantiser; a block read as an
eight-bit DC field and up to ten groups of four coefficients, each group's own pattern code naming which
of its four positions are coded and an explicit End Of Block code standing in for an eleventh; and a
packet stored with every four-byte word's byte order reversed before any of that can be read.

**Two things the document states as a diagram and this settles by measurement.** Its coordinate diagrams
— the sixteen coefficient groups across a block, and the four positions within one group — are drawn as a
page reads, left to right then top to bottom, but a real encoded picture only reconstructs when the row
and column each diagram states are swapped, at both levels at once: a flat frame's every DC field matches
its known pixel value regardless, since that identity does not depend on where an AC coefficient lands,
but a frame with real detail only reconstructs against ffmpeg's decode once the swap is applied. And
"byte-swapped 32-bit words" needed no correction at all once tried literally — reversing each four-byte
group once, up front, leaves an ordinary most-significant-bit-first reader for everything after it.

**Right column and bottom row.** A picture whose size is not a whole number of macroblocks codes the
macroblocks that are, in raster order, then the partial-width column top to bottom, then the
partial-height row — including its own corner — left to right, exactly as clause 3.1's own worked example
draws it.

**Measured.** Five streams built here with ffmpeg's own encoder — 64x64 to 352x288, one of them 100x60
and so not a whole number of macroblocks in either direction, quantisers 1 to 31, and content from flat
colour through a hard-edged colour bar pattern to a fractal zoom — 325 frames in all, decoded here and by
ffmpeg and compared **plane by plane**, not in RGB, sampling every frame rather than the endpoints. Every
plane of every frame differs from ffmpeg's decode by at most one level, flat across every stream rather
than growing, which is the shape of the shared inverse transform's own rounding and not a defect — the
same residual this library's MPEG-1, H.263 and H.261 decoders measure against the same oracle, for the
same reason: none of these formats specifies the transform as an algorithm, only as a formula.

**Writing it.** The encoder is the decoder read backwards and nothing else: the same two variable-length
code tables inverted at start-up rather than transcribed a second time, the same coefficient-group scan,
the same macroblock walk, and the same word byte-swap — which is its own inverse, so applying it is
literally the call the decoder makes to undo it. The forward transform is the adjoint of the inverse
this package evaluates, so a coefficient quantised at the finest step comes back to what went in. What
the document leaves to the encoder, this settles once: one quantisation parameter of eight for the whole
file, every picture whole (there is nothing else it could be), trailing empty coefficient groups never
written because End Of Block ends the block anyway, and a level chosen by evaluating the decoder's own
`(level * f) >> 4` for the two candidates that can win — that shift rounds down on both signs, so the
plain quotient would reconstruct half a step low everywhere.

**Forty positions of sixty-four.** Clause 3.3 states coefficient groups ten to fifteen "cannot be coded
(they must be 0)", and End Of Block is why: there is no way to reach a later group without writing every
earlier one. So the twenty-four highest-frequency positions are dropped before quantisation decides
anything rather than written and then refused. That is the whole of what ASV1's coding cannot express
and the whole of why its pictures are coarser than ASV2's at the same effective step.

**Measured, the other way round.** A writer checked only by its own reader is worth less than no writer,
because the two can share a misunderstanding. So the reading direction was re-confirmed first: eight
streams **ffmpeg's own encoder** wrote — 34x18 to 352x288, quantisers 1 to 31, 72 frames — decoded here
and by ffmpeg and compared plane by plane, every plane of every frame within one level and two of the
eight identical. Only then is this package's decode admissible as the second opinion below.

Ten streams written here — 34x18 to 352x288, four of them not a whole
number of macroblocks, content from a flat colour through `testsrc2`, `mandelbrot`, `smptebars`,
`rgbtestsrc` and a gradient to uniform noise, 82 frames in all — were muxed to AVI by this package's own
writer and handed to ffmpeg 9.0.1. It accepted every frame of every file with no message at all and
produced all 82 pictures. Compared **plane by plane** against this package's own decode of the same
bytes: 14838 differing samples of 2869164, none by more than one level, which is the same
transform-rounding residual the read direction shows. Against the pictures that went in, the mean peak
signal-to-noise ratio over the nine non-flat streams is 37.2 dB and the flat one is exact. On the same
ten clips at the same quantiser, ffmpeg's own ASV1 encoder writes 331868 bytes of AVI where this one
writes 261704, and is closer to the source on two of the ten (by 0.05 dB and 0.01 dB), further on five
and level on the other three.

What refuses, by name: a quantisation parameter of zero, which the dequantisation divides by; a
coefficient group's pattern naming the block's own DC position, which the document states must always be
coded as zero and read from the separate DC field instead; a block reading an eleventh coefficient group
without having reached End Of Block first; and codec-private data shorter than the eight-byte global
header the document's own bitstream clause needs. The encoder refuses a stream that is not video, a
picture size the container never stated, and a picture of a size other than the one the stream was
opened at — the bitstream carries no picture size, so a stream cannot change one.

### ASUS V2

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

### Creative YUV

The codec Creative Labs' Video Blaster capture cards wrote, and the whole of it: 4:1:1 samples coded as
differences along each row, where every difference is a four-bit index into one of three sixteen-entry
signed tables the frame itself carries. There is no transform, no quantiser in the decoder, no
run-length coding, no escape and nothing carried between frames — one running sum per component and a
table block that makes every packet self-contained.

**Two documents describe it and they agree.** Mike Melanson's *Simple YUV Coding Formats* and Dr. Tim
Ferguson's `cyuv.txt`, written at Monash University and mirrored at `multimedia.cx/mirror/cyuv.txt` since
its own address stopped resolving. They are not fully independent — Melanson's cites Ferguson's as its
source — but they check each other arithmetically: Ferguson states the coded picture as
`width * height * 6 / 8` bytes, and Melanson's byte layout reduces to exactly that, six nibbles carrying
four luminance samples and one of each chrominance. The file confirms both. Every one of the 150 packets
of `samples.ffmpeg.org/V-codecs/CYUV/cyuv.avi` is exactly 19,056 bytes, which is the 48-byte table block
plus 176 × 144 × 6 / 8.

**One thing measurement decided against both documents.** Each gives the third byte of a group as its
high nibble naming the third luminance sample and its low nibble the fourth. It is the other way round.
This is a difference no picture would announce: read as written, every *fourth* sample still comes out
right, because a running sum does not care which order two differences are added in, and only the sample
between them is wrong — at a plausible value between its two correct neighbours. The measurement showed
exactly that shape: 3,996 of 25,344 luminance samples differing on frame 0, every one at a column
congruent to two modulo four, with both chrominance planes already exact. Swapping the two nibbles takes
the frame to zero.

**A seed nibble is the top four bits of its sample**, so it widens by shifting rather than by repeating
the pattern — measured the same way, shifting leaving only the nibble-order difference above where
repeating leaves 37,725 of 38,016 samples wrong. Each row restarts from its own seed rather than carrying
on from the row above.

**The format has a second, uncompressed shape, and only its length says so.** A packet as long as the
picture's packed 4:2:2 byte count is samples in U, Y, V, Y order with no table block and no prediction,
stored bottom row first — the Windows bitmap convention, where the coded shape's rows run top-down. Both
are real: `samples.ffmpeg.org/V-codecs/CYUV.AVI` is 320x240 and carries the uncompressed shape in all 14
of its packets, and both files state `cyuv` and sixteen bits a pixel in the same header fields, so
nothing but the length separates them.

**Measured.** Both recordings, on the coded samples themselves rather than through a colour conversion,
since this is a subsampled format and the chroma-siting convention would otherwise sit inside the
comparison. The coded shape: 150 frames of 176x144 against `ffmpeg -threads 1 -fps_mode passthrough -f
rawvideo -pix_fmt yuv411p`, **every sample of all three planes identical on every frame** — max delta 0,
nothing drifting across the run. The uncompressed shape: 14 frames of 320x240 against the same command
at `-pix_fmt uyvy422`, identical as well.

**What is not settled, and is recorded as such.** Whether a sum leaving the byte range wraps or
saturates: swept over all 150 coded frames, no running sum of any component ever goes below zero or above
255, so both readings reproduce every measured frame exactly. Byte arithmetic is implemented, which is
what this package's other prediction-coded lossless codecs do, and it is a choice the files did not
decide rather than a fact they did. The coding is lossy at the encoder — each sample is quantised to one
of sixteen table entries — and exact at the decoder, so max delta 0 is the right bar despite that.

What refuses, by name: a width that is not a whole number of four-sample groups, since that is the unit
both the coded rows and the chrominance are built from; a packet whose length is neither of the two
shapes, rather than one of them decoded partway; and a picture size the stream states as nothing.

### Uncompressed 4:2:2 10-bit (012v)

The name is `v210` written backwards and the resemblance goes all the way down: the sixteen-byte group
is that codec's own, sample for sample and bit for bit — six luma samples and three chroma pairs in
four little-endian 32-bit words, ten bits a sample, three samples to a word. Nothing is compressed and
nothing is predicted. The whole of the difference is the row: v210 pads every row out to a multiple of
128 bytes, and this does not — a row here is as long as the packet's own length divided by the
picture's height, which is the only thing there is to read it from, since neither the stream
description nor the packet states it.

**The two bits above every ten-bit field are not padding to be trusted.** They are masked rather than
assumed clear, because the one real sample does not leave them clear: seven of its 50,880 words carry
something in bits 30 and 31, and the reference decoder ignores it. A group past the picture's own width
is read and thrown away — a 316-pixel row is 53 whole groups, which is 318 luma samples and 159 chroma
columns, and the two samples and one column past the width are discarded rather than assumed absent.

**Why the earlier investigation stopped, and why that was the wrong codec.** This format was once set
aside because the reference decoder logs "transparency is not implemented" for it, and an oracle that
announces its own incompleteness is a real problem — it is part of why Lagarith is in
`codec-investigations.md`. That message is not this codec's. The same implementation serves a second
four-character code, `a12v`, which carries an alpha channel it drops, and the message belongs to that
one: patching nothing but the four tag bytes of the real sample from `012v` to `a12v` makes it appear
on byte-identical picture data, and the unpatched file decodes with no warning at all. So the oracle is
sound here in a way it is not for `a12v`, and only `012v` is claimed — `a12v` has neither a sample nor a
decoder anywhere that states it reads all of it, and is not accepted.

The other half of that stop was that the coded packet size does not match a naive sixteen-bit-per-sample
layout, which is true and has an ordinary explanation: 203,520 bytes over 240 rows is 848 bytes a row,
and 848 is 53 sixteen-byte groups of six pixels each.

**Measured.** On the planes, at the coded depth. The one sample that exists —
`fate-suite.ffmpeg.org/012v/sample.avi`, 316x240 in a single 203,520-byte packet — compared against
`ffmpeg -threads 1 -fps_mode passthrough -f rawvideo -pix_fmt yuv422p10le`: **all 303,360 bytes of its
three planes identical**. The comparison is at ten bits on purpose. Taking it through eight-bit RGB
would stack a depth reduction, a chroma siting and a colour conversion on top of a decode that is
exact, and report a difference none of them is this decoder's.

What refuses, by name: a picture with no pixels; a packet whose length is not a whole number of rows;
and a row shorter than the whole groups its width needs. The last is a real limit rather than a
formality — the format permits a final group cut short, a trailing pair of pixels costing five bytes and
a trailing single one two, and no file measured here uses it, the one sample's rows being 848 bytes
where that rule would make them 842. It is refused rather than read under a packing nothing confirms.
### Apple Motion JPEG-B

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
### Avid AVRn

Ordinary baseline JPEG, marker for marker — every packet is `FF D8`, a JFIF `APP0`, a comment naming
`AVID`, a restart interval, the quantisation and Huffman tables, the frame and scan headers, entropy
data, `FF D9`, decoded by the same reader Motion JPEG already uses because it genuinely is the same
coding under a different fourcc. The one place it departs from a plain Motion JPEG stream is which of
the JPEG's own stated size and the container's is trusted, and here it is the other way round.

There is no published bitstream description of this one either, so what follows was recovered directly
from four real captures at samples.ffmpeg.org — two broadcast recordings at 720x486 (NTSC) and
720x576 (PAL) and two small test clips at 160x120 — by reading a packet on its own as a standalone
JPEG and comparing that against ffmpeg's own decode of the whole file.

**Where it differs is one thing the plain Motion JPEG decoder does deliberately.** That decoder trusts
the JPEG's own stated size over the container's, on the reasoning that the JPEG is the thing that was
actually coded. Two of the four captures measured are the case that reasoning gets wrong for this
codec: the NTSC one's packets code a frame header stating 720x496, sixteen lines taller than the
720x486 the container's own `BITMAPINFOHEADER` states, and one of the two PAL ones codes 720x592
against a stated 720x576 — again sixteen lines, again exactly one macroblock row. ffmpeg's own decode
of both files is the container's own, shorter figure, not the frame header's: what is happening is an
encoder padding its coded frame out to a whole number of macroblock rows and never trimming the frame
header back down to say so, leaving the true height nowhere but the container. The other two
captures' frame headers already state their real size exactly, so the difference is invisible on half
the corpus and would still be a defect for the other half if unhandled — a picture with sixteen rows
of undefined content that nothing tells you not to trust.

**Which sixteen rows are padding is not the half of this that goes without saying.** The padded rows
sit above the real picture, not below it: cropping the coded frame's own top rows down to the
container's height disagreed with ffmpeg on every sample of every frame, and keeping the bottom rows
instead — discarding the top of the coded frame — matched exactly. A hand-built fixture whose top half
and bottom half are two different flat colours is what a test can check this against without a real
capture at all, since which colour survives says on its own face which end a decoder kept.

**Verified.** All four captures — 46, 200, 50 and 50 pictures — were compared against ffmpeg's own
decode of the same file, plane by plane, sampling every frame. Every picture agrees with ffmpeg to
within the same small, pre-existing chroma-upsampling margin every JPEG-family decoder in this package
carries — including every frame of the padded NTSC and PAL captures, which need the crop applied, and
every frame of the two that need none. The one exception in 346 real pictures is the NTSC capture's own
last packet, which the file itself cuts off mid-picture before either decoder ever sees the rest of it;
both produce a picture from what bytes exist, and the two do not agree on filling in what neither had,
which is not a defect in either.

What refuses, by name: a container stating a picture size larger than the one its own JPEG frame
header codes, which nothing here has bytes to fill in.

### Avid Meridien Compressed

The `AVDJ` half of Avid's Meridien pair — the compressed one, against the uncompressed `AVUI` already in
this package. The payload is Avid JFIF, which is baseline Motion JPEG and decoded by the same reader, and
everything interesting about the codec is in the two layout rules the JPEG does not carry: whether a
packet is one frame or two fields, and which output rows each of two fields belongs on.

**A packet holds two fields when its coded picture is under three quarters of the frame height.** Not
half exactly, because two things move the coded height off half: an encoder padding its field out to a
whole macroblock row, and a container stating a display height a few rows shorter than what was coded.
The three-quarter margin absorbs both and is the reference decoder's own. Measured against ffmpeg 8.1.2
with hand-built QuickTime files at a stated 486 lines: coded field heights of 240, 243 and 248 all weave
into a frame, and a coded 486 is read as one whole picture with anything after it in the packet ignored.

**The padding is above the picture.** A coded 720x496 against a stated 720x486 loses its top ten rows,
not its bottom ten: a fixture whose top ten rows are red over a blue remainder came back from ffmpeg
entirely blue. That is the same crop AVRn needs, and both codecs now take it from one place.

**Which field goes on which row is the part the fourcc cannot answer**, and three things can. In order:

- *QuickTime's `fiel` image-description extension.* Apple's four two-field values say both which field
  is stored first and which is displayed first — 1 is top stored/top shown, 6 bottom/bottom, 9 top
  stored/bottom shown, 14 bottom stored/top shown. Weaving needs the stored half, so 1 and 9 put the
  first coded field on the top row and 6 and 14 put it on the second.
- *The Video-for-Windows Avid discriminator.* `2C 00 00 00 18 00 00 00` and a television standard at byte
  twelve: 1 NTSC puts the first coded field on odd rows, 2 PAL on even. Read either on its own or behind
  a complete `BITMAPINFOHEADER`, which is how AVI and VfW Matroska hand it over. Measured against ffmpeg
  with hand-built AVI files: 1 and 2 weave opposite ways and no discriminator weaves as 2 does.
- *The geometry.* The two D1 rasters Meridien switched between have a field order Avid fixes — 486-line
  NTSC stores its lower field first, 576-line PAL its upper.

A two-field packet at a geometry none of those covers is **refused**, not woven one way and hoped for.

**One deliberate disagreement with the oracle.** ffmpeg's MJPEG decoder reverses the weave for `fiel` 6
alone; 14 it treats like 1 and 9, which for a bottom-stored stream is upside down. Apple's own
description of the value is unambiguous about which field is stored first, so 14 is read here the way
Apple documents it rather than the way ffmpeg reads it. This costs nothing in either direction for what
this package writes, because the writer never emits 9 or 14 — see below.

**The writer.** Baseline 4:2:2 JPEG at one fixed IJG quality, since the encoder contract carries no
quality setting. 720x486 and 720x576 are written as two complete JPEG fields per packet in temporal
order and every other geometry as one progressive JPEG; interlace follows the geometry because a stream
description carries no field order to ask for one, and inferring interlace from a height alone would
mis-code progressive standard-definition material. The sample description states `fiel` 2/6 for the
525-line raster and 2/1 for the 625-line one — the stored-order forms, deliberately, since the
display-only forms make ffmpeg weave both rasters the same way round and one of them is then upside
down. Only the progressive case claims Matroska's `V_MJPEG`: a two-field packet under that CodecID reads
back through any Motion JPEG decoder as its first field alone, a picture of half the height with nothing
reporting a problem, so the interlaced case names no CodecID and a Matroska muxer refuses it instead.

**Alpha is not claimed.** Avid documentation describes an alpha-bearing Meridien Compressed variant and
no public bitstream description found says how that alpha is represented. Nothing here reinterprets a
second JPEG or a four-component JPEG as alpha, which would silently turn ordinary CMYK/YCCK JPEG syntax
into a different colour model, and the writer refuses a picture carrying non-opaque alpha rather than
flattening it. An all-opaque alpha channel is accepted, because discarding it loses nothing.

**Verified.** Three five-frame clips written here — 720x486, 720x576 and a progressive 320x240 — were
muxed into QuickTime files, handed to ffmpeg 8.1.2 and decoded to RGB24. Every frame of every clip came
back, with nothing on ffmpeg's error channel, at a mean absolute error of 1.1 against the pictures that
went in for the two interlaced clips and 1.9 for the progressive one, which is the JPEG quantisation and
the chroma round trip and nothing else. The comparison is per frame rather than averaged over the clip,
and it bites: writing `fiel` 14 instead of 6 leaves frame 0 of the 525-line clip at 134, and comparing
any frame against its neighbour instead of itself leaves 25.

What refuses, by name: a packet whose first bytes are not a complete JPEG picture; a two-field packet
whose second JPEG is missing or truncated; two fields whose decoded pictures disagree on width, height
or pixel format; a two-field packet whose row parity nothing states; and a container stating a picture
size larger than the one its own JPEG codes.

### Silicon Graphics Motion Video Compressor 1 (`mvc1`)

Sourcing rung 1: FFmpeg's `libavcodec/mvcdec.c` (Peter Ross, 2012, LGPL-2.1-or-later), with the original notice beside the conversion. The [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Mvc1/FORMAT.md) records both block modes and padding. The encoder is original RGB555 two-means fitting.

Measured against FFmpeg n9.1 on real SGI Movie files, with ffprobe supplying the packet boundaries: all 80 pictures of FATE `mv/posture.mv` (384x288) and all 579 of `prod.ov.mv` (320x240, from samples.ffmpeg.org) equal FFmpeg's `rgb555le` output byte for byte. Packets the encoder writes, wrapped in a minimal silent MV v2 envelope, decode in FFmpeg to the same pictures our decoder gives. Truncated and corrupted packets fail with `InvalidDataException`. The encoder carries no FFmpeg conformance mark yet because the generic claim test needs a muxer that carries MVC1; the native SGI Movie container is #1489.

## IgCodec (IGC1–IGC4)

Derived from the vendor driver `igcodec.dll` 1.00: static analysis of its `DriverProc`, then
black-box encoding and decoding of synthetic 16x8 and 320x240 pictures under Wine. Rung 1 for the
FastLZ stage (FastLZ 0.1.0, MIT, converted); the zlib stage is the runtime's. `IgCodecVendorVectors`
holds the captured driver packets and SHA-256 hashes of its decoded RGB32, RGB24, UYVY and YUY2
output. The decoder reproduces every captured output, including zlib packets the driver cut short;
the encoder reproduces the driver's records for RGB32 in all four variants, RGB24 and UYVY, and its
FastLZ packets byte for byte. See the
[specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/IgCodec/SPEC.md).
## CGDI record inspection (not a codec)

The public sample catalogue lists Resistance.avi (MD5 b7ac0f7185f5ac815374966401ad787a), but the sample download and proprietary GDICOD97.DRV oracle were unavailable for measurement here. Synthetic tests exercise the documented record envelope, opaque command data, invalid lengths and AVI preservation. They do not establish pixel correctness or actual sample coverage. The byte-order interpretation is unverified. See [the record specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Cgdi/SPEC.md). Neither video codec capability is claimed.

### Luo CCTV DAT (read-only)

Rung 1: FFmpeg's LGPL-2.1-or-later [luodatdec.c](https://ffmpeg.org/doxygen/trunk/luodatdec_8c_source.html), copyright 2020 Paul B Mahol. See the [layout and provenance](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/LuoDat/SPEC.md).
Synthetic records test multi-camera packet order, 64-bit PTS, key flags, strict signature probing, zero-length termination and bounded damage recovery.
The independently documented [16-camera sample](https://github.com/tracewind-world/multicam-dump-player/blob/a52da4794958619d31e6aaa35a9d972419b97899/docs/FORMAT.md) is not bundled. The opt-in LUODAT_SAMPLES test compares ffprobe raw packet sizes, SHA-256, timestamps, flags, stream indices and time bases. The source bytes were inspected separately: 2,107 complete records, 66 key flags, 16 streams, 352×288 at 16 fps, and the same trailing header marker on every record. The optional pinned-sample test records those observations without bundling the footage. The C# and ffprobe comparisons have not yet been executed on that real sample. No proprietary writer or audio/index interpretation is claimed.

## VideoGram VGM1/VGM2 container

Sourcing rung 4: the published [VGM layout](https://wiki.multimedia.cx/index.php?title=VGM&oldid=15527) is a reverse-engineering description by [Kostya Shishkov](https://codecs.multimedia.cx/2021/02/done-with-vgm-xvd/), not a normative vendor specification. No licence-compatible demuxer was found, and no third-party implementation code was reused. The [native corpus](https://samples.ffmpeg.org/internets/bha-xvd-vg2/) lists both VGM1 and VGM2 files; the VTLP-VGPX archive contains AVI instead. Binary sample retrieval and vendor playback could not be performed. Unit fixtures are independent handwritten examples of the documented framing, not measurements from an external oracle. They cover stream declarations, geometry, millisecond timestamps, both byte orders, packet-size field widths, repeatable traversal and malformed input. No claim is made for index semantics, key-frame detection, the proprietary codecs, muxing or viewer playback. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Vgm/SPEC.md) for precise limitations.

### TiVo TY stream

Rung 1: the record header layout, PES conventions and AC-3 padding rule were adapted from FFmpeg's LGPL-2.1-or-later [ty.c](https://ffmpeg.org/doxygen/trunk/ty_8c_source.html). Constructed records exercise split PES, continuation across chunks, PTS, captions and corrupt tables. No real-sample or external oracle results are claimed; compare the elementary streams and packet timing with FFmpeg using the [TiVo corpus](https://samples.ffmpeg.org/TiVo/). No public muxer is available. See the [specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Ty/SPEC.md).

## MoonShell DPG (DPG0–DPG4)

Wire layout derived from [dpgv4](https://github.com/pawel-slowik/dpgv4) (MIT, copyright 2018 pawel-slowik; sourcing rung 1) and older [dpg4x](https://dpg4x.sourceforge.net/dpg.html) behavior (GPL, rung 2, no implementation code copied). Both identify audio selector zero as MP2, one as GSM, and three as Vorbis; the issue's reversed selector is not followed. The existing MPEG elementary splitter supplies coded pictures; the DPG header supplies the fixed-point clock. The index is generated by scanning GOP start codes and is checked against the declared video range. RGB15 thumbnail words are retained as native cover art. See [the format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Dpg/SPEC.md). Constructed header/packet tests are not independent device conformance; FFmpeg can decode extracted streams only. No public full DPG sample corpus was established. The writer claims no container oracle.

### Nintendo DS Mobiclip MODS container

The packet framing, 8.24 frame rate, keyframe table and opaque payload walk
follow FFmpeg's LGPL-2.1-or-later [MODS demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mods.c).
The compatible [mobipeg muxer](https://github.com/quatric/mobipeg/blob/master/libavformat/modsenc.c)
documents the header-done marker, four-byte hardware alignment and maximum
record length. No dependencies were added. Synthetic tests exercise the
wire layout, keyframe seeking, malformed records, truncated-file recovery
and byte-exact remuxing.
Header and packet geometry for five N2/N3 retail/SDK cuts was independently
inspected in the [mobipeg sample corpus](https://github.com/quatric/mobipeg/tree/master/tests/mobiclip/samples).
The samples are not redistributed. Set MODS_SAMPLE_DIR to that directory
for optional packet-copy and FFmpeg RGB24 comparisons. No decoded pixel/PCM
measurements have been performed. Inline audio is carried with video, not exposed as independently
decoded packets; the decoder's exact consumption is needed to separate it.
The writer's oracle remains None.

### Ingenient raw MJPEG (`Ingenient`)

Rung 1: the LGPL-2.1-or-later [FFmpeg demuxer](https://ffmpeg.org/doxygen/trunk/ingenientdec_8c_source.html) (Alex Beregszaszi, 2005) and [original camera notes](https://multimedia.cx/ingenient.txt) establish the 48-byte framing. The [wire specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Ingenient/SPEC.md) records the known and unknown fields. Constructed records exercise exact JPEG payloads, private headers, bounded length checks and damage recovery; the external test compares FFmpeg's decoding of the wrapped and raw JPEGs. No external run, real camera sample or vendor writer has been verified yet. Read-only as specified in issue #1446; no encoder performance claim.

### ViewQuest VQC

Sourcing rung 1: the decoder is converted from Peter Ross's 2022 LGPL-2.1-or-later
`libavcodec/vqcdec.c`. See [packet contract](Codecs/Vqc/SPEC.md) and the attribution alongside it.
The writer independently inverts the lifting steps approximately with unit quantisation and emits the
same entropy codes. The last coefficient is omitted to match the reference decoder's early
termination. Both FourCCs are exposed in AVI through its generic FourCC path. Native output is
`Yuv420P8`.

Measured against FFmpeg n9.1's `yuv420p` output: the one picture of FATE's `vqc/samp1.avi` (320x240,
`VQC1`) is identical, and its frame checksum matches the one FATE publishes. FFmpeg has no VQC
encoder; that picture re-encoded into AVI decodes in FFmpeg identically to this decoder, at 68.6 dB
PSNR (largest error 5) against the source, and the constructed `VQC1` and `VQC2` clips of the AVI
oracle test decode to the same planes in both. 300 rounds of byte corruption over each of the two
files gave only clean refusals.

Narrower than FFmpeg: widths must divide by 32 (FFmpeg accepts 16), and nonzero gamma or contrast
fields, which FFmpeg logs and ignores, are refused because nothing states how they reconstruct. Other
subversions and the VQS tags are refused as in FFmpeg.

### Sunplus JPEG (SP5X)

Rung 1: the LGPL-2.1-or-later [FFmpeg SP5X decoder](https://ffmpeg.org/doxygen/trunk/sp5xdec_8c_source.html)
and its [fixed tables](https://www.ffmpeg.org/doxygen/trunk/sp5x_8h_source.html), constants copied
exactly. A packet is 14 bytes of unknown meaning, skipped, then a baseline 4:2:0 JPEG scan without
byte stuffing; the decoder rebuilds the JPEG around it with the index-5 (Q60) quantisation tables and
the standard Huffman tables and hands out full-range `Yuv420P8`. See [packet specification](Codecs/SP5X.md).

Measured against FFmpeg n9.1's `yuvj420p` output on `sp5x_problem.avi` (10 pictures) and
`img_0020.avi` (154 pictures), both 320x240 `SP54` from `samples.ffmpeg.org/V-codecs/SP5x/`: no sample
differs by more than 1, PSNR 56.1 dB and 67.3 dB, 17 of the 164 pictures identical. The difference is
the inverse DCT's rounding, FFmpeg's and this package's being different conforming integer transforms.
FFmpeg has no SP5X encoder; twenty pictures of `img_0020.avi` re-encoded into AVI decode in FFmpeg to
pictures within 1 of this decoder's (PSNR 65.4 dB). 300 rounds of byte corruption over
`sp5x_problem.avi`'s packets gave only clean refusals.

Not claimed, for want of any description or sample: the other tags MPlayer lists (`SP53`, `SP55` to
`SP58`), per-frame quality selection, 4:2:2, and what the 14-byte prefix holds; the encoder writes it
as zeros.

### Silicon Graphics Motion Video Compressor 2 (MVC2)

Sourcing rung 1: FFmpeg `libavcodec/mvcdec.c`, copyright (c) 2012 Peter Ross,
LGPL-2.1-or-later; the original notice accompanies the decoder. The encoder is the inverse
of the documented packet grammar, not a port of an external encoder. See [the packet specification](Codecs/Mvc2.md).

Constructed vectors cover all four block forms, both scan orientations, adjacent repeated
blocks crossing a row boundary, cropped dimensions and invalid/truncated packets. The writer
uses a frame-local palette (exact for at most 128 colours, otherwise a 125-entry RGB cube) and
farthest-pair quadrant coding; general RGB inputs are lossy and alpha is discarded. Every
packet is a key picture. The bitmap feature has no public implementation and is refused.
FFmpeg has no run/repeat opcode for MVC2; there is no invented encoding for one.

Measured against FFmpeg n9.1's `bgra` output, the packets read from each file at the offsets
`ffprobe` reports (`Mvc2RealSampleOracleTests`): every picture of the five MVC2 films in FATE's
`mv/12345.mv` and `samples.ffmpeg.org/sgi/` (`Anasnof.272.movie`, `Anasnof.300.movie`,
`Paperweight.mv`, `vtx_16560_16691.mv`) is identical, 365 pictures in all; FFmpeg stops `12345.mv`
after 60 of its 225 pictures (see the SGI Movie container notes). FFmpeg has no MVC2 encoder and no AVI
tag for it; forcing its MVC2 decoder on the packets this encoder writes into AVI gives the pictures
this decoder gives. The encoder's oracle claim waits for a container FFmpeg reads MVC2 from without
being forced, which is SGI Movie (#1489).

### SGI RLE 8-bit (rle1)

Rung 1: converted from Peter Ross's LGPL-2.1-or-later FFmpeg `libavcodec/sgirledec.c` (raster order,
the two run kinds and the RBG323-to-BGR8 permutation); `Codecs/SgiRle.md` and the notice beside it
carry the details. Pictures come out as their native BGR8 bytes, held as `Indexed8` under a fixed
palette, so the comparison is free of any RGB conversion.

Measured against FFmpeg n9.1's `bgr8` output: all 40 pictures of each of `mag.qt` and `teapot.qt`
(320x240, `samples.ffmpeg.org/V-codecs/rle1/`) are identical. FFmpeg has no rle1 encoder, so the
encoder is the package's own: ten pictures of `mag.qt` re-encoded into QuickTime decode in FFmpeg to
the same bytes as here, and those equal the source's. 300 rounds of byte corruption over `teapot.qt`'s
packets gave only clean refusals.

## Sigmatel Motion Video (SMV JPEG)

The RIFF/WAVE prefix, version 0200 header, 24-bit fields and fixed block stride follow the [SMV description](https://wiki.multimedia.cx/index.php/SMV) and the [FFmpeg WAV demuxer](https://ffmpeg.org/doxygen/trunk/wavdec_8c_source.html). The [FFmpeg MJPEG decoder](https://ffmpeg.org/doxygen/trunk/mjpegdec_8c_source.html) is a behavioural reference (LGPL-2.1-or-later); the existing managed JPEG reader and writer perform the picture coding, without importing external source. See [the format specification](Formats/Smv/SPEC.md).

A logical packet identifies one visible picture by its frame ordinal and references the whole stacked JPEG; consecutive logical packets share the underlying bytes. The picture size is the JPEG's width by its height divided by the frames per JPEG, as in FFmpeg; blocks run to the end of the file, and the declared count only trims the last group when it agrees with the blocks present (checked against the five public samples at samples.mplayerhq.hu/smv: identical frame counts to FFmpeg, 37.5-47.4 dB PSNR in RGB24). The writer emits constant-rate JPEG groups and preserves unchanged WAV audio; a video-only stream receives a short silent PCM prefix. Only baseline eight-bit JPEG and version 0200 are supported. JPEG decode yields RGB24, not native chroma planes; conformance comparisons allow RGB conversion and IDCT rounding. No external result or real-file measurement is claimed until the oracle tests have run. The optional SMV_SAMPLES directory can contain clock.smv, Traller_The_Vagalumes_480x272.smv and the other public samples.

## Radius Studio Video (PGVV)

- Sourcing rung 2: the [MultimediaWiki format notes](https://wiki.multimedia.cx/index.php/Radius_Studio_Video) and older/refactored AGPL-3.0 NihAV decoders were consulted as behavioral evidence, and the i386 slice of Glenn Anderson's [RadiusVVTranscoder 1.0.1](https://samples.ffmpeg.org/V-codecs/PGVV-RadiusStudio/RadiusVVTranscoder101.zip) (PGVV to Motion JPEG B) was read statically. No external implementation code was copied; the implementation uses the repository's JPEG primitives.
- The transcoder settles the quantisation selector: both chroma components use the Annex K chrominance table, as this decoder does (upstream NihAV dequantises chroma with the luma table).
- Pixel check: all 455 pictures of the public airfone.mov, rewrapped as baseline JPEG the way the transcoder rewraps them and decoded by libjpeg-turbo 3.2.1 (`djpeg -dct int`), match this decoder's RGB24 output byte for byte; written packets checked the same way also match. The Radius vendor component itself was not run or examined (it sits in a StuffIt method-13 resource fork that could not be unpacked here), so vendor acceptance of written packets and real interlaced files remain unverified.
- The [format specification](Codecs/RadiusStudio/FORMAT.md) records the field framing and the progressive-only writer profile.

### LVF surveillance recording

- Source: FFmpeg `libavformat/lvfdec.c`, LGPL-2.1-or-later, copyright 2012 Paul B Mahol (rung 1). The wire specification records the source blob and known fields. The implementation adds bounded best-effort packet resynchronization.
- Synthetic tests cover mixed streams, raw tags, unsigned PTS, key flags, a 4 KiB zeroed region, impossible lengths and truncated tails. The opt-in `LVF_SAMPLES` test compares raw demux packet hashes, sizes, timestamps and flags to ffprobe. Measured on the public sample https://samples.ffmpeg.org/camera-dvr/test.lvf against FFmpeg n9.1: all 630 complete packets match in stream, size, SHA-256, PTS and key flag; the file ends inside a 631st packet, which FFmpeg returns flagged corrupt and this reader omits.
- Read-only per #1453: no recorder-compatible muxer or proprietary index/metadata layout documented. No external runtime dependency.

### Iterated Systems ClearVideo

Rung 1: the integer intra transform, DC predictors, recursive tile prediction and the VLC codebooks
are converted from Konstantin Shishkov's LGPL-2.1-or-later FFmpeg decoder
([clearvideo.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/clearvideo.c),
[clearvideodata.h](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/clearvideodata.h)).
The adjacent notice preserves the upstream copyright and terms. The decoder uses the existing MPEG
zigzag and returns the native planar 4:2:0 samples without a colour conversion.

The tests construct neutral intra and predictive packets, an AC coefficient, a three-level tile tree
with a signed bias escape, and an AVI stream. The opt-in ClearVideoRealSampleOracleTests fixture uses
FFmpeg's yuv420p output with no numerical tolerance; set CLEARVIDEO_SAMPLES to a directory of
[UCOD samples](https://samples.ffmpeg.org/V-codecs/UCOD/), then run again for the noextradata directory.
No external sample comparison has yet been executed. Odd dimensions, unknown private headers and
picture sizes above the managed allocation limit are refused. No writer is provided (optional in
[#1448](https://github.com/Hawkynt/PNGCrushCS/issues/1448)).

- **MotionCam RAW (`MCRW`, `.mcraw`)**: rung 1, Apache-2.0 MotionCam [RawData.cpp](https://github.com/mirsadm/motioncam-decoder/blob/main/lib/RawData.cpp), [RawData_Legacy.cpp](https://github.com/mirsadm/motioncam-decoder/blob/main/lib/RawData_Legacy.cpp), and [DecoderTest.cpp](https://github.com/mirsadm/motioncam-decoder/blob/main/tests/DecoderTest.cpp). The original test vectors specify a 32x1 alternating mosaic (100/200) and a 64x4 constant mosaic (321). These are published expectations, not new measured results. The managed codec preserves the right-justified sensor samples; the type-7 writer chooses the smallest compatible packing code per plane. Librempeg is GPL-3.0-or-later and used only as comparison material; its Bayer phase/scaling and mode-1 bit order differ from MotionCam's implementation. The pinned upstream decoder at `b931ec0e2466c8217c49f13df925531b78f76e33` read back generated type-7 frames (packing depths 0–6, 8, 10 and 16), camera/frame JSON and PCM exactly. [CI evidence](https://github.com/Hawkynt/PNGCrushCS/actions/runs/49164267704/job/151240032455) reports eight passing focused tests and an inconclusive real-sample test. The additional legacy writer modes and real-camera cut have separate pending checks.

## Winnov Video 2 (WINX)

- Sourcing rung 2: the vendor's `wnvwinx.dll` 1.3, read statically and run as a black box in a Video for Windows host under Wine; rung 4 write-ups (Kostya Shishkov 2023, MultimediaWiki) agree on the code book but not on the tile header, shifts or escape. See the [specification](Codecs/Winx/SPEC.md).
- Measured: all 202 pictures of the public `winx-codec.avi` decode to the vendor DLL's YUY2 output byte for byte; the encoder's packets (both tile modes, key and delta pictures, up to 1280x1024) decode in the vendor DLL to exactly what this decoder returns. The vendor's RGB and planar output conversions are not reproduced.

## Blackmagic RAW — preliminary sensor-space decoder (#1552)

Sourcing rung 1: the [April 2025 FFmpeg decoder proposal](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-April/342224.html) and [braw-pack sensor transforms](https://github.com/yratof/braw-pack), LGPL-2.1-or-later. See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/BlackmagicRaw/SPEC.md) for precise layout and refusals.

Constructed vectors cover versions 1 and 2, DC prediction and biased saturation, colour-difference placement, AC variation, opaque metadata and side-byte preservation, and truncated/invalid packets. The three sensor-space planes are available separately from the experimental CFA-shaped preview; the April 2025 FFmpeg proposal was withdrawn because the CFA interpretation was uncertain. An optional captured-oracle NUnit fixture compares each plane against braw-pack within one sample and requires exact side bytes; the Go exporter pins upstream 5a03fb465f4317b3876986992e218e47ff8d1595. Neither has been executed on camera footage. They are mathematical expectations, not captured independent oracle results. No camera clip, quality setting, sensor calibration, SDK colour-development comparison, speed measurement or real-file viewer test has been verified. The [vendor camera-original gallery](https://www.blackmagicdesign.com/products/blackmagicpocketcinemacamera/gallery) supplies prospective fixtures; do not redistribute those files without permission. The GPL librempeg decoder and the LGPL proposal differ in quantisation and reconstruction; a comparison must explicitly account for their sample layouts before any bit-exact claim. This codec is still partial, decode-only, and remains in missing-format tracking.

## CGDI record inspection (not a codec)

The public sample catalogue lists Resistance.avi (MD5 b7ac0f7185f5ac815374966401ad787a), but the sample download and proprietary GDICOD97.DRV oracle were unavailable for measurement here. Synthetic tests exercise the documented record envelope, opaque command data, invalid lengths and AVI preservation. They do not establish pixel correctness or actual sample coverage. The byte-order interpretation is unverified. See [the record specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Cgdi/SPEC.md). Neither video codec capability is claimed.
### Xing MPEG I-frame video (XMPG)

FFmpeg's LGPL-2.1-or-later RIFF table maps XMPG to MPEG-1; MultimediaWiki and the historical AVI overview describe it as intra-only. The implementation reuses this package's own MPEG-1 engine; only the factual tag mapping comes from FFmpeg, no code. See [the specification and limits](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Mpeg/Xmpg.md).

Xing's films keep their only sequence header in the AVI stream's `strd` chunk, not in the packets; without it nothing decodes. The AVI reader therefore hands `strd` over as the stream's container data and the writer writes it back. Measured against FFmpeg n9.1 on the four films of samples.ffmpeg.org/V-codecs/xmpg (2,246 pictures), every picture agrees with FFmpeg's decode put through this package's MPEG-1 colour conversion: 59.65 to 60.84 dB PSNR per film, no sample more than 4 away, which is inverse-transform rounding MPEG-1 leaves to each decoder. FFmpeg reads the encoder's output, which repeats the sequence header in every packet; the original Xing decoder has not been run.

## 📜 License

LGPL-3.0-or-later.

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

### Eidos Escape 130

The FMV codec that replaced Escape 122 and Escape 124 for the PC Tomb Raider era, carried in the
ARMovie/RPL container above and sharing almost nothing else with either predecessor: no codebook and no
quadtree, just a picture built from 2x2 blocks in a mixed Y'Pb'Pr' colourspace, each block a flat
colour, a four-way brightness pattern around one, or a clone of the block before it. Read from the
format's own "EIDOS ESCAPE Codec 130" technical description — mirrored at
`multimedia.cx/mirror/dec130-spec.txt`, a reverse-engineer's account of disassembling Eidos' own
`dec130.dll` rather than a paraphrase of any other project's decoder — and checked against real files
at every point real files could settle it, four of which turned out to need a different reading than a
literal one gives.

**Every skip code is decremented by one, not only the frame's first.** The specification's own table
gives a skip code's four tiers as stating `1`, `v+1`, `v+8` and `v+263` blocks skipped, and says only
the picture's first skip code is decremented by one to address its own top-left block. Read literally, a
keyframe — which the same specification states may only ever skip zero blocks — could never actually
skip zero anywhere but its own first skip code, since every tier's stated minimum is one. Measured
against real keyframes, every skip code decodes to that minimum and every one of them has to mean zero:
applying the `-1` correction uniformly is what turns a full 320x240 keyframe into exactly 19,200 explicit
block codes with nothing skipped, consuming the bitstream to within a handful of bits of its own stated
length.

**A block code's "previous block" resets to zero at the start of every frame, not only the very first
one.** The specification's own "Persistent Storage" section states Y'/Pb'/Pr' are initialised to zero
"before decoding the first frame" and are otherwise carried across frame boundaries. Read literally, a
delta-coded block at a later frame's own top-left corner would adjust against whatever the picture's
*last* block held several frames back — measured against a real interframe whose own first coded block
is a Y-adjust code, that reading is off by a magnitude no adjustment code can cover, where treating every
frame's own first coded block as adjusting from a fresh zero reproduces the file exactly. Only the
delta and reuse reference resets each frame; the picture's own per-position state a *skip* copies
forward is untouched.

**A four-brightness block's five-bit Y' field is doubled to the shared six-bit scale in all three of its
own variants**, not only the two the specification calls it out for. Its own words — "ccccc0 ⇒ New Y'.
(Note the trailing 0)" — appear only where a Pb'/Pr' field follows, and say nothing for the plain
"Set Y" variant. Fit against 71,267 pixels of one real file's own keyframe, its four-brightness and
single-colour blocks together, doubling that field uniformly reproduces every one exactly; leaving the
one undoubled variant as read reproduces none of them — corroborated afterward by all five files' own
full decodes matching ffmpeg byte-exact end to end.

**"Reuse previous block" clones the whole rendered block, sign pattern included** — the specification's
own word for it is "cloning," and a real file's own reuse code following a four-brightness block
reproduces that block's non-uniform four pixels rather than a flat repaint of its shared base colour.
Every other single-colour code that only restates Y' leaves the previous block's own sign pattern behind
and paints flat, which is what the rest of every file measured needs.

**MultimediaWiki's own correction to the chroma adjustment table was not carried here.** Its Escape 130
page states plainly that the source document above "had errors" in this one table and prints a
different reading for three of its eight entries. Measured against 202,374 absolute Pb'/Pr' block codes
and every adjustment code reachable from them, on the one real file found with genuine colour rather
than the near-flat greyscale most of the others open on, the source document's own table, unmodified,
reproduces every Cb and Cr sample of every picture with no difference at all — settling which of the two
tables real files were actually encoded against, without needing to try the wiki's own three altered
entries against the same data at all.

The colourspace conversion itself uses the specification's own nonlinear Pb'/Pr' table rather than the
plain linear one it also offers as an alternative: fit the same way, `U = round(256 × table[Pb'] + 128)`
and `V = round(256 × table[Pr'] + 128)` reproduce every chroma sample exactly, where the linear mapping's
own best-fit line reproduces well under half of the same samples.

**Measured.** Five real files from `samples.ffmpeg.org/game-formats/rpl/` — 320x240, 25 to 869 pictures
apiece, 1,297 in all, one of them a Watch advertisement's own intro carrying genuine colour rather than
the greyscale most of the others open on — were decoded here and by ffmpeg and compared against ffmpeg's
own decoded `yuv420p` planes, sample by sample, every frame of every file: Y, Cb and Cr are all bit-exact
on every one. A direct YCbCr comparison rather than an RGB one is what settles it, for the same reason
id RoQ's own decoder here is measured that way — this decoder converts to RGB for its own output, but
ffmpeg's `swscale` RGB is not perfectly faithful to its own decoded planes, where the codec's native
colourspace is.

What refuses, by name: a picture whose width or height is not a whole number of 2x2 blocks, and — in
`RplContainer` rather than here, since it is the demuxer's own business — an ARMovie/RPL chunk stating
more than one frame.
### VMware Screen Codec (VMnc)

An RFB/VNC session written to a file. A packet is a two-byte prefix, a rectangle count, and then that
many rectangles, each with a position, a size and a 32-bit encoding: 0 for raw pixels, 5 for Hextile,
and seven `WMV`-prefixed magic numbers VMware added for its cursor and for the RFB server's own
`ServerInitialization` record. Nothing in the format is compressed.

**The pixel layout is stated twice and the two statements can disagree.** The container carries a
depth, and the `WMVi` rectangle carries a whole RFB `PIXEL_FORMAT` — bits, depth, an endian flag, a
true-colour flag, a maximum and a shift for each channel. The reference decoder reads the depth, checks
the endian flag and skips the remaining thirteen bytes, painting from the layout the container stated;
this decoder reads the whole descriptor and adopts it when it is one it can paint from, which is what
lets an 8-bit true-colour screen decode at all. Where the two disagree the container wins here as it
does there, because a stream that plays everywhere else must not stop playing here.

A five-bit channel widens to eight by repeating its own bits, not by proportional rounding: three
becomes 24 and seven becomes 57. The difference is one count at two of the thirty-two levels, and it
is the difference between agreeing with every other decoder of this format and not.

**A Hextile sub-rectangle is bounded by its rectangle, not by its own tile.** Its position is four bits
and its size four more, so it can reach 31 pixels across a tile only 16 wide. The reference decoder
allows exactly that, clipping against what is left of the rectangle; a decoder that clipped against the
16-pixel tile instead would refuse streams that decode. Painting order makes the spill invisible — the
next tile fills its own area before anything reads it — so the looser bound changes which files open,
not what they look like.

**The cursor is composited onto the returned picture and never into the reference canvas.** The
reference decoder does the opposite: it paints the cursor into its own picture, saves what was under it
first, and restores that region at the top of the next frame. The two produce the same pictures, and
the second is simply the first with an extra copy. Where they part is a cursor hanging off the top or
left edge, which the reference decoder clips by height and width while still reading the sprite from
its first row and column — drawing the wrong part of the pointer. This decoder offsets the source as
well, so a cursor half off the screen shows its correct half.

**Measured against ffmpeg 9.0.1** on both of FATE's own VMnc files — `VMnc/test.avi`, 192 frames of
720x400 at 16 bits, and `VMnc/VS2k5DebugDemo-01-partial.avi`, 1268x961 at 32 bits — decoded here and by
ffmpeg to `rgb24` with frame duplication turned off, and compared frame by frame. **Every byte of every
one of the 241 frames is identical**, cursor composition included. The 32-bit file is a truncated
capture and both decoders stop at the same frame, 49, for the same reason: a Hextile tile whose data
ends mid-sub-rectangle. Five smaller streams were built by hand for the cases those two files do not
reach — the whole 32-level widening table, a sub-rectangle leaving its tile, an undefined rectangle
encoding, the 32-bit channel order, and the cursor — muxed into AVI, read back out of ffmpeg, and the
numbers it returned are what the tests assert.

What refuses, by name: a stored depth other than 8, 16, 24 or 32; a picture with no pixels; a rectangle
reaching outside the canvas; an RFB endian flag that is neither 0 nor 1; an 8-bit screen that never
stated a true-colour descriptor, since the packet carries no palette to draw one with; and a packet
that ends inside a field. An encoding the codec does not define ends the packet and keeps the picture
decoded so far, which is what the reference decoder does with one.

### TDSC

Tiles onto a canvas, the whole packet behind zlib. A frame is a `TDSF` block — a tile count, a
`BITMAPINFOHEADER` restating the picture size, and then `TDSB` tiles each carrying a rectangle and
either raw BGR24 rows or a whole JPEG — optionally followed by a `DTSM` cursor record, which can also
arrive as a packet of its own with no picture data at all.

**The four-character code is `TDSC` and the reference decoder's own file header says `TSDC`.** Its
registration table says `TDSC`, every sample carries `TDSC`, and the comment at the top of the file is
simply wrong. Both spellings are accepted here rather than one of them being guessed at. The raw tile
mode reads `' WAR'` in a little-endian 32-bit field, which is `RAW ` written backwards; taking the
letters in the order they read rather than the order they are stored is the same mistake in a different
place, and it makes every raw tile in every file unreadable.

**The reference decoder writes JPEG tiles with red and blue transposed.** It declares its picture
`BGR24`, copies raw tiles into it byte for byte — which is what makes them BGR — and then writes
`R, G, B` for every pixel of a JPEG tile, so a single frame carrying both comes out with two different
channel orders in it. That is not copied here. The evidence is in the frames themselves: on FATE's
`tdsc/tdsc.asf` the raw tiles agree with the reference decoder to the byte over 368,640 pixels, and the
JPEG tiles agree only once red and blue are exchanged.

JPEG tiles go through the image package's own JPEG reader rather than a copy of one. That reader
reconstructs chroma properly where the reference decoder takes the nearest sample, so the two differ
slightly inside a JPEG tile — most pixels by nothing or a count or two, and up to a hundred on a sharp
colour edge, which is where a nearest-sample reconstruction is at its worst.

**Measured against ffmpeg 9.0.1** on FATE's `tdsc/tdsc.asf`, 1440x900. The sample is truncated and both
decoders stop at the same frame, 41. Raw tiles were compared against ffmpeg's own `bgr24` output over
two of the largest — 276,480 and 92,160 pixels — with **no difference at all**, and the cursor paths
were measured on hand-built streams muxed into AVI and read back out of ffmpeg: a 32-bit BGRA sprite,
its move to a second position, and a monochrome sprite with its AND and XOR planes. The numbers ffmpeg
returned are what the tests assert.

What refuses, by name: a picture with no pixels or one implausibly large; a `BITMAPINFOHEADER` that is
not 40 bytes, not one plane or not 24 bits; a tile that is not `TDSB`, reaches outside the canvas, or
is too small for the rows it claims; a tile mode that is neither raw nor JPEG; a cursor larger than
256 pixels either way; a cursor format the reference decoder does not define either; a packet that is
not a zlib stream, or that inflates past what its own frame size can account for. A JPEG tile that will
not decode leaves that part of the canvas alone rather than failing the frame, an unknown cursor action
leaves the cursor where it was, and a packet whose leading tag is neither `TDSF` nor `DTSM` hands back
the canvas unchanged — each of which is what the reference decoder does.

### Fraps

The Fraps game recorder's own codec, lossless and intra only, in six versions that all share the
`FPS1` four-character code. Version 0 is a reordered YUV 4:2:0 — six thirty-two-bit words to a group of
eight pixels, two luminance rows, a chroma row's worth of Cr and then Cb — and demands a picture a
multiple of eight wide and two tall. Version 1 is a twenty-four-bit BGR picture stored upside down, the
way a bitmap stores its rows. Versions 2 to 5 code three planes with Huffman: 2 and 4 over YUV 4:2:0,
3 and 5 over RGB, and in every one a plane is a green with the blue and red held as deltas from it,
stored bottom row first and then coded as deltas down its own columns, so a frame predicts from nothing
but itself.

Two things are load-bearing and both are easy to get wrong. **The coded data is in byte-swapped
words**, so every four bytes of a plane have to be turned round before a single codeword can be read,
and the bits are then taken most-significant-bit-first. And **the Huffman tree's shape is not
negotiable**: the bitstream was written by the Fraps recorder, and the tree is rebuilt from the 256
symbol counts the plane itself carries. A different but equally valid tree over the same counts would
hand out the same code lengths and assign different bit patterns, and the same bytes would decode to
noise. So the sort, the tie-breaking between equal counts, the depth-first order the codewords are
assigned in and the running `code += 1 << (32 - len)` are reproduced operation for operation from
FFmpeg's Huffman builder rather than re-derived.

The version-1 palette mode — a frame whose second header byte is two, carrying a 256-entry palette and
indexed bytes — is not implemented. No published Fraps film uses it, FFmpeg's FATE suite carries none,
and this package's pictures carry no palette to write it into; refusing it by name beats decoding it to
a blank picture.

**Measured against ffmpeg** over the six Fraps films FFmpeg's FATE suite carries, one for each version,
95 pictures in all. A film's pictures come out in one of two native layouts — YUV 4:2:0 for the even
versions, BGR24 for the odd — and ffmpeg is asked for that layout so it hands back the coded samples
untouched; every picture is identical to ffmpeg's, sample for sample. The encoder, which FFmpeg does
not have, was measured the other way round: its pictures were muxed into AVI and handed to ffmpeg,
whose `bgr24` output was compared against the pictures that went in over five sizes from 1x1 to
320x240 — thirty pictures, none differing.

What refuses, by name: a version above five, which FFmpeg itself marks as a feature nobody has written;
the version-1 palette mode; a raw or palette frame whose length is not what the picture and header say
it must be; a coded frame that does not open with the tag its plane offsets are described by, or whose
offsets run out of the packet or overlap; and a coded plane too small to hold its 256 counts. None is
swallowed into a blank or repeated picture, because a genuine Fraps frame can be almost entirely one
repeated value and a refusal would be indistinguishable from working.

### BitJazz SheerVideo

Converted from FFmpeg's `libavcodec/sheervideo.c` and `sheervideodata.h`, LGPL-2.1-or-later. A frame is twenty
bytes — `Shir` or `Zwak`, and at byte 16 the layout's four-character code — then rows, each a bit choosing
raw samples or Huffman-coded differences. The 29 layouts' 25 row decoders differ in small ways — which
component reads which of two code tables, the start values, how 4:2:2 chroma and the second luma sample of a
pair are predicted — so rather than restate them they were transcribed mechanically by a script: every
pointer becomes an offset into a plane held as integers, and every store is masked to the plane's sample
width as FFmpeg's stores narrow. The code tables are built as FFmpeg's `build_vlc` builds them, from counts of
each length going up to sixteen and back down.

No real SheerVideo file has been found. Any bits are a valid frame, though, so each of the 29 layouts is
decoded from frames of random bits, here and by FFmpeg n9.1, at 40x12 and at the odd 37x9, and every plane
agrees — RGB0's never-written fourth byte excepted.

The encoder is this package's own, FFmpeg having none, and lossless at eight bits: 4:2:2 as `BYRY`, 4:4:4 as
` YbR` and anything else as ` RGB`, every row predicted and each residual the one that lands on the sample
given, in the order the decoder reads them. FFmpeg decodes what it writes, odd widths included, to exactly
the pictures given.

### HuffYUV MT

The slice handling is converted from FFmpeg's `libavcodec/huffyuvdec.c`, LGPL-2.1-or-later; each slice is
decoded by this package's HuffYUV decoder at the slice's height. A frame ends in sixteen bytes — zero, the
slice count, the slice height and the offset of a table of each slice's offset and length — and a frame without
them is plain HuffYUV. Where the frame carries its own code tables FFmpeg reads them once from its start, and
each slice then starts that many bytes into its own data; so does this decoder. FFmpeg places slice `s` at row
`height - (s + 1) * slice_height`, so slice 0 is the bottom one, except in its median-predicted 4:2:2 and
version 3 row loops, which ignore the offset and stack every slice at the top; that is followed too. Rows above
the last slice are left empty, as FFmpeg leaves them.

No real file has been found. The encoder is this package's own and lossless: slices of equal height, the count
the smallest from two up that divides the height so the slices cover the picture, each written by this
package's HuffYUV encoder with left prediction, whose row loops honour the offset; a height no count divides
goes as plain HuffYUV. FFmpeg n9.1 reads those films back to exactly the pictures given — 4:2:2 directly, packed
colour with `-cpuflags 0`. With its vector routines on, FFmpeg's x86 BGR32 left prediction, given the
`width - 1` pixels after a slice's first one, writes a whole block and so one pixel past the row; in plain
HuffYUV that pixel is padding or a row about to be overwritten, but between slices, where FFmpeg's rows have
no padding — widths whose four bytes a pixel fill a 64-byte multiple — it lands on the first pixel of the slice
below, already decoded. The plain C routine the vector one stands in for writes exactly the row.

### ScreenPressor

Converted from FFmpeg's `libavcodec/scpr.c`, `scpr.h`, `scpr3.c` and `scpr3.h`, LGPL-2.1-or-later.
A frame's first byte names it: 2, 18 and 34 are key frames of the first, second and third generations, 0
and 1 inter frames of whichever generation the last key frame was (0 changing nothing, which yields no
picture, as in FFmpeg), and 17 and 33 a picture of one colour. The two generations share their models and differ in
their range coder: the second scales the range by each total, the first divides exactly and keeps a second
code. A new colour is three components, each through one of 4096 adaptive frequency tables chosen by the
components before it, each table keeping sixteen running sums to find a value quickly; every table halves
once its total passes 65,536. A key frame codes runs of new colours until a row and a pixel are done, and
from then on each run first names how it is made — a new colour, the last pixel, the one above, a gradient or
the one above-left — through a table chosen by the run before. An inter frame names the range of 16x16 blocks
it touches and fills each with a kind: left alone, recoded as runs (which may also copy the last picture),
narrowed to a sub-rectangle, or moved from the last picture by a vector. FFmpeg's pixel models are allocated
here only when first used, since most of the 12,288 never are.

Measured against FFmpeg n9.1 with `-flags +bitexact`: all 105 pictures of `samples.ffmpeg.org`'s
`V-codecs/SCPR.avi`, a second-generation film, are identical.

The third generation keeps the frame layout — the same runs, the same block kinds and the same run
operations — and replaces everything that codes it. Its coder is a byte-wise rANS over a 4096-wide code
space: the state is a 32-bit word kept at or above 2^23 by reading bytes, each symbol takes its slot from
the state's low twelve bits, and every 131,072 symbols a fresh state is read outright. Raw bytes for the
colour models that take them come from the same stream between the coder's own. The fixed tables (runs,
operations, block kinds, counts, rectangles, vectors) keep counts that grow by sixteen and halve past
4096, with a 32-entry lookup by the slot's top bits. A colour model changes shape as it learns: it takes
raw bytes while it collects the symbols seen (types 0 to 3), codes up to four and then sixteen symbols
adaptively with the unseen ones spread evenly between them (4 and 5), keeps up to sixty-four in frequency
order with scaled shares (6), and ends as a full 256-symbol table (7), each step taken when a symbol is
seen again or a limit is reached. A moved block opens with an even binary choice between the last
vector and a new one. The arithmetic is FFmpeg's to the bit, unsigned wrap-arounds and the 16-bit
storage of every frequency included.

No third-generation film is published — `samples.ffmpeg.org`, the FATE suite and FFmpeg's tracker were
searched, and the tracker's ScreenPressor files are of a fourth generation FFmpeg does not read — so
the generation is measured on streams the package writes with an internal third-generation encoder,
which runs every symbol through the decoder's own models and codes the result backwards. FFmpeg n9.1
decodes them to exactly this decoder's pictures, which are exactly the pictures given, at 16x16, 37x21,
160x96 and 560x420. The films are built to reach what a real one would: every colour-model type and
every transition between them, every intra and inter run operation, all four block kinds with the last
vector both kept and replaced, and a key frame long enough to cross a fresh coder state. That encoder
is not the one the package hands out: on `SCPR.avi` its output is a fifth larger and slower to make
than the second generation's, so the public encoder stays on the second.

The encoder is this package's own, FFmpeg having none, and lossless at 24 bits: the second generation's key
frame, then inter frames that leave unchanged blocks alone and recode the rest. Each run is the longest any
copy reproduces from where it starts, or else a run of one new colour. Its range coder propagates carries into
what it has written, because FFmpeg's decoder renormalises without the carry-less trick. FFmpeg decodes what it
writes, at odd sizes too, to exactly the pictures given.

### Smacker Video

RAD Game Tools' own FMV codec, behind more games of the 1990s than anything else in this package's
game-and-FMV family, and carried in the Smacker container this package already read and wrote. A
picture is 4x4 blocks, each described by a run-length descriptor read through one of four Huffman
tables — `MMap`, `MClr`, `Full` and `Type` — that the file states once, in a section of its own ahead
of the first frame, and every frame then shares.

This codec had an entry in `codec-investigations.md` for a long time, and that entry is kept because
its account of the published description is still accurate. What it stopped on was not the tree
algorithm, which it settled correctly on its own, but the step that composes the four sixteen-bit
tables out of two byte sub-decoders and three markers. RAD's "Optimized Compression" section describes
that step in prose that reads the same in every revision of the document, is complete enough to
implement, and does not describe what the files contain: twelve structural readings of it were built
and measured, and every one left between 79% and 98.7% of a real file's declared tree section
unconsumed.

**Four things the prose leaves out, all of them in FFmpeg's `libavcodec/smacker.c` and, as far as could
be established, nowhere else.** Each of the two byte sub-decoders inside a sixteen-bit table carries
its own presence bit ahead of it and one padding bit after it, so a reading that expects two bare trees
back to back is out of step before it reaches the first marker. The three markers are sixteen raw bits
each rather than values read through those sub-decoders. One further padding bit follows the
sixteen-bit tree itself, before the next of the four tables begins. And the tree occupies one slot per
**four** bytes of the size its file header states for it, not the one per eight those byte counts
invite — which is what the investigation's own arithmetic, dividing all twelve size fields by eight and
finding entry counts from 25 to 8,939 that no reading came within three orders of magnitude of, was
measuring against the wrong denominator. With those four in place the tree sections of every file
tested unpack completely.

**The move-to-front cache is three positions in the table, not three values beside it.** This is the
part the published prose gestures at — an unpacked value different from the one before it "will be
moved together with another two recent codes to shortest tree' branches" — without saying what is
actually moved. A leaf whose unpacked value equals one of the three markers does not become a leaf
holding that marker. It becomes a leaf holding zero, and its **position** is remembered as one of the
table's three cache slots; decoding a symbol then rewrites those three positions in place, the value
just decoded into the first and each previous occupant one slot along. Three details of that only an
implementation states: only the *last* leaf matching a given marker is remembered, so an earlier one
keeps its zero and never moves again; every table's three slots are reset to zero at the start of every
frame; and a marker that never appeared in the tree at all is given a slot of its own past the tree's
last real node, which is why the slot array is allocated three longer than the header's own count.

**The block coding, once the tables parse, is straightforward and matches the published description.**
Four block types in the low two bits of a `Type` descriptor — a two-colour mono block whose sixteen
pixels are picked by an `MMap` bit map, a sixteen-colour full block, a skipped block that leaves the
picture before it alone, and a solid block whose colour is the descriptor's own high byte — and a
six-bit run index selecting from a table that counts up one block at a time to 59 and then jumps to
128, 256, 512, 1024 and 2048. A full block's two `Full` symbols a row are not painted left to right:
the first carries the row's third and fourth pixels and the second its first and second. `SMK4` adds
one or two bits read once for a whole run, immediately after its descriptor and before any of the run's
blocks are painted, choosing between that row shape, four solid 2x2 quadrants at two colours a symbol,
and the row shape with every row painted twice.

**The palette is resolved here rather than in the demuxer**, which is the one place this decoder's
input differs from FFmpeg's. FFmpeg's demuxer keeps the running palette itself and prepends a
resolved 768-byte copy to every packet; `SmackerContainer` deliberately does not, on the grounds that
resolving a chain of partial restatements is decoding. So this decoder takes the frame's own flag byte
and, where the flag says so, the palette chunk in the form the file states it: runs kept as they were,
runs copied from elsewhere in the *previous* palette, and new colours at six bits a component widened
through a sixty-four-entry ladder that rises in steps of four except at every sixteenth entry, where
it rises by five.

**Measured.** Every `.smk` file on `samples.ffmpeg.org` and in FFmpeg's own FATE suite — nine of
them, found under `game-formats/smacker/` and under two of `ffmpeg-bugs/trac/`, from five games and
two of FFmpeg's own bug reports — was decoded here and by FFmpeg 9.0.1. One of the nine,
`mech2/mintro.smk`, is truncated to 106,496 bytes where its own header states a 180,961-byte tree
section alone, so that section runs past the end of the file and neither decoder will open it: FFmpeg
refuses it as invalid input and `SmackerReader` refuses it by name for the same reason, which is
agreement rather than a gap.

The other eight — 120x76 to 640x480, 1 to 787 pictures apiece, 1,473 pictures in all — were compared
on the paletted output both decoders produce, with no colour conversion anywhere between them:
FFmpeg's `-pix_fmt pal8` rawvideo output carries the 256-entry palette after each picture's index
plane, so both the index of every pixel and every byte of every palette are directly comparable. All
127,616,480 palette indices and all 1,131,264 palette bytes are identical, with no difference on any
frame of any file.

**The `SMK4` half of that is one file, and it does the work.** Eight of the nine are `SMK2`; the only
`SMK4` file anywhere public is `ffmpeg-bugs/trac/ticket2728/test.smk`, 320x240 and 303 pictures. It is
enough: across those pictures it emits 83,075 full-block runs, and they are spread over all three of
the shapes `SMK4` adds rather than favouring one — 21,040 of the plain row form, 38,441 of the
quadrant form and 23,594 of the doubled-row form. Every one of them, and the one or two bits that pick
between them, is covered by the bit-exact comparison above. The same three shapes are also exercised
on bitstreams built for the purpose in `SmackerVideoDecoderTests`, which is what pins each one's
painting down pixel by pixel rather than only in aggregate.

Where the two decoders do differ is on invalid data, deliberately. FFmpeg checks the return of its
symbol decoder for the `Type` table and not for the other three, so a stream that runs out of bits
inside an `MClr`, `MMap` or `Full` code carries on there with a garbage value; this decoder refuses.
On all 1,170 pictures of valid input that difference never arises.

What refuses, by name: a picture whose width or height is not a whole number of 4x4 blocks, since
Smacker codes nothing for the pixels such a picture would leave over and no sample states one; a
stream whose header states none of its four tables, which would decode every block of every picture to
the same descriptor; a tree section shorter than the tables it declares; and a palette chunk whose copy
block reaches past the palette's own 256 entries.

### Winnov WNV1 (WNV1)

YUV 4:2:2 from the Winnov Videum capture boards, as Huffman-coded deltas: eight header bytes and then
the picture as a bitstream. The third header byte's high nibble asks for the picture's shift — six
asks for two, the value the FATE films carry, and any other nibble for eight minus the nibble,
clamped to one through four the way ffmpeg's own decoder clamps it while asking in its log for a
sample of the odd value. The little-endian width and height at bytes four through seven are the
picture's own size restated; ffmpeg reads neither and this decoder reads neither either, the geometry
coming from the stream description alone. A macropixel is two pixels and the one chroma pair covering
them, coded in the order luma, Cb, luma, Cr, row after row across the whole picture: the luma chain
runs unbroken from the end of one row to the start of the next, the second luma of a macropixel
predicts from the first beside it, the two chroma chains run unbroken within their own planes, and
every chain starts at nought with each picture — the codec is intra-only and every picture a key
frame.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/wnv1.c`,
Copyright (c) 2005 Konstantin Shishkov, is LGPL-2.1-or-later, which this package's LGPL-3.0-or-later
can absorb — rung 1 of the ladder, taken because the format's own films and ffmpeg's own decoder
could check it. What came across: the sixteen-row code table {symbol, length} exactly as the reference
sets it down; the assignment of the codes in table order; the offset of seven applied to the table's
symbols, which is what makes the code's output a signed number from minus seven to seven with eight
reserved for the escape; the escape taking the picture's value from the eight-minus-shift bits behind
it; the macropixel order and the three prediction chains; the shift's derivation and clamping; the
packet floor of the eight header bytes and a byte for every eight macropixels; the least-significant-
first bit order; and the eight-bit stores that wrap. The attribution sits in
`Codecs/THIRD-PARTY-NOTICE.FFmpeg.Wnv1.txt` beside the code. Converted rather than vendored for the
same reason as `frwu.c`: the decode is a hundred-odd lines of VLC wiring welded to FFmpeg's
internals, so a verbatim subtree would carry a shim layer thicker than the code itself.

**The codes are assigned in table order, not by length class.** This is the one place a canonical
DEFLATE-style reading goes wrong: every code is followed by one bit shifted to the width of the code
that took it, which is why the escape's code is `11111111` and not the `11111110` a length-class
assignment would give — and the reference builds its table for a least-significant-first reader,
which lands every code's bits in the window in the order they appear in the stream. The table's
symbols then carry the reference's offset of seven, so what comes out of a code is a signed number
from minus seven to seven — the deltas are that number times one bit shifted to the picture's shift —
or eight for the escape, which takes the picture's value from the eight-minus-shift bits behind it,
first bit read least significant, shifted back up onto the picture's grid.

**The wiki's shape is right; its shift is not.** The MultimediaWiki's "Winnow Video" page describes
the code as unary runs with a sign bit and a shift of six. The shape is true of the table once the
offset of seven is applied: every code is a run of ones — the magnitude — then a zero and a sign bit,
with the all-ones eight-bit pattern standing apart as the escape, exactly as the page says. The shift
is not: the FATE film's own header asks for two, and every one of its 3,302,400 samples sits on a
grid of fours.

**A tag without evidence is not accepted.** The issue's identity table lists `YUV8` beside `wnv1` and
`WNV1`. No source publishable or otherwise found ties that tag to this codec — not FFmpeg's tag
tables, not this repository's — so the decoder accepts `WNV1` without regard to case and `YUV8` is
not accepted; the over-acceptance a tag without evidence would invite having been the lesson of an
earlier codec here.

**Measured, in both directions and on the samples themselves.** The decoder against the real world:
all eighty-six pictures of the FATE `wnv1-codec.avi` (160x120 — the capture board vendor's own test
movie, its bundle carrying a note that the Winnov player DLL decoded it) decoded here and compared
against ffmpeg's own `yuv422p` decode of the very same packets: **not one of the 3,302,400 bytes
differing**. The code table, the shift, the macropixel order, the prediction chains and the wraps are
all checked by that comparison and not by reading alone. An odd-width film was measured for the
refusal: ffmpeg decodes such a picture but codes nothing for its last luma column, leaving it to
whatever the frame pool held — differing from frame to frame — so there is no defined picture to hand
back. The encoder against ffmpeg's own decoder: packets written here, muxed into an AVI and read back
at 320x240, 64x48 and 16x17 — three frames each — and at 1920x1080, **every picture byte for byte
what was written** for the pictures already on the grid the encoder codes onto. FFmpeg has no WNV1
encoder, so the encoder is this package's own inverse of the decoder, checked the other way round;
the real-film comparison runs as an opt-in test — `WNV1_SAMPLES` names a directory holding the film —
because this repository keeps no room for the file itself.

**The encoder codes at the finest shift the reference honours.** The header's nibble asks for eight
minus the nibble, and seven asks for a shift of one without the reference filing a complaint — the
smallest grid a picture can be coded onto, the grid of even values. A picture already on that grid
goes in and comes back identical; one off it has every sample moved to the nearer even value — ties
upward, and two hundred and fifty-five snapping to two hundred and fifty-four, the grid's top — a
worst case of one level anywhere. The escape carries any value the deltas cannot reach, seven bits of
it behind the code, so nothing is lost to the code's reach; only to the grid.

What comes out is the samples, not colour, for the reasoning the ten raw pixel layouts above give:
the decode is a rearrangement of eight-bit samples and nothing more, so the picture is handed back as
`Yuv422P8`.

What refuses, by name: a packet shorter than the floor ffmpeg checks against before it reads a single
bit — the eight header bytes and a byte for every eight macropixels; a bitstream that runs out of
bits before the picture's last sample is coded, which ffmpeg papers over with zeroes and this decoder
refuses; a picture one pixel wide or less, which ffmpeg's own decoder refuses at init; and an odd
width, for the reason measured above.

### Mirillis FIC (fic, FICV)

Mirillis' screen-capture video, as slices of 8x8 DCT-coded blocks over a persistent picture. A packet
carries a twenty-seven-byte header — the slice count, a skip-frame flag, the quantisation-matrix
selector and the size of a cursor region that follows — then that region, then a big-endian table of
the slices' cumulative offsets, then the slices' coded data. Each slice is a band of the picture read
as three planes, all the luma blocks then all the U then all the V; every block is a skip bit or a
seven-bit coefficient count and that many signed Exp-Golomb coefficients through one of the two
quantisation matrices the header's selector names, scattered through the zigzag, then the format's own
two-pass fixed-point transform and a clip to bytes. A block whose skip bit stands keeps the pixels it
covers from the picture before it; the picture is decoded in place over that picture, so an unchanged
region costs one bit per block. A packet whose seventeenth byte stands for a skip frame parses nothing
past it and hands back the picture before it whole, cursor and all. The cursor is a thirty-two-by-
thirty-two blue-green-red-alpha sprite at a fixed offset of fifty-nine in the cursor region, composited
onto the picture with the sprite converted to YUVA and the blend a row pair at a time.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/fic.c`,
Copyright (c) 2014 Konstantin Shishkov and Copyright (c) 2014 Derek Buitenhuis, is LGPL-2.1-or-later,
which this package's LGPL-3.0-or-later can absorb — rung 1 of the ladder, taken because the format's own
films and ffmpeg's own decoder could check it. What came across: the header's fields and the cursor
region's layout; the big-endian slice table and the slice geometry built from it, the aligned height
divided by the slice count and rounded to the block grid the way the reference rounds it, the last slice
taking all the data left and its own height; the band read as three planes in the order luma, U, V; the
two quantisation matrices and the zigzag, copied exactly rather than re-derived; the block's skip bit,
coefficient count and signed Exp-Golomb coding with the range the reference stops on; the two-pass
fixed-point transform with its constants, its wrapping products, its reinterpretations, its arithmetic
shifts and its truncations to a signed short, reproduced operation for operation; the skip-frame repeat;
and the cursor's compositing, its chroma a 2x2 box average and its blend carrying the reference's own
off-by-one chroma column. The attribution sits in `Codecs/THIRD-PARTY-NOTICE.FFmpeg.Fic.txt` beside the
code. Converted rather than vendored for the reason `frwu.c` and `wnv1.c` give: the decode is a few
hundred lines of bitstream and transform wiring welded to FFmpeg's internals — `AVCodecContext`, the
slice execute, the frame buffers — so a verbatim subtree would carry a shim layer thicker than the code
itself.

**A slice that runs out of data does not refuse the packet.** The reference hands a null return array
to its slice execute, which swallows the slice's error, and the picture goes out with the undecoded
blocks standing; this decoder stops the slice the same way, and the eighty-sixty-five verified pictures
include slices that stop exactly so. The cursor, though, is drawn into a writable copy of the picture —
the reference's reget copies a frame nothing else holds a writable reference to — so the picture the
next packet decodes over is the one before the cursor, and a cursor that moves leaves no smear of
itself in what follows; this decoder keeps the pre-cursor picture as the one it decodes over and
composites onto a copy. Where the reference's bit reader would answer a read past a slice's end with
stale or nought bits — a version's habit, not the format's — this decoder stops the slice; only a
corrupt packet ever reaches it, and both answers leave the picture's remaining blocks standing.

**Measured against the format's own films, in both of the shapes that exist.** Every picture of
`samples.ffmpeg.org`'s `ficv.avi` — seven hundred and forty-four of them, at a height the block grid
does not divide evenly — and every picture of the FATE `fic-partial-2MB.avi` film, one hundred and
twenty-one, decoded here and compared against ffmpeg's own `yuv420p` decode of the very same packets:
**not one of the eight hundred and sixty-five pictures differing on any plane**, the FATE film's own
framecrc references, which ffmpeg's decode of it matches, standing behind that oracle. The real-film
comparison runs as an opt-in test — `FIC_SAMPLES` names a directory holding the films — because this
repository keeps no room for the files themselves; hand-built packets of every geometry the block grid
rounds oddly, from one pixel to 1920x1080, run in the normal suite against ffmpeg's decode.

**The encoder writes the simplest legal variant, and FFmpeg reads it back.** FFmpeg has a decoder and
no encoder for the format, so the writer (`FicVideoEncoder`) is checked the only way the issue allows:
FFmpeg's decode of its packets against this package's decoder, byte for byte. It needs no exact inverse
of the fixed-point transform: the levels come from a conventional floating-point forward DCT at the scale
the format's inverse expects (DC eight times the block mean, no level shift), divided by the
high-quality matrix and rounded, and the encoder then runs the decoder's own fixed-point inverse, so the
reference picture it keeps is the one every decoder rebuilds. A block skips when the picture before it
is no farther from the source than the coded block would be; a picture where every block skips is a
skip frame; the first picture and every sixtieth after it code every block, which FFmpeg marks as a key
frame. No cursor region and no low-quality matrix are written. The header fields FFmpeg ignores are
filled the way both public films fill them: the packet length as a big-endian word at offset seven, the
aligned 8x8 luma block count as a big-endian 24-bit value at fourteen, width and height as big-endian
words at eighteen and twenty, and whole frames per second at twenty-two. Measured: FFmpeg and our decoder
agree on every picture of four-picture runs (smooth, repeated as a skip frame, hard-edged, shifted) at
1x1, 33x17, 64x48, 320x600 (two slices) and 1920x1080; the round trip keeps at least 40 dB PSNR on smooth
content and 30 dB on black-on-white bars. What the decoder hands back is `Yuv420P8`, the format the
codec codes, cropped from the block-padded planes the way ffmpeg's rawvideo output carries it.

What refuses, by name: a packet too short for the header and one slice's table entry; a skip frame
before any picture; a packet stating no slices; a cursor region larger than the packet carries past its
header; a packet whose slice data cannot cover the blocks the geometry states; and a slice whose stated
size runs behind its offset. A slice whose coded data runs out mid-picture is not a refusal — the slice
stops and the picture goes out with its remaining blocks standing, as FFmpeg's does.

### Winnov WNV1 (WNV1)

YUV 4:2:2 from the Winnov Videum capture boards, as Huffman-coded deltas: eight header bytes and then
the picture as a bitstream. The third header byte's high nibble asks for the picture's shift — six
asks for two, the value the FATE films carry, and any other nibble for eight minus the nibble,
clamped to one through four the way ffmpeg's own decoder clamps it while asking in its log for a
sample of the odd value. The little-endian width and height at bytes four through seven are the
picture's own size restated; ffmpeg reads neither and this decoder reads neither either, the geometry
coming from the stream description alone. A macropixel is two pixels and the one chroma pair covering
them, coded in the order luma, Cb, luma, Cr, row after row across the whole picture: the luma chain
runs unbroken from the end of one row to the start of the next, the second luma of a macropixel
predicts from the first beside it, the two chroma chains run unbroken within their own planes, and
every chain starts at nought with each picture — the codec is intra-only and every picture a key
frame.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/wnv1.c`,
Copyright (c) 2005 Konstantin Shishkov, is LGPL-2.1-or-later, which this package's LGPL-3.0-or-later
can absorb — rung 1 of the ladder, taken because the format's own films and ffmpeg's own decoder
could check it. What came across: the sixteen-row code table {symbol, length} exactly as the reference
sets it down; the assignment of the codes in table order; the offset of seven applied to the table's
symbols, which is what makes the code's output a signed number from minus seven to seven with eight
reserved for the escape; the escape taking the picture's value from the eight-minus-shift bits behind
it; the macropixel order and the three prediction chains; the shift's derivation and clamping; the
packet floor of the eight header bytes and a byte for every eight macropixels; the least-significant-
first bit order; and the eight-bit stores that wrap. The attribution sits in
`Codecs/THIRD-PARTY-NOTICE.FFmpeg.Wnv1.txt` beside the code. Converted rather than vendored for the
same reason as `frwu.c`: the decode is a hundred-odd lines of VLC wiring welded to FFmpeg's
internals, so a verbatim subtree would carry a shim layer thicker than the code itself.

**The codes are assigned in table order, not by length class.** This is the one place a canonical
DEFLATE-style reading goes wrong: every code is followed by one bit shifted to the width of the code
that took it, which is why the escape's code is `11111111` and not the `11111110` a length-class
assignment would give — and the reference builds its table for a least-significant-first reader,
which lands every code's bits in the window in the order they appear in the stream. The table's
symbols then carry the reference's offset of seven, so what comes out of a code is a signed number
from minus seven to seven — the deltas are that number times one bit shifted to the picture's shift —
or eight for the escape, which takes the picture's value from the eight-minus-shift bits behind it,
first bit read least significant, shifted back up onto the picture's grid.

**The wiki's shape is right; its shift is not.** The MultimediaWiki's "Winnow Video" page describes
the code as unary runs with a sign bit and a shift of six. The shape is true of the table once the
offset of seven is applied: every code is a run of ones — the magnitude — then a zero and a sign bit,
with the all-ones eight-bit pattern standing apart as the escape, exactly as the page says. The shift
is not: the FATE film's own header asks for two, and every one of its 3,302,400 samples sits on a
grid of fours.

**A tag without evidence is not accepted.** The issue's identity table lists `YUV8` beside `wnv1` and
`WNV1`. No source publishable or otherwise found ties that tag to this codec — not FFmpeg's tag
tables, not this repository's — so the decoder accepts `WNV1` without regard to case and `YUV8` is
not accepted; the over-acceptance a tag without evidence would invite having been the lesson of an
earlier codec here.

**Measured, in both directions and on the samples themselves.** The decoder against the real world:
all eighty-six pictures of the FATE `wnv1-codec.avi` (160x120 — the capture board vendor's own test
movie, its bundle carrying a note that the Winnov player DLL decoded it) decoded here and compared
against ffmpeg's own `yuv422p` decode of the very same packets: **not one of the 3,302,400 bytes
differing**. The code table, the shift, the macropixel order, the prediction chains and the wraps are
all checked by that comparison and not by reading alone. An odd-width film was measured for the
refusal: ffmpeg decodes such a picture but codes nothing for its last luma column, leaving it to
whatever the frame pool held — differing from frame to frame — so there is no defined picture to hand
back. The encoder against ffmpeg's own decoder: packets written here, muxed into an AVI and read back
at 320x240, 64x48 and 16x17 — three frames each — and at 1920x1080, **every picture byte for byte
what was written** for the pictures already on the grid the encoder codes onto. FFmpeg has no WNV1
encoder, so the encoder is this package's own inverse of the decoder, checked the other way round;
the real-film comparison runs as an opt-in test — `WNV1_SAMPLES` names a directory holding the film —
because this repository keeps no room for the file itself.

**The encoder codes at the finest shift the reference honours.** The header's nibble asks for eight
minus the nibble, and seven asks for a shift of one without the reference filing a complaint — the
smallest grid a picture can be coded onto, the grid of even values. A picture already on that grid
goes in and comes back identical; one off it has every sample moved to the nearer even value — ties
upward, and two hundred and fifty-five snapping to two hundred and fifty-four, the grid's top — a
worst case of one level anywhere. The escape carries any value the deltas cannot reach, seven bits of
it behind the code, so nothing is lost to the code's reach; only to the grid.

What comes out is the samples, not colour, for the reasoning the ten raw pixel layouts above give:
the decode is a rearrangement of eight-bit samples and nothing more, so the picture is handed back as
`Yuv422P8`.

What refuses, by name: a packet shorter than the floor ffmpeg checks against before it reads a single
bit — the eight header bytes and a byte for every eight macropixels; a bitstream that runs out of
bits before the picture's last sample is coded, which ffmpeg papers over with zeroes and this decoder
refuses; a picture one pixel wide or less, which ffmpeg's own decoder refuses at init; and an odd
width, for the reason measured above.

### Winnov WNV1 (WNV1)

YUV 4:2:2 from the Winnov Videum capture boards, as Huffman-coded deltas: eight header bytes and then
the picture as a bitstream. The third header byte's high nibble asks for the picture's shift — six
asks for two, the value the FATE films carry, and any other nibble for eight minus the nibble,
clamped to one through four the way ffmpeg's own decoder clamps it while asking in its log for a
sample of the odd value. The little-endian width and height at bytes four through seven are the
picture's own size restated; ffmpeg reads neither and this decoder reads neither either, the geometry
coming from the stream description alone. A macropixel is two pixels and the one chroma pair covering
them, coded in the order luma, Cb, luma, Cr, row after row across the whole picture: the luma chain
runs unbroken from the end of one row to the start of the next, the second luma of a macropixel
predicts from the first beside it, the two chroma chains run unbroken within their own planes, and
every chain starts at nought with each picture — the codec is intra-only and every picture a key
frame.

**The algorithm comes from FFmpeg's decoder, converted and not vendored.** `libavcodec/wnv1.c`,
Copyright (c) 2005 Konstantin Shishkov, is LGPL-2.1-or-later, which this package's LGPL-3.0-or-later
can absorb — rung 1 of the ladder, taken because the format's own films and ffmpeg's own decoder
could check it. What came across: the sixteen-row code table {symbol, length} exactly as the reference
sets it down; the assignment of the codes in table order; the offset of seven applied to the table's
symbols, which is what makes the code's output a signed number from minus seven to seven with eight
reserved for the escape; the escape taking the picture's value from the eight-minus-shift bits behind
it; the macropixel order and the three prediction chains; the shift's derivation and clamping; the
packet floor of the eight header bytes and a byte for every eight macropixels; the least-significant-
first bit order; and the eight-bit stores that wrap. The attribution sits in
`Codecs/THIRD-PARTY-NOTICE.FFmpeg.Wnv1.txt` beside the code. Converted rather than vendored for the
same reason as `frwu.c`: the decode is a hundred-odd lines of VLC wiring welded to FFmpeg's
internals, so a verbatim subtree would carry a shim layer thicker than the code itself.

**The codes are assigned in table order, not by length class.** This is the one place a canonical
DEFLATE-style reading goes wrong: every code is followed by one bit shifted to the width of the code
that took it, which is why the escape's code is `11111111` and not the `11111110` a length-class
assignment would give — and the reference builds its table for a least-significant-first reader,
which lands every code's bits in the window in the order they appear in the stream. The table's
symbols then carry the reference's offset of seven, so what comes out of a code is a signed number
from minus seven to seven — the deltas are that number times one bit shifted to the picture's shift —
or eight for the escape, which takes the picture's value from the eight-minus-shift bits behind it,
first bit read least significant, shifted back up onto the picture's grid.

**The wiki's shape is right; its shift is not.** The MultimediaWiki's "Winnow Video" page describes
the code as unary runs with a sign bit and a shift of six. The shape is true of the table once the
offset of seven is applied: every code is a run of ones — the magnitude — then a zero and a sign bit,
with the all-ones eight-bit pattern standing apart as the escape, exactly as the page says. The shift
is not: the FATE film's own header asks for two, and every one of its 3,302,400 samples sits on a
grid of fours.

**A tag without evidence is not accepted.** The issue's identity table lists `YUV8` beside `wnv1` and
`WNV1`. No source publishable or otherwise found ties that tag to this codec — not FFmpeg's tag
tables, not this repository's — so the decoder accepts `WNV1` without regard to case and `YUV8` is
not accepted; the over-acceptance a tag without evidence would invite having been the lesson of an
earlier codec here.

**Measured, in both directions and on the samples themselves.** The decoder against the real world:
all eighty-six pictures of the FATE `wnv1-codec.avi` (160x120 — the capture board vendor's own test
movie, its bundle carrying a note that the Winnov player DLL decoded it) decoded here and compared
against ffmpeg's own `yuv422p` decode of the very same packets: **not one of the 3,302,400 bytes
differing**. The code table, the shift, the macropixel order, the prediction chains and the wraps are
all checked by that comparison and not by reading alone. An odd-width film was measured for the
refusal: ffmpeg decodes such a picture but codes nothing for its last luma column, leaving it to
whatever the frame pool held — differing from frame to frame — so there is no defined picture to hand
back. The encoder against ffmpeg's own decoder: packets written here, muxed into an AVI and read back
at 320x240, 64x48 and 16x17 — three frames each — and at 1920x1080, **every picture byte for byte
what was written** for the pictures already on the grid the encoder codes onto. FFmpeg has no WNV1
encoder, so the encoder is this package's own inverse of the decoder, checked the other way round;
the real-film comparison runs as an opt-in test — `WNV1_SAMPLES` names a directory holding the film —
because this repository keeps no room for the file itself.

**The encoder codes at the finest shift the reference honours.** The header's nibble asks for eight
minus the nibble, and seven asks for a shift of one without the reference filing a complaint — the
smallest grid a picture can be coded onto, the grid of even values. A picture already on that grid
goes in and comes back identical; one off it has every sample moved to the nearer even value — ties
upward, and two hundred and fifty-five snapping to two hundred and fifty-four, the grid's top — a
worst case of one level anywhere. The escape carries any value the deltas cannot reach, seven bits of
it behind the code, so nothing is lost to the code's reach; only to the grid.

What comes out is the samples, not colour, for the reasoning the ten raw pixel layouts above give:
the decode is a rearrangement of eight-bit samples and nothing more, so the picture is handed back as
`Yuv422P8`.

What refuses, by name: a packet shorter than the floor ffmpeg checks against before it reads a single
bit — the eight header bytes and a byte for every eight macropixels; a bitstream that runs out of
bits before the picture's last sample is coded, which ffmpeg papers over with zeroes and this decoder
refuses; a picture one pixel wide or less, which ffmpeg's own decoder refuses at init; and an odd
width, for the reason measured above.

### Eidos Escape 130 encoder

Lossy 2x2 YCbCr block encoder for ARMovie/RPL codec id 130, cross-checked against FFmpeg's
LGPL-2.1-or-later `libavcodec/escape130.c`. Writes the 16-byte Escape 130 frame header followed by
LSB-first coded skip runs, absolute or delta luma adjustments, and 5-bit chroma updates. Multi-frame
RPL clips decode pixel-for-pixel identically in FFmpeg and in `Escape130VideoDecoder`.

### Sierra VMD Video encoder

Lossless 8-bit palettised rectangle encoder for `VMDV` codec version 2, cross-checked against
FFmpeg's LGPL-2.1-or-later `libavcodec/vmdvideo.c`. Key frames emit full-frame method-2 raw data
with the 6-bit VGA palette carried in the VMD header; subsequent frames emit the minimal changed
bounding rectangle using the smaller of method-1 RLE and method-2 raw. FFmpeg decodes its `.vmd`
output pixel-for-pixel identically to `VmdVideoDecoder`.

### MS Screen 1 encoder

Lossless palettised arithmetic-coded encoder for `MSS1`, cross-checked against FFmpeg's
LGPL-2.1-or-later `libavcodec/mss1.c` and `libavcodec/mss12.c`. Key frames carry the palette update
and recursively split non-uniform regions; inter frames carry the minimal changed bounding rectangle.
Every encoded key and inter frame decodes pixel-for-pixel identically in FFmpeg and `Mss1VideoDecoder`.

### Bitpacked (RFC 4175 YUV 4:2:2)

RFC 4175 packed YUV 4:2:2 decoder and encoder (`BPCK` / `bitpacked` / 20-bpp `UYVY`), supporting
both 8-bit (`UYVY` layout) and 10-bit (5 bytes per 2 pixels MSB-first `U, Y0, V, Y1`, output as
`Yuv422P10`). Cross-checked against FFmpeg's LGPL-2.1-or-later `bitpacked_dec.c` and
`bitpacked_enc.c`: encoded frames match `ffmpeg -c:v bitpacked` byte-for-byte.

### Pinnacle TARGA CineWave YUV16 (Y216)

Uncompressed 14-bit-in-16-bit packed YUV 4:2:2 (`Y216`) decoder and encoder for QuickTime/MP4,
cross-checked against FFmpeg's LGPL-2.1-or-later `targa_y216dec.c`. Rows are padded to 4-pixel
alignment, samples are stored little-endian (`U, Y0, V, Y1`) with the 14-bit value in the low bits,
and decoded to `Yuv422P16` via `(v << 2) | (v >> 14)`. QuickTime/MP4 clips written via `Mp4Writer`
decode sample-exactly in FFmpeg.

### Loki SMJPEG, Sega FILM / CPK, MTV, NC camera feed, and TechnoTrend PVA

Five classic video containers with full demuxing and muxing, cross-checked against FFmpeg's
LGPL-2.1-or-later `smjpegdec.c`/`smjpegenc.c`, `segafilm.c`/`segafilmenc.c`, `mtv.c`, `ncdec.c`,
and `pva.c`:

- **Loki SMJPEG (`Smjpeg`)**: 8-byte `\0\nSMJPEG` header, `_TXT`/`_VID`/`_SND`/`HEND` header chunks,
  `vidD`/`sndD`/`DONE` packet chunks with millisecond timestamps, verified bi-directionally with FFmpeg.
- **Sega FILM / CPK (`SegaFilm`)**: `FILM`/`FDSC`/`STAB` chunks carrying Sega Cinepak (stripping on
  demux and re-inserting on mux the 2-byte extra Cinepak frame header) or top-down RGB24 plus PCM/ADX
  audio, verified against FFmpeg.
- **MTV (`MtvVideo`)**: 512-byte `AMV`/`MP3` header interleaving 512-byte MP3 audio slots ahead of
  bottom-up RGB565BE video frames, verified bit-exact against FFmpeg.
- **NC camera feed (`NcVideo`)**: 16-byte `00 00 01 A5` + little-endian 16-bit payload size headers
  framing MPEG-4 Part 2 packets, verified against FFmpeg.
- **TechnoTrend PVA (`Pva`)**: 8-byte `AV` + `0x55` reserved + PTS-flagged 90 kHz MPEG-2 video
  packets (split across 6136-byte PVA payloads and reassembled into pictures) and PES-wrapped MP2
  audio packets, verified against FFmpeg's `pva` demuxer.

## Brute Force & Ignorance Video (`BFIV`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/bfi.c` and `libavformat/bfi.c`) and Rung 4 (MultimediaWiki BFI).
Quantises pictures into a 256-colour 6-bit VGA palette carried in the 960-byte `.bfi` header (`CodecPrivateData`), writing
key frames with literal and solid-fill opcodes (`0x00..0x3F`, `0xC0..0xFF`) and inter frames with skip opcodes (`0x80..0xBF`)
over unchanged runs. `BfiWriter` writes FPS at header offset 28 and defaults `sampleRate = 11025, channels = 1` at offsets
828..835 when no audio stream is present so FFmpeg's `libavformat/bfi.c` accepts video-only `.bfi` files without error.
Verified bit-for-bit against both `BfiVideoDecoder` and live `ffmpeg` (`BFIV` in `.bfi`).

## Commodore CDXL Video (`CDXL`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/cdxl.c` and `libavformat/cdxl.c`) and Rung 4 (MultimediaWiki CDXL).
Writes 6-bit (64-colour) standard bit-planar frames with a 12-bit (`0x0RGB`) palette, 16-bit big-endian plane words, and the
32-byte per-frame `CDXL` chunk header in `ContainerPrivateData` so `CdxlWriter` emits self-contained multi-frame `.cdxl`
files. Verified pixel-for-pixel against both `CdxlVideoDecoder` and live `ffmpeg`.

## id Cinematic Video (`IDCV`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/idcinvideo.c` and `libavformat/idcin.c`) and Rung 4 (MultimediaWiki CIN).
Builds 256 order-1 Huffman trees on the first frame into the 65,536-byte `CodecPrivateData` table, and writes each frame with
the 768-byte 8-bit palette (marking unused slot 255 bright if all active colours are `<= 63` so decoders do not misclassify
the palette as 6-bit VGA) followed by the `chunkSize` (including the 4-byte `decodedPixelCount`) and Huffman bitstream.
Verified pixel-for-pixel against both `IdcinVideoDecoder` and live `ffmpeg`.

## TDSC (`TDSC`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/tdsc.c`).
Writes lossless zlib-compressed raw BGR24 tiles (`0x54445343` header + `0x54494C45` raw-tile entries) onto a persistent
canvas, emitting all tiles on key frames and only changed tiles on inter frames. Verified pixel-for-pixel against both
`TdscVideoDecoder` and live `ffmpeg` in AVI.

## Adobe Filmstrip (`Filmstrip`, `.flm`) container

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavformat/filmstripdec.c` and `libavformat/filmstripenc.c`) and Rung 4 (MultimediaWiki Adobe Filmstrip).
Reads and writes vertically stacked 32-bit RGBA frames followed by the 36-byte big-endian `Rand` trailer (`num_frames`,
`packing=0`, `width`, `height`, `leading`, `fps`). `VideoFormatRegistry.Detect` checks the 36-byte trailer for buffers and
files longer than 4,096 bytes while keeping exact-size validation so Flimatic `.flm` images are never claimed. Remuxing
FFmpeg's `.flm` output is byte-identical, and decoded pixels match live `ffmpeg` bit-for-bit.

## SER astronomical capture (`SerVideo`, `.ser`) container

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavformat/serdec.c`) and Rung 3 (SER Format Specification v3).
Reads and writes the 178-byte `LUCAM-RECORDER` header, raw frame payloads (8/16-bit mono, RGB, BGR, and Bayer RGGB/GRBG/GBRG/BGGR
with SER v3's inverted `LittleEndian` flag verified against live `ffprobe`: `0` = little-endian 16-bit, `1` = big-endian
16-bit), and optional trailing 64-bit UTC 100-ns per-frame timestamps. Verified against live `ffmpeg`/`ffprobe`.

## AVS1-P2 (`CavsVideo`), AVS2-P2 (`Avs2Video`), AVS3-P2 (`Avs3Video`), and MPEG-5 EVC (`EvcVideo`) elementary streams

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavformat/cavsvideodec.c`, `avs2dec.c`, `avs3dec.c`, `evcdec.c`, and
`libavcodec/avs2_parser.c`, `avs3_parser.c`, `evc.h`, `evc_ps.c`) and Rung 3 (GB/T 20090.2, IEEE 1857.4, IEEE 1857.10,
ISO/IEC 23094-1).
- `CavsVideo` (`.cavs`), `Avs2Video` (`.avs2`, `.avs`), and `Avs3Video` (`.avs3`) parse their respective `00 00 01 B0`
  sequence headers (width, height, profile, 8/10-bit precision, frame rate table, and AVS3 HDR `0x0A` extension), disambiguate
  by sequence header payload length (`< 21` bytes for CAVS1 vs `>= 21` for AVS2) and AVS3's five mandatory marker bits without
  colliding with MPEG-4 Part 2's 5-byte VOS, and split coded pictures (`00 00 01 B3` / `B6`) identically to live `ffprobe`.
- `EvcVideo` (`.evc`) parses 4-byte big-endian NAL unit length prefixes, 2-byte NAL headers, and EBSP-unescaped SPS NAL units
  (Baseline and Main profiles, geometry, bit depth) and merges access units (`SPS`/`PPS`/`APS`/`SEI` + `IDR`/`Non-IDR` slices)
  identically to live `ffprobe` (`evc_frame_merge`).

## Elementary stream containers (`H261Video`, `Mpeg4Video`, `DvVideo`, `Vc1Rcv`, `Vc1Video`, `DnxHdVideo`, `DiracVideo`, `Av1AnnexB`, `VvcVideo`, `ApvVideo`)

All ten elementary stream demuxers and muxers were derived from the normative specifications (ITU-T
H.261, ISO/IEC 14496-2, IEC 61834 / SMPTE 314M / SMPTE 370M, SMPTE 421M Annex E/G/L, SMPTE ST
2019-1, SMPTE ST 2042-1, AV1 Specification Annex B, ITU-T H.266, IETF `draft-lim-apv`) and
cross-checked against FFmpeg n9.1 (`ffmpeg` / `ffprobe`):

- **`H261Video` (`.h261`):** Probes a byte-aligned 20-bit PSC (`0x00010`) at offset 0 followed by
  valid PTYPE, PEI and 16-bit GBSC (`0x0001`) + valid group number. Pictures are split as FFmpeg's
  LGPL-2.1-or-later `h261_parser.c` splits them (converted, rung 1): real encoders do not byte-align
  picture start codes, so the code is searched at every bit and the cut falls on the byte FFmpeg cuts
  at, leaving up to seven of the code's leading zeros on the picture before. The decoder takes those
  zeros as implied, as FFmpeg's does. Packet sizes match `ffprobe -f h261` on FFmpeg-encoded QCIF/CIF
  streams and on all five `samples.ffmpeg.org` `V-codecs/h261/h261-raw/` streams (1,367 pictures); a
  byte-aligned split had found only 186 of those; output of `H261VideoEncoder` + `H261VideoWriter`
  decodes cleanly in `ffmpeg`.
- **`Mpeg4Video` (`.m4v`, `.cmp`, `.xvid`, `.mpg4`):** Splits at VOS/VO/VOL/GOV/VOP start codes,
  detects DivX/XviD packed-bitstream user data (`00 00 01 B2`), rejects Apple MP4 `.m4v` and MPEG-1/2
  `00 00 01 B3`. Simple/Core Studio VOLs (object types 14/15) are read for their rectangle and
  Studio VOPs for their coding type, after FFmpeg's `decode_studio_vol_header`. Packet sizes match `ffprobe -f m4v` with B-frames; `Mpeg4VideoWriter` prepends
  VOS/VO framing to bare VOL packets so FFmpeg's `m4v` probe and `EncoderOracleTests` decode every
  frame cleanly.
- **`DvVideo` (`.dv`, `.dif`):** Identifies DV25/DV50/DVCPRO HD profiles via `DvProfile.Identify`,
  extracts subcode Title Time Code (`0x13`) and VAUX/AAUX recording date/time (`0x62`/`0x63`/`0x52`/`0x53`),
  and de-shuffles 16-bit linear and 12-bit nonlinear (IEC 61834-2 Table 15) audio DIF blocks bit-exact
  against `ffmpeg -i in.dv -map 0:a:0 -f s16le`. `DvVideoWriter` populates sequential subcode timecode
  packs on frames lacking them so raw output decodes cleanly in `ffmpeg -f dv`. A file cut mid-frame
  ends at its last whole frame (FFmpeg hands the stump out as one more packet). Packets match
  `ffprobe -f dv` on `samples.ffmpeg.org` `DV-raw/` and on FATE's DVCPRO HD 1080i50/720p50 clips
  remuxed to raw DV.
- **`Vc1Rcv` (`.rcv`):** Reads both RCV v1 (`0x85`, 20-byte header) and RCV v2 (`0xC5`, 36-byte header
  with `STRUCT_B`, millisecond timestamps and key-frame bits); writes RCV v2 from either raw 4-byte
  `STRUCT_C` or VFW `BITMAPINFOHEADER` + `STRUCT_C`. Verified in `EncoderOracleTests` and via
  `ffmpeg -f vc1test` remux/decode round-trip.
- **`Vc1Video` (`.vc1`):** Parses Annex E start codes (`00 00 01 0F/0E/0D/0C/0B/0A`), Annex E
  `00 00 03` emulation-prevention insertion/removal, and Advanced Profile sequence headers. Dimensions,
  profile, level and packet boundaries match `ffprobe -f vc1`, also on the FATE suite's SMPTE
  `SA00040`-`SA20021` and `ilaced_twomv` streams. `rtvc1.vc1` from `samples.ffmpeg.org` is not
  claimed: it opens with eight bytes that are no start code, and FFmpeg takes it only by extension.
- **`DnxHdVideo` (`.dnxhd`, `.dnxhr`, `.vc3`):** Splits classic HD frames by SMPTE ST 2019-1 Annex C
  CID table (`DnxHdProfile`) and variable-size DNxHR frames by `0x600DC0DE` EOF-marker + header scan.
  Verified against `ffmpeg -c:v dnxhd` (HD CID 1251 and DNxHR SQ CID 1273) and `DnxHdVideoEncoder`.
- **`DiracVideo` (`.drc`, `.vc2`):** Validates the 13-byte `BBCD` parse-info `next_parse_offset` /
  `prev_parse_offset` chain, decodes interleaved Exp-Golomb sequence headers, and remuxes FFmpeg
  `vc2` streams byte-identically with full FFmpeg decode verification. A packet is every parse unit up
  to and including the next picture, the trailing end-of-sequence unit a packet of its own, as
  FFmpeg's `dirac_parser.c` gathers them; packet sizes match `ffprobe -f dirac` on the Dirac core and
  VC-2 low-delay samples of `samples.ffmpeg.org` and the FATE suite. An end-of-sequence unit that
  another sequence follows (as FFmpeg's own `vc2` encoder writes between pictures) opens the next
  packet here, where FFmpeg's parser drops it because the next sequence header's `prev_parse_offset`
  is zero; those packets are 13 bytes longer than ffprobe's and a remux keeps every byte. Key frames
  follow the parse code (a picture with no references), not FFmpeg's display-order guess.
- **`Av1AnnexB` (`.av1`, `.obu`):** Parses LEB128 `temporal_unit_size` / `frame_unit_size` /
  `obu_length` nesting with `obu_has_size_field == 0`, cleanly disambiguated from low-overhead
  `Av1Video` (`.obu`), converting OBUs to/from canonical low-overhead framing. Verified against
  `libaom-av1`, `ffprobe -f av1`, and `ffmpeg -f av1` decode.
- **`VvcVideo` (`.vvc`, `.266`, `.h266`):** Parses 2-byte VVC NAL headers (disjoint from H.264/H.265),
  extracts dimensions and bit depth, and splits access units as `ffprobe -f vvc` does on single-layer
  streams. The SPS walk skips the 71 constraint bits of `general_constraints_info()` and the subpicture
  layout, with field widths taken from FFmpeg's `cbs_h266_syntax_template.c`. The reported size is the
  first picture's: the PPS its picture header names states it, which under reference picture
  resampling (`RPR_A_4`) is smaller than the SPS maximum. Picture units are gathered into access units
  by `nuh_layer_id` (H.266 clause 7.4.2.4.4); on multi-layer streams (`OPI_B_3`, `VPS_A_3`) FFmpeg's
  parser instead hands each base-layer picture out with the previous instant's enhancement layer, so
  packet boundaries differ there while the bytes are the same. Checked on the FATE suite's `vvc/` and
  `vvc-conformance/` (JVET) streams, 47 files, 16-bit range-extension streams included.
- **`ApvVideo` (`.apv`):** Splits `u32be au_size` + `"aPv1"` access units, validates PBU framing,
  parses primary frame `frame_info()` geometry/profile/bit depth, rejects Apac3 `.apv` still images,
  and matches `ffprobe -f apv` packet sizes.


## Material eXchange Format (`Mxf`, `.mxf`) container

Rung 1 conversion of FFmpeg's `libavformat/mxfdec.c`, `mxfenc.c`, `mxf.c` and `mxf.h` (LGPL-2.1-or-later),
see `Formats/Mxf/THIRD-PARTY-NOTICE.FFmpeg-MXF.txt`. Universal labels were cross-checked against the BBC
bmx `mxf_labels_and_keys.h` (BSD-3-Clause); no bmx code was taken and no bmx tool was run.

- **Demux:** KLV/BER walk with run-in skip and resync, partition pack scoring (closed and complete
  partitions win over open ones), primer-mapped local sets, Preface → ContentStorage → Material/Source
  package → Track → Sequence → SourceClip/EssenceGroup → (Multiple) descriptor resolution, essence
  container and coding label tables, frame/clip/D-10 wrapping (OP-Atom is clip-wrapped regardless of its
  label, as in FFmpeg), CBE/VBE index tables with FFmpeg's temporal-offset PTS reconstruction, D-10 AES3
  sound unpacked to PCM, start timecode (drop-frame aware), identification metadata, essence nobody
  references carried as an extra stream rather than dropped, growing files read up to the last whole
  edit unit, and index-table seeking to the governing key frame.
- **Mux:** OP1a, frame-wrapped, one picture track (MPEG-2, DV, VC-3, ProRes, UYVY, v210) plus any number
  of 16/24-bit little-endian PCM tracks; closed complete header, body and footer partitions, primer pack,
  VBE index in the footer with MPEG-2 flags and temporal offsets as FFmpeg computes them, and a random
  index pack. Labels are taken from FFmpeg's `mxfenc.c` tables.
- **Refused by name:** encrypted essence (SMPTE ST 429-6), OP2/OP3 edit decisions (tracks are read, the
  edit list is not applied), AS-02 bundles and multi-file OP-Atom groups (one file at a time), AS-11/RDD 9
  descriptive metadata schemes, and writing AVC, JPEG 2000, D-10, OP-Atom or clip-wrapped files.
- **Oracle:** `MxfContainerTests` compare streams and every packet (size, MD5, PTS, DTS, key flag) with
  `ffprobe -show_packets -show_data_hash md5` on FFmpeg-muxed OP1a (long-GOP MPEG-2 with 16/24-bit PCM,
  DNxHD, ProRes), OP-Atom (video, audio), DV and D-10 files; check that FFmpeg decodes this package's
  OP1a output for all six picture codecs; and that the frame-wrapped MPEG-2 essence equals
  `ffmpeg -c copy -f mpeg2video`. Run against FFmpeg n9.1 locally and FFmpeg 8.0.1 in CI.

### Lossless AVI encoders: M101, VBLE, MVHA, SPV1, LSCR, CSCD, MWSC, WCMV, RSCC, TSCC, MSCC

All eleven encoders are this package's own clean-room inverses of the corresponding decoders, because FFmpeg ships no encoder for any of them (rung 1 reference decoders under LGPL-2.1-or-later in FFmpeg, verified independently by decoding muxed AVI clips with FFmpeg n9.1).

- **Matrox Uncompressed SD (`M101`)**: writes 8-bit packed YUYV and 10-bit 16-pixel/40-byte groups with the 24-byte Matrox AVI trailer (`extra[8]` bit depth, `extra[12]` field flags, `extra[20..24]` stride) in progressive, top-field-first, and bottom-field-first layouts. Verified bit-exact in FFmpeg n9.1 (`yuv422p` and `yuv422p10le`) at 720x486, 720x576, 64x48 (TFF/BFF), and 2x2.
- **VBLE Lossless (`VBLE`)**: writes version-1 YUV 4:2:0 left/median-predicted residuals with reverse-unary lengths followed by zig-zag payload bits. Verified bit-exact in FFmpeg n9.1 (`yuv420p`) at 320x240, 64x48, 18x14, and 2x2; odd dimensions refused.
- **MidiVid Archive (`MVHA`)**: writes bottom-up YUV 4:2:2 left/median-predicted residuals in both `LZYV` (zlib) and `HUFY` (adaptive per-frame Huffman tree, including single-symbol frames) modes, defaulting to the smaller payload. Verified bit-exact in FFmpeg n9.1 (`yuv422p`) across both modes at 320x240, 64x48, 16x17, and 2x2; odd widths refused.
- **Screenpresso (`SPV1`)**: writes bottom-up 4-byte-padded keyframes and additive modulo-256 deltas behind zlib at 16 (RGB555), 24 (BGR24), and 32 (BGR0) bpp. Verified bit-exact in FFmpeg n9.1 at 320x240, 64x48, 33x17, and 1x1.
- **LEAD Screen Capture (`LSCR`)**: writes the first picture as one full-picture fragment and each picture after it as one fragment over the bounding box of what changed, the rows coded bottom-up and filtered with the best of the five PNG filters per row, the rectangle's top and bottom measured from the bottom of the picture, behind one zlib stream per fragment written as IDAT chunks closed by an IEND. Verified bit-exact in FFmpeg at 1x1, 33x17, 64x48 and 1920x1080, and the decoder reproduces all sixteen pictures of the FATE `lscr` film byte for byte.
- **CamStudio (`CSCD`)**: writes bottom-up 4-byte-padded keyframes and additive modulo-256 deltas in both zlib (method 1) and pure-managed LZO1X (`Lzo1x.Compress`, method 0) modes at 16, 24, and 32 bpp; 8-bit refused. Verified bit-exact in FFmpeg n9.1 across both modes and all three depths at 320x240, 64x48, 33x17, and 1x1.
- **MatchWare (`MWSC`)**: writes bottom-up 24-bit BGR RLE commands (short runs 1..254, extended 32-bit runs opcode 0, and copy-from-previous opcode 255) inside zlib. Verified bit-exact in FFmpeg n9.1 at 320x240, 33x17, and 1x1.
- **WinCAM (`WCMV`)**: writes 16 (`Rgb565`), 24 (`Bgr24`), and 32 (`Bgra32`) bpp dirty-band updates with 2-byte zero-block unchanged packets and raw (<= 5) or zlib (> 5) descriptor tables plus zlib pixels. Verified bit-exact in FFmpeg n9.1 (`rgb24` and native `rgb565le`) at 320x240, 64x48, 33x17, and 1x1.
- **innoHeim/Rsupport (`RSCC` / `ISCC`)**: writes 8 (palettised with AVI palette), 16 (RGB555), 24 (BGR24), and 32 (BGR0/BGRA) bpp dirty-tile updates, choosing raw or zlib independently for both tile tables (> 5 tiles) and pixel payloads. Verified bit-exact in FFmpeg n9.1 for both `RSCC` (all four depths) and `ISCC` (24/32 bpp) at 320x240, 64x48, 33x17, and 1x1.
- **TechSmith (`TSCC`)**: writes generalized bottom-up Microsoft RLE (`TsccRle.Encode`) behind zlib at 8 (palettised), 16 (RGB555), 24 (BGR24), and 32 (BGRA32) bpp with delta skip escapes. Verified bit-exact in FFmpeg n9.1 across all four depths at 320x240, 64x48, 33x17, and 1x1.
- **Mandsoft / Screen Recorder Gold (`MSCC` / `SRGC`)**: writes intra-only generalized bottom-up Microsoft RLE behind obfuscated (`MSCC`) or plain (`SRGC`) zlib at 8 (palettised), 16 (RGB555), 24 (BGR24), and 32 (BGRA32) bpp. Verified bit-exact in FFmpeg n9.1 for both tags across all four depths at 320x240, 64x48, 33x17, and 1x1.


## Euclid Video (not measured)

No real packet, original decoder output, or independent encoder conformance result was
available for [#1437](https://github.com/Hawkynt/PNGCrushCS/issues/1437). No timing, pixel
comparison, round-trip, or output size is claimed. See the
[Euclid investigation](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/codec-investigations.md#euclid-video)
for the evidence and required oracle capture.

## RivaTuner Video (RTV1)

- Rung 1: FFmpeg's LGPL-2.1-or-later `rtv1.c` (Paul B Mahol, 2023) and MIT texture DSP, reusing this package's Hap BC1 compressor and palette.
- [Packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/RTV1.md): bottom-up padded raster, solid, repeat, raw and BC1 commands; a 16-channel-value maximum error for the writer, raw fallback where required.
- Synthetic fixtures cover odd dimensions, reserved commands, punch-through, malformed data and writer output. `Rtv1VideoTests` compares AVI output with FFmpeg's native BGR0, ignoring the unused byte. The independent comparison is pending CI; no original recording has been measured.

## Vodei fallback AVI container

[Vodei](https://wiki.multimedia.cx/index.php/Vodei) wraps an ordinary AVI with a proprietary media portion and private control data; no byte-level signature, layout or oracle is published. The AVI reader opens the fallback as any AVI, exposes whatever follows the declared RIFF `AVI ` and consecutive `AVIX` segments as `AviContainer.TrailingData` without copying it, and names it in the file metadata as unidentified (it is not claimed to be Vodei: other tools append data too). A RIFF segment cut short by the end of the file is reported as truncation, and a packet it cuts is not returned. Remuxing writes the declared AVI only. No external source was copied; see the [specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Avi/Vodei.md).

Measured on `avi/test_vodei.avi` from samples.ffmpeg.org, whose own note calls it an MS-RLE intro chained with a Vodei sample: the AVI part ends at byte 3,597,420 and 9,202,580 opaque bytes follow. All 210 video packets and all 14 audio packets match FFmpeg n9.1's `ffprobe -fflags +noparse` in size and keyframe flag, and all 210 pictures equal FFmpeg's `rgb24` decode. The trailing bytes stay unidentified: nothing in them was decoded.

## Creature Shock AVS

Rung 1: converted FFmpeg's [AVS decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/avs.c) and [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/avs.c), copyright 2006 Aurelien Jacobs, LGPL-2.1-or-later. See the notice beside the decoder and the [packet and container specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/CreatureShockAvs/SPEC.md).
The fixed geometry is 318x198; the four vector modes are tested with hand-built dictionaries and row-padded change maps. Full-palette intra encoding is exact only within the stated six-bit palette and 256-vector limits.
An FFmpeg comparison test checks two generated pictures and separate corpus tests read OUTATIME.AVS, INT0_0.AVS and THEEND.AVS when supplied via `CREATURE_SHOCK_AVS_CORPUS`. No frame count, timing, pixel comparison or performance measurement has yet been obtained; Oracle remains none. VOC type 1/2 headers and payloads can span AVS chunks: the demuxer hands out unsigned 8-bit mono PCM and sample-based timestamps. The sound parser follows FFmpeg's libavformat/voc_packet.c (same author and licence). Other VOC types, nonzero packing and rate changes are refused. Audio mux, game-data remux and independent audio measurements remain #1189.

## Windows Television (`Wtv`, `.wtv`) container

Issue [#1505](https://github.com/Hawkynt/PNGCrushCS/issues/1505). Sourcing rung 1: FFmpeg's LGPL-2.1-or-later WTV demuxer, muxer and shared GUID definitions converted to managed C#, with the notice beside the implementation. Reading follows FFmpeg on cut recordings: allocation and the last timeline chunk are read as far as the bytes go, and legacy attributes stop where FFmpeg's do. On `law-and-order-partial.wtv` every stream agrees with `ffprobe -fflags +noparse` packet for packet (size and MD5); on `Test1.wtv` the AC-3 and MP2 payloads are byte-identical and the H.264 payload is identical wherever both have it. The writer handles clear MPEG-2 video with MP2/AC-3 audio; FFmpeg reads its output with the same `framemd5` as the source. H.264, AAC, teletext and DVB subtitles are not written, DRM and DVB scrambling are refused. Details and measurements: [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Wtv/SPEC.md).

## Silicon Graphics Movie (`Mv`, `.mv`) container

Rung 1 conversion of FFmpeg's `libavformat/mvdec.c` (Peter Ross, LGPL-2.1-or-later), see
`Formats/Mv/SPEC.md` and `Formats/Mv/THIRD-PARTY-NOTICE.FFmpeg-MV.txt`. Versions 2 and 3 are read and
written; version 2 for ARGB, version 3 for ABGR and the other supported tags. MVC1, MVC2, SGI RLE and
Motion JPEG are carried as packets for their codecs; raw ARGB/ABGR has a managed codec. Unknown
compression is named on demux and refused on mux. Title, comment and the version-3 textual parameters
are kept; reserved binary bytes and duplicate parameter names are not.

Measured against FFmpeg n9.1 on all eleven files of `samples.ffmpeg.org/sgi/` and FATE's `mv/`
(versions 2 and 3; MVC1, MVC2, SGI RLE, Motion JPEG, raw ABGR, with and without 16-bit sound; the
`MV_SAMPLES` explicit test): stream kinds, sizes, time bases, sample rates and channel counts agree,
and every packet FFmpeg hands out agrees in size, SHA-256, timestamp and keyframe flag. Remuxing each
file through the writer gives a file whose `ffprobe` packet hashes and stream parameters equal the
original's. The two raw-video files, `newmovie.mv` and `splat.mv` (bottom-up), decode to the same
RGB24 pixels as in FFmpeg, all 72 pictures, and FFmpeg decodes what the raw encoder writes into MV
exactly.

Two places differ from FFmpeg, both on purpose. IRIX writes version-3 numbers such as `SAMPLE_RATE` as
`16000.000000`; FFmpeg reads them with `strtol`, and so does this reader now. And FFmpeg's demuxer stops
the whole file as soon as one stream's directory runs out, so of `12345.mv`'s 225 pictures it hands
out the first 60, as many as there are sound packets; this reader hands out every directory entry. The
reported picture sizes of MVC1 and MVC2 streams also differ from `ffprobe`'s, which shows what FFmpeg's
decoders round them to (MVC1 up, MVC2 down, to a multiple of four), not what the file states.

Not supported: version 1 and several tracks of one kind, which no description or reference covers.
Version-3 signed 8-bit PCM has no reader outside this package.

## SDR2 surveillance recording (`Sdr2`, `.sdr2`) container

Rung 1 conversion of FFmpeg's `libavformat/sdr2.c` (Paul B Mahol, LGPL-2.1-or-later), see
`Formats/Sdr2/SPEC.md` and `Formats/Sdr2/THIRD-PARTY-NOTICE.Sdr2.txt`. The reader hands out the
records as FFmpeg's demuxer does before its H.264 parser runs: stream index, payload, the record's
bit-12 keyframe flag, the 24-byte parameter-set prefix on the first record whatever its stream, and no
timestamps. Against `ffprobe -fflags +noparse+nofillin` (FFmpeg n9.1) on `ak000073.sdr2` from FFmpeg
trac ticket 3099, all 2,132 records (442 audio, 1,690 video) agree in order, stream, size, keyframe
flag and MD5. With the parser enabled FFmpeg marks every PCM packet and the H.264 access units it
finds as keys, which is its own inference and not stored in the file. The 1,690 pictures this package
decodes from the recording equal FFmpeg's. The recording ends in a 506-byte block whose record size
reads 48; FFmpeg's demuxer stops there, and so does this one. The writer fills only the fields the
reader interprets and zeroes the other 40 of the 52 record-header bytes, since nothing states what
the recorder keeps there. FFmpeg decodes what it writes: remuxing `ak000073.sdr2` through this reader
and writer gives a file whose FFmpeg `framemd5` (all 442 sound and 1,690 picture frames) equals the
original's, and which differs from it only in those zeroed header bytes and the missing closing block.

## Playdate Video (PDV) container

Rung 1: the LGPL-2.1-or-later [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/pdvdec.c) and [muxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/pdvenc.c), supplemented by [Dave Hayden's format clarification](https://devforum.play.date/t/video-encoder-work-in-progress-mac-only/1390/15). The [wire specification](Formats/Pdv/SPEC.md) describes the 28-byte header, 30-bit offsets, frame types, and the index gap emitted by FFmpeg. The constructed fixtures exercise all three frame types, malformed indexes, timing and packet-copy round trips. The FFmpeg oracle tests compare I/P output against two known packed monochrome frames, and hold the reader to ffprobe (packet bytes, key flags, timing) on a 30-frame clip FFmpeg's own PDV encoder and muxer wrote, whose remux through this writer FFmpeg decodes to identical pictures. FFmpeg cannot decode combined type 3; no Playdate-made corpus or hardware measurement has been performed. Codec support is tracked in #1346.

## PlayStation Portable PMP

Rung 1: packet framing and codec mapping from FFmpeg `libavformat/pmpdec.c` (LGPL-2.1-or-later, Reimar Döffinger, 2011); cross-checked against the MultimediaWiki PMP page and the original PMP Mod GPL header definitions (wire facts only). No new dependencies. Constructed groups exercise index, audio tracks, empty slots, delays, truncation and timestamp-based grouping of new interleaved streams. The two public PMP files (samples.ffmpeg.org `playstation/psp/`: Dolby_Rain_Logo.pmp, LG_Demo.pmp; MPEG-4 Part 2 + MP3) demux to packets byte-identical to FFmpeg's (ffprobe MD5 per packet, every stream), and remux through the writer to files that demux identically again; the registry's container oracle has FFmpeg decode the writer's output. PCM/RGB comparisons and PSP playback are unverified; FFmpeg itself warns that AAC support is incomplete.

## 📜 License

LGPL-3.0-or-later.
## Phantom Cine (#1562)
Container implementation follows Vision Research Cine File Format release 705 and FFmpeg's LGPL-2.1-or-later `libavformat/cinedec.c`. See [SPEC.md](Formats/Cine/SPEC.md) and the adjacent third-party notice. Synthetic tests cover version 0/1 indexes, annotations, exposure tags, truncation and 8/16-bit raw packet copy. `EncoderOracleTests.PhantomCineWriterPreservesNativeSamples` compares new mono and Bayer clips against FFmpeg in native pixel formats. The test is not evidence of a successful run until CI executes it; real-camera corpus measurements and viewer validation remain outstanding.
Raw pixel handling additionally uses the vendor P10 linearization table (release 705, appendix 1), with the numeric transcription and P12L packing checked against LGPL-3.0 pycine. CFA uses the shared native Cfa16 representation. No proprietary LEAD codec is claimed. Packed sample and viewer tests are included, but not yet run.
Set `CINE_SAMPLES` to the complete camera recordings in the FFmpeg sample corpus (leave the explicitly truncated samples out). `CineRealSampleOracleTests` compares stream geometry, time base, frame count, packet flags, timestamps and SHA-256 payload hashes with ffprobe, and packet-copy preservation of annotations and camera timing tags. FFprobe does not expose the original Cine trigger TIME64 or exposure tags, so these are checked through lossless remux, not claimed as externally measured. The test is opt-in and has not run yet.
Independent header-layout experiment (not a compiled C# test): FFmpeg 7.1.5 accepted equivalent generated 32×16, three-frame Cine files for gray8, gray16le, GBRG8 and RGGB16LE and returned every native byte unchanged. It refused CFA values 5 and 6; FFmpeg n8.0 supports those two phases, so their oracle tests are inconclusive on recognized older releases. The real-file harness now compares every unpacked frame in its native pixel format and includes an opt-in FATE packet checksum (0x8555ed33, FFmpeg tests/ref/fate/cine-demux, initial Adler-32 value 1). The FATE sample could not be downloaded; the FATE and full real-file tests have not yet been executed.
### Canon Cinema RAW Light container (CRM)
Initial demuxing uses the existing MP4 sample-table walk. Rung 1 references: MIT/Apache-2.0 crm-container and LGPL MOV demuxer; no upstream implementation copied. C200 structural values are captured in [CRM-SPEC.md](CRM-SPEC.md), including the CNCV discriminator, co64 and PCM stsz=1 correction. Synthetic tests only; real-file ffprobe comparison, RMF, large-file registry access and Canon SDK validation remain open. No writer is advertised.
The typed CRM file reader now seeks with absolute co64 offsets rather than loading mdat; the synthetic sparse-file test covers a sample beyond 2 GiB. Registry/viewer byte-array access is still limited.
CMP1 and CDI1/IAD1 fields are read at their documented offsets; the raw CMT child payloads remain available verbatim. The opt-in CRM_SAMPLES ffprobe test compares packet SHA-256 and timestamps, including PCM regrouping, but no original corpus has been supplied yet.

Typed CRM random access resolves the requested chunk and timing runs, reading only the requested payload. The sparse-file and damaged-earlier-chunk tests distinguish actual indexed access from skipping packets in an enumeration.

### Blackmagic RAW container

Container-only support reuses the MOV atom and sample-table reader. The April 2025 FFmpeg MOV demux proposal identifies brxq, brhq, brst, brlt, brvl and brvm; additional issue-listed identifiers are accepted provisionally without assigning compression profiles. The three-letter brp spelling is not recognised without evidence of the missing fourth byte. Movie-level QuickTime keys/ilst metadata retains original typed and localised bytes; UTF-8 text is exposed in the standard metadata model. No external implementation code was copied. Vendor sample downloads are identified but not measured; constructed fixtures test packet bytes and timing only. No BRAW writer or sensor decoder is claimed. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Braw/FORMAT.md).

## Amuse Graphics Movie (AGM0–AGM7)

Source: FFmpeg's LGPL-2.1-or-later AGM decoder (Paul B Mahol) and JPEG Annex K quantization tables. See [the packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Agm/SPEC.md) and attribution beside the implementation. The existing integer simple IDCT and zigzag scan are reused. The legacy AGM0/AGM1 Huffman wrapper has no implementation in the reference and is refused. AGM4 is written as independent lossless BGR24 key pictures. Constructed vectors cover raw, DCT bias, cropping, inter reference state and invalid input; the encoder oracle compares AVI-decoded BGR bytes with FFmpeg. Vendor-produced corpus and full variant interoperability remain unmeasured.


### Little Big Adventure FLA (container)

Rung 2: original Adeline GPL-2.0 engine and ScummVM GPL-3.0 playback establish the wire fields; no implementation code reused. [Specification and provenance](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Fla/SPEC.md). Constructed packet tests cover timing, unknown events, malformed framing and byte-exact remux. Constructed indexed picture tests cover palette updates, raw copy, black, byte-run and line delta, and malformed operations. The opt-in EncoderOracleTests FLA case invokes na_game_tool 0.6.0 (NIHAV_GAME_TOOL) and ffmpeg on constructed data; it has not been run. A viewer test covers opening, stepping, empty hold frames, packet-copy saving and AVI conversion. Real files, external sound, actual viewer playback and performance have not been verified.

## Panasonic WJ-RT416 DVR (RT4) recovery

Rungs 3/4: [Panasonic operating instructions](https://www.manualslib.com/manual/761391/Panasonic-Wj-Rt416.html), [MultimediaWiki RT4](https://wiki.multimedia.cx/index.php/RT4), and ISO/IEC 14496-2 clause 6.2. No native demuxer or public sample was found. The existing MPEG-4 elementary reader supplies VOL geometry and VOP boundaries. The conformance test wraps a generated elementary stream in a deliberately synthetic opaque prefix, recovers the original bytes and asks FFmpeg to decode three frames. It does not validate any vendor bytes. No external code is reused, no RT4 writer is offered, and real-file interoperability and metadata remain unverified. See [the recovery contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Rt4/SPEC.md).

## NuppelVideo RTJPEG

The native packet and block syntax is specified in [RTJPEG.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Nuv/RTJPEG.md). The LGPL-2.1-or-later FFmpeg NUV and RTJPEG sources by Reimar Doeffinger informed the decoder; the attribution is kept with the code. The writer uses the repository's managed DCT and LZO1X helpers and emits raw, RTJPEG, LZO RTJPEG or LZO raw packets. The container writer emits native video-only NuppelVideo, not the full MythTV container feature set.

Constructed unit vectors exercise quantizer changes, repeated blocks, all four compression modes, and MythTV geometry updates. EncoderOracleTests exercises native YUV420 output with FFmpeg. Set `NUV_SAMPLES` to a directory of original RTJPEG recordings to run the explicit real-sample comparison against FFmpeg, including `Today.nuv`, `mythtvexample.nuv` and `rtjpeg_frameheader.nuv` where available. Neither the real-sample run nor bit-exact integer IDCT agreement has been established; the oracle ledger consequently says `none`.


### MSN TCP webcam stream

Rung 1: Ramiro Polla's LGPL-2.1-or-later [FFmpeg demuxer](https://ffmpeg.org/doxygen/trunk/msnwc__tcp_8c_source.html)
defines the 24-byte record framing, ML20 tag and millisecond clock. See
[the framing specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/MsnwcTcp/SPEC.md).
The [public ML20 corpus](https://samples.ffmpeg.org/V-codecs/ML20/) includes four CAM recordings.
Synthetic vectors cover both dimensions, timestamps, flag bits and damaged headers. The
optional ffprobe comparison uses packet size, timing, flags and payload hashes; results have not
yet been measured against the corpus. No muxer or codec decoder is claimed, and a valid header
cannot reveal corruption inside its payload. The generated API reference is sourced from the
reader's XML documentation.

## Mobotix MxPEG clip (MXG)

Rung 1: FFmpeg `libavformat/mxg.c` (Anatoly Nenashev, LGPL-2.1-or-later) and the original [Mobotix frame](https://developer.mobotix.com/docs/mxpeg_frame.html), [MXF](https://developer.mobotix.com/docs/mxf.html) and [audio](https://developer.mobotix.com/docs/audio.html) specifications. FFmpeg FATE lists [m1.mxg](https://fate-suite.ffmpeg.org/mxpeg/m1.mxg); set `MXG_SAMPLES` to a directory of clips to compare with ffprobe. Constructed packet fixtures cover timestamps, marker stuffing, recovery and payload boundaries. No real-file measurements or successful oracle execution claimed yet. Writing is excluded by the issue's explicit read-only scope.

## Mobiclip MOFLEX container

Rung 1: FFmpeg `libavformat/moflex.c` (LGPL-2.1-or-later); endpoint framing and timing corroborated by mobipeg and MoLiveDemux. See `Formats/Moflex/SPEC.md` and the adjacent attribution. Handcrafted stereo/audio/timeline and truncated packet fixtures exercise demuxing, with a fragmented PCM packet-copy round-trip. FFmpeg sample corpus: https://samples.ffmpeg.org/game-formats/moflex/ (B7.moflex). Real-file packet, decoded video/audio, hardware and index seeking comparisons have not yet been run; no writer oracle is claimed.

## Mobotix MxPEG (`mxpeg`)

Rung 1: the packet grammar, reference handling and mask order follow FFmpeg's `libavcodec/mxpegdec.c` (2011 Anatoly Nenashev, LGPL-2.1-or-later) and `mjpegdec.c`; the JPEG transform, quantisation, tables and encoder are shared with the managed image package. A scan updates spatial samples, not previously quantised coefficients, so a new quantisation table cannot change a skipped tile. The encoder compares quantised blocks and refreshes the picture at least every 30 frames. Its quality 85 is a fixed lossy setting. The decoder bounds the picture to 64 Mi pixels and refuses non-baseline/non-4:2:0 scans and incomplete entropy. Partial startup pictures are withheld until their tile coverage is complete. Native MXG framing, audio and timestamps belong to #1465. Constructed grayscale key/delta/repeat/edge-size/malformed tests and an FFmpeg native planar comparison (up to three sample levels for IDCT rounding) are provided; no external results have yet been measured. The FATE `mxpeg/m1.mxg` sample and native YUV comparison results remain unverified. See [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Mxpeg.md).


### MidiVid VQ (MVDV)

Rung 1: decoder adapted from FFmpeg `libavcodec/midivid.c` (Paul B Mahol, LGPL-2.1-or-later). Native YUV444, raw and LZSS packets, 8/9-bit indices and inter update maps. Original deterministic encoder, 256-vector dictionary; writes raw or LZSS packets and inter updates when smaller, with a key frame at least every thirtieth picture. Exact for native frames with at most 256 distinct vectors; otherwise nearest squared-error vector in the retained dictionary. No separate Huffman mode is established for MVDV. Oracle tests added; corpus, speed and output size measurements pending. See `Codecs/MVDV.md`.


### Miro VideoXL (VIXL)

See [the bitstream specification](Codecs/VideoXL.md). Rung 1: FFmpeg xl.c (Konstantin Shishkov, LGPL-2.1-or-later); the writer independently inverts the decoder's differential coding. The native sample error bound of 35 was derived by exhaustive enumeration of all predictor and target values. Constructed packet tests and an AVI/FFmpeg yuv411p comparison are included; no real corpus or external writer verification has yet been run.


### MIME multipart JPEG (MpJpeg)

Sourcing rung 1: [FFmpeg mpjpeg demuxer](https://ffmpeg.org/doxygen/trunk/mpjpegdec_8c_source.html) and [muxer](https://ffmpeg.org/doxygen/trunk/mpjpeg_8c_source.html), LGPL-2.1-or-later, establish the JPEG MIME type, optional Content-Length, 1/25 time base and CRLF framing. [RFC 2046 §5.1.1](https://www.rfc-editor.org/rfc/rfc2046#section-5.1.1) specifies delimiters. Implementation uses the existing JPEG marker walker and independently written MIME parsing; no external implementation code or dependencies copied. Tests construct camera-style multipart bodies and exercise packet-copy round trips, damage recovery and the FFmpeg reader. No camera corpus or executed external comparison yet; the writer does not claim verification. See the format SPEC.md for scope and refusals.

## Mimic (ML20 / LM20)

Rung 1: FFmpeg `libavcodec/mimic.c` (LGPL-2.1-or-later), with attribution beside the codec. The integer IDCT and forward DCT are existing package primitives. The writer emits 8-bit YUV 4:2:0 at the two legal resolutions, using quality 8000, periodic intra refresh and skip-only repeat frames. See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Mimic/SPEC.md). Synthetic unit, viewer remux and external AVI tests are provided. The sample oracle is opt-in: set MIMIC_SAMPLES to the four .cam files from https://samples.ffmpeg.org/V-codecs/ML20/ and run MimicRealSampleOracleTests. The explicit FATE test embeds all 76 published framecrc values from FFmpeg tests/ref/fate/mimic (simple IDCT, Adler-32 initialised to zero) and does not require FFmpeg installed. No passing measurements against the FATE/sample corpus or encoder throughput have yet been recorded.

## LEAD MCMW 2.0 (LCW2)

Rung 2 (LEAD's `LCMW2.dll` run as a black box under Wine and read for constants, no code taken) and
rung 3 (ITU-T T.800). Packets are headerless JPEG 2000 tile-parts coded by the repository's own
JPEG 2000 codec; the 60-byte block after the BITMAPINFOHEADER is turned into the main header. See the
[stream specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Lcw2/LCW2.md).
Unit tests carry two vendor-captured packets with the vendor decoder's output. No performance
numbers are claimed.

## KUX (Youku) — FLV envelope demux

Rung 1: [FFmpeg's KUX demuxer introduction](https://ffmpeg.org/pipermail/ffmpeg-cvslog/2019-April/117359.html), Swaraj Hota, commit `208ae228fa129041dc6671dcc45c025a11bf2cc6` (LGPL-2.1-or-later). Its five-byte probe and absolute FLV header offset are the format facts used here; the existing managed FLV parser handles the packets. No third-party package or C source is needed. The upstream change explicitly skips encrypted metadata at `0xE00004`; this reader does likewise. The original issue report (FFmpeg #4519) could not be accessed, and no redistributable real KUX fixture was found.

The synthetic unit fixtures wrap interleaved AVC/AAC tags, test composition offsets, codec configuration, data ownership and a 4096-byte erased block. The external-tool fixture wraps an FFmpeg-generated FLV clip and compares packet stream, timestamp, size and key flags with `ffprobe -f kux`. The viewer fixture opens and steps a wrapped lossless Flash Screen Video clip, and remuxes it to ordinary FLV. These comparisons are tests, not measured results until executed. No genuine Youku playback or encrypted metadata interpretation is claimed. KUX has no writer under issue #1449's read-only scope; no writer oracle attribute applies. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Kux/FORMAT.md).

- **IFV CCTV DVR (`Ifv`)**: sourcing rung 1, FFmpeg `libavformat/ifv.c` (LGPL-2.1-or-later, copyright 2019 Swaraj Hota). Indexed H.264 and optional GRAW mono PCM, millisecond PTS, zero-copy packets. Constructed index tests, an executable FFmpeg packet-copy/decode comparison and a Viewer playback/conversion test. Their results and real DVR packet comparisons remain unverified. The linked camera-dvr directory does not list IFV recordings; the upstream demuxer announcement references FFmpeg ticket 2956, which is currently inaccessible. No muxer by issue scope. See `Formats/Ifv/SPEC.md`.

### ImagePower Motion JPEG 2000 (IPJ2)

FFmpeg RIFF and MPlayer identify IPJ2 as JPEG 2000; the implementation reuses the existing managed T.800 image codec. The vendor DLL is archived but has not been run. The independent FFmpeg AVI raster comparison is scripted in `EncoderOracleTests`; no measured result is claimed yet. See [the bounded packet profile](Codecs/IPJ2.md) for provenance and refusals.

## Emblaze EV2 (`Emblaze`, `.ev2`) container

Sourcing rung 4: independent implementation of the [MultimediaWiki layout](https://wiki.multimedia.cx/index.php?title=Emblaze&oldid=15537); no compatible demuxer source located. The [archive](https://samples.ffmpeg.org/internets/emblaze/) lists EV2 files and original playback binaries, but binary retrieval was unavailable. Constructed packet tests cover timing, flags, alternating streams, detection and bounds. No real-file or FFmpeg comparison was performed. EV2 output is intentionally unsupported per issue #1436. See [format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Emblaze/FORMAT.md).

## Dahua DAV (DHAV)

Read-only demux, sourcing rung 1: [FFmpeg `dhav.c`](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/dhav.c), LGPL-2.1-or-later, copyright 2018 Paul B Mahol. See the [wire specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Dhav/SPEC.md) for record, extension and timing semantics and refusals. Tests construct interleaved records, counter repeats, channel separation, unknown codec IDs, corrupt lengths and footers, a preamble and a truncated tail. No real recording, external oracle run or viewer result has been measured yet. No muxer is claimed.



### Dwarf Fortress CMV / CCMV

Sourcing rung 1: [Ben Lubar's MIT df2014 CMV reader](https://github.com/BenLubar/df2014/tree/master/cmv), with [MultimediaWiki](https://wiki.multimedia.cx/index.php/Bay_12_CMV) and [DF wiki](https://dwarffortresswiki.org/index.php/CMV) for the wrapper and version notes. The specification is in `Formats/DwarfCmv/SPEC.md`. Synthetic wire-layout tests exercise both wrappers, clocks, sound headers and plane order. Captured oracle: Go 1.23.2 executed the upstream `cmv/reader.go`, `cmv/compression.go` and `cp437/cp437.go` from revision `a0f82c11e11636a6116051cf6c79675b51845874` (all three Git blob hashes checked), with a small harness writing the documented headers, a shim for termbox's public colour constants only, and the upstream `NewCompression1Writer` emitting one chunk per grid. Go's standard zlib generated CCMV wrappers. The reference reader returned 2×2 cells at 30 ms, two grids in row-major order A,C,B,D and E,G,F,H, and v10001 sound `bell` at frame 1/channel 0. `CapturedGoReferenceGridsAndSoundHeader` stores those bytes and expected EGA colours, checks metadata and packet times, and remuxes them. Go's reader does not support 10005; real game recordings, pixel comparisons against an original tileset, and an external reader consuming actual managed-muxer output remain unverified. `[VerifiedBy(ConformanceOracle.None)]` is retained for the writer; no FFmpeg or other writer-conformance claim is made. Default rendering uses the existing CP437 bitmap font resampled to 8×12, not an original DF tileset.

## Ecco the Dolphin LMS (#1250)

Sourcing rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/LMS) gives block offsets; the [NihAV author's description](https://codecs.multimedia.cx/category/game-video/page/2/) establishes geometry. No compatible source found. The GPL-3.0 [game tool](https://nihav.org/game_tool.html) is an oracle only; no code was copied. Two public samples (`live1.lms`, `live2.lms`) are indexed at https://samples.mplayerhq.hu/game-formats/segacd/ecco-lms/. Constructed tests cover exact packet-copy framing, tile positions, extension-only probing and partial groups. No oracle output captured; sample depth, clock, actual palette and any PC variant are not established. The optional writer oracle test compares RGB24 when the tool is installed. No independent measurement is claimed.

### DXA (Feeble Files / ScummVM)

Header, packetisation and split-stream blocks follow FFmpeg's LGPL-2.1-or-later [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/dxa.c) and [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/dxa.c) (sourcing rung 1). The old inline method 12 wire layout and omitted sound marker were established from ScummVM's GPL decoder without copying its code. The writer copies coded frames, including unknown methods, and retains the WAVE envelope. The encoder emits type 2 zlib pictures with complete RGB palettes, using ColorQuantizer. No independent execution or sample corpus measurements have yet been recorded. Constructed packet, block, palette and viewer tests and an FFmpeg RGB24 comparison are provided; real sample packet/PCM comparison and external execution remain pending. See the [wire contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Dxa/SPEC.md).

### Eidos Escape 122

The initial implementation was derived independently from MultimediaWiki's Escape 122 description, then corrected against the public behavior of [NihAV's AGPL-3.0 decoder and packetiser](https://github.com/chiririll/nihav/blob/eda2fb2ffb58391a4a7b0bd24d97b260e0401309/nihav-acorn/src/codecs/escape.rs) (sourcing rung 2, no implementation code copied). The wiki's two-length frame header and BGR palette description disagree with NihAV's actual 0x116 marker, inclusive length and RGB24 palette. The decoder uses the existing little-endian bit reader and RPL frame-length splitter. The six published NihAV INTROSND.RPL frame hashes are independent expected data; the real file could not be downloaded here, so no successful measurement is claimed. Constructed NUnit cases cover both BTC passes, skip tiers, repeat frames, palette updates, malformed data, dimensions and mutations. Read-only per #1251. No external dependencies added.

### Factor 5 VID1 container

Read-only chunk demux, from the independently derived [wire specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/vid1-container-spec.md). Rung 2: librempeg's GPL-3.0-or-later `vid1.c` provides field offsets and framing, with the ISC vgmstream audio reader as rung 1 partial corroboration; no source is copied. The preservation project and MultimediaWiki establish the proprietary video codec identity, so its packets are not advertised as MPEG-2. Constructed fixtures exercise stream geometry, both byte orders, packet boundaries, PCM timestamps, DSP coefficients, Vorbis packet lengths, and bounds errors. No real sample, executable oracle comparison, pixel decode, DSP sample comparison, or performance measurement has been obtained. VID1 writing is out of scope per the issue's read-only clause.

## Entertainment Software Partners RL2 container

Rung 1: [FFmpeg RL2 demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/rl2.c), copyright 2008 Sascha Sommer, LGPL-2.1-or-later; corroborated by [MultimediaWiki](https://wiki.multimedia.cx/index.php/RL2). RLV2/RLV3 packet copy, fixed palette and optional background configuration, and PCM timing follow the [container contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Rl2/SPEC.md). Constructed fixtures test packet and metadata preservation; the FFmpeg RGB24 test is provided but not yet measured. Set RL2_SAMPLES to the complete recordings directory to exercise ffprobe stream and packet hashes, RGB24 frame hashes and PCM hashes before and after remux. Those corpus tests and viewer playback/transcode remain unverified. The separate RL2 picture codec is tracked in #1365; no independent palette update chunks are documented.

### Makh-Shevet SMA container

Sourcing rung 4: [MultimediaWiki SMA](https://wiki.multimedia.cx/index.php?title=SMA&oldid=15840) and [December 2024 research notes](https://codecs.multimedia.cx/2024/12/). Related unlicensed PHP research corroborates little-endian header offsets but is not a conformance oracle; no implementation code was reused. The [format contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Sma/SPEC.md) describes the framing and the limits of the evidence. Constructed packet fixtures cover all three documented frame-mode families and malformed tables; no real-file comparison, independent decode, timing measurement or performance measurement has been performed. The reader keeps packet slices over the original buffer, with no count-sized allocation. No writer is provided (issue #1318 explicitly specifies read-only). Pixel decoding, external palette/background binding and viewer playback remain unverified and unsupported.

## EVA animation (T. Yamamoto)

EVA3, EVA4 and EVA5 packet framing and two-bit picture decoding are independently implemented from the [MultimediaWiki EVA description](https://wiki.multimedia.cx/index.php/EVA) (sourcing rung 4; no external code copied). The [S.U.P.E.R. archive](https://casio.ledudu.com/HPLX/super2.html) lists the original EVA5FMT document, player and films, but the ZIP was not retrievable. Hand-authored fixtures exercise raw packets, the four RLE commands, skipped bytes and interleaved audio; they are not external conformance measurements. Read-only; no oracle or muxer. Non-two-bit picture depths, non-byte-aligned rows and audio decoding are unsupported. Byte order, palette, raster ordering and delta initialisation remain to be verified. See [the format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Eva/eva-format.md).


### Manic Karts AMF Video

See [AMF wire specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/amf-format.md). Independent implementation of the documented format (rung 4); NihAV is GPL-3.0 and is an oracle candidate only. No external code was copied. Constructed tests cover palette changes, delta RLE, PCM records, opaque records, BMP trailer and truncation. No independent output comparison or performance measurement has been performed. Nominal 10 fps and 11025 Hz clocks, palette initial state, and real-file compatibility remain unverified. No picture encoder or seek index; packet-copy mux only.

## Magic Lantern DIFF (Amiga)

The [framing specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/magic-lantern-diff-spec.md) records the MultimediaWiki evidence and the unavailable GPL-3.0 na_eofdec oracle. Synthetic fixtures exercise only signature, chunk boundaries, palette ordering and truncation. No RGB output, timing, dimensions, index, mux or real-file interoperability has been verified. No external code is reused.

## ATI VCR1

Rung 1: FFmpeg vcr1.c (LGPL-2.1-or-later); [packet specification](Codecs/Vcr1.md). Native planar 4:1:0; constructed packet vectors and bounded luma round trip, AVI and independent FFmpeg comparison tests. No real-sample or external-tool measurement has been completed yet.


### Auravision Aura 2

Rung 1: FFmpeg `libavcodec/aura.c` (LGPL-2.1-or-later). Its per-packet signed table at offset 16, row seeds and modulo-256 reconstruction define the native planar output. The uniform-grid writer bounds native sample error by 15; the AVI oracle fixture compares three grid-aligned frames exactly. No executed oracle result or real-file measurement is claimed. Both AVI samples listed at https://samples.ffmpeg.org/V-codecs/AUR2/ are named in the frame-exact corpus fixture. Download them into a directory named by the AUR2_SAMPLES environment variable and run Aura2VideoTests.PublishedCorpusMatchesFFmpeg with FFmpeg installed. The encoder oracle also checks the same packets after a Matroska VfW remux. Viewer tests exercise conversion from/to YUY2, seeking, and AVI-to-Matroska packet copy. These tests are written but not yet measured.


### Auravision AURA

Specification for #1425. Sources: [Auravision](https://wiki.multimedia.cx/index.php/Auravision)
and FFmpeg's [cyuv.c](https://ffmpeg.org/doxygen/trunk/cyuv_8c_source.html)
(LGPL-2.1-or-later, Mike Melanson, rung 1). The latter also resolves the raw
packet shape and modulo arithmetic. AURA differs from CYUV in table offsets,
not nibble order. AUR2 is a separate codec.

* AVI FourCC AURA (case insensitive), 8-bit components, width divisible by four,
  positive height. Every nonempty packet is independently decodable.
* Coded packet: 48-byte header, conventionally beginning with ASCII YUV411;
  bytes 16–31 are signed luma differences, 32–47 shared Cb/Cr differences.
  Tables are per **frame**, not per row. Exactly three bytes per four pixels,
  rows top-down. At the start of each row the first byte's high/low nibbles
  seed Cb/Y0, and the second byte's high nibble seeds Cr (shift left four).
  Other nibbles are delta indices: second byte low is Y1, third byte low
  is Y2, third byte high is Y3. Subsequent groups use the first and second
  high nibbles for Cb and Cr differences, first low for Y0; remaining order
  unchanged. Each addition wraps modulo 256.
* The reference decoder also accepts an exactly width × height × 2 byte
  packet of bottom-up UYVY, without tables. No other lengths are valid.
  Display conversion follows the existing CYUV BT.601 RGB24 path.
* Encoder policy: write coded 4:1:1, with both delta tables containing
  multiples of 16 modulo 256. Quantise each plane sample to the nearest
  multiple of 16 in [0,240], ties upward. The maximum absolute error is 15
  on the 4:1:1 grid, before RGB conversion and excluding chroma resampling.
  This is an independently chosen quantisation policy, not a vendor
  encoder reconstruction. No inter-frame prediction.
* Given two rows with different seeds and nonidentical luma/chroma tables,
  when decoded, then each row starts independently and every sample follows
  its own table. Given an encoded frame, when FFmpeg reads its AVI packet,
  then its planar samples equal the expected quantised samples. Given bad
  dimensions or packet sizes, refuse by name. Empty packets produce no new
  picture; container-level repeat handling remains separate.

Container mapping: AVI uses the AURA bitmap compression FourCC. Matroska uses the existing
V_MS/VFW/FOURCC fallback with that same BITMAPINFOHEADER. No AURA-specific QuickTime
sample-entry mapping is documented; no MOV/MP4 writer mapping is claimed.
The AVI and Matroska tests compare three independently quantised pictures, including
changing chroma and wrapped differences, against FFmpeg's native planar output.

Corpus locations: [AURA samples](https://samples.ffmpeg.org/V-codecs/AURA/)
and [FATE](https://fate-suite.ffmpeg.org/auravision/). Real sample comparison,
encoder interoperability and performance measurements are not yet executed.

## ARRIRAW / ARRIRAW HDE

Sourcing rung 3: SMPTE [RDD 30](https://pub.smpte.org/pub/rdd30/rdd30-2014.pdf), [RDD 51](https://pub.smpte.org/pub/rdd51/rdd51-2020.pdf) and [RDD 54](https://pub.smpte.org/latest/rdd54/rdd54-2022.pdf). No compatible source implementation was located; the code is independent and uses no SDK. The original sensor code values (Cfa16, right justified) are preserved for 12-bit ordinary/reverse packing, 13-bit packing and four-plane HDE version 1. The HDE reader validates the seven disclosed row parity masks, both row orderings, group boundaries and the raw, equal-width and reordered differential modes. RDD 51 Table 8 literally omits indicators 16–28; those and reserved 172–255 are refused. RDD 54 equation (1) is exposed as integer linearization, not as a camera colour renderer. The registry accepts the legacy 12-bit AR12 (also ARRI) / ARRIRAW and AH12 / ARRIRAW HDE stream contracts of #1555; RDD 54 MXF dispatch also accepts AR12, AR1R, AR13, AH12 and AH13 with their matching UL and precision. Packed MXF requires the Table 4 CFA UL from the demuxer; HDE can infer its CFA from plane IDs. Other elementary payloads require explicit geometry/phase and wrapper removal. The packed elementary encoder writes only existing CFA codes (all three packing modes); the registered encoder uses the legacy 12-bit contract. No camera-file writer or HDE encoder is provided: the RDDs reserve ARRIRAW file creation or exclude HDE encoding, and the encoder-ID assignment is not public.

Validation: synthetic specification-derived encode/decode vectors cover word boundaries, high bits, CFA phases, parity, predictor carry, row orders, reserved indicators and truncation. No camera corpus was downloaded and no independent ART/Codex comparison is claimed. The [vendor footage](https://www.arri.com/en/learn/camera-systems/camera-sample-footage-reference-image) lists paired RAW/HDE clips. Explicit RDD 31 calibrated demosaic and LogC3 (all eleven documented EIs) and ARRI LogC4 transfer functions are implemented; the ALEV 4 path needs a caller-supplied sensor-to-scene AWG4 matrix. Automatic camera calibration, MXF CFA/padding metadata, ARX wrapper and Viewer integration remain open; see [the codec specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Arriraw/SPEC.md).


## ARRIRAW legacy frame container (#1555)

RDD 30:2014 is the normative source (sourcing rung 3); no compatible reusable parser was found. GPL TestDisk corroborates the magic only; no code was copied. Tests construct synthetic headers and opaque payloads; neither real sample parity nor ART output has been measured. RDD 54 Tables 2 and 3 supply MXF coding identification and the picture-start padding rule; synthetic tests exercise those boundaries. RDD 55 Annexes A/B identify supplemental data; tables 28–33 define position/orientation, lens configuration and frame capture metadata; Annex B also defines the optional ten-byte creation timestamp. Synthetic universal-set fixtures cover metadata values, multiple sets and malformed lengths. The direct-HDE ARX profile is independently implemented from the CDXA header corroborated by telemetry-parser (MIT or Apache-2.0) and LunaApp (MIT), with RDD 51 bitstream framing checks and synthetic parity fixtures. Other ARX framing, static RDD 55 MXF metadata and system items, conformant remapping and codec work (#1556) remain gaps. Public ARI writing is disabled per RDD 30 creation restrictions. See `Formats/Arriraw/SPEC.md` for sources and verification plan.

## RED R3D (RED1 container)

Rung 1: FFmpeg `libavformat/r3d.c` (LGPL-2.1-or-later), converted packet layout, and RED's clip structure documentation. See [R3D specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/R3d/SPEC.md). Constructed tests cover exact packet bytes, timing, PCM geometry, index recovery, numbered parts, bounded clip metadata and early RED2 refusal. The RED1 directory offsets and tag IDs are factual data from ExifTool Red.pm; no GPL/Artistic-licensed implementation was copied. RED2 descriptor and index evidence from telemetry-parser (MIT OR Apache-2.0) is recorded in the specification, but coded-image and audio boundaries remain unverified. The ffprobe conformance test compares packet hashes and DTS for a constructed clip using an existing OpenJPEG fixture, or a real RED1 file supplied via R3D_ORACLE_SAMPLE. The tests have not yet been executed; no measured camera-file interoperability or performance result is claimed. No writer or REDCODE decoder is registered.

## Apple ProRes RAW (aprn, aprh)

Sourcing rung 1: FFmpeg's LGPL-2.1-or-later [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/prores_raw.c) and scalar IDCT. See [the frame specification](Codecs/ProResRaw/SPEC.md) and attribution notice. Native RGGB CFA16, versions 0/1, metadata and adaptive tile codebooks. Synthetic coefficient fixtures only; no independent comparison has been executed. Encoder absent because no verified writing process is available. Camera and viewer validation remain outstanding.



## RealNetworks IVR (`Ivr`, `.ivr`) container

Sourcing rung 1: FFmpeg `libavformat/rmdec.c` (LGPL-2.1-or-later), corroborated by the [MultimediaWiki layout](https://wiki.multimedia.cx/index.php/IVR). Reuses RealMedia codec descriptions and slice assembly. [Three public recordings](https://samples.mplayerhq.hu/real/ivr/) were located, but no real-file measurements have been executed. Constructed tests cover single-record and collection headers, single-description MLTI, property retention, packet copy, audio geometry, long slice numbers and truncation. An opt-in corpus test compares FFmpeg decoded RGB and PCM frame hashes of originals and packet-copied recordings (set IVR_SAMPLES to the downloaded sample directory). An FFmpeg fixture test is provided; the oracle column stays `none` until execution confirms compatibility. See [the format contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Ivr/README.md) for refusals.






### Adragon NXV watch video

Rung 4, independent implementation from the [MultimediaWiki NXV description](https://wiki.multimedia.cx/index.php?title=NXV&oldid=11519), corroborated by the [MP4 Watch reverse-engineering notes](https://www.improwis.com/projects/reveng_MP4_watch/). The 512-byte audio blocks and sequence-marked RGB565BE payloads are tested using constructed data; no upstream implementation was copied and no dependencies added. The full and half-resolution layouts have primary-colour and replication vectors. Version 3.0.2 is demuxed but its undocumented raster layout is refused by the decoder. The sample directory lists Bear.nxv; binary retrieval failed, so these are not measurements against real samples. Nominal frame rate uses the WAVE byte rate and documented audio-block interval when available. Raster orientation, exact timing, audio playback and the real sample remain unverified. No muxer or encoder is claimed, following the explicit read-only scope. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Nxv/FORMAT.md).


## MVR CCTV (#1471)

Sourcing rung 1: FFmpeg `libavformat/mvrdec.c` (Zhao Zhili, 2026, LGPL-2.1-or-later; blob `fe27f08f9bdd0f826c4e88f36a136f6893d932a8`). See [layout and behaviour](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Mvr/SPEC.md). The reader reuses the H.264 access-unit splitter for individual pictures; raw indexed GOP payloads are available separately. No native dependency. The linked camera-dvr directory does not list an MVR sample; tests use constructed indexes and GOPs. External ffprobe packet/timestamp and real-file playback comparisons remain unmeasured; the old ffmpeg in CI may lack MVR. No writer, since recorder-local header fields are undocumented and the issue specifies read-only support.


### MidiVid 3.0 (MV30)

Rung 1: FFmpeg's [mv30.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mv30.c) (Paul B Mahol, 2020, LGPL-2.1-or-later) and [aandcttab.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/aandcttab.c); corroborated by [MultimediaWiki](https://wiki.multimedia.cx/index.php/Midivid#MidiVid_3). See [SPEC.md](Codecs/Mv30/SPEC.md). The encoder reuses the MPEG forward DCT and writes adaptive block modes, differential DC and zero runs, with motion-only repeats and exact neighbouring macroblock matches mixed with intra-coded changes. No new dependencies. No measurements claimed yet: the constructed packet tests, AVI FFmpeg comparisons and viewer test are added but not executed; run the explicit real-sample comparison with MV30_SAMPLES pointing at the directory containing mv30.avi. FFmpeg's inter-mask calculation cannot cover some non-aligned dimensions; refuse those inter packets and write key pictures instead. Decoder dimensions capped at 8192; encoder field limits checked.

## Linux Media Labs MPEG-4 (`Lmlm4`, `.lmlm4`) container

Sourcing rung 1: FFmpeg's LGPL-2.1-or-later [lmlm4.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/lmlm4.c) (Ivo van Poorten, 2008), cross-checked against the [MultimediaWiki packet layout](https://wiki.multimedia.cx/index.php/LMLM4). The reader strips the eight-byte big-endian prefix and 512-byte alignment padding without copying the coded packet. The nominal video time base is 1001/30000; timestamps and indexes are absent. Tests construct records independently and exercise interleaving, separate channels, opaque mu-law/ADPCM audio, recovery, probe and size bounds. A generated MPEG-4 elementary stream is also wrapped by the test and compared with FFmpeg's decoding, with a separate Viewer playback/conversion test. Measured on FFmpeg's FATE sample `lmlm4/LMLM4_CIFat30fps.divx` against FFmpeg n9.1: all 1030 complete packets match the raw demux (stream, size, MD5, video key flags); the sample ends inside its last record, which FFmpeg returns flagged corrupt and this reader omits. Decoded pictures match FFmpeg's within 42.6 dB PSNR after RGB conversion (the MPEG-4 decoder outputs RGB). No muxer is claimed (issue #1452 explicitly specifies read-only).

## LEAD MCMP (`LEAD`)

Rung 1: Peter Ross's LGPL-2.1-or-later FFmpeg `leaddec.c`, `leaddata.h`, and JPEG tables, with the shared DV integer IDCT and MPEG forward DCT. See `Codecs/Lead/FORMAT.md` for the derived bitstream specification. The writer emits mode 0x2000, quantizer 1, with twenty opaque private bytes required by FFmpeg and no inter-frame state. Tests construct neutral packets for all seven modes and a progressive AVI oracle comparison with a gradient. No corpus measurements or successful external decode have yet been recorded; the writer's oracle remains `none` until measured.

FFmpeg's four [FATE sample files](https://fate-suite.ffmpeg.org/lead/) are available publicly. `LeadRealSampleOracleTests` compares each to the exact committed `framecrc` from FFmpeg's `tests/ref/fate/lead-yuv420p`, `lead-yuv420p-half`, `lead-yuv420p-zero` and `lead-yuv444p` references; set `LEAD_SAMPLES` to the downloaded files and run the explicit tests. `lead_0x0.avi` is 352x288 and uses the mode-zero layout, not zero stream dimensions. Viewer integration exercises an AVI conversion to LEAD, opening and seeking, and conversion to I420 using generated flat frames (no chroma information lost by subsampling).


### Infinity IMM5

Sourcing rung 1: FFmpeg `imm5.c`, copyright (c) 2019 Paul B Mahol, LGPL-2.1-or-later. See [IMM5 packet specification](Imm5-spec.md). Fixed-table and in-band AVC IDR writer tests compare native YUV420 samples against FFmpeg in AVI; real sample and hardware validation remain outstanding.

### IndigoVision 8000 (IV8)

Rung 1: FFmpeg `libavformat/iv8.c` (LGPL-2.1-or-later, Michael Niedermayer), with its `iv8-demux` FATE reference. See [the record layout and recovery policy](Formats/Iv8/SPEC.md). The reference fixture is `iv8/zzz-partial.mpg` (704x576, 90 kHz clock); an opt-in test checks the first 23 complete packets against the published FATE sizes, relative PTS, key flags and seed-zero Adler-32 checksums. Set IV8_FATE_SAMPLE to the downloaded fixture. The real-sample test and pixel comparisons have not been run here. Constructed fixtures exercise record framing and an external decode. No muxer is claimed, because no consumer or reference writer is documented.

## Infinity IMM4 (`IMM4`)

Sourcing rung 1: Paul B Mahol's LGPL-2.1-or-later [FFmpeg decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/imm4.c). The bitstream contract and attribution are in `Codecs/Imm4/`. The existing DV integer IDCT and planar image factory are reused. The reference predicts from the last key picture, without displacement vectors. AVI already passes its FourCC through. Synthetic coverage includes cropped DC blocks, a predicted DC residual and skip, repeat, missing reference and truncated data. Set `IMM4_SAMPLES` to a directory containing both AVI files from https://samples.ffmpeg.org/V-codecs/IMM4/ to run the real sample comparison; use native full-range `yuvj420p` to avoid range conversion. No sample-exact measurements or writer interoperability are claimed yet.

## IBM UltiMotion (ULTI)

Sourcing rung 1: FFmpeg's `ulti.c` and `ulti_cb.h` (Konstantin Shishkov, 2004, LGPL-2.1-or-later); the exact 4096-entry codebook and expansion tables are retained. The [format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/UltiMotion/SPEC.md) records the packet modes and reference chroma-plane ordering. The encoder writes independent solid and literal quadrants, with maximum native in-range errors of two luma and three chroma levels; it clamps out-of-range values. The AVI comparison in EncoderOracleTests checks all three native planes; the real-file test accepts the sample corpus through ULTI_SAMPLES. Neither measurement has been run yet, so the oracle column is none. Partial superblocks, reserved commands, invalid modifiers, overrun skips and truncated payloads are refused; geometry is capped at 64 megapixels to bound allocation.

### HXVS / HXVT IP camera recording

Sourcing rung 1: FFmpeg's LGPL-2.1-or-later `libavformat/hxvs.c` (Zhao Zhili,
2025); the wire layout and behavior are documented in
[FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Hxvs/FORMAT.md).
Synthetic tests cover both headers, packet boundaries, interleaved audio, timestamps,
key flags, index seeking, invalid offsets, and recovery after 4 KiB of damage.
No recorder writer is supported. The actual HXVT recording used by FFmpeg FATE
was inspected independently: all 36 video and 150 audio reference packet PTS,
sizes, Adler-32 checksums and key flags agree with the documented grouping rules.
The opt-in managed test uses HXVS_FATE_SAMPLE; execution and real-picture decode
remain unverified. A constructed AVC packet-copy FFmpeg test and a viewer open /
conversion test also exist.

### Duck TrueMotion 2.0 Real Time (TR20)

Rung 1: FFmpeg `libavcodec/truemotion2rt.c` (LGPL-2.1-or-later, Paul B Mahol; notice beside the code). The [packet specification](Codecs/TrueMotion/TR20.md) records the predictor, all three tables, corrections, edge policy and inverse encoder. There is no FFmpeg encoder. Native YUV410 samples are compared without RGB conversion in `TrueMotion2RtOracleTests`; the registry's `EncoderOracleTests` also checks writer acceptance. Set `TR20_SAMPLES` to the FATE duck directory and explicitly run the real-sample cases. No sample-backed or writer-oracle measurements have been obtained yet. The default writer chooses 4-bit full-scale deltas by nearest corrected sample and does not promise losslessness or a nontrivial universal error bound.


## Adobe HTTP Dynamic Streaming (HDS)

The F4M/F4F container implementation follows Adobe HDS 3.0, Adobe F4M 3.0 and the Adobe FLV 10.1 box/tag definitions. The compatible reference writer is FFmpeg `libavformat/hdsenc.c` (LGPL-2.1-or-later); the managed writer independently emits its named-access layout using the existing FLV writer. See `Formats/Hds/SPEC.md` and the adjacent third-party notice for provenance. Reader-only additions follow rung 3: FLV 10.1 §§2.11.1–2.11.2.2 (local/global AFRA and full/cumulative update tables), §§2.12.1–2.12.2.2 (movie/track fragment run validation), HDS 3.0 §§7.2–7.3 (fragment names and membership), §7.1 and Annex B.6 (AMF0 timed data), and FLV 10.1 E.4.2.1 (original audio headers).

The supported scope is local recorded named-access presentations and finite live snapshots, inline/external bootstraps and matching cumulative updates, quality-specific run tables, forward naming discontinuities, arbitrary non-negative starting fragment IDs and FLV-tag media data. Local and global AFRA offsets are translated to validated FLV tag boundaries for seeking within loaded media; a missing target or invalid offset falls back to scanning. Movie and track headers and sample runs are checked against their optional-field flags without trusting their sample counts for allocation. Timed AMF0 script packets, original audio headers and AAC configuration are retained without decoding; ordinary FLV behavior remains unchanged.

FFmpeg has an HDS muxer but no HDS demuxer. Its generated presentations serve as input fixtures: the audio/video oracle compares ffprobe descriptors and per-stream packet MD5, size, DTS, PTS and key flags against the source FLV; EncoderOracleTests independently extracts emitted mdat tags and requires a decoded frame from FFmpeg. For native F4M writer validation, the optional `Oracle_YtDlpReadsEveryWrittenNamedFragment` fixture uses [yt-dlp's independent F4M downloader](https://github.com/yt-dlp/yt-dlp/blob/master/yt_dlp/downloader/f4m.py) via local file URLs, compares all packets and requires an FFmpeg-decoded frame. Set `YTDLP` if yt-dlp is not on PATH. [CI run 49273774613](https://github.com/Hawkynt/PNGCrushCS/actions/runs/49273774613) at b57103e passed all four external checks with zero skips, using FFmpeg/ffprobe 8.0.1-3ubuntu2 and yt-dlp 2026.03.17. The native reader is therefore recorded in `[VerifiedBy(ConformanceOracle.YtDlp)]`; the registry-driven container oracle invokes the same executable fixture.

Native server-side hint construction (FLV 10.1 Annex C.5 modes 0–2) is not the FLV-compatible client fragment layout described by HDS 3.0 Annex C.1. Legacy range access is identified in FLV 10.1 §2.11.2, but the available F4M 3.0 specification §11.4 defines named access only; no range-address construction is assumed. Isolated bootstrap updates, live polling and DRM are outside the current implementation; backward/duplicate fragment IDs violate HDS 3.0 §7.3. A generated API reference refresh requires a built assembly. No throughput benchmark or archived third-party HDS sample corpus is claimed; the measured interoperability evidence is the generated reference corpus and native writer check above.

## Magic Lantern Video (MLV)

See [the wire specification](Formats/Mlv/SPEC.md). The LGPL-2.1-or-later FFmpeg MLV demuxer and raw decoder (rung 1) establish the v2.0 block layout and MSB-first samples in little-endian 16-bit words. GPL Magic Lantern headers were consulted for factual fields only. LJ92 uses the existing managed lossless JPEG implementation. Synthetic fixed packed vectors and an independent FFmpeg decode test are included; no external execution result is claimed yet. The FATE sample `mlv/M19-0333-cut.MLV` is available from the FATE suite, but real-camera samples (including LJ92 and split recordings) still need independent validation.

For a real packed Bayer corpus, set `MLV_SAMPLES` to the directory containing the primary MLV files and their numbered siblings, and run `MlvRealSampleTests.CameraPackedFramesMatchIndependentBayerDecode` with FFmpeg available. It compares up to 16 frames per recording, after the explicit right-justified-to-FFmpeg 16-bit replication. This opt-in test has not yet been executed against the FATE fixture.

The focused MLV conformance workflow downloads the FATE M19-0333-cut.MLV fixture outside the checkout, uses the installed FFmpeg/ffprobe as independent tools and compares packet SHA-256 and the published FATE Adler-32 (0x937f8af3). The ordinary tests remain offline. No successful workflow result is claimed until the job completes.

The first focused conformance run (49163826248, 0eaefe4) built successfully, downloaded the real FATE fixture, and passed 19/20 tests including FATE's independent packet checksum and the FFmpeg writer comparison. The only failure was the packed camera decode: the recorded raster is smaller than the original sensor pitch. The decoder now uses tightly packed recorded dimensions, as MLV App and FFmpeg do; the follow-up run must establish pixel parity.

The MLV writer carries `VerifiedBy(FFmpeg)` on the strength of the successful writer oracle in run 49163826248; its independent Bayer sample check is also called by `EncoderOracleTests` for the registry claim. The MLV App MIT liblj92 source at `bef76ea59d4bbb80c8bcf3a5b608abb238cf0497` is fetched and compiled as an external test oracle for 10/12/14-bit compressed sensor data, not a production dependency. Its result has not yet been measured.

Extended conformance run [49164494525](https://github.com/Hawkynt/PNGCrushCS/actions/runs/49164494525) at `1a68198`: build succeeded, 24/24 tests passed with no skips, including the independent pinned liblj92 10/12/14-bit cases and real FATE packed-camera pixel/packet parity. Full smoke at the same revision exposed a viewer test source-link omission: separate the toolkit-free pixel code into a partial ImageBridge file compiled by the viewer test project, without taking any native widget dependency.

## Elige Tu Muerte FX (provisional)

Rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Elige_Tu_Muerte_FX); GPL-3.0 [NihAV 0.6.0](https://nihav.org/game_tool.html) is the intended independent oracle, not copied code. The [fourteen original files](https://discmaster.textfiles.com/browse/12498/PCMania%20CD38_1.iso/anima/muere) are catalogued but were not retrieved. Synthetic packet tests only; no external measurements, no mask framing or picture codec yet. See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/EligeFx/SPEC.md).

## CPiA webcam video (CPIA)

Rung 1: FFmpeg cpia.c, copyright 2010 Hans de Goede, LGPL-2.1-or-later. The historical Linux CPiA driver supplies wire-format facts for 422, UYVY, ROI and decimation, not copied implementation code. See [specification](Codecs/Cpia.md) and [notice](Codecs/THIRD-PARTY-NOTICE.Cpia.txt). No public capture found. Constructed native-plane fixtures cover both byte orders and grids, literal rows, skips, decimation, malformed packets, seeking and repeat packets. Writer is literal 420 only. FFmpeg has no RIFF CPiA mapping; the explicit-input-decoder AVI test is pending CI, so no external oracle claim yet. FFmpeg refuses 422, UYVY and decimation. Hardware capture, camera metadata and timing, and performance remain unverified.

Cross-check: libv4lconvert's LGPL-2.1-or-later cpia1.c and the historical Linux driver agree that compressed odd-row literals are two luma samples and skip counts are even. FFmpeg's odd-row byte walk differs; it can interpret the second sample as an escape. The implementation follows the two camera readers; regression vectors include odd second samples and end-of-row skips, including 422 UYVY. This is source-level evidence, not an executed oracle comparison.

### Coktel Vision IMD (#1216)

Rung 2: ScummVM GPL-3.0-or-later playback behavior, with MultimediaWiki IMD as secondary documentation. Independent managed demux and indexed picture decoder; reused the existing LGPL-derived VMD LZSS implementation. no source translation. Synthetic header, PCM, packet, raw, sparse, scaled and LZ fixtures only; no real-file or external oracle results, muxing or performance measurements. Candidate samples: https://www.scummvm.org/demos/.

Follow-up: indexed FFFD commands now redirect the same picture, consume but suppress redirected audio, and reject cycles; export is bounded by the declared frame budget. Tests cover extended packet lengths, full and partial palettes, flow breaks, untrusted buffer hints, LZ back references and viewer conversion. Sample acquisition attempted from the official [Gobliins 2 DOS demo](https://downloads.scummvm.org/frs/demos/gob/gob2-dos-demo-en.zip) and [Goblins Quest 3 DOS demo](https://downloads.scummvm.org/frs/demos/gob/gob3-dos-demo-en.zip); both downloads failed in the available environment. No sample-derived assertions or oracle claims are made. To reproduce acquisition, download the archives, extract any STK/ITK resources using ScummVM tools' extract_gob_stk, and capture indexed picture and PCM outputs from ScummVM playback before comparing with the managed reader.

## Xanth PIC (#1218)

Container framing was derived at sourcing rung 2 from the GPL-2.0-or-later [Legend fork picture reader](https://github.com/dreammaster/scummvm/blob/legend/engines/legend/gfx/picture.cpp) and the [May 2024 reverse-engineering description](https://codecs.multimedia.cx/2024/05/all-of-legendary-animation-formats/). No GPL engine code or tables were copied. The [format specification](xanth-pic-format.md) records the observed 12-byte index, coordinate pairs, optional palette, and DCL picture boundaries. Tests construct records and check byte-exact packet copy and bounded rejection of invalid framing; these are not independently measured outputs. No real Xanth sample or runnable NihAV oracle was available, so picture composition, timing, audio and game playback remain unverified. No new dependencies are introduced. API reference regeneration requires the built assembly.

DCL picture payload support reuses [CompressionWorkbench's PKWARE DCL decoder](https://github.com/Hawkynt/CompressionWorkbench/tree/main/Compression.Core/Dictionary/PkwareDcl) (LGPL-3.0; derived from MIT StormLib, rung 1), adapted for allocation-free validation and bounded span output without a project cycle. The independent zlib-licensed `blast.c` 1.3 reference (Mark Adler, 2003/2012/2013) supplies the published eight-byte vector expanding to 13 ASCII bytes. Local notices preserve both licenses. Tests also cover both literal modes, all dictionary parameters, overlapping matches, malformed distances, every truncation of the published vector, padding, and allocation ceilings. Six-bit RGB palette scaling follows the Legend screen source (rung 2 factual conversion); the packet-local APIs do not claim delta composition. The C# tests and real-sample oracle remain unexecuted.

Xanth follow-up evidence: the MIT [native-port PIC reader](https://github.com/Blizz127/Companions-Of-Xanth-Decompile/blob/main/port/src/pic_loader.c) corroborates the record layout, signed coordinates and a zero-offset terminator. It is a retired loader, not a validated oracle, and its bit-replicated VGA scaling differs from the ScummVM fork's integer scaling. The explicit composition canvas therefore leaves the on-disk mode/placement mapping and exact scaling equivalence unclaimed. Constructed tests cover full replacement, rectangular replacement/XOR, retained palettes, invalid bounds, direct indexed access and both supported zero terminator layouts. NihAV's public download page was reachable but its archive was not; local retrieval also failed DNS. No real-sample parity is claimed.

## CRI USM (Sofdec 2) container (#1221)

Sourcing rung 1: FFmpeg `libavformat/usmdec.c` (Paul B Mahol, LGPL-2.1-or-later), with the MultimediaWiki chunk layout and CRI @UTF column layout corroboration. See [SPEC.md](Formats/Usm/SPEC.md) and the attribution alongside the implementation. Constructed packet tests are not independent oracle evidence. An FFmpeg development submission identifies an [encrypted HCA USM sample](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-June/345785.html); the sample is not redistributed and its contents have not been independently checked. Set USM_SAMPLES to independently obtained unmasked files for opt-in ffprobe packet hash and geometry tests. No external mux verification was obtained; explicit-key unmasking is derived independently from WannaCRI and CriCodecs wire-layout facts (WannaCRI declares MIT; CriCodecs license compatibility not established). Constructed known-answer vectors, a VP9 FFmpeg comparison and Viewer integration tests are provided but have not run. Automatic encryption detection, selection of mask layout without caller guidance, full metadata preservation and real-file playback remain incomplete. No new dependencies.

## Early Cryo HNM (0 and 1)

The OpenRakis LOGO.HNM sample (revision be486c4445f001bc07ee9493a77059ee4fbcdd68) was inspected: 18,417 bytes, 39 length-prefixed records including the palette. The HNM1 framing and raster grammar are derived from MultimediaWiki and documented REforge behavior; GPL implementation code was not incorporated. The stateful decoder covers raw, row-RLE, HNM0 auxiliary LZ, HNM1 HSQ and split raster; independently constructed vectors cover palette updates, transparency, compression, RM and bitmapless records, plus a viewer conversion test. The HNM1 sample corpus and NihAV 0.6.0 oracle have not been executed; checksum 172, in-game effects/timing, VOC audio decoding and picture encoding remain unsupported. The [wire contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/hnm01-container-spec.md) records exact limitations and provenance. No external code or game assets were incorporated.

### Cryo HNM4 container

Rung 1: FFmpeg `libavformat/hnm.c`, David Kment (2012), LGPL-2.1-or-later; MultimediaWiki HNM4 documents the shared HNM4/HNM4A layout. Constructed packet round-trip and truncation tests cover the container, not pixel or audio decoding. The FFmpeg oracle test builds literal-only intra frames with midstream palette changes for both variants, including HNM4A's 8-bit palette flag. The Viewer regression checks picture count, backward stepping across a palette change, exact HNM4 save and lossless AVI conversion when the companion codec (#1225) is available. An opt-in corpus test (`HNM4_SAMPLES`) checks FFprobe SHA-256 packet hashes and FFmpeg RGB24 frame digests before and after remuxing. These tests have not been executed. FFmpeg skips SD and IV. ScummVM `video/hnm_decoder.cpp` (GPL-3.0-or-later) was consulted as behavioural evidence only: the sound header field is not a reliable channel count and 16-bit format 2 uses 22050 Hz DPCM. No ScummVM code was copied. TAB offsets bound sequential packet walking. Exact indexed packet copies preserve the raw TAB bytes, guarded by a digest of the original preceding bytes; neither index semantics nor new index generation is claimed. No external oracle claim for the packet-copy writer until tests execute successfully.

## Cryo HNM4 video

Rung 1: David Kment's LGPL-2.1-or-later FFmpeg decoder, corroborated by the MultimediaWiki HNM4 description. See [the packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Hnm4/Specification.md). Crafted unit cases cover display layout, palette updates and wrap, alternating buffers, keyframe reset, overlapping backreferences, boundary runs, signed column offsets and invalid data. Hnm4VideoOracleTests compares synthetic native HNM4 and HNM4A files against FFmpeg RGB24 at zero tolerance. Hnm4RealSampleOracleTests checks every frame of every HNM4 file under HNM4_SAMPLES (FATE boundary-runs.hnm and Lost Eden corpus). Those oracle tests have not been executed. IV is refused by name because its separate coding is not implemented by FFmpeg; ScummVM's GPL source was not reused. Native HNM4 container integration and viewer validation remain outstanding; the optional writer is not implemented.

### Cryo HNM6 container

Structural fixtures exercise padded IX/IW video and AA/BB audio groups, Riverworld SOUN framing, signature rejection, truncation and packet-copy round trips. These fixtures contain opaque synthetic payloads, not independently decoded pictures. Sourcing rung 2: GPL ScummVM and Game Media Formats filters supplied format facts only, cross-checked with MultimediaWiki. See the [wire contract and provenance](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/hnm6-format.md). NihAV game tool 0.6.0 is the intended independent oracle; real sample comparisons, timing, PCM and RGB output remain unmeasured. No external dependencies or copied code.

## Cryo UBB2 (HNM5)

[Wire specification and provenance](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/ubb2-format.md). Rung 2: ScummVM GPL-3.0-or-later behaviour only, corroborated by MultimediaWiki and the related LGPL FFmpeg HNM4 reader. Constructed packet fixtures only; NihAV HNM5, real RGB/PCM comparisons and viewer playback have not been verified. Packet-copy mux omits TAB, refuses unknown tags and does not encode native video or audio. Actual audio chunks determine stream presence; silent video uses the documented 80 ms interval even if the header claims sound. Audio-bearing timing uses the preceding SD buffer's sample count for video and cumulative decoded sample counts for audio, where the first table is complete. The first complete audio table supplies the reference player's size-based channel heuristic (not an authoritative header field).

HNM5 picture decoding now implements the published column modes and width/displacement tables with bounds checks, a persistent six-bit palette and alternating frame buffers. Constructed tests cover palette snapshots, literals, mirrored motion and malformed input. Independent NihAV output and actual game palettes remain unmeasured.

The typed Ubb2AudioDecoder reconstructs interleaved signed PCM16 using per-channel wrapping predictors and replaceable delta tables. Constructed tests cover mono, stereo, table replacement and malformed operands. Native PCM equivalence to NihAV is not yet measured.

A trailing same-group palette update defers picture emission without reordering stored packets. Audio-timed packets retain group identity separately from derived timestamps for exact packet-copy grouping. Timing and deferred palette behavior have constructed tests; oracle measurements remain outstanding.

## CyberFlix DreamFactory (#1228)

[Rung 2 specification](cfdf-format.md) derived from Librempeg's GPL-3.0-or-later CFDF and D5 demuxers and dreamREfactory's reverse-engineering documentation; the older audio bank helper is LGPL-2.1-or-later. No external implementation code copied. NUnit fixtures construct DFile resources and check v4/D5 frame tables, D5 audio selectors, timestamps and damaged sizes. No real files or Librempeg binary were available; no frame/sample-exact result, writer interoperability, viewer playback or performance result is claimed. Legacy banks and non-linear/scheduled movie behavior remain open.

Continuation: synthetic fixtures now cover tagged prototype/revision 1 frame tables and STEP literal, row prediction, delta, palette and dirty-rectangle output. No independent execution yet. Early/D5 sound packets are exposed, but audio decoding and scheduled movie sound remain incomplete.

Further coverage: revision 1/v4 bank directories, D5 STHM/SSND and SOUN block sequences, independently authored palette/prediction fixtures and a synthetic D5 viewer load/step/HuffYUV conversion test. `CfdfRealSampleOracleTests.EveryMoviePictureMatchesLibrempeg` is explicit: set `CFDF_SAMPLES` to original short movies and `FFMPEG` to a Librempeg ffmpeg executable. It compares all RGB24 frames and checks the damaged signature. The oracle has not run; no real-file or sample-exact audio result is claimed. Movie soundtrack scheduling and engine-driven control flow remain open.

Linear scheduling continuation: independently authored v4/D5 effect, hold and looping-background fixtures; DFile typed and offset-based gaps are tested. Coded packets retain their original bytes; clipped audio carries a trailing-discard annotation. No sample-exact audio or actual movie-corpus comparison has been executed. Game scripts/input gates, geometry changes, early scheduled audio and mixed-rate tracks remain incomplete.

PCM continuation: standalone CfdfAudioDecoder covers V40 legacy/D5 seed differences and scale, V41 continuous/independent wraparound, D5 IMA with standard step table and final nibble padding. Synthetic exact PCM vectors and early movie group selector/hold/playlist tests added. Real-file audio comparison not yet executed.

### Cyclemania indexed movie (#1229)

Sourcing rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Cyclemania_Video) describes the quartet and the literal/repeat/skip coding. [NihAV 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0) is an oracle candidate, not a source of copied code. The [sample directory](https://samples.ffmpeg.org/game-formats/cyclemania/) lists ACCO, BIKE and LOGO quartets, but binary files and the oracle archive were not retrievable. Synthetic tests exercise the indexed interpretation only; no external output was captured. Method ID semantics, non-indexed VID, component precision, timing, audio and palette changes remain unverified. No new-picture encoder or registered decoder is claimed.

## Cydonia Paco (#1230)

Rung 2/4: [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Cydonia_Paco), [reverse-engineering notes](https://codecs.multimedia.cx/2024/10/). See [packet layout and limitations](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/cydonia-paco-format.md). Synthetic packet-copy tests only; public samples and oracle not measured. No converted or vendored code.

## Dark Moon UM

Rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Dark_Moon_UM). Rung 2 GPL-3.0 NihAV archive unavailable; no code copied. See the [wire contract](Formats/DarkMoonUm/SPEC.md). Synthetic two-frame RGB vectors cover bank order and palette replacement, not independently captured output. Real files and na_game_tool comparison (including timing and DAC expansion) remain unverified.


### Data East Sega CD FMV

Sourcing rung 2: [scdtools format observations](https://github.com/classiccoding/scdtools/blob/653b45e22216e41a1c954fb9a85b59c505d7519d/scdmoviedecode#L263-L420) (GPL-2.0-or-later) and [NihAV notes](https://codecs.multimedia.cx/2025/04/). No code copied. Constructed record tests cover the four layouts and packet-copy round trip; neither real samples nor NihAV output was available for measurement. Raw tile decode and the evidenced sarc20 token subset have constructed RGB24 and palette-change tests; unresolved token classes are refused. Real tile and PCM parity and viewer playback remain unverified. No speed or size measurement was performed.

External conformance: `DataEastSegaCdOracleTests` and `EncoderOracleTests.DataEastSegaCdPacketCopyWriterIsReadableByNihav` run with `NIHAV_GAME_TOOL`, `DATA_EAST_SEGA_CD_SAMPLES` and the existing FFmpeg runner. They check RGB24 and PCM8 against NihAV AVI output. The executable and source samples were unavailable for execution, so the oracle claim remains none. PCM conversion follows [MAME RF5C68/RF5C164 hardware polarity](https://sources.debian.org/src/mame/0.289%2Bdfsg1-1/src/devices/sound/rf5c68.cpp); scdtools exports inverted polarity. No loop address is present in the container, so linear conversion refuses 0xff.

## Delphine CIN (#1236)

Container framing adapted from FFmpeg `libavformat/dsicin.c` (LGPL-2.1-or-later, rung 1). Synthetic sequential/indexed palette and DPCM packet vectors cover demux and packet-copy mux; an FFmpeg RGB24 fixture test is provided but no oracle result is claimed yet. Native DSIV/DSIA decoding, sample-corpus comparisons and viewer playback are unverified. Stereo is refused because FFmpeg rejects it. No external runtime dependency was added.

## Delphine Software CIN video (DSIV / dsicinvideo)

Rung 1: Gregory Montoir's LGPL-2.1-or-later FFmpeg dsicinvideo.c, source blob 7001a195e2e97930e3602f9571f02bc4d1c55d1d. Packet framing follows dsicin.c; MultimediaWiki corroborates the seven frame modes. See [the specification](Codecs/DelphineCin/SPEC.md) for mode semantics and strict operand bounds. The encoder writes independent full-palette RLE pictures without quantisation. Synthetic vectors cover every mode; external FFmpeg encoder comparison is defined but not yet measured. LOGO-partial.CIN, LOGO.CIN and INTRO.CIN corpus comparisons, native container/viewer integration (#1236), and performance measurements remain outstanding. No native FourCC exists; DSIV is a package-internal tag.


## Defcon 5 VID (#1234) — provisional documented-layout implementation

Rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Defcon_5_VID) and the [October 2022 reverse-engineering notes](https://codecs.multimedia.cx/2022/10/). No compatible implementation or independently verified sample was found. The intended oracle is [NihAV Game Tool](https://nihav.org/game_tool.html) 0.6.0 (GPL-3.0); its archive could not be retrieved. No source was reused. The [format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Defcon5/DEFCON5-VID.md) records the provisional little-endian interpretation, palette start/count prefix interpretation, and unmeasured VGA expansion convention. Constructed NUnit cases cover picture/audio packet preservation, palette changes, malformed/truncated records and square index decoding; no independent RGB, PCM, timing or game playback measurements are claimed. No new dependencies.

## Digital Integration Q3 (Hind) — provisional container support

The [MultimediaWiki description](https://wiki.multimedia.cx/index.php/Digital_Integration_Q3) is the source for the ANIM header and frame flags. No compatible source was located (rung 4); the GPL-3.0 NihAV Game Tool 0.6.0 is a prospective independent oracle, not incorporated code. See [the wire contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Q3/SPEC.md) for what remains uncertain about length accounting and byte order.

Constructed packet fixtures exercise raw palettes, tiled and masked updates as opaque records, signature detection, bounded truncation and remux. No measurements or original-file comparisons have been made. The optional EncoderOracleTests.Q3WriterProducesReadableRawFrame test uses NA_GAME_TOOL (path to the tool) and FFMPEG to compare a constructed black frame with the independent decoder's RGB output. Until that test and real sample comparisons succeed, the writer's oracle remains none. No picture codec, audio or index is claimed.

## Death Rally HAF

The container is derived from the [HAF format description by GreaseMonkey](https://moddingwiki.shikadi.net/wiki/Death_Rally_HAF_Format) and [Kostya's independent analysis](https://codecs.multimedia.cx/2024/09/a-quick-look-at-death-rally-haf/); the [MIT-licensed dRally game player](https://github.com/urxp/dRally/blob/master/cinem.c) corroborates frame boundaries and direct palette indices. No implementation code is imported from either player or GPL-3.0 na_game_tool. The existing managed GIF LZW codec supplies bounded strict picture decoding. See [haf-format.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/haf-format.md) for wire and packet semantics.

Constructed fixtures cover timing, trigger preservation, per-picture palettes, structural detection, packet-copy equality and truncation. No independent oracle measurements have been captured; the muxer's oracle state is none. The game supplies music and sound instruments externally, so PCM comparison is not applicable to standalone HAF. The 320x120 embedded pictures omit external game letterboxing. Exact palette expansion, the reported anomalous ENDANI frame and the legally obtained SANIM/ENDANI corpus still need comparison with na_game_tool.

## Digital Pictures SGA Video

Rung 1: decoder adapted from FFmpeg `libavcodec/sga.c`, copyright 2021 Paul B Mahol (LGPL-2.1-or-later); see the codec specification. C6 LZSS, raw C1 and deduplicated C1 map encoder are original, with no external encoder reference. Mixed-width tile attributes follow the MultimediaWiki SGA description (rung 4; absent in FFmpeg). Synthetic tests and opt-in native PAL8 Double Switch comparison added; real corpus, FFmpeg writer interoperability and performance not yet measured.

## Digital Pictures SGA container (`Sga`)

Sourcing rung 1: FFmpeg's [SGA demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/sga.c), Paul B Mahol (2021), LGPL-2.1-or-later, for chunk types, packet framing and PCM clock. The [SGA format description](https://wiki.multimedia.cx/index.php/SGA) documents sector continuations and additional types beyond FFmpeg's coverage. See [the format contract](Formats/Sga/SPEC.md). The [Double Switch corpus](https://samples.mplayerhq.hu/game-formats/segacd/sga/doubleswitch/) lists two public samples; packet/timestamp measurements against these are pending. Constructed packet tests cover classic continuation, sectorless demux/mux and truncation; an external FFmpeg RGB24 test uses a single legal black C1 tile. Oracle not yet executed, so the writer claims none. Indexed sector reassembly is independently implemented from MultimediaWiki (rung 4) and tested with interrupted media chunks, but real indexed samples are not verified; F0/F1/F2 nested/unknown metadata are explicitly unsupported. No new dependencies.


## Discworld II BMV container

Rung 1: FFmpeg's LGPL-2.1-or-later [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/bmv.c), with attribution beside the managed adaptation. The packet-copy writer preserves counted audio and opaque video; synthetic packet tests are supplied. Real samples, old fixed audio and decoded pixels/PCM have not yet been measured. No oracle claim is made until the writer has been externally checked.

### Discworld II BMV video

Rung 1: the decoder adapts FFmpeg's LGPL-2.1-or-later [bmvvideo.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bmvvideo.c), copyright Konstantin Shishkov (2011). The [packet and run specification](Codecs/Bmv/SPEC.md) records the reverse cursor convention and guard row. The original literal-only encoder preserves indices and RGB palette at 640×429; it refuses other dimensions, pixel formats and transparency. No new dependency. Synthetic vectors and an FFmpeg encoder comparison are provided; real corpus (BMV_SAMPLES), actual oracle results and viewer integration remain unverified. No size/speed measurements were performed.

## Disney Animation Studio CFAST container (#1244)

Sourcing rung 2: the [Librempeg demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/cfast.c) and [decoder](https://github.com/librempeg/librempeg/blob/master/libavcodec/cfast.c) carry GPL-3.0-or-later headers. No expressive code was ported. [ArchiveTeam's CC0 layout](https://fileformats.archiveteam.org/wiki/CFAST_Disney_Animation_Studio) independently describes the packet framing and LOCK variant; see [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Cfast/FORMAT.md) for the derived contract. The [public sample index](https://sembiance.com/fileFormatSamples/video/disneyCFAST/) is located but the sample binaries and redistribution rights have not been verified. Tests use independently constructed GUCF, STDY and LOCK headers, palette and cycle data, one/five-plane packets and truncation cases. No captured oracle result, throughput measurement or frame-exact comparison is claimed. Librempeg ffprobe packet comparison is still required; LOCK is not recognised by that oracle's probe. The issue explicitly excludes writing; no writer or writer oracle is registered. Exposure-sheet interpretation and CFAST picture decoding remain unsupported.


### Disney's Hercules ETV container

Independent framing implementation from [MultimediaWiki ETV](https://wiki.multimedia.cx/index.php/ETV); sourcing rung 2 oracle is [NihAV game tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0, no code reused). No licence-compatible demuxer found. Synthetic tests cover packet order, palette/noise preservation, mismatched inner lengths, partial final seconds, truncation and exact packet-copy round trip. The opt-in EncoderOracleTests case takes ETV_SAMPLES and NA_GAME_TOOL (plus FFmpeg), compares original and remuxed RGB24 output, and checks PCM bytes against the original and remuxed AVI. Neither real-file comparisons with the [sample corpus](https://samples.ffmpeg.org/game-formats/etv/) nor NihAV execution have been performed. Picture codec, noise filter, PCM signedness and viewer playback remain unverified. No performance measurements were made.

### Dorling Kindersley animation container

Rung 2: behavioral framing evidence from the GPL Librempeg DK demuxer, checked against MultimediaWiki and the ADPCM extraction report. No implementation copied. See [FORMAT.md](Formats/DkAnimation/FORMAT.md) for field layout, conflicting size labels, sample directory and outstanding checks. Synthetic structural fixtures only; NihAV playback oracle, background lookup, palette/RLE rendering and PCM comparison not run. No production writer.

### DPEG (container, provisional)

Rung 4: the [MultimediaWiki description](https://wiki.multimedia.cx/index.php/DPEG) and its author's reverse-engineering notes. No compatible source was located; the GPL-3.0 [NihAV Game Tool](https://nihav.org/game_tool.html) archive was not retrievable. The initial raw picture establishes framing; synthetic tests exercise size conventions, scaled intra and inter packets, audio, truncation and exact trailer-free copying. No timings, real files, independent oracle output or viewer behavior have been measured. The picture decoder implements the documented intra and motion-compensated tile modes, with synthetic expected RGB values, palette replacement and malformed-data tests; ambiguous C3 and undocumented opcodes are refused. The July 24, 2025 [reverse-engineering update](https://codecs.multimedia.cx/2025/07/) identifies a distinct version 2 picture codec, whose bitstream and version discriminator are not established here. An explicit oracle case exercises a constructed fixture via NA_GAME_TOOL and FFmpeg when installed; it has not yet been run. No new dependency or external implementation code was introduced.

### Flashpoint Noctropolis VID

Rung 2: MultimediaWiki layout corroborated by the GPL-3.0-or-later ScummVM Access player; independently implemented without copying code. Constructed packet vectors exercise raw, delta, fill, partial, palette, audio and EOF chunks, plus malformed inputs. No captured oracle output or actual demo VID was tested; two demos are listed at https://www.scummvm.org/demos/. No throughput measurements. No mux (read-only scope). Constructed decoded-index and DAC palette vectors and viewer conversion tests are included, but not executed locally.

The Access VID wiki and FFmpeg Bethesda VID demuxer both document the same magic; FFmpeg also checks version 2. A producer-specific rejection test cannot be justified from these header bytes alone. No Bethesda source code was reused.


### Stargunner packed FLC (PGBP)

See the [wrapper specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/game-flic-variants.md). Rung 2: the GPL-3.0 Camoto implementation and ModdingWiki wire description establish the byte-pair envelope; the inner stream uses the existing FLIC reader. Constructed packet and picture comparisons only; no external oracle or real game sample was run. No new muxer is claimed.


### Origin FORM/FLIC (Ultima VII)

Rung 2: [Exult's IFF technical notes](https://github.com/exult/exult/blob/master/docs/u7tech.txt) and GPL-2.0-or-later FLIC loader establish the named-object envelope independently of NihAV. The [wrapper specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/game-flic-variants.md) exposes each animation independently using the existing FLIC reader and retains non-FLIC object bytes. Constructed fixtures only; actual cutscene order, speech interpretation, game timing and real samples are not verified. No archive writer is claimed.


### Alien Virus ANI (3333)

Rung 4: the NihAV author's December 2025 FLIC investigation documents the alternate tag and one-byte subchunk length discrepancies. The standard FLI reader is reused; unique boundary recovery is independently derived and bounded, not oracle-confirmed. See the [wrapper specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/game-flic-variants.md). No game samples, independent timing or correction parity, or writer are claimed.

## Gates of Skeldal MGIF97

Rung 1: the original [MIT-licensed Napoleon Games engine](https://github.com/ondra-novak/gates_of_skeldal/tree/main/libs), specifically `mgifmem.h`, `mgifmem.c`, `mgfplay.c`, `mgifplaya.c`. The [format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Mgif/SPEC.md) records the wire format and API packet convention. Constructed fixtures test raw RGB555, delta LZW, palette persistence, opaque chunks, truncation and exact packet-copy remux. No measurements against real game files or NihAV yet; audio remains compressed in the container; a standalone differential PCM helper follows platform/sdl/sound.cpp and has constructed stereo vectors. Text and sound-init chunks remain opaque, timing is nominal. An opt-in NihAV mux test uses NA_GAME_TOOL and FFmpeg; not run here. No general-purpose encoder. No external dependencies.

## FutureVision FST (Harvester)

Independent implementation from the published [FST layout](https://wiki.multimedia.cx/index.php/FutureVision_FST), [soundtrack description](https://wiki.multimedia.cx/index.php/FutureVision_audio_formats#FST_Movie_Soundtrack), and [original-player observations](https://codecs.multimedia.cx/2021/01/a-look-on-futurevision-formats/). Rung 4; GPL NihAV source not reused. The [format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Fst/SPEC.md) describes the frame index, PCM clocks, palette and block coding, and packet-copy mux. Nine publicly indexed samples are at https://sembiance.com/fileFormatSamples/video/futureVisionFSTVideo/; neither corpus nor NihAV was executed. Synthetic tests only; no independent pixel/audio measurements or performance results are claimed. No fresh FST encoding or FCMP support.


### Gremlin Digital Video

Rung 1: FFmpeg `libavcodec/gdv.c` (LGPL-2.1-or-later, Konstantin Shishkov and Paul B Mahol). See [packet contract](gdv-codec-spec.md). Constructed packet tests cover palette changes, overlapping copies, end markers, scaling and malformed inputs. The explicit GDV_SAMPLES corpus fixture compares every RGB24 frame against FFmpeg, with zero tolerance, and a constructed native-film fixture exercises all documented methods. A separate encoder oracle test compares encoded representable RGB source pixels against FFmpeg. None has been executed yet. The packet encoder writes independent method 2 or 6 key pictures; supplied VGA palettes are exact and default RGB332 quantization is bounded at 18/18/42 per RGB channel. Native container support is tracked separately in #1273 (PR #1825); its writer currently requires original container headers, so fresh native mux integration remains pending.

## Gremlin Digital Video (GDV) container

Rung 1: FFmpeg libavformat/gdv.c (LGPL-2.1-or-later, copyright 2017 Paul B Mahol) and MultimediaWiki GDV framing. Packet-copy only; the original header and palette are preserved. Constructed packet round-trip and truncation tests are provided; real-sample and FFmpeg comparisons have not yet been run. Video coding and DPCM decoding remain separate work.

## Gunmetal SBV

Packet framing is independently implemented from the [format description](https://wiki.multimedia.cx/index.php/Gunmetal_SBV), [reverse-engineering notes](https://codecs.multimedia.cx/2026/08/sbv-an-unusual-game-codec/) and [published TrID header bytes](https://file-extension.net/seeker/file_extension_sbv). See the [SBV specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Sbv/SPEC.md). No source code was reused. Constructed packet fixtures are not valid wavelet pictures; no oracle or performance measurements are claimed. NihAV 0.6.0 and complete game samples remain to be checked.

## Gryphon Software ARBC

Rung 1: adapted FFmpeg `libavcodec/arbc.c` (Paul B Mahol, LGPL-2.1-or-later, source blob `537af4d455fbf74e805ad84564cac6c0c89d3751`). The [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/arbc-codec-spec.md) describes all five mask resolutions and the independent-key-frame writer. The writer is an original inverse of the tile grammar, not a port of a vendor encoder. `ArbcRealSampleOracleTests` compares the AVI corpus with FFmpeg using `ARBC_SAMPLES`; `EncoderOracleTests` compares AVI-wrapped output as RGB24. Neither has been executed locally; no real-file parity, throughput, or original-driver interoperability is claimed.

### GTE Vantage animation (GAV)

Independent implementation from [MultimediaWiki revision 16108](https://wiki.multimedia.cx/index.php/GTE_Vantage_animation), sourcing rung 4. No compatible source identified; [NihAV Game Tool](https://nihav.org/game_tool.html) is the incompatible-license oracle candidate, not copied. Constructed packet, palette and RLE fixtures exercise both palette modes and damaged data. No original files, oracle output, or performance measurement were obtained. Frame-length interpretation is provisional; the external index format is unknown and scanning replaces it. See [the specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Gav/SPEC.md).

## Guts'n'Garters ANI

Rung 4: [MultimediaWiki GnG ANI](https://wiki.multimedia.cx/index.php/GnG_ANI) and [GnG 15](https://wiki.multimedia.cx/index.php/GnG_15). No compatible implementation located; [NihAV 0.6.0](https://nihav.org/game_tool.html) is GPL-3.0 and its release archive could not be retrieved. No source was converted. Constructed ANI vectors exercise multiple sets, independent palettes, packet seeking and bounds checking. No independent decode or performance measurements are claimed. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/GngAni/FORMAT.md) for all assumptions and refusals.

## Guts'n'Garters .15

Rung 4: [MultimediaWiki GnG 15](https://wiki.multimedia.cx/index.php/GnG_15). Both modes expose opaque size-prefixed packets, with an initial palette in indexed mode. Explicit mode selection allows recovery of complete packets before truncation; automatic selection refuses ambiguity. Synthetic tests only; LZSS dialect, archive and per-file wrappers and pixel output remain unverified. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Gng15/FORMAT.md).

## Harrow Media VDO (Artform)

Rung 4: independent packet framing from [MultimediaWiki](https://wiki.multimedia.cx/index.php/Harrow_Media_VDO); [na_game_tool](https://nihav.org/game_tool.html) (GPL-3.0 per issue #1278) is an intended oracle, not copied or run. [Public sample directory](https://sembiance.com/fileFormatSamples/video/vdoVideo/) was located; sample bytes and tool archive could not be retrieved. Constructed packet fixtures cover both documented versions, palette/header preservation, empty frames, invalid signatures and truncated records. No frame or speed measurement, palette conversion, RLE decode/encode or oracle result is claimed. See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/HarrowVdo/SPEC.md).

## Highlander FMV container and picture codec (`hl-fmv` / `HLFM`)

Rung 2: the historical [NihAV revision ff6a914f](https://github.com/Pheo/nihav/commit/ff6a914f5b07a9c62d7624fb6dd9f1fc093e82ca) (AGPL-3.0) confirms the framing, 25/2 fps, PCM geometry, history flag polarity and fixed palette. [MultimediaWiki](https://wiki.multimedia.cx/index.php/Highlander_FMV) and [reverse-engineering notes](https://codecs.multimedia.cx/2022/10/looking-at-yet-another-game-format/) corroborate the format; the wiki has reversed flag polarity. See the [independently derived wire contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/HighlanderFmv/SPEC.md). Only factual pattern and palette data are reproduced, not source code. Synthetic legal pictures cover all modes, both expansion layers and remux. The original source reports an MD5 for 0260.fmv, but neither that clip nor the executable game tool was retrieved; no external measurement is claimed.

## Humongous Entertainment CUP (#1281)

Container framing and timing are derived from [MultimediaWiki](https://wiki.multimedia.cx/index.php/Humongous_CUP) and [ScummVM's CUP player](https://github.com/scummvm/scummvm/blob/master/engines/scumm/he/cup_player_he.cpp) (GPL-3.0-or-later, rung 2: behaviour only). The original packet-preservation implementation introduces no external dependency. See the [CUP specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Cup/SPEC.md) for packet layout and limitations. Tests construct chunk bytes independently of the writer. Additional constructed vectors exercise implicit TRLE, SRLE, palette persistence, Tri-LZ literal streams, compressed RATE commands, malformed bounds, raw PCM and TALK sound-bank entries. The offline PCM renderer is exercised with constructed start/restart/loop/stop, overlap and fractional-duration vectors. WRLE, explicit FRAM modes, timing-affecting game scripting and device-exact mixing are not implemented. Real CUP files, NihAV's decoded RGB/PCM output, viewer integration and performance have not yet been measured. The writer claims no independent oracle. The missing-formats ledger retains the issue as partial until those gaps are resolved.

## Hudson HVQM container (#1280)

Independent managed parser; wire-format facts from Hudson's HVQM2 documentation, the LGPL HVQM2 FFmpeg fork, MultimediaWiki, GPL librempeg and vgmstream. See [hvqm-container-spec.md](hvqm-container-spec.md) for offsets, packet timing and provenance. Constructed tests cover both H4M versions, reordered video, audio sample timing, HVQM2 hold records, truncation and HVQM3 refusal. No real-file/oracle execution or decoded picture/audio comparison was performed. No writer is provided under the read-only policy.

Stereo IMA track routing: h4m-rs 0.4.0 (LGPL-2.0-or-later) documents the shared count, equal track segments and initialization/continuation lengths; vgmstream corroborates contiguous track segments and distinguishes Nintendo AFC/AFC 4X profiles. Added constructed isolation, timing, malformed-partition and AFC tests. No external decoder was executed.


## ICOM IMV (#1282)

Rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/ICOM_video) and [independent VIS disc measurements](https://github.com/vs-sr-dev/vis-sherlockholmes-doc/blob/master/docs/04-imv-format.md). No compatible source was found. The GPL-3.0 NihAV game tool archive could not be retrieved; no external implementation was converted. The documented layout was measured across 157 files by the external investigation, not by this repository. Constructed sector tests cover framing, palette ordering, PCM extraction, timing and truncation; real samples and oracle outputs remain unverified. No muxer or picture decoder is registered. See [IMV-SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Imv/IMV-SPEC.md).

## Ikarion MVI1 / MVI2 (#1284)

Rung 4: independent implementation of frame tables described by [MultimediaWiki](https://wiki.multimedia.cx/index.php/Ikarion_MVI) and the [November 2025 reverse-engineering notes](https://codecs.multimedia.cx/2025/11/). No compatible source was found; [NihAV game tool 0.6.0](https://nihav.org/game_tool.html) is GPL-3.0 and intended only as an oracle; the release archive could not be retrieved. No source was copied. Constructed framing tests are not external conformance vectors. Battle Race demo is a candidate source, not a verified sample. See the [framing contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/IkarionMvi/SPEC.md) for missing audio boundaries, codecs and validation. No performance measurements or oracle results are claimed.

## ILDA Image Data Transfer Format (#1285)

See the [section and preview specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/ilda-spec.md). Revision 011 defines the layouts and default RGB table; the MIT/Apache-2.0 ilda-idtf crate is a compatible layout reference. The GPL-3.0-or-later Librempeg implementation is an independent behavioral reference only. Constructed fixtures test exact section retention, projector separation and rendering. An optional external test compares a horizontal true-color line against an ILDA-capable Librempeg build; no execution claimed yet. Independent header measurements on five actual files are recorded in the spec and covered by an optional corpus test; one ShowNET file justified accepting complete physical EOF without a terminator. The sample files are not redistributed. Raster-to-vector conversion and unratified format 3 are refused. No new dependency.

## Independence Day EGG / YQS (issue #1287)

Saturn EGG sector framing is implemented from [MultimediaWiki](https://wiki.multimedia.cx/index.php/EGG) and [the reverse-engineering report](https://codecs.multimedia.cx/2025/04/one-game-two-rare-letter-formats/). The synthetic tests exercise packet boundaries, detection, truncation and test-only packet-copy assembly, not picture fidelity. The opt-in EGG corpus test runs NihAV on original and reassembled files and compares its AVI video packets and frame count (`EGG_SAMPLES`, `NA_GAME_TOOL`). It is inconclusive without both inputs. The [NihAV oracle](https://nihav.org/game_tool.html) (GPL-3.0) is not incorporated; no oracle or real-sample comparison has been executed. YQS framing and audio, picture decoding, timing/dimensions, and writing remain unverified and unimplemented. See the [wire-format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Egg/EGG-SPEC.md).

### Infocom/Activision PMV

Rung 2: ScummVM MADE (GPL-3.0-or-later) and rtztool (no license identified), wire facts only; MultimediaWiki corroborates framing. See [PMV specification](Formats/Pmv/SPEC.md). Nine accessible samples are indexed by dexvert; no sample bytes or NihAV outputs were verified. Constructed packet tests are not independent oracle evidence. Managed indexed picture decoding implements fill, two/four-color masks, skip blocks, RLE segments and palette updates; constructed tests cover these modes. Managed audio decoding covers raw, repeat, silence, 1/2/4-bit delta tables and two/fourfold interpolation. The optional NihAV test compares RGB24 and unsigned PCM after packet-copy remux; the viewer fixture covers stepping and video-only conversion. No local or CI test execution or oracle measurement has verified these claims. Arbitrary encoding is refused; cross-container viewer audio conversion remains unsupported.

## Imagination Pilots Matte Animation (Ipma / Ip20)

See [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Ipma.md). Daniel Marschall's reverse engineering and Apache-2.0 extractor establish raw GIF LZW, fixed palettes and both matte modes. Encoder reuses repository GIF LZW; bounded decoder independently implements packet semantics. Synthetic vectors only; original drivers and four published sample AVIs remain untested. No external oracle claim or performance measurement.

## Infogrames MUX container

Sourcing rungs 2 and 4: [ScummVM Prisoner of Ice player](https://github.com/scummvm/scummvm/blob/master/engines/prisoner/muxplayer.cpp) (GPL-3.0-or-later, behavioral evidence only) and [MultimediaWiki MUX](https://wiki.multimedia.cx/index.php/MUX) and [reverse-engineering notes](https://codecs.multimedia.cx/2021/03/looking-at-infogrames-video-format/). No compatible implementation found; [na_game_tool](https://nihav.org/game_tool.html) (GPL-3.0) is an intended independent oracle, not copied code. Structural fixtures cover indexed chunks, palette updates, PCM sample offsets, truncation and byte-exact native packet copy. Separate decoder fixtures check known palette indices, literal and overlapping LZ runs for modes 0/1/2/3/4/6, inter skips, palette lifetime and malformed input. The indexed video seek selects a prior group containing an independent picture and full palette; constructed tests cover intra and inter targets. Real corpus retrieval failed; no external comparisons, timing calibration, or viewer validation were performed. Method 8 and nonzero picture output starts are refused; no encoder is claimed. See the [container contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Mux/SPEC.md).

## Intelligent Games MOV (Azrael's Tear, AZMV)

Sourcing rung 4: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Intelligent_Games_MOV) and the author's [reverse-engineering notes](https://codecs.multimedia.cx/2024/03/a-look-at-compressed-game-video-formats/). No compatible implementation located; the GPL NihAV Game Tool archive could not be fetched and no code was copied. The [format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/AzMov/SPEC.md) records the working length/control conventions, container-private fields, and bounded failure handling. Constructed tests cover raw and Huffman groups, packet-copy remux, palette changes, skip and all four documented inter-block commands. The [dexvert sample directory](https://sembiance.com/fileFormatSamples/video/intelligentGamesVideoCutscene/) lists seven files; none could be retrieved here. Opt-in external tests use AZMOV_NIHAV and AZMOV_SAMPLES to compare RGB24 and PCM with NihAV's AVI output. No captured external results or speed measurements; the nominal rate, actual frame cadence, signedness of PCM and wire interpretations remain unconfirmed. Writer emits raw groups, not new coded video; viewer integration and game playback not verified.

## Interplay C93 container

Sourcing rung 1: FFmpeg `libavformat/c93.c` (Anssi Hannula, LGPL-2.1-or-later); wire layout cross-checked against [MultimediaWiki](https://wiki.multimedia.cx/index.php/C93). Native video flags and original palette bytes are preserved; Constant-format single-block VOC PCM is exposed with sample timing; other VOC layouts remain opaque. VOC block layout is based on FFmpeg `libavformat/voc_packet.c` (Aurelien Jacobs, LGPL-2.1-or-later) and [Creative Voice](https://wiki.multimedia.cx/index.php/Creative_Voice). Synthetic packet-copy and raw-intra FFmpeg tests are included, but no external run or real sample comparison has been verified. See the [container contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/C93/SPEC.md).

## Interactive Pictures VID

The packet envelope and raw/solid tile subset follow the [MultimediaWiki description](https://wiki.multimedia.cx/index.php/Interactive_Pictures_VID) (sourcing rung 4). [NihAV game tool](https://nihav.org/game_tool.html) is GPL-3.0 and no compatible source was found; its archive could not be retrieved. No upstream code was copied. Constructed tests cover palette updates and packet-copy round trips but are not independent oracle evidence. The remaining tile modes, PCM coding, keyframe classification and sample compatibility are unverified. See [the format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/InteractivePicturesVid/SPEC.md).

## Interplay C93 (Cyberia)

Rung 1: FFmpeg `libavcodec/c93.c` (Anssi Hannula, 2007, LGPL-2.1-or-later). See [packet specification](Codecs/C93.md). Nine opcodes, two alternating reference pictures, RGB8 palette updates and literal-only intra encoding. Constructed block tests and a native single-frame FFmpeg oracle test are provided; no real corpus or external run has yet been verified. Native container integration is tracked separately in #1293.

## Interplay M95 container (#1294)

The [M95/C93 public format descriptions](https://wiki.multimedia.cx/index.php/M95) establish the sector table, block offsets, palette and RIFF/WAVE regions (sourcing rung 4; no compatible M95 implementation found, and the rung-2 NihAV source archive could not be retrieved). No external implementation code was reused. The pure-managed reader returns opaque picture regions and PCM packets; the restricted writer copies complete validated original sector blocks, including unknown words, auxiliary bytes and padding. It rebuilds the index without claiming new-block authoring. The decoder independently implements the documented tile modes, relative motion, palette updates and bounded LZ dictionary, with inherited C93 mode semantics cross-checked against the LGPL-2.1-or-later [FFmpeg C93 decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/c93.c). Handcrafted tests cover the modes, reference state, malformed input and viewer playback/remux/transcode; they are not external picture conformance vectors. The five-file [sample corpus](https://samples.ffmpeg.org/game-formats/cyberia2-m95/) and [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) are listed but binaries were unavailable here. Set M95_SAMPLE_DIRECTORY and M95_NA_GAME_TOOL to run the optional decode and remux oracle comparison in EncoderOracleTests. No external oracle result, bit-exact decoded pixels, or verified picture timing is claimed. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/M95/SPEC.md) for all limitations.

## Interspective animation (guilty)

Rung 4: [MultimediaWiki layout](https://wiki.multimedia.cx/index.php/Interspective_animation); no compatible implementation located. Independent managed implementation; GPL-3.0 [NihAV game tool](https://nihav.org/game_tool.html) is the intended external oracle only. Constructed intra/predicted, palette-change, remux and truncation tests are specification-derived, not measured output. [Sample index](https://sembiance.com/fileFormatSamples/video/interspectiveAnimation/) located; download and oracle execution unavailable. No conformance or performance claim. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Interspective/SPEC.md).

Optional external comparison: `EncoderOracleTests.Interspective*`, using `NA_GAME_TOOL`, `INTERSPECTIVE_SAMPLES` and the existing FFmpeg RGB24 comparison helper. No captured measurements available yet.

### Jack Orlando AVX

Rung 4: MultimediaWiki and the investigator's 2024 AVX report establish the fixed audio preambles and FLX records; the GPL-3.0 NihAV reference archive was unavailable for inspection or execution. No external code was copied. Constructed packet tests are not oracle vectors. See [AVX-SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Avx/AVX-SPEC.md) for the read-only subset and outstanding audio, block, decoding and interoperability gaps.


## JAM video (#1297)

Public framing and LZSS description: https://wiki.multimedia.cx/index.php/JAM ; corroborating reverse-engineering notes: https://codecs.multimedia.cx/2022/09/looking-at-some-fmv-formats/ . GPL DarkPlaces playback and GPL-3.0 NihAV are behavioral references only (rung 2); no external implementation code copied. Public corpus: https://sembiance.com/fileFormatSamples/video/jamVideo/ . Constructed tests cover chunk order, metadata, truncation, packet-copy remux, RGB output of three picture modes and invalid differential references. No independent execution or real-sample measurement yet. Full palette updates are supported; partial/compressed palettes and control semantics remain unverified. A conventional 15 fps is assumed, not stored. Writer is packet-copy only; oracle None until verified. See Formats/Jam/SPEC.md.


## Jazz Jackrabbit 2 cutscene (J2V)

Sourcing rung 2: no compatible reference implementation found. GPL-3.0 NihAV and Jazz2 Resurrection are references for behavior only; the implementation is original managed C# using System.IO.Compression. The [wire specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/J2v/SPEC.md) records the sources and public sample index. Constructed tests cover three frames, a palette change, previous-frame copy and row-tail retention, malformed chunk lengths and packet-copy remux. No independent oracle has yet run; neither real-file frame comparisons nor performance measurements are claimed. J2V itself carries no audio or index.

The opt-in NihAV conformance fixture uses `NA_GAME_TOOL` (absolute executable path) and `J2V_SAMPLE_DIR` (directory of extracted .j2v samples), plus the existing FFmpeg oracle executable. It compares RGB24 frame by frame without retaining the decoded film in memory. The viewer test exercises a constructed two-frame clip, seek-back, J2V remux and conversion to AVI/ZMBV. These tests are not evidence of a successful run until executed.

## Kalisto CRH

The [reverse-engineering write-up](https://codecs.multimedia.cx/2023/08/) and [published format layout](https://wiki.multimedia.cx/index.php/CRH) informed an independent managed implementation: audio/video demux, byte-preserving original-header remux, RGB555 plane/tile reconstruction and DPCM sample reconstruction. Synthetic fixtures exercise both game geometries, intra/predicted frames, tile modes 0–2, both audio delta scales, malformed/truncated records and Viewer stepping/remux/conversion. Tile mode 3 and out-of-range DPCM accumulation are refused because their semantics are undocumented. [Sample directory](https://sembiance.com/fileFormatSamples/video/crhVideo/) located; no sample bytes or NihAV output measured. Set CRH_NIHAV_TOOL to the GPL-3.0 na_game_tool executable and CRH_DARK_EARTH_SAMPLES / CRH_NIGHTMARE_CREATURES_SAMPLES to the respective local sample directories to enable the optional CrhRealSampleOracleTests fixture. See [the framing specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Crh/SPEC.md) for the size convention, variant inference and limitations. No upstream code was copied.


## Karl Morton's Video Codec (KMVC)

Sourcing rung 1: FFmpeg's LGPL-2.1-or-later [kmvc.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/kmvc.c), copyright Konstantin Shishkov (2006). The [bitstream contract](Codecs/Kmvc.md) documents the fixed-stride canvas, palette metadata and eager flag refill. The encoder is independent and writes only method 3. Constructed packet tests cover fills, prediction, repeat and palette events; the AVI encoder oracle test compares RGB samples to FFmpeg. No measured sample results are claimed yet. The [FATE corpus](https://fate-suite.ffmpeg.org/KMVC/) contains LOGO1.AVI; the [larger corpus](https://samples.ffmpeg.org/V-codecs/KMVC/) includes twelve Team17 clips and baseball1.avi. Historical methods and 16x16 roots follow MultimediaWiki's published grammar. AVI palette-change chunks use Microsoft AVIPALCHANGE, are retained in packet-local data and are applied before the next picture. The opt-in KmvcRealSampleOracleTests fixture uses KMVC_SAMPLES for an RGB24 comparison. None of these additional paths has yet been independently verified.

## Kega Game Video (KGV1)

Sourcing rung 1: Daniel Verkamp's LGPL-2.1-or-later FFmpeg `kgv1dec.c`, corroborated by the MultimediaWiki Kega Video packet description. See [the bitstream specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Kgv1.md). Unit vectors exercise each opcode; the AVI encoder test compares packed RGB555 words against FFmpeg. The optional `KGV1_SAMPLES` conformance test covers `kgv1.avi` and `strider-attract-mountain.avi` from the public sample directory. No real-sample measurement or speed result is claimed before execution. Corrupt packets are rejected instead of concealed; RGB24 is quantized on encode, and native five-bit samples are preserved exactly.


## Kheops Studio Video (KSV1)

The [dexvert layout](https://github.com/Sembiance/dexvert/blob/a9fe8564c2e0b1aae1631529debc871bd0f6c6e9/bin/vibe2avi/kheopsStudioVideo/kheopsStudioVideo.txt) documents both size modes, XV and AA alignment, APC preload and the measured 200 Hz cadence. Rung 1 (public domain / Unlicense upstream); independently implemented from layout facts, not copied Python. Constructed tests cover these boundaries and metadata; no actual movie or independent decoder has been exercised here. APC packets are opaque, and the explicit issue scope excludes a writer. See [profile and refusals](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Ksv/SPEC.md).

## Klondike Moon VID/SEQ/SFX (#1303)

Public MultimediaWiki layout and April 2025 reverse-engineering report (rung 4); the GPL-3.0 NihAV game-tool archive and sample binaries could not be retrieved. No upstream implementation was copied. Constructed tests cover initial indexed picture, opaque companions, encoded update boundaries and truncation. No independent measurement has been made. Frame grouping, timing, palette changes and sound semantics remain unresolved; no registry or writer claim. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/KlondikeMoon/FORMAT.md).

Chunk-local pixel expansion now shares the structural token parser. Constructed vectors cover literal indices, runs of 0 and 255, empty updates, trailing data, truncation and the 64,000-pixel output bound. The destination location is explicit; offset endianness and frame assembly are still unverified. Both the direct sample URLs and the alternate MPlayer sample host failed to deliver the binary data; the reference archive likewise remains inaccessible. No independent output comparison was performed.

## Legend Entertainment Q

Rung 2: behavioral facts from NihAV's Q demuxer and the MultimediaWiki format description; no external implementation code was reused. See [the Q specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/LegendQ/SPEC.md). Synthetic header, palette, field, PCM and truncation tests cover the packet contract; no real-file or independent oracle measurement was executed. Full-frame decoding supports fill, masks, motion, prediction, mode 6/7 runs and version-7 compact colours; synthetic vectors only. Partial/interlaced picture decoding and picture encoding remain unsupported. Viewer integration has not been verified.


### Lord of the Rings AV container

The packet boundaries and initial audio prebuffer are specified in [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/LotrAv/FORMAT.md), using Michal Benes's LGPL-2.1-or-later engine and MultimediaWiki. Constructed packet tests are not independent oracle evidence; na_game_tool and retail clips remain unverified. The picture decoder uses two rotating buffers and the game's VGA component scaling; synthetic tests exercise current and previous picture references. Viewer tests exercise native save and conversion to AVI. Neither the tests nor the external oracle have been executed locally.

## LucasArts Dark Forces LFD resource demuxing

The [LFD specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Lfd/SPEC.md) records the RMAP layout, FILM command layout and provenance. XLEngine's actual repository license is MIT (rung 1), but its incomplete player is not ported. Constructed tests cover names, tags, packet boundaries, invalid lengths, direct resource access, FILM command ticks/layers and unknown opcodes, sparse DELT literal/RLE row segments, ANIM frame slices and PLTT ranges. No real archive, DOSBox capture, rendered frames, audio mixing or performance measurement has been verified. The visual renderer has synthetic pixel/palette expectations for layer ordering, position, visibility, integer velocity, clipping and animation wrap. The FILM stream carries one packet per tick and the archive as codec-private data, so the `LfdFilmDecoder` codec gives the registry and viewer a silent preview through the ordinary codec lookup, at a fixed 10 ticks/s because the real rate lives in CUTSCENE.LST outside the archive; `LfdSceneList` reads that rate for callers that have the list. PLTT cycle metadata, VOIC/CUST cue order, companion access and the external list grammar have constructed tests. Two additional readers corroborate inclusive DELT endpoints; animation frame selection follows the two Dark Forces engines rather than the conflicting general Landru description. Transitions, palette-cycle playback, fractional motion, audio mixing, game-specific state and real-file playback remain unverified. The public demo downloads failed in this environment.

## Lords of the Realm VAS (#1310)

Rung 4: [MultimediaWiki VAS](https://wiki.multimedia.cx/index.php/VAS), with [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0, rung 2 oracle candidate) identified but inaccessible for inspection or execution. No external implementation code was reused and no compatible reference implementation was located. The [structural specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Vas/SPEC.md) identifies the assumptions and refused capabilities. Constructed fixtures cover mode 0 and 1, frame windows, metadata, malformed indices and partial final-frame truncation; no real-file measurements or oracle captures exist. Standalone plane RLE fixtures exercise all four intra operations, skip/XOR delta operations and malformed runs. The delta polarity is not oracle-confirmed. Four-plane picture reconstruction uses the documented record fields and standard VGA addressing; the same-stem .256 companion is supported based on the retail depot file listing, with an explicit palette path for differently named assets. Constructed tests cover intra/delta pictures, reference preservation after errors and viewer opening. The plane-size convention, palette scaling, retail timing and compatibility remain unverified. No public muxer is provided because the issue explicitly declares the format read-only.


## LucasArts SANM/SMUSH (packet codec)

The packet layouts and decoding modes are adapted from FFmpeg's LGPL-2.1-or-later `libavcodec/sanm.c` (Cyril Zorin and Konstantin Shishkov). See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Sanm/SPEC.md) for mode coverage and remaining gates. Constructed packet tests are not independent measurements. The external oracle test constructs native ANIM/SANM file wrappers around independently encoded packets and compares RGB565 as `rgb565le` or indexed frames as indices plus the native palette. No passing external run or real sample corpus measurement has been established. Codec 44 is treated as the historical codec-21 alias and is not dispatched by current FFmpeg. Native container integration is tracked separately in #1313; ZNM decompression and viewer round trips remain pending.

## LucasArts SMUSH container

Rung 1: FFmpeg `libavformat/smush.c` (Cyril Zorin, LGPL-2.1-or-later), with SAN and SANM wire layouts cross-checked against MultimediaWiki. Constructed packet and palette vectors cover the two signatures, timing, interleave, exact uncompressed remux, bounded gzip input, SHDR placement, Bl16 reset flags and truncation. The separate SAN subchunk view classifies IACT audio only when code=8/flags=46 (ScummVM GPL source consulted for behavior only; no code reuse). The external tests include raw 37/47 objects, NPAL/XPAL palette changes, Bl16 RGB565 and both Wave header variants in mono/stereo; the opt-in SMUSH_SAMPLES corpus checks ffprobe stream and coded-packet hashes and remux equivalence. No real-file or external pixel/PCM measurement has been completed. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Smush/SPEC.md).

## LZANIM (.lza), #1314

Original July 1996 [LZA.TXT](https://files.mpoli.fi/unpacked/software/programm/general/lzanim2.zip/lza.txt) and the [CAR01.LZA hex view](https://files.mpoli.fi/unpacked/software/programm/general/lzanim2.zip/car01.lza) establish the file and first two record headers (v2, 72 records declared, 78 x 29, 40 ms, 771 and 955 bytes). This is byte-level inspection, not playback validation. Rung 3 for the format; rung 2 for the independently specified LZO1C token grammar derived from GPL LZO 2.10. No GPL source is incorporated. Synthetic fixtures cover v1/v2, palette, sparse updates, malformed data and line counts. Set LZA_CAR01_SAMPLE to the extracted original sample for the optional test. DOS player/converter comparison and real v1 sample remain unverified. Read-only per issue scope.

The first CAR01.LZA image block was independently decoded from its published hexadecimal representation using LZO 2.10 `lzo1c_decompress_safe`: 945 compressed bytes, 2,262 output bytes (78 × 29), SHA-256 `3382407160d41b89178cad4ec30ba5e5a6a0734ed408d8608945a2e4332f622c`. The optional sample fixture checks the compressed and decoded hashes. Both synthetic LZO1C-9 compressor vectors were also regenerated and decoded successfully by LZO 2.10. These are independent compression-layer observations, not a run of the managed decoder or original player. The full animation remains unverified.

## Machine Hunter / Eurocom FMV (AFMV)

Independent rung-4 container implementation from the [Machine Hunter FMV](https://wiki.multimedia.cx/index.php/Machine_Hunter_FMV) and [Eurocom FMV](https://wiki.multimedia.cx/index.php/Eurocom_FMV) layout descriptions. No compatible code was found and the GPL NihAV archive could not be retrieved. The [dexvert sample index](https://sembiance.com/fileFormatSamples/video/machineHunterFMVVideo/) lists ten files, but attempts to retrieve binary data failed. Synthetic NUnit fixtures cover packet boundaries, round-trip header and payload preservation, truncation, refusals and indexed skip/run reconstruction with caller-supplied extent; no oracle or actual sample was measured. The frame-length interpretation, dimensions, cadence and palette semantics need confirmation against NihAV before registering a picture decoder. See the [specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/MachineHunterFmv/SPEC.md).

## Bitmap Brothers JV container

Rung 1: FFmpeg `libavformat/jvdec.c` and `libavcodec/jvdec.c` (Peter Ross, LGPL-2.1-or-later). Constructed indexed PCM8 and palette fixtures cover packet copy and truncation; an external FFmpeg RGB24 check uses a solid-colour packet. Neither real-file comparisons nor external checks have yet been executed. MultimediaWiki's palette ordering conflicts with the FFmpeg decoder; the latter is followed. Pixel coding belongs to #1203.

The opt-in `JV_SAMPLE_DIR` comparison covers the published E_INTRO.JV corpus via ffprobe, FFmpeg frame hashes and PCM, but has not been executed.

## Bethesda Softworks VID (#1200)

The native packet-copy path follows FFmpeg's LGPL demuxer (rung 1; notice beside the implementation). The constructed fixture exercises palette, intra and row-offset delta blocks, initial and subsequent PCM, delays and EOF. FFmpeg RGB comparison is supplied as an external-tool test; no measured result or real-file coverage is claimed yet. Managed pixel decoding and encoding are tracked by #1201; viewer integration is unverified.


### Bitmap Brothers JV video

Sourcing rung 1: FFmpeg `libavcodec/jvdec.c`, Peter Ross (2011), LGPL-2.1-or-later. The packet preamble, BTC row orders, palette expansion and palette-only behaviour follow that decoder. The writer independently implements the inverse, using solid or recursive BTC pictures with a fresh palette; colours outside the exact six-bit RGB ladder are refused. Constructed unit vectors exercise every block depth, mask order, palette changes, repeat blocks, truncation and 1920x1080 geometry. No measurements or FFmpeg execution have yet been performed. Corpus: https://fate-suite.ffmpeg.org/jv/ and https://samples.ffmpeg.org/game-formats/jv/. Native JV container integration is tracked separately in #1202.

### Beam Software VB Video

Rung 1: FFmpeg's `libavcodec/vb.c` (Konstantin Shishkov, 2007, LGPL-2.1-or-later) converted to bounded managed packet parsing, corroborated by [Beam Video](https://wiki.multimedia.cx/index.php/Beam_Video) and [SIFF](https://wiki.multimedia.cx/index.php/SIFF). The independent encoder emits full palettes, solid/literal blocks and unchanged delta blocks. The constructed FFmpeg SIFF oracle test compares native PAL8 indices and BGRA palette bytes. The sample index lists FANT.VB and INTRO_B.VB; sample measurements and package SIFF mux/reader integration (#1198) are not yet verified. No frame count or external conformance result is claimed. RGB555, incomplete 4x4 blocks and transparent/non-indexed encoder input are refused; empty/no-video packets repeat the previous image intentionally rather than alternating stale buffers.

## Caiman MXV (#1207)

Legacy packet tables independently implemented from the [published layout](https://wiki.multimedia.cx/index.php/MXV) (sourcing rung 4); the GPL-3.0 [NihAV game tool](https://nihav.org/game_tool.html) is an oracle candidate, not a code source. See [the specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Mxv/SPEC.md) for field preservation, assumptions and refusals. Synthetic tests plus an opt-in real-file remux conformance test (`MxvEncoderOracleTests.LegacyCorpusRoundTripsThroughNihav`), using `NA_GAME_TOOL`, `MXV_SAMPLE_DIR` and `FFMPEG` or PATH. The test compares independent original/remux RGB24 output, frame counts, dimensions, and PCM bytes; it has not been executed. No sample bytes or captured external oracle results, no performance measurements, and no newer FHDR/Vorbis support.

## Beam Software SIFF / VB

Issue #1198: FFmpeg `libavformat/siff.c` and `libavcodec/vb.c` (LGPL-2.1-or-later, copyright 2007 Konstantin Shishkov) are rung-one sources. MultimediaWiki documents FCP and RGB555 headers and packed PCM. Constructed tests cover VBV1 version 1/2 headers, motion and interleaving, SON packed PCM groups, native FCP frame boundaries, truncation and indexed palette changes. These are not measurements against real samples. FFmpeg only supports version 1 and basic PCM. RGB555, FCP audio, palette and timing follow the format facts independently established from MultimediaWiki and NihAV (AGPL, rung two; no implementation copied). Constructed tests cover these variants and viewer conversion. FFmpeg tests compare RGB24 for a constructed clip and opt-in real indexed clips (SIFF_SAMPLES); no oracle run is claimed yet. No writer per the issue's legacy read-only scope. See [FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Siff/FORMAT.md).

### Brainstorm Technology DMV (#1205)

Physical framing derived independently from [MultimediaWiki DMV](https://wiki.multimedia.cx/index.php/DMV) and the [reverse-engineering notes](https://codecs.multimedia.cx/2025/11/some-words-about-dmv-format/), sourcing rung 4. No compatible code was located; the GPL-3.0 [NihAV Game Tool](https://nihav.org/game_tool.html) archive was not retrievable, so rung 2 oracle evidence is unavailable and no source code is reused. Synthetic region tests check both block boundaries, exact packet-copy including padding and rejection of truncated blocks. They do not establish legal coded pictures, PCM sample interpretation, dimensions or timing. No size/speed measurements, reference playback or external conformance results are claimed. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Dmv/SPEC.md).

## Ascon AN15 header investigation (#1195)

The [field specification](ascon-animation-spec.md) documents the published header and index layout. The internal header tests construct byte arrays and check individual values and rejection of truncated or invalid fields. These are unit test expectations, not measured oracle results. No registered container, frame decoder or muxer is claimed; complete chunk framing, real sample and independent oracle output are still needed. See [codec-investigations.md](codec-investigations.md#ascon-animation-an15--issue-1195) for provenance and the unresolved evidence.

The palette parser now also preserves the 768 VGA palette bytes and the remaining opaque lookup bytes as slices of a caller-bounded PALT chunk. Tests cover boundary rejection and backing-buffer identity; neither the outer extent nor the colour conversion is inferred. The source archive was rechecked without success.

## Bethesda VID video

Rung 1: FFmpeg's LGPL-2.1-or-later decoder by Nicholas Tung (2007), plus its native demuxer for packet boundaries. Constructed NUnit cases exercise literals, cross-row repeats, skips, row offsets, palette expansion, malformed packet rollback, independent intra encoding at 1x1, odd and HD dimensions, exact RGB indexing, rejection of excess colors and transparency, and inherited-palette seek behavior. Conditional Viewer cases exercise native VID-to-AVI-to-VID conversion, packet durations and the Vidcom64 image-extension collision. Playback uses individual native frame delays; fixed-rate transcoding uses their average, and native packet-copy remux retains individual delays. The encoder has no independent verification yet (`None`); the corpus and viewer need the native container from #1200. No external dependencies or measurements are claimed.

### Ascon SKS (Patrician II)

Independent implementation from the [MultimediaWiki SK10 description](https://wiki.multimedia.cx/index.php/Ascorn_SKS) and the [NihAV author's chroma note](https://codecs.multimedia.cx/2025/12/these-weeks-in-na_game_tool/) (sourcing rung 4; GPL-3.0 NihAV is a proposed rung 2 oracle, not copied). Constructed baseline JPEG frames check header/index geometry, timestamps, direct frame access, truncation, packet-copy preservation and the expected exchanged-chroma RGB transform. These tests are not independent game-file evidence. No accessible real SKS sample or runnable NihAV archive was obtained. The little-endian, absolute-offset and total-file-size conventions remain unverified; the limited writer refuses unknown original size conventions and non-native streams. No audio or palette chunks are documented. See the [format contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/ascon-sks-format.md).

## Castles II M (`byon-m`) — tiled grayscale decoder and intra-only fixture writer

MultimediaWiki specifies the 16-byte BYON PIZZA header and the three 2x2 tile opcodes; Kostya Shishkov's 6 April 2025 report independently describes the 64 grayscale values and previous-frame skips. The na_game_tool release page lists Castles 2 support in 0.4.0. No upstream implementation code was reused: NihAV is GPL-3.0 and serves only as a specification/oracle target.

The decoder expands six-bit inverted samples to Gray8, carries positive skips from the previous picture and rejects invalid first-frame skips or incomplete tile grids. The fixture encoder accepts only exact 64-level Gray8 and emits independent tiles; the writer refuses delta packets and timing fields. No audio layout is documented in the accessible reference; PCM presence and handling remain unverified. No index, timestamps or frame-rate field is documented.

The following remain hypotheses pending an original sample: little-endian words, payload-only frame lengths, raster tile order and standard bit-replicated grayscale expansion. The optional `NA_GAME_TOOL` / FFmpeg fixture test checks the intra encoder and writer; `CASTLES_M_SAMPLE` enables frame-by-frame comparison of our decoder against an original file. Neither external test has been executed here. Keep #1208 open and retain its missing-format entry until real-sample and viewer evidence is recorded. See [the format specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/castles-ii-m-spec.md).

## CD+Graphics packet container

The 24-byte packet layout, 300 Hz clock and FFmpeg key flag convention are documented in [SPEC.md](Formats/Cdg/SPEC.md). Sourcing rung 1: Michael Tison's LGPL-2.1-or-later FFmpeg demuxer (`libavformat/cdg.c`), cross-checked with Jim Bumgardner's CD+G Revealed. Packet-copy muxing is original and preserves parity and idle packets. Synthetic timing, truncation and remux tests plus an FFmpeg writer test are provided. Set CDG_SAMPLES to a folder containing the karaoke corpus to compare packet SHA256, timestamps, key flags, stream geometry and duration against ffprobe. The real corpus test has not yet been executed.

The graphics decoder follows FFmpeg's LGPL cdgraphics.c (Michael Tison); it outputs RGBA and skips idle packets. The original managed encoder selects an RGB444 palette and emits XOR tile bitplanes over a memory preset. The viewer replays palette-dependent key packets from the beginning, holds the previous picture over idle slots and consumes batched command output. The CDG_SAMPLES oracle also compares each RGB24 frame hash against FFmpeg's framemd5 without materialising all frames. Synthetic and external oracle tests are provided. FFmpeg 7.1.5 (Debian 7.1.5-0+deb13u1) decoded the original 17-packet command vector and a separate five-packet multicolour tile vector without diagnostics (15 and 5 RGB24 frames respectively); ffprobe confirmed the command vector's 300 Hz timestamps and key flags. CdgCapturedOracleTests checks these captured frame hashes and exact muxed stream digests in the fast tier without FFmpeg. Managed comparison awaits CI; corpus measurements remain outstanding.

## Celestial Impact DXV (#1211)

Rung 4: [MultimediaWiki framing](https://wiki.multimedia.cx/index.php/Celestial_Impact_DXV). Rung 2 oracle candidate: [NihAV Game Tool](https://nihav.org/game_tool.html) (GPL; archive retrieval failed). [dexvert's public-domain identification rule](https://github.com/Sembiance/dexvert/blob/a9fe8564c2e0b1aae1631529debc871bd0f6c6e9/src/format/video/celestialImpactDXV.js) confirms little-endian sizes and a compressed-frame upper bound (rung 1 factual constraints, no implementation copied). Packet-copy mux and bounded raw RLE expansion; control polarity accepted only when the output length proves the interpretation or both outputs agree. No palette layout, timing or pixel interpretation invented. Synthetic framing fixtures, no independent measurement yet. The [dexvert sample directory](https://sembiance.com/fileFormatSamples/video/celestialImpactDXV/) now provides a concrete original `intro.dxv` (22,520,527 bytes); binary retrieval was unsuccessful. Sample inspection, palette/RLE semantics, oracle output and Viewer playback remain outstanding. See the [wire contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/CelestialDxv/SPEC.md).

## CDToons (`QkBk`)

Rung 1: adapted from Alyssa Milburn's FFmpeg LGPL-2.1-or-later decoder. The [packet specification](Codecs/CDToons.md) records the definition and placement fields, PAL8 palette, row coding, expiry and Diff blocks. The writer emits independent literal sprites and alternating palette IDs. Synthetic tests cover rendering and round trips; the MOV FFmpeg oracle is scripted but not yet measured. No public Living Books sample corpus was located. Unknown metadata is ignored as in the reference; malformed packets are rejected, and cache/canvas limits are documented.

## Chewy CFO container

Rung 2: factual wire layout corroborated by [ScummVM's GPL-3.0-or-later CFO decoder](https://github.com/scummvm/scummvm/blob/master/engines/chewy/video/cfo_decoder.cpp) and [MultimediaWiki](https://wiki.multimedia.cx/index.php/CFO); no code copied. The reader reuses the FLIC decoder. Constructed packet, palette and truncation tests are not external conformance measurements. [NihAV game tool](https://nihav.org/game_tool.html) and real game files were not run. See the [wire contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Cfo/SPEC.md) for command/timing limitations.

### Cinepak for Sega (early Sega CD, #1215)

The early `sega` / `SEGA` codec remains unsupported. FFmpeg's LGPL-2.1-or-later
FILM demuxer recognises `cvid`, and its decoder's 2/6-byte framing correction is
for modified CVID. The six-byte Lemmings 3DO prefix is now covered by a
constructed packet-demux test alongside the existing two-byte and plain
variants. FILM refuses the early Sega CD tags explicitly rather than losing
video or misinterpreting their audio metadata. No external code was copied;
no early-codec RGB output, palette update or encoder interoperability has been
measured. See [the format boundary](Codecs/Cinepak/SEGA-SPEC.md).

### AMV container

FFmpeg amvenc.c and avidec.c (LGPL-2.1-or-later, rung 1) and MultimediaWiki establish the zero-size list layout and codec identities. Constructed packet fixtures cover both streams, odd-sized video payloads and truncation. No independent execution or real sample comparison has yet been performed. AMV JPEG and AMV IMA ADPCM remain opaque; ordinary MJPEG and PCM are not substitutes. See [specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Amv/SPEC.md).

## SWF embedded media

FFmpeg swfdec.c/swfenc.c (LGPL-2.1-or-later, Fabrice Bellard and Tinic Uro) and Adobe SWF v19 guided tag handling. Constructed FWS/CWS, multiple-character, truncation and remux tests are in Formats/Swf. No external sample measurements have been captured yet; ZWS and JPEG muxing have constructed packet tests; full oracle comparisons remain open. ZWS uses a bounded managed LZMA1 decoder adapted from Igor Pavlov's public-domain SDK.

The SWF regression fixture accepts `SWF_SAMPLE_DIR` (the extracted [FFmpeg sample corpus](https://samples.ffmpeg.org/SWF/)); the viewer test opens, steps, saves and converts a constructed Screen Video clip. The sample oracle is opt-in and its results have not yet been measured. The writer defaults to FWS; CWS uses the BCL and ZWS uses a bounded greedy LZMA1 encoder. Its external encoder conformance remains to be verified.

JPEG3 alpha decoding follows Adobe SWF v19 (zlib opacity plane) and the observed premultiplied-color semantics described in Ruffle's render/src/utils.rs (MIT/Apache-2.0; independently implemented here, no source copied). The constructed JPEG3 test checks straight RGBA and exact alpha length; no external alpha sample has been compared yet.

The ZWS writer's range coding follows the public-domain LZMA SDK, with a fixed 64 KiB dictionary and one candidate per hash. CompressionWorkbench's published package targets net10.0, unlike this net8.0 package; no new dependency is introduced. The 100 KB repeated-packet test exercises matches beyond the dictionary size.

## AMV video (#1418)

- Fixed SP5X Q60 tables, Annex K Huffman codes and bottom-up 4:2:0 scans; see [packet specification](Codecs/Amv.md).
- The AVI `AMVF` alias permits an independent FFmpeg writer comparison. The constructed grayscale-bar oracle requires at least 40 dB PSNR; it has not yet been executed.
- Native AMV container integration depends on #1417; FATE and player samples have not been compared. Decoder preserves native full-range YUV420P8 planes. A generated FFmpeg AMVF AVI corpus comparison allows at most four sample levels of IDCT rounding difference; this test is not yet executed. The shared JPEG reader may conceal malformed entropy after valid packet framing.

## AJPG camera Motion JPEG (`AJPG`)

See the [packet specification](ajpg-spec.md). Rung 1: Jack Dunford's FFmpeg decoder proposal #22917 (LGPL-2.1-or-later, notice beside the codec) for the four-plane layout. Rung 2: static analysis of the vendor decoder `aoxdxipl.ax` for the 12-byte camera header, the table rules, the scan end without EOI and the BGGR filter layout; the same DLL under Wine is the oracle. Both public corpus files decode with a mean absolute difference below one level against the vendor's output; the vendor decoder reads the writer's packets. Not bit-exact: the vendor mirrors its picture, offsets it by a pixel and interpolates green differently.

## Sony X-OCN and Sony RAW (MXF identification only)

Rung 1 for factual identification: MediaInfoLib's BSD-2-Clause-style MXF
coding and container labels and Dec18 Studios' MIT X-OCN essence key
recognition. No implementation code is copied. The vendor's sample links,
contradictory quality inference in a second metadata parser, and exact
identifier contract are recorded in [sony-raw.md](Formats/Mxf/sony-raw.md).
Tests use a synthetic MXF with rewritten labels and a thousand single-byte
opaque payload mutations; they establish named refusal, not pixel decoding.
Real Sony sample clips and RAW Viewer exports were not available to the tests.
No encoder exists, no external oracle has read any writer output, and no
size/speed or pixel-fidelity measurements are claimed.

## NuppelVideo / MythTV NUV

Wire framing follows FFmpeg's LGPL-2.1-or-later `libavformat/nuv.c` (rung 1); VLC was consulted for index field offsets only. Constructed packet-copy cases cover both signatures, native framing, MPEG-4, PCM/MP3, text and truncated payloads. An external FFmpeg PCM test reads the muxer's audio back bit-exactly; RTJPEG/LZO pictures are covered under NuppelVideo RTJPEG above. Real corpus comparisons remain unmeasured. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Nuv/SPEC.md).

MythTV Q/K seek structures and original recorder sync offsets were checked against `fixes/0.22` `format.h` and `NuppelVideoRecorder.cpp` (wire facts only). Constructed tests cover valid and damaged Q tables; no claim about real indexed recordings until corpus measurements run.

The muxer generates R and S/V records at safe keyframes, and a sparse Q table for MythTV using the original recorder's offset convention and nominal keyframe distance. It never copies stale file offsets or invents K corrections. Generated-index and dynamic S/M refusal cases are included.

### DXA encoder and codec tests

Codec contract in [the packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/dxa-codec-spec.md); the decoder is the one described under DXA (Feeble Files / ScummVM) above. Constructed vectors cover every block opcode, both method-12 layouts, XOR and palette-only repeats, and the encoder's exact indexed path, XOR choice, NULL repeats and periodic palette-carrying key frames. EncoderOracleTests asks FFmpeg to decode encoder output in a hand-built header and through the package muxer; a Viewer test steps, saves and converts an encoded clip to and from ZMBV AVI. Methods 4, 6 and 7 remain refused. No performance measurements were made.

## Metal Gear Solid: The Twin Snakes VP3 (`MgsVp3`, `.vp3`) container

Sourcing rung 1: FFmpeg's `libavformat/mgsts.c` (Paul B Mahol, 2012, LGPL-2.1-or-later) is an existing demuxer, despite the issue originally listing none. Its count/rate field order is used instead of the reversed order described by MultimediaWiki. See [the layout and behaviour specification](Formats/MgsVp3/SPEC.md) and adjacent attribution. Packets remain slices of the input, with padding skipped and VP3 key-frame flags derived from the frame header. There is no separate seek table or known audio/subtitle track in this extracted movie representation. No writer per the issue's read-only policy.

Synthetic unit tests cover header fields, timing, packet boundaries, empty packets, unknown tags and damaged lengths; a constructed VP31 clip has FFmpeg/ffprobe packet and planar decode comparisons, and the viewer test opens, steps and converts it. Real-file measurements have not been performed: the three samples are listed at https://samples.ffmpeg.org/game-formats/mgs1-vp3/ but could not be downloaded in this environment. Set `MGSTS_SAMPLES` to that directory for the opt-in corpus comparison. No performance numbers or oracle successes are claimed before execution. The generated API reference is regenerated from the reader's XML documentation by the normal package-reference workflow.

## Motion Pixels Video (MVI1/MVI2)

Packet decoding adapts FFmpeg's LGPL-2.1-or-later `motionpixels.c` (Gregory Montoir) and `motionpixels_tablegen.h` (Reimar Döffinger). The specification is [Motion Pixels packet coding](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/MotionPixels/SPEC.md). The encoder's rectangle selection and adaptive delta quantization are original. Synthetic fill, repeat, Huffman, malformed input, AVI round-trip, small/odd/large dimensions and dense frame tests are supplied; a test-only native MVI wrapper also enables FFmpeg RGB555 comparison for synthetic fill and dense delta writer packets. No sample corpus or successful external writer verification is claimed until run. FFmpeg has no RIFF codec mapping for MVI1/MVI2; native MVI container implementation is tracked in #1326. The updated MultimediaWiki revision 16125 establishes distinct Video for Windows packet syntax. Rung 2: the original parameterized AVI reconstruction derives behavior from the AGPL-3.0 [NihAV mirror](https://github.com/chiririll/nihav/blob/main/nihav-misc/src/codecs/motionpixels.rs), without copying or translating its implementation. It handles all five classic modes, split field streams, smooth deltas, chunked maps, supported low-resolution and crop geometries, golden-frame state, and orientations. The remaining refusals are named in the specification and README. The writer emits classic/extended fill maps, bounded tiled fills and repeat packets; native adaptive writing is unchanged.

The Video for Windows fill decoder also accepts the documented top-down orientation flag and rejects a handler/compression-suffix mismatch. A viewer service fixture exercises encoding from ZMBV to both AVI variants, backwards stepping, and converting the reconstructed RGB555 pictures back to ZMBV. These tests are synthetic and do not establish original-file interoperability.

Native chroma uses the FFmpeg `av_clip_intp2(x, 5)` range -32..31; a regression vector exercises saturation past +15. The native sample test is opt-in via MOTION_PIXELS_SAMPLES and compares complete INTRO.MVI and INTRO-partial.MVI packets in RGB555, with a test-only packet splitter.

The opt-in MOTION_PIXELS_VFW_SAMPLES fixture checks 101 published stored-order RGB555 MD5 values across L1GS5.AVI, L3AS5.AVI, BKGFILE2.AVI, SHOT09.AVI, MVITEST.AVI, L2KPU.AVI, sirius.avi and SEVEN1.AVI. Values are from NihAV's public test vectors (blob 6e536b3f0732f377d938d3b220079ff095407096); samples are not redistributed. The comparisons and independent AVI writer reading still need to run before an oracle claim is made.

## Aware Motion Wavelets (MWV1)

The partial intra-frame decoder follows the [recovered bitstream specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/MotionWavelets/SPEC.md). Sourcing rung 2: fixed codebook values from NihAV; no AGPL implementation code reused. Constructed packet tests cover neutral frames, coefficient repetition, bounds and named refusals. The internal version 3/4 intra writer inverts synthesis algebraically, quantizes and writes the ordinary coefficient syntax, preserving a supplied complete AA tag. Constructed AVI and frame tests exercise the writer without claiming the opaque header fields are understood. Published NihAV first-three-frame hashes and opt-in full-film dump comparisons are recorded in the conformance tests. Vendor BGR24 comparison, NihAV's published YUV digests, the complete AVI corpus and independent reading of writer output remain unverified; no generic encoder is registered. Issue #1427 remains incomplete.


### Creative ZEN CMV (read-only)

Sourcing rung 4: [MultimediaWiki CMV revision 13693](https://wiki.multimedia.cx/index.php?title=CMV&oldid=13693), with [WAVE framing](https://mmsp.ece.mcgill.ca/Documents/AudioFormats/WAVE/WAVE.html) and [IMA ADPCM](https://wiki.multimedia.cx/index.php/Microsoft_IMA_ADPCM). The historical [encoder discussion](https://forum.videohelp.com/threads/314874-Creative-Media-Format-(-CMV)-proof-of-concept-encoder) reports both experimental converters and playback failures; neither a usable licensed implementation nor genuine device footage was located. The EA CMV samples linked by the wiki are unrelated. No external code was copied; the existing managed JPEG reader is reused.

The synthetic NUnit fixture checks RIFF boundary detection beyond the normal probe window, exact ADPCM and JPEG packet bytes, timing, crop geometry, last-chunk trimming and truncation. These are specification-derived expectations, not measured device results. The header's alignment and timing interpretations are community observations, not vendor-confirmed. Original sample playback, independent packet comparisons, unknown RIFF metadata and alternate versions remain unverified. Read-only per #1431, so no muxer, encoder, VerifiedBy claim or writer-oracle test is applicable.

## Caimans 2.2 GBA video (#1429)

The vendor's [2.x](https://www.caimans.net/gbavideo/demos2.shtml) and [Pro](https://www.caimans.net/gbavideo/demos.shtml) demo listings and the [mobipeg fork](https://github.com/quatric/mobipeg) restore the evidence missing from the original issue. The 2.2 packet contract and licence provenance are recorded in [Caimans22.md](Codecs/Caimans22.md). Tests construct codebook/raster packets and check the five-bit reconstruction and state transitions; these are synthetic expected values, not captured oracle output. A simple-cell key-picture writer uses an independently generated palette. No real-ROM frame counts, timings, compression comparisons, hardware verification or independent writer decode have been measured. The recovered fixed-address 2.2 cartridge now has a reader and template writer that retain the player prefix, record spacers and audio tail. Synthetic tests cover exact remux, replacement padding and viewer opening, stepping, same-container save, explicit template-preserving lossy re-encoding and AVI conversion. The player cell capture in mobipeg's handoff (raw 75 75 75 75 E3 C5, output words 2300 and 1F00) is an independent known-answer vector; it is not a full-ROM measurement. Set CAIMANS22_SAMPLE to the supported Bad Boys 2 ROM and FFMPEG to mobipeg's ffmpeg to compare every native BGR555LE pixel; set CAIMANS22_ORACLE=1 to additionally compare a newly encoded, padded synthetic cartridge. Neither oracle test has run. The ordinary upstream FFmpeg build lacks this decoder. Other 2.2 ROM layouts, audio pipeline integration and real-ROM viewer validation remain gaps. The shared CaimansAdpcmCodec independently encodes and decodes unsigned PCM buffers with continuous state; calculated high-magnitude and silence tests are unrun. REFERENCE.md is generated from the source XML documentation and is not manually edited.

## Caimans Pro GBA video (#1429)

The [mobipeg decoder and demuxer](https://github.com/quatric/mobipeg) and its `doc/caimans_handoff.md` describe the recovered Pooh HQ layout, 1068 decoded YUV410 pictures and upstream hardware validation. No such measurements have been executed for this package. The [packet and cartridge specification](Codecs/CaimansPro/SPEC.md) records bounded ROM table access, intra/inter VQ decoding, syntax-only picture boundary parsing and flat intra encoding by inverse VLC lookup. The recovered fixed-offset ROM reader and exact-template writer keep the original tables, terminal record and compressed audio. Synthetic tests cover odd geometry, independent planar values, inter skip, truncation, flat encoding, cartridge boundaries and exact remux; they are unrun. Set CAIMANS_PRO_SAMPLE to the recovered Pooh HQ cartridge and FFMPEG to mobipeg to compare all 1068 native YUV410 pictures; the reference's terminal record is excluded from that comparison. The opt-in viewer test opens, seeks, saves and converts that same ROM to RGB AVI. Set CAIMANS_PRO_ORACLE=1 for the independent writer test, which replaces the larger final picture in a synthetic cartridge using optional-header padding and compares its native YUV410 samples. The new exact-extent encoder also writes inter pictures using intra-coded macroblocks, preserving key flags and refusing pictures too large for their template. None of these tests have run. The viewer dialog does not offer template-free cartridge output or route Caimans textual identities as raw video. General resized Pro ROM encoding, unrecovered hold timing, viewer audio transcoding and other revisions remain gaps. No external oracle claim.

## Microcosm CA2 (container and scalable RLE, #1321)

Source rung 4: [MultimediaWiki CA2](https://wiki.multimedia.cx/index.php/CA2) and the [original September 2024 reverse-engineering article](https://codecs.multimedia.cx/2024/09/a-look-on-some-of-psygnosis-formats/). No LGPL-compatible implementation was located; the intended rung-2 [NihAV game tool 0.6.0](https://nihav.org/game_tool.html) is GPL-3.0 and was not copied or translated. The [CA2 specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/ca2-container-spec.md) documents the provisional wire interpretations: payload-size basis, structural byte-order inference, one-byte mode selectors, native palette components, row-major groups and 16-bit commands.

Constructed tests cover all five documented modes, both 16-bit command orders, column interleaving, even/odd reference histories, failed-update atomicity, packet-copy equality, ambiguous framing and malformed input. A viewer test covers signatureless opening, stepping, exact CA2 packet-copy saving and conversion to AVI using the existing 25 fps fallback. No CA2 encoder is provided; this is a read-only game playback format.

The [public sample directory](https://sembiance.com/fileFormatSamples/video/ca2Video/) lists six CA2 files, but neither samples nor oracle archive could be retrieved. `EncoderOracleTests.Ca2PacketCopyCanBeReadByNihavWhenSampleIsAvailable` accepts a single CA2 file or a directory via `CA2_SAMPLE` and the executable via `NA_GAME_TOOL`; it compares remuxed bytes and every expanded RGB24 picture against NihAV's independent decode. The generated-fixture case `EncoderOracleTests.Ca2FixtureWriterCanBeReadByNihavWithoutGameSamples` needs only `NA_GAME_TOOL`: it uses the muxer to write two mode-0 intra frames followed by a mode-2 unchanged update, then compares the independent decode. Its little-endian fixture layout remains provisional until that check passes. The unit test also checks every truncation point in the third frame record for both byte orders and compares the two preceding decoded pictures. Neither oracle case has been run. No independent conformance, real-file viewer playback or performance result is claimed. The missing-format entry remains partial.

### Crusade FPK

Provisional packet-copy container only; [MultimediaWiki](https://wiki.multimedia.cx/index.php/Crusade_FPK) documents the record fields. [na_game_tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0, oracle only) could not be retrieved or run. No external code reused. No real samples or independent measurements; RLE/LZSS picture decoding, viewer playback and archive extraction remain unverified/unimplemented. See [the layout contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/crusade-fpk-spec.md).

### Microsoft Xbox XMV

- Source: FFmpeg `libavformat/xmv.c`, LGPL-2.1-or-later, Sven Hesse and Matthew Hoops 2011 (rung 1); see [Formats/Xmv/SPEC.md](Formats/Xmv/SPEC.md). The video is plain WMV2: the demuxer turns each little-endian 32-bit word around and rewrites XMV's coding-tool word into the four-byte WMV2 extension header, so the existing WMV2 decoder needed no change.
- Opt-in `XMV_SAMPLES`, FFmpeg n9.1, 16 public films (Monopoly, Thrillville, Xiaolin Showdown from samples.ffmpeg.org; three dexvert logos): all 7,841 demuxed packets match ffprobe's in stream, size, SHA-256, video PTS and key flag, and all 3,728 decoded pictures match FFmpeg's `yuv420p` byte for byte. `logos2p.fmv` has a frame overrunning its packet; both readers drop the rest of that packet and continue.
- Audio (Xbox IMA ADPCM, PCM) is exposed, not decoded. The writer (one picture a packet, at most one track) is checked by FFmpeg decoding its output to the same pictures as this package's decoder.

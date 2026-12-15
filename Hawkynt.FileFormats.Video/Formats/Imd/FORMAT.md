# Coktel Vision IMD demultiplexing

Sources: [MultimediaWiki IMD](https://wiki.multimedia.cx/index.php/IMD), [ScummVM Coktel decoder](https://github.com/scummvm/scummvm/blob/master/video/coktel_decoder.cpp) (GPL-3.0-or-later, behavioral reference only, no code reuse). The latter resolves ambiguities in the wiki. [ScummVM demos](https://www.scummvm.org/demos/) are candidate sample sources; no extracted files or captured oracle outputs are available yet.

## Wire contract

All integers are little-endian. The fixed prefix is 786 bytes (not invariably 816): zero handle, byte version (at least 2), byte feature mask, unsigned frame count, signed x/y/width/height, flags, unsigned first-frame offset, 768 bytes of VGA RGB palette. The offset determines the header extent. Version >=3 adds a standard rectangle count (0 or 1) and optional four signed words (x, y, width, height). Version >=4 adds a 32-bit position-table offset (zero means absent). Feature 0x80 adds a 32-bit coordinate-table offset; entries are signed inclusive left/top/right/bottom, with left -1 meaning default. Feature 0x40 adds signed sample frequency, slice size and initial slice count (negative frequency is absolute, negative count maps to -count-1). Feature 0x20 adds two unsigned buffer sizes, either two words or zero sentinel followed by two dwords. Buffer hints never drive allocations. Table ranges and frame offsets must fit the file. The first frame always uses the base rectangle; subsequent frames select per-frame, standard, or base rectangle.

Silent animation uses 12 fps; sound-bearing animation uses sample rate / slice size. Sound is unsigned mono 8-bit PCM. The video tag is IMD with a trailing space. The original header is codec-private data. Picture packets retain the complete coded payload (including type, partial palette and compressed bytes); packet-private bytes contain the selected rectangle and any complete palette update. An empty picture is a repeat. Only the first nonempty picture is considered independently decodable, conservatively.

Frame commands are words. FFF0 prefixes two ignored bytes and another command; FFF1 ends an empty frame, FFF2 and FFF3 end a frame after skipping a word- or dword-sized region. FF00 carries one audio slice; FF01 carries the initial slice count. FFF4 carries two reserved bytes and 768 palette bytes. A zero video command repeats the picture; ordinary nonzero commands give payload length plus two; FFFC uses a following dword length plus two. FFFD is a playback jump; this initial linear demux refuses it explicitly rather than silently dropping it. Audio timestamps count samples; absent audio on an ordinary frame yields a slice of silence. Position tables are exposed for inspection; coordinate metadata is retained. The demuxer refuses truncation, invalid ranges, or unsupported flow commands without allocating based on untrusted size hints.

## Acceptance

- Given a silent v2 file, when demuxed, then geometry, palette, 12 fps and coded packets are preserved.
- Given a sound header and slice commands, then audio has its own stream, sample timestamps and unchanged PCM bytes.
- Given a v4 file with coordinate and position tables, then offsets and effective rectangles are retained.
- Given a truncated packet or out-of-range table, then parsing or enumeration throws InvalidDataException.
- Given the format-specific read-only policy in #1216, no writer is registered; no remux or writer-oracle claim is made.
- Raw, RLE, LZ77 and scaled video modes are opaque at demux; a separate IMD video decoder and real-file playback verification remain required for viewer playback.

# Chewy: Esc from F5 — CFO wire contract

CFO is extracted from the game's cut.tap archive. This is a read-only video
container as specified by issue #1212; the archive itself is not a CFO file.
No engine execution, sound mixing or game-compatible writer is provided.

## Binary layout

All integer fields below are unsigned little-endian. The 22-byte header is:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII CFO followed by zero (signature) |
| 4 | 4 | Reserved zero |
| 8 | 2 | Number of top-level frame slots |
| 10 | 2 | Width |
| 12 | 2 | Height |
| 14 | 4 | Delay in milliseconds per slot |
| 18 | 4 | Absolute offset of first slot |

A slot starts with a 32-bit size, 16-bit type and 16-bit subchunk count.
Unlike standard FLC, there are no eight extra frame-header bytes.
ScummVM walks the stated subchunk count rather than relying on the outer size;
this reader does likewise because the outer size convention is not established
by a real sample. Video slots (0xF1FA) contain normal FLIC subchunks with
a 32-bit total size (including the six-byte subchunk header) and 16-bit type.
Known video types are 4 (palette), 7 (delta), 15 (byte run), 16 (copy)
and 18 (postage stamp). The packet contains these subchunks verbatim,
allowing the existing 8-bit FLIC decoder to preserve palette and delta state.

Subchunks inside command slots (0xFAF1) use a 32-bit payload size excluding
the six-byte subchunk header and a 16-bit command type. Commands are skipped, not executed;
this includes screen effects, music and sound. Each top-level slot consumes
one delay according to ScummVM, including command slots; only video slots
emit packets. Header count is not exposed as a picture count because it
includes commands. The stream uses a millisecond time base. A zero delay
means timing is unknown. A packet is marked independently decodable only
when it contains a full image and full palette replacement.

## Observable behavior

- Given a valid signature and header, when opened, then one paletted FLIC
  video stream with the declared dimensions and delay is reported.
- Given video and engine command slots, when packets are walked, then only
  complete video subchunks are returned, preserving their bytes and slot times.
- Given palette and delta updates, when decoded, then they use the preceding
  FLIC state and appear on the corresponding video frame.
- Given a truncated header, slot or subchunk, when reached, then an
  InvalidDataException reports the damaged structure; earlier complete
  packets remain available. No allocation uses an untrusted chunk size.
- Given a changed signature, when probed, then CFO is not recognized.
- Given a request to mux CFO, then no writer is advertised. No index is defined.

## Provenance and verification

Rung 2: independent implementation from factual format layout, not a port.
ScummVM's GPL-3.0-or-later decoder corroborates the layout and timing:
https://github.com/scummvm/scummvm/blob/master/engines/chewy/video/cfo_decoder.cpp
and https://wiki.multimedia.cx/index.php/CFO. No compatible CFO demuxer was
located in FFmpeg. NihAV's GPL game tool is the intended video-only oracle:
https://nihav.org/game_tool.html (na_game_tool -f cfo infile out.avi).
NihAV Game Tool 0.6.0 verified the constructed video-only wire profile
below. Native command execution and original-game samples still need evidence.


## Writing indexed video slots

Write the file header with the number of physical slots and set the first-slot
offset to 22 for a fresh file with no extra prefix. Keep one delay value for
all slots. Supply indexed 8-bit images and RGB palette entries. Emit a complete
palette in the first independently decodable slot. Later palette and picture
subchunks update the preceding state in their recorded order.

For NihAV compatibility, set the outer slot size to the sum of its subchunk
sizes, excluding the eight-byte slot header. Set the subchunk count separately.
ScummVM reads the count and ignores the outer size. Retain the original size
word for an unchanged slot during a byte-preserving remux. In video slots,
compute each subchunk size including its six-byte header. FLIC color type 4,
word delta type 7, byte run type 15 and copy type 16 can use the existing FLIC
payload contract. Type 18 carries a thumbnail. Retain any original thumbnail
payload when remuxing. Keep command subchunks opaque with their payload-only
length convention.

The three-picture vector uses width 4, height 2 and a delay of 80 ms. Write
these slots in order.

1. Write a type-4 palette subchunk with one packet, skip 0 and count 0 to
   replace all 256 entries. Entry `i` is `(i, 3*i mod 256, 255-i)`. Write a
   type-16 copy subchunk with the eight indices 0 through 7 in row order.
2. Write a type-4 subchunk with payload `01 00 03 01 c7 12 d3 00`. Its last
   byte aligns the subchunk. This changes palette entry 3 to `(199, 18, 211)`.
   Follow it with a type-7 subchunk containing `01 00 01 00 02 01 03 09`.
   This updates two indices at the end of the first row to 3 and 9.
3. Write a type-15 subchunk with `01 04 03 01 04 09`. The first row contains
   four copies of index 3 and the second row four copies of index 9.

The result is 878 bytes with SHA-256
`ee341bfbe8c231832c81f254357d4af2aa0c6921688dbbcef0fc312bdfaf5861`.
Insert an empty `0xFAF1` slot between the first and second pictures and
increase the header slot count to 4. The resulting 886-byte file has SHA-256
`3ac50a8bc5cc18d725233763c65c20c1e564f2b40ce4cf44c497142fd27d830f`.

With `na_game_tool -ifmt cfo input.cfo -ofmt imgseq output-%02d.ppm`, both
files produce the three expected visible RGB24 frames. NihAV treats the
header count as a picture count and reports EOF after producing the third
picture from the four-slot file. The no-command file reaches its declared
count. Preserve the physical slot count for ScummVM-style command playback.

| Frame | RGB24 SHA-256 |
| --- | --- |
| Palette and copy | `d0229d9dcfc71bc016136cc02d9372017b232545d8304babc03763168f6e74df` |
| Palette change and word delta | `dcfd6a78ba53f4a2c60a3dbb29f665ecc70d4d462d84c398c92fe489f6c037b3` |
| Byte run | `dda35bee15b7d0ac74a9889e3d19eacdd01a1b188bba51559ee1f141d3fda40a` |

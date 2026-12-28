# Mindjongg IPG tilesets

An IPG packages tile artwork and the settings the application uses to
place it. The images are complete BMP, GIF, JPEG or TGA files. Preserve
their encoded bytes, slot roles, metadata and presence flags for a
reversible structured writer. A single displayed image cannot supply
all the fields of a tileset.

All multibyte integers in this document are little-endian. Both verified
generations end with a four-byte CRC-32 of every preceding byte, with
the standard reflected IEEE polynomial and initial and final XOR of
`0xffffffff`. The CRC is outside all image ranges. A writer must
recalculate it when repacking. Validate image bounds against the
start of the CRC field.

| Image type | Payload |
| ---: | --- |
| 0 | BMP file with its file header |
| 1 | GIF file |
| 2 | JPEG file |
| 3 | TGA file |
| `0xffffffff` | Absent image |

## IPK01

The signature is `05 49 50 4b 30 31 01 00 00 00`. This consists
of an MFC archive string of length five containing `IPK01`, then
the 32-bit version 1. Next are two MFC archive strings containing
the displayed name and author. The archive length code is shared
by both fields.

| Count | Length code |
| ---: | --- |
| 0 through 254 | One byte with the count |
| 255 through 65,533 | `ff`, then the 16-bit count |
| 65,534 and greater | `ff ff ff`, then the 32-bit count |

For ANSI text, the count is the number of encoded bytes. For
UTF-16LE text, write the marker `ff fe ff` before the length code
and count UTF-16 code units. Neither text form has a terminator.
The native ANSI reader converts UTF-16LE to the current Windows
ANSI code page. Preserve the original serialized text form and
payload when repacking. Validate the entire encoded byte range
against the available input before reading it.

The 17 bundled samples use one-byte lengths and ANSI text.
The `mfc42.dll` bundled with Mindjongg 6.2 wrote and read ANSI
strings of lengths 0, 1, 254, 255, 65,533, 65,534, 65,535 and
65,536. It also read UTF-16LE strings at the same lengths and
consumed exactly the declared code units before the next field.
Native length prefixes at the two
transitions are `fe`, `ff ff 00`, `ff fd ff` and
`ff ff ff fe ff 00 00`. The verified DLL has SHA-256
`6cd7105ea47eaed3b07fc1d9fdb30e2cc9c3707821e140f0f95e2cfbde1ea9bb`.

A 72-byte fixed header follows, containing 18 32-bit words. Its
first 12 words hold rendering settings. The last six words,
starting at fixed offset 48, are group presence flags in order of
image group number. A nonzero word consumes one group of three
image records. Leave out the entire group for a zero word.

Group 0 is the preview, with the icon in slot 0. For the other
groups, slot 0 holds the tile atlas, slot 1 the mask, and slot 2
the separate edge artwork where present. The groups represent
the available tile sizes in ascending order. Sparse group
identities survive through the six flags, even though the
corresponding records are packed without gaps.

Each image record is three 32-bit words in the order absolute
offset, byte length, type. An absent slot in a present group
uses `0, 0, 0xffffffff`. Emit the index as three records per
present group. Copy the present images immediately after the
index, in index order, without alignment bytes. The preview
offset therefore points to the byte after the index when the
preview occupies the first slot. Read the group flags to determine
the number of records. The native reader uses these flags and
does not need to infer the count from the first image offset.

The fixed words at offsets 12, 40 and 44 are the observed tile
count, atlas columns and atlas rows, respectively. For example,
the original `classic.ipg` contains 36 tile identities and a
9 × 5 atlas, leaving cells for auxiliary artwork. Preserve the
remaining opaque settings as 32-bit words. Group-presence words of
one, with zero for disabled groups, match the reference files.

Mindjongg 6.2's loader at PE virtual address `0x00415b73` reads
the two strings, twelve settings and six group flags before
reading the records for each enabled group. The verified game
binary SHA-256 is
`76ef89233dfae90d9b8083e58a90a4ec74f4a358bf95bb13a919047ad71de31e`.
Its help states that 6.2 has no tileset creation command.
[Mindjongg 6.2 installer](https://ftp.icm.edu.pl/pub/winsite/winxp/games/mindjongg6_2.zip).

## IPK03

Begin with a 32-bit UTF-16 code-unit count of five, then `IPK03`
encoded as UTF-16LE without a terminator. At offset 14, write the
32-bit version 3. The next three 32-bit words contain the tileset
identifier and two opaque values that are zero in all reference
files. Starting at offset 30, write four strings in the order name,
description, author and organization. Each string has a 32-bit
count of UTF-16 code units followed by that many UTF-16LE code
units without a terminator. Count a surrogate pair as two units.

The four strings are followed by ten 32-bit words. The first
seven are tileset-wide settings. Words 7 through 9 are presence
flags for three ordered size groups. Read one 100-byte size
record per nonzero flag, in flag order, without placeholders
for disabled groups. The image data starts after the last group
record. All bundled files have only the first group enabled.
The original reader and writer both support three flags.

| Offset | Bytes | Meaning |
| ---: | ---: | --- |
| 0 | 16 | Four rendering settings, preserved as 32-bit words |
| 16 | 4 | Number of tile identities |
| 20 | 4 | Number of atlas columns |
| 24 | 4 | Number of atlas rows |
| 28 | 12 | Size group 0, 1 and 2 presence flags |

Within each 100-byte size record, offsets are relative to that record.

| Offset | Bytes | Meaning |
| ---: | ---: | --- |
| 0 | 12 | Tile atlas record |
| 12 | 8 | Two additional 32-bit settings |
| 20 | 4 | Atlas width in pixels |
| 24 | 4 | Atlas height in pixels |
| 28 | 12 | Mask record |
| 40 | 12 | Auxiliary image record |
| 52 | 48 | Twelve additional 32-bit settings |

Image records are absolute offset, type, byte length. An absent
image uses type `0xffffffff`, length zero and the offset it
would occupy if present. For contiguous writing, this is the
current image-data cursor, which advances only for a present
payload. The original editor template `editor.ipe` uses absent
atlas and mask records followed by a present auxiliary image.
The reader can use the same structure for `.ipe` when detected
by content.

The native writer places all enabled group records before the
first payload. It then writes the images in group and slot order
without padding, followed by the CRC. The atlas size fields
describe the tile image, including cells beyond the tile count.
Preserve all twelve trailing fixed words as metadata. Their
semantic names and valid authoring ranges require the original
editor's configuration data.

Headless Ghidra identifies the 7.0.5 reader at `0x00414f70` and
the writer at `0x00414560`. Both read or write every enabled
group, including the per-group image lengths and offsets.
The writer computes its first payload offset as the end of
the flags plus 100 times the count of enabled groups.
The verified 7.0.5 executable has SHA-256
`2dbb542d5d42c1daf64f71b7837c4cf178d91bd78d75b0633066d434ef240a33`.
The original archived ZIP has SHA-256
`4890393c999cfb38c23cbac74cdd37defd1eca51507acc1cacba2a277c574284`.
[Mindjongg 7.0.5 vendor snapshot](https://web.archive.org/web/20070317202005id_/http://www.mindertech.com:80/product/mindjongg7.0.5.zip).

## Verification

An independent structured repacker reproduced all 17 IPK01 and
18 IPK03 files from the original installations byte for byte,
including the editor template and every checksum. Deark
extracted the same 96 IPK01 images and 51 IPK03 images byte
for byte. The independent extractor was pinned at
commit `316a2c52a3c54ec7fc81a211f2ffd376329026c0`.
[Deark Mindjongg extractor](https://github.com/jsummers/deark/blob/316a2c52a3c54ec7fc81a211f2ffd376329026c0/modules/mahjong.c).

| Reference file | Bytes | SHA-256 |
| --- | ---: | --- |
| 6.2 `classic.ipg`, includes five groups and edge artwork | 100,890 | `b18a5bfa54f21d4470357be7cd46d1d706d26c543098feb1df3d0738a7c86c87` |
| 6.2 `gold.ipg`, includes sparse groups 0, 3 and 4 | 109,106 | `77f12be55cdda1ad910da3bee463511197a10cfcd298c42d993732557cba046b` |
| 7.0.5 `classic.ipg`, includes all three image roles | 73,043 | `fadd83dae8cf81a38d6977944e2342510eadef76e53991bb3f55862fa6d725ab` |
| 7.0.5 `textile.ipg`, absent mask | 48,604 | `3f372a85d3a1cfe96447b7fa26f801e2fdf49e07aba9fef0c378242db8cf964d` |
| 7.0.5 `editor.ipe`, absent atlas and mask | 65,842 | `dbdbb973e88c531b94945a6c7cdd36c26e7776a14f3d2662c5b1843adf8e68e7` |

Generated test packages include an IPK01 package with BMP, GIF,
JPEG and TGA atlases, and an IPK03 package with a surrogate pair in
its name and separately authored JPEG, GIF and TGA roles. Deark
recovered every encoded image from both. The IPK01 vector is
499,267 bytes with SHA-256
`bc49f6010d9228b389684ee64c5721946cbd8c86a3f438fb14847e1bb16f7dc9`.
The IPK03 vector is 86,743 bytes with SHA-256
`cc2ce3c632ea0af64338cd2a5f338fd9461fa93c938e9df5477df564ea1b33a3`.

The size-group matrix uses the same IPK03 metadata and images in
every enabled group, except that group 1 has no mask. The vector
with flags `1 0 1` is 173,274 bytes with SHA-256
`f84035a688efd46252a85dcbe7c6c2875e525ef4a7eff91881db2d93502f0176`.
The vector with flags `1 1 1` is 259,669 bytes with SHA-256
`c62aaceb10269d3e8e0049b2322c788e4639d30b3215e76c2d13aaacb677c919`.
The seven nonempty combinations follow the traced native layout.
The installed example files and Deark extraction cover the
single-group case. The 7.0.5 application started in Wine but
returned to its title screen after its server sign-on failed.
An interactive editor save was unavailable offline.

Given either reference generation, when a structured writer saves
the same metadata, groups and encoded images, then the original
package is reproduced. Given an absent mask or atlas, then its slot
retains its position and absent type. Given a changed image length or
string, then every affected absolute offset and the final CRC are
updated. Given an image range beyond the CRC, when opened, then the
reader rejects it before passing the bytes to the image decoder.

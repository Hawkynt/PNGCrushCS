# Comic book archives (`.cbz`, `.cbr`, `.cb7`, `.cbt`, `.cba`)

Issue #1053. Read all, write `.cbz` and `.cbt`. A comic book is an archive of pictures, one to a page.

## Sources

- **Rung 1:** decoders for RAR, ACE and PPMd converted from acefile, libarchive and XADMaster; notices in `Codecs/Archives`.
- Archives: [ZIP](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT), [RAR 5](https://www.rarlab.com/technote.htm),
  [7z](https://github.com/ip7z/7zip/blob/main/DOC/7zFormat.txt), [TAR](https://www.gnu.org/software/tar/manual/html_node/Standard.html).
- [`ComicInfo.xml`](https://github.com/anansi-project/comicinfo), versions 2.0 and 2.1 (MIT).

## Names

| Name | Archive | Start of the file |
|---|---|---|
| `.cbz` | ZIP | `PK 03 04` |
| `.cbr` | RAR | `Rar! 1A 07 00` (1.5 to 4), `Rar! 1A 07 01 00` (5) |
| `.cb7` | 7z | `37 7A BC AF 27 1C` |
| `.cbt` | TAR, often packed as a whole | checksum of the first block, or that of the packing |
| `.cba` | ACE | `**ACE**` at byte 7 |

- The contents decide which archive it is, as many books have the wrong one of these names.
- Nothing else tells a comic book from any other archive, except for a `ComicInfo.xml` in it.

## Pages

- A page is a file with the ending of a picture, in whatever folder it is.
- Files and folders named `__MACOSX` and files that start with a dot are no pages.
- Pages are in the order of their whole names: numbers by their value, letters regardless of case.
- An archive without a page is refused.

## Packings

| Archive | Read | Refused by name |
|---|---|---|
| ZIP, ZIP64 | stored, Deflate, Deflate64, BZip2, LZMA, Zstandard, XZ | PPMd, other methods, encryption |
| RAR 1.5 to 5 | all methods and filters, solid archives, copies of files | volumes, encryption, the dictionary sizes only RAR 7 knows |
| 7z | Copy, Delta, LZMA, LZMA2, PPMd, Deflate, BZip2, Zstandard, solid or not | filters for programs, Deflate64, encryption |
| TAR | plain, gzip, bzip2, xz, Zstandard | |
| ACE 1 and 2 | all methods, solid archives | volumes, encryption |

RAR 1.4 and older (`RE~^`) is not recognized. A RAR 5 file with no CRC-32, but another checksum, is read without a check.

## `ComicInfo.xml`

A file of this name, in any case and folder. Its fields without elements inside come with every page as texts named `ComicInfo.<field>`.
A damaged one is left out; the pages are read all the same.

## Writing

| File | Contents |
|---|---|
| `ComicInfo.xml`, the first file | the fields in the order of the schema, `PageCount`, and for each page its size in bytes and pixels |
| `001.png` and on | the pages as PNG, without loss, or picture files such as JPEG as they are; more digits from page 1000 on |

- In ZIP the pages are stored, as pictures are packed already. TAR is not packed.
- Every file has the time 1980-01-01, so that the same pages make the same bytes.
- RAR, 7z and ACE are not written. Books read from them are written as `.cbz` with every file as it is.
- Books read from ZIP or TAR are written unchanged.

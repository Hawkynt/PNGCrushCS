sserife.fon
  Three sizes of a sans serif typeface from Wine, https://gitlab.winehq.org/wine/wine, as Arch Linux packages it.
  Wine is under the GNU Lesser General Public License, version 2.1 or later.

vt100w-100.fnt
  From https://sembiance.com/fileFormatSamples/font/windowsFont/. Its copyright notice reads "Public domain
  terminal emulator font.  Share and enjoy."

fnt-sheets.tsv
  The glyph sheets of the fonts in all 50 .fon files of Wine and in the 13 files of the sembiance folder.
  Columns: SHA-256 of the file; name; number of the font in the file; width and height of a cell; number of
  characters; SHA-256 of the sheet, sixteen characters to a row, one byte a pixel, 1 for ink; what drew it.
  FreeType   versions 2 and 3, through freetype-py, every glyph by its index.
  Deark      version 1 with bitmaps, which FreeType does not read, cut out of the picture Deark draws.
  strokes    version 1 with strokes, which neither reads: a separate script that follows the Windows 3.1
             Device Driver Kit and draws Bresenham's lines. What it reads of MODERN.fnt was compared with
             the Hershey font "Roman simplex" as Paul Bourke publishes it: 92 of the 95 ASCII characters
             have the same lines and widths. Microsoft redrew the asterisk, circumflex and underscore.

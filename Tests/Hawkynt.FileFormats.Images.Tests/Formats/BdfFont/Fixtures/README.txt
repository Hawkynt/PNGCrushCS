symb08.bdf
  From https://gitlab.freedesktop.org/xorg/font/adobe-75dpi. Copyright 1984-1989, 1994 Adobe Systems
  Incorporated; copyright 1988, 1994 Digital Equipment Corporation. The licence is in the file's comments.
  Its glyphs lie at negative offsets and one of them stands for no character.

tektite.bdf
  From https://www.chiark.greenend.org.uk/~sgtatham/fonts/. Simon Tatham asserts no copyright in his
  changes to VFONT by clySmic Software; the terms are in the file's comments.
  It is written with blank lines between the glyphs and lower-case digits.

vertical.bdf
  From https://github.com/robhagemans/monobit, tests/fonts (MIT). Figure 4 of Adobe's specification, a
  glyph with measures for horizontal and vertical text.

spec-example.bdf
  From https://github.com/fontpixel/bdfparser, tests/fonts (MIT). Example 1 of Adobe's specification, with
  the row that is missing there put back.

bdf-sheets.tsv
  The glyph sheets of 136 fonts: these four, the others of xorg/font/adobe-75dpi, all of
  xorg/font/misc-misc, 4x6.bdf of monobit, and Unifont and HanWangYanKai of bdfparser's tests.
  Columns: SHA-256 of the font; name; width and height of a cell; number of glyphs; SHA-256 of the sheet,
  sixteen glyphs to a row in stored order, one byte a pixel, 1 for ink.
  The bitmaps and boxes are those Pillow 13.0.0 (BdfFontFile.bdf_char) reads. Every glyph a character reaches,
  266832 of 275450, was also rendered by FreeType through freetype-py: bitmaps and positions are the same.
  FreeType does not open vertical.bdf, whose METRICSSET it does not know.

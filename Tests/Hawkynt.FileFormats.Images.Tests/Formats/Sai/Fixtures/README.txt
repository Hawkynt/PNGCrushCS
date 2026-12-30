What is kept of real PaintTool SAI documents. The drawings themselves belong to the people who made them, so only these few
numbers are here.

Head.bin
  The first two blocks (8192 bytes) of MeltAwayYourSorrowsFIN.sai: a table of checksums and a header, enciphered.
LayerStacks.tsv
  Single pixels out of two drawings, Eve.sai (document 1) and MeltAwayYourSorrowsFIN.sai (document 2). Lines that begin with
  "layer" have the number, depth, kind, blend mode, opacity, visibility and clipping of each layer, the topmost first. All
  others are one pixel: the colour in the picture the application exported, then number:pixel for every layer that has paint
  there, as red, green, blue and opacity in 14 bits, premultiplied. For each combination of blend modes there are up to 4 (12
  in the second) pixels, drawn at random.

SAI_SAMPLES names a folder with the whole files, for the tests of the category Integration:
  Eve.sai, Eve.png, MeltAwayYourSorrowsFIN.sai, MeltAwayYourSorrowsFIN.png
    From the items wip-6 and wip-2_202411 of the Internet Archive; the PNG is what the application exported.
  tower.sai, tower.png (there DarkTower.png), FLCLMOTO.sai, FLCLMOTO.png
    From https://github.com/nikita-shchipachev/paint.
  Bright_Charsheet_1.sai2, Bright_herfece_1.sai2, Bright_NewCanvas1tyryu6u6u_1.sai2
    From Art/Concept_Art/Editor_Files of https://github.com/gmarino2048/AGD_Project.

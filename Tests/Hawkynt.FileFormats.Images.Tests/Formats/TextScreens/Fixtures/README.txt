The .ans, .nfo, .diz, .adf, .idf, .bin, .pcb, .tnd and .tdf files were put together by a script that follows the SPEC.md files of the formats, not by the writers here.

colours.ans    100 cells in a row and bright grounds that only SAUCE states, comments, all pairs of colours, moves, clearing; no character ansilove has another shape for
lines.nfo      100 cells in a row, which only SAUCE states, comments, every kind of line end, tabs, blanks behind a line; no line is full
colours.diz    codes for colours and moves, the end-of-file byte before the end, no SAUCE
colours.adf    colour 6 differs between entries 6 and 20 of the 64, a glyph and three colours of its own, SAUCE
runs.idf       runs over the end of a row, character 1, any value in the unused byte of a run, filler up to 512 cells
nine-dots.bin  40 cells of nine dots, bright grounds, SAUCE with comments; only characters that both tools draw alike
plain.bin      160 cells, nothing said about them
codes.pcb      all 256 colour codes, @CLS@, tabs, a line that is full, bright grounds; no character ansilove has another shape for
colours.tnd    40 cells in a row, commands 2, 4 and 6, SAUCE; no character ansilove has another shape for
letters.tdf    a font of each type: every part of an outline, rows below the base line, & as a character and as a sign,
               rows that end early, all colours, a name with junk behind it, SAUCE

*.ansilove.png  what ansilove 4.2.3 with libansilove 1.4.7 draws (nine-dots.bin with -i -b 9 -c 40, colours.ans, lines.nfo, colours.diz and colours.tnd with -S);
               of letters.tdf a frame each, from a .bin file of the screen SPEC.md says it has, with -i -c 160
*.ffmpeg.png    what FFmpeg 9.1 draws

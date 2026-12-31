The .ans, .adf, .idf, .bin, .pcb and .tnd files were put together by a script that follows the SPEC.md files of the formats, not by the writers here.

colours.ans    100 cells in a row and bright grounds that only SAUCE states, comments, all pairs of colours, moves, clearing; no character ansilove has another shape for
colours.adf    colour 6 differs between entries 6 and 20 of the 64, a glyph and three colours of its own, SAUCE
runs.idf       runs over the end of a row, character 1, any value in the unused byte of a run, filler up to 512 cells
nine-dots.bin  40 cells of nine dots, bright grounds, SAUCE with comments; only characters that both tools draw alike
plain.bin      160 cells, nothing said about them
codes.pcb      all 256 colour codes, @CLS@, tabs, a line that is full, bright grounds; no character ansilove has another shape for
colours.tnd    40 cells in a row, commands 2, 4 and 6, SAUCE; no character ansilove has another shape for

*.ansilove.png  what ansilove 4.2.3 with libansilove 1.4.7 draws (nine-dots.bin with -i -b 9 -c 40, colours.ans and colours.tnd with -S)
*.ffmpeg.png    what FFmpeg 9.1 draws

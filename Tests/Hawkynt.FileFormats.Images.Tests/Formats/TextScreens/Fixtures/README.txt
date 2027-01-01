The .ans, .nfo, .diz, .adf, .idf, .bin, .pcb, .tnd, .tdf and .tlf files were put together by a script that follows the SPEC.md files of the formats, not by the writers here.

colours.ans    100 cells in a row and bright grounds that only SAUCE states, comments, all pairs of colours, moves, clearing; no character ansilove has another shape for
scenes.ans     an animation of three pictures: moves, lines that go up, a character in the last place, clearing, music, one of 256 colours; no character FFmpeg has another shape for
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
letters.tlf    colours, a letter of rows that differ in length, an empty one, hard blanks, other signs at the end, tags in all
               three number systems and a negative one, a number twice, a character two cells wide
standard.flf   from FIGlet 2.2.5 (BSD-3-Clause, see THIRD_PARTY_NOTICES.md of the package)

*.ansilove.png  what ansilove 4.2.3 with libansilove 1.4.7 draws (nine-dots.bin with -i -b 9 -c 40, colours.ans, lines.nfo, colours.diz and colours.tnd with -S);
               of letters.tdf a frame each, from a .bin file of the screen SPEC.md says it has, with -i -c 160
*.ffmpeg.png    what FFmpeg 9.1 draws; of scenes.ans the three pictures one below the other, each from the bytes before its end with -chars_per_frame 99999
*.figlet.txt    what FIGlet 2.2.5 prints with -W, ! to ~ and the German letters one below the other, of letters.tlf without A and with A2, A3, 20AC, FF21
*.toilet.txt    what TOIlet 0.3 prints with -W -E utf8 of letters.tlf without ß and with 20AC

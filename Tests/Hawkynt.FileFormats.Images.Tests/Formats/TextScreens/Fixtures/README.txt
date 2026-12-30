The .adf, .idf and .bin files were put together by a script that follows the SPEC.md files of the formats, not by the writers here.

colours.adf    colour 6 differs between entries 6 and 20 of the 64, a glyph and three colours of its own, SAUCE
runs.idf       runs over the end of a row, character 1, any value in the unused byte of a run, filler up to 512 cells
nine-dots.bin  40 cells of nine dots, bright grounds, SAUCE with comments; only characters that both tools draw alike
plain.bin      160 cells, nothing said about them

*.ansilove.png  what ansilove 4.2.3 with libansilove 1.4.7 draws (nine-dots.bin with -i -b 9 -c 40)
*.ffmpeg.png    what FFmpeg 9.1 draws

# Microsoft RLE

Run-length coded palettised frames at four bits a pixel and at eight, with the end-of-line, delta and
end-of-bitmap escapes. There is no second copy of the coding here: a run-length Windows bitmap is the
same opcodes over the same kind of picture, so the walk lives with the bitmap reader and takes the
canvas it paints on as an argument. That argument is the whole difference between the two uses — a
still starts on an empty canvas, and a frame starts on the frame before it, which is what turns the
escapes from a way of leaving parts of a picture unstated into the entire inter-frame coding.

The coding is lossless, so there is nothing to round: every frame of every stream measured came out
identical to ffmpeg's decode of the same file, key frames and delta frames alike, with no differing
samples at all.

What is not implemented refuses and says so: a depth the coding is not defined at, a depth that
disagrees with the compression stated beside it, a stream carrying no palette, rows stored top-down,
and any opcode that runs off the picture or off the end of the data. QuickTime's `WRLE` — the same
coding with a QuickTime colour table in place of the bitmap header's palette — is not claimed, so a
`.mov` carrying it is refused by name rather than decoded against the wrong colours.

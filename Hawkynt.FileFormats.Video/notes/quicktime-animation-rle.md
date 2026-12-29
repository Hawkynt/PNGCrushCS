# QuickTime Animation (RLE)

Lossless, and line-based rather than block-based: a frame names the band of lines it touches and
writes them as runs, literal pixels and skips over a canvas the frames before it left behind. All of
1, 2, 4, 8, 16, 24 and 32 bits, and the greyscale depths 33, 34, 36 and 40 that are the same indices
into a ramp running from white. Thirty-two bits carries alpha and the alpha survives.

Every count in the bitstream is in coded units and not in pixels. Above eight bits a unit is a pixel;
at eight and below it is four bytes — four indices at eight bits, eight at four, sixteen at two — and
at one bit it is two bytes, which is sixteen pixels again. One bit is a different shape altogether:
each opcode carries its own skip, and the skip's top bit is what starts a line.

Twenty-two streams covering every depth ffmpeg's encoder can write were decoded here and by ffmpeg and
compared pixel for pixel on every frame, alpha included: 360 frames, all identical. The depths ffmpeg
cannot encode — one, two and four bits, eight bits through a colour table, and widths that are not a
whole number of coded units — were checked the other way round, by building streams that say a known
picture and confirming ffmpeg reads them as that picture and this reads them as ffmpeg does: another
sixty frames across fifteen streams, all identical.

What refuses: a depth the compressor does not code; an indexed depth carrying no colour table, since
the Macintosh default palettes cannot be checked against anything here and a picture drawn through a
guessed table cannot be told from one drawn through the right one; a stream that opens with a frame
touching only part of the picture; and any count that would write outside the line it is on.

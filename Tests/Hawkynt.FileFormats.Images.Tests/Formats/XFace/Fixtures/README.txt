smiley.xface         compface 1.5.2: a drawn face, from smiley.hex
glow.xface           compface 1.5.2: a disc of white on black, from glow.hex
smiley.hex, glow.hex what uncompface 1.5.2 makes of them: 48 lines of 48 pixels, 1 for black
ffmpeg-smiley.xface  FFmpeg 9.1: the same face, with a zero byte at the end
                       ffmpeg -i smiley.pbm -c:v xface -pix_fmt monow ffmpeg-smiley.xface
fields.xface         smiley.xface behind "X-Face:" and glow.xface behind "x-face:"

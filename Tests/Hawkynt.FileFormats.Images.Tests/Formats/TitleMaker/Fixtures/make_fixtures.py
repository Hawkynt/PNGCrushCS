# Writes the Title-Maker test displays with Pillow, an encoder independent of this repository's GIF writer.
# Every display holds the index pattern ((x // 40) + (y // 25)) % colours, so a test can recompute each pixel.
# Run: python3 -I make_fixtures.py <output folder>
import os, sys
from PIL import Image

out = sys.argv[1]
displays = [('vga', 640, 480, 16), ('ega', 640, 350, 16), ('cga', 640, 200, 2), ('egam', 640, 350, 2)]
for name, width, height, colours in displays:
    image = Image.new('P', (width, height))
    image.putpalette([(17 * i * (c + 1)) % 256 for i in range(colours) for c in range(3)])
    image.putdata([((x // 40) + (y // 25)) % colours for y in range(height) for x in range(width)])
    path = os.path.join(out, name + '.gif')
    image.save(path, bits=4 if colours == 16 else 1)
    if colours == 2:
        # Pillow pads a two-colour table to four entries; a CGA or monochrome display holds two, as DEMO.EXE's do.
        # Halving the global table leaves the LZW data valid, since it names only colours 0 and 1.
        data = bytearray(open(path, 'rb').read())
        assert data[10] & 0x87 == 0x81, hex(data[10])
        data[10] = (data[10] & 0xF8) | 0
        del data[13 + 6:13 + 12]
        open(path, 'wb').write(data)
    if name == 'vga':
        image.save(os.path.join(out, 'vga-comment.gif'), bits=4, comment=b'Title-Maker test display')

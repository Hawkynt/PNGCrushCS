# Decodes the four displays of a Title-Maker EXE with Pillow and prints their geometry, palette and index hashes;
# TitleMakerDemoTests holds the values this printed for DEMO.EXE. Run: python3 -I titlemaker_oracle.py DEMO.EXE
import hashlib, io, struct, sys
from PIL import Image
d = open(sys.argv[1], 'rb').read()
idx = struct.unpack('<4I', d[-16:])
for i, o in enumerate(idx):
    end = idx[i + 1] if i < 3 else len(d) - 16
    im = Image.open(io.BytesIO(d[o:end]))
    assert im.mode == 'P', im.mode
    pal = im.getpalette()[: 3 * (2 ** ((d[o + 10] & 7) + 1))]
    data = im.tobytes()
    print(i, im.size, 'max index', max(data), 'pixels', hashlib.sha256(data).hexdigest(), 'palette', bytes(pal).hex())

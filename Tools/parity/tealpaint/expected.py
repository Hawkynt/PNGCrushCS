# Prints the expected picture size and pixel hash of each fixture, from paintlib's own export (PPM beside each .pdb).
# A one-tile export is paintlib's full 160 x 160 record; it is cropped to the size the tile name states, after checking
# that what is cut away is padding (white, or RGB565 white: every channel at least 0xF8).
import hashlib, re, struct, sys
from PIL import Image
def names(db):
    d = open(db, 'rb').read(); n = struct.unpack('>H', d[76:78])[0]
    offs = [struct.unpack('>I', d[78 + 8 * i:82 + 8 * i])[0] for i in range(n)] + [len(d)]
    res = []
    for i in range(n):
        r = d[offs[i]:offs[i + 1]]; no = struct.unpack('>I', r[16:20])[0]; res.append(r[no:r.index(b'\0', no)].decode('latin1'))
    return res
for db in sys.argv[1:]:
    starts = [n for n in names(db) if re.match(r'#\(0,0\) - ', n)]
    for k, start in enumerate(starts):
        im = Image.open('%s.%d.ppm' % (db[:-4], k)); w, h = map(int, re.match(r'#\(0,0\) - (\d+)x(\d+)', start).groups())
        full = im.tobytes(); W, H = im.size
        if (W, H) != (w, h):
            assert all(min(full[(y * W + x) * 3:(y * W + x) * 3 + 3]) >= 0xF8 for y in range(H) for x in range(W) if x >= w or y >= h), db
            im = im.crop((0, 0, w, h))
        print('    ("%s", %d, %d, %d, "%s"),' % (db, k, w, h, hashlib.sha256(im.tobytes()).hexdigest()))

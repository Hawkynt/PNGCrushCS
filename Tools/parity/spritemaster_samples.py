# Decodes the Sprite Master distribution's sample sprites with the coding in SpriteMaster/SPEC.md, independently of the
# C# reader, and prints what SpriteMasterSampleTests holds them to: size, missing array bytes, SHA-256 of the indices.
# It also re-encodes each array greedily and checks that this gives back the original file.
# Run: python3 -I spritemaster_samples.py <folder with the unpacked spr_mast.zip>
import hashlib, os, struct, sys

def expand(stream):
    out = bytearray(); i = 0; prev = None
    while i < len(stream):
        b = stream[i]; i += 1; out.append(b)
        if prev is not None and b == prev:
            c = stream[i]; i += 1; out.extend([b] * (c - 2)); prev = None
        else:
            prev = b
    return bytes(out)

def compress(array):
    out = bytearray(); i = 0
    while i < len(array):
        j = i
        while j < len(array) and array[j] == array[i] and j - i < 255:
            j += 1
        out += bytes([array[i], array[i], j - i]) if j - i >= 2 else bytes([array[i]])
        i = j if j - i >= 2 else i + 1
    return bytes(out)

for name in ['3D45S.SPR', '3DFRED.SPR', 'CLOWN.SPR', 'DRAGON.SPR', 'GIRLPIC.SPR']:
    data = open(os.path.join(sys.argv[1], name), 'rb').read()
    words, bits, height = struct.unpack('<3H', data[:6]); width = bits // 8; size = 4 + width * height + (width * height & 1) + 2
    if words == 0:
        array, missing = data[2:], 0
    else:
        array = expand(data[2:]); missing = size - len(array)
        assert words * 2 == size and missing >= 0 and data[2:] == compress(array), name
        array += bytes(missing)
    print('    ("%s", %d, %d, %d, "%s"),' % (name, width, height, missing, hashlib.sha256(array[4:4 + width * height]).hexdigest()))

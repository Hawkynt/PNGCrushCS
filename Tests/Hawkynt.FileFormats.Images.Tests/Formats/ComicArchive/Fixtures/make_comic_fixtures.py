#!/usr/bin/env python3
"""make_comic_fixtures.py <folder of codec vectors> <this folder>

Makes the archives of every packing (made-*) with 7-Zip and bsdtar, renames the files in the codec vectors so that
they count as pages, and writes to expected.tsv what 7-Zip, bsdtar and acefile unpack from each: file, name, length, MD5.
"""
import hashlib, io, os, subprocess, sys, tempfile, zlib

vectors, here = map(os.path.abspath, sys.argv[1:3])
RAR = {
    'rar155-solid': 'Dos-rar155-solid', 'rar200-media-solid': 'Dos-rar200-solmm', 'rar393-solid': 'Dos-rar393-solid', 'rar393-ppm': 'Dos-rar393-ppm',
    'rar624-rgb': 'ReferenceVectors-rar624-rgb', 'rar624-delta': 'ReferenceVectors-rar624-delta', 'rar624-e8': 'ReferenceVectors-rar624-e8',
    'rar624-itanium': 'ReferenceVectors-rar624-itanium', 'rar5-solid': 'Modern-r5-solid', 'rar5-delta': 'Modern-r5-delta', 'rar5-x86': 'Modern-r5-x86',
    'rar5-copy': 'Modern-r5-filecopy', 'rar4-encrypted': 'Libarchive-test_read_format_rar4_encrypted', 'rar5-encrypted': 'Libarchive-test_read_format_rar5_encrypted'}
ACE = {'ace-solid': 'ReferenceVectors-ours-solid', 'ace-picture': 'ReferenceVectors-ace26-rgb24', 'ace-sound': 'ReferenceVectors-ace26-mono8', 'ace-encrypted': 'ReferenceVectors-ours-encrypted'}


def page(name):
    return name[:-4] + b'.png'


def renamed(header, old):
    assert header.count(old) == 1, old
    return header.replace(old, page(old))


def rar4(data):
    out, at = bytearray(data[:7]), 7
    while at < len(data):
        flags, size = int.from_bytes(data[at + 3:at + 5], 'little'), int.from_bytes(data[at + 5:at + 7], 'little')
        header, kind = data[at:at + size], data[at + 2]
        packed = int.from_bytes(header[7:11], 'little') if flags & 0x8000 or kind == 0x74 else 0
        if kind == 0x74:
            assert not flags & 0x100
            header = header[:32] + renamed(header[32:], header[32:32 + int.from_bytes(header[26:28], 'little')])
            header = (zlib.crc32(header[2:]) & 0xFFFF).to_bytes(2, 'little') + header[2:]
        out += header + data[at + size:at + size + packed]
        at += size + packed
    return bytes(out)


def number(data, at):
    value = shift = 0
    while True:
        value |= (data[at] & 127) << shift
        shift += 7
        at += 1
        if data[at - 1] < 128:
            return value, at


def rar5(data, names):
    out, at = bytearray(data[:8]), 8
    while at < len(data):
        size, start = number(data, at + 4)
        header = data[at + 4:start + size]
        kind, i = number(data, start)
        flags, i = number(data, i)
        _, i = number(data, i) if flags & 1 else (0, i)
        packed, i = number(data, i) if flags & 2 else (0, i)
        if kind == 2:
            for name in names:
                header = header.replace(name, page(name))  # a copy names the file it is of, too
        out += zlib.crc32(header).to_bytes(4, 'little') + header + data[start + size:start + size + packed]
        at = start + size + packed
    return bytes(out)


def ace(data):
    out, at = bytearray(), 0
    while at < len(data):
        size = int.from_bytes(data[at + 2:at + 4], 'little')
        header, packed = data[at + 4:at + 4 + size], 0
        assert (zlib.crc32(header) ^ 0xFFFFFFFF) & 0xFFFF == int.from_bytes(data[at:at + 2], 'little')
        if header[0] == 1:
            packed = int.from_bytes(header[3:7], 'little')
            length = int.from_bytes(header[29:31], 'little')
            header = header[:31] + page(header[31:31 + length]) + header[31 + length:]
        out += ((zlib.crc32(header) ^ 0xFFFFFFFF) & 0xFFFF).to_bytes(2, 'little') + data[at + 2:at + 4] + header + data[at + 4 + size:at + 4 + size + packed]
        at += 4 + size + packed
    return bytes(out)


def unpacked(path):
    """What another program unpacks: pairs of name and contents."""
    if path.endswith('.cba'):
        import acefile
        with acefile.open(path) as archive:
            return [(m.filename, archive.read(m)) for m in archive if not m.is_dir()]
    with tempfile.TemporaryDirectory(dir=os.environ.get('SCRATCH')) as folder:
        program = ['bsdtar', '-xf', path, '-C', folder] if path.endswith('.cbt') else ['7z', 'x', '-y', '-o' + folder, path]
        subprocess.run(program, check=True, stdout=subprocess.DEVNULL)
        return [(os.path.relpath(os.path.join(at, n), folder), open(os.path.join(at, n), 'rb').read()) for at, _, names in os.walk(folder) for n in names]


def bitmap(seed):
    """A BMP of 40 by 30, smooth enough to be worth packing."""
    rows = b''.join(bytes((x * 5 + seed * 20) & 255 if c == 0 else (y * 8) & 255 if c == 1 else ((x ^ y) * seed) & 255 for x in range(40) for c in range(3)) for y in range(30))
    return b'BM' + (54 + len(rows)).to_bytes(4, 'little') + bytes(4) + (54).to_bytes(4, 'little') + (40).to_bytes(4, 'little') + (40).to_bytes(4, 'little') + (30).to_bytes(4, 'little') \
        + b'\1\0\x18\0' + bytes(4) + len(rows).to_bytes(4, 'little') + bytes(16) + rows


def make():
    with tempfile.TemporaryDirectory(dir=os.environ.get('SCRATCH')) as folder:
        os.mkdir(folder + '/Book')
        for n in (1, 2, 10):
            open(f'{folder}/Book/page {n}.bmp', 'wb').write(bitmap(n))
        open(folder + '/Book/notes.txt', 'w').write('Not a page.\n')
        for at, folders, names in os.walk(folder):
            for name in folders + names:
                os.utime(os.path.join(at, name), (946684800, 946684800))
        def seven(name, *options):
            subprocess.run(['7z', 'a', '-mtm=off', *options, f'{here}/made-{name}', 'Book'], cwd=folder, check=True, stdout=subprocess.DEVNULL)
        for name in os.listdir(here):
            if name.startswith('made-'):
                os.remove(os.path.join(here, name))
        for method in ('Copy', 'LZMA', 'LZMA2', 'PPMd', 'BZip2', 'Deflate'):
            seven(method.lower() + '.cb7', '-t7z', '-m0=' + method)
        seven('delta.cb7', '-t7z', '-m0=Delta:3', '-m1=LZMA2')
        seven('nonsolid.cb7', '-t7z', '-ms=off')
        seven('encrypted.cb7', '-t7z', '-psecret')
        for method in ('Copy', 'Deflate', 'Deflate64', 'LZMA', 'BZip2', 'PPMd'):
            seven(method.lower() + '.cbz', '-tzip', '-mm=' + method)
        seven('encrypted.cbz', '-tzip', '-psecret')
        for name, options in {'plain': ['--format=ustar'], 'pax': ['--format=pax'], 'gnu': ['--format=gnutar'], 'gz': ['-z'], 'bz2': ['-j'], 'xz': ['-J'], 'zst': ['--zstd']}.items():
            subprocess.run(['bsdtar', '-cf', f'{here}/made-{name}.cbt', *options, '--uid', '0', '--gid', '0', '--uname', '', '--gname', '', 'Book'], cwd=folder, check=True)


make()
for name, source in RAR.items():
    path = f'{vectors}/{source}.rar'
    data = open(path, 'rb').read()
    listed = subprocess.run(['7z', 'l', '-slt', '-ba', path], check=True, stdout=subprocess.PIPE).stdout
    names = [line[7:] for line in listed.split(b'\n') if line.startswith(b'Path = ') and line[-4:-3] == b'.']
    open(f'{here}/{name}.cbr', 'wb').write(rar5(data, names) if data[6] == 1 else rar4(data))
for name, source in ACE.items():
    open(f'{here}/{name}.cba', 'wb').write(ace(open(f'{vectors}/{source}.ace', 'rb').read()))

lines = []
for name in sorted(os.listdir(here)):
    if name[-4:] in ('.cbz', '.cbr', '.cb7', '.cbt', '.cba') and 'encrypted' not in name and name != 'made-ppmd.cbz':
        for member, data in sorted(unpacked(os.path.join(here, name))):
            lines.append(f'{name}\t{member}\t{len(data)}\t{hashlib.md5(data).hexdigest()}\n')
open(here + '/expected.tsv', 'w', newline='\n').writelines(lines)

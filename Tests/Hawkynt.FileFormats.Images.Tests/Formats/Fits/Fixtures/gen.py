import numpy as np, subprocess, os, sys, hashlib
from astropy.io import fits
out = sys.argv[1]
os.chdir(out)
rng = np.random.default_rng(704)
def src(name, arr, header=None):
    h = fits.PrimaryHDU(arr)
    if header:
        for k, v in header.items(): h.header[k] = v
    h.writeto(name + '.fits', overwrite=True)
# smooth-ish image with noise so codecs do real work; odd sizes give partial edge tiles
y, x = np.mgrid[0:37, 0:53]
base = 1000 + 300 * np.sin(x / 7.0) * np.cos(y / 5.0)
src('i16', (base + rng.normal(0, 20, base.shape)).astype(np.int16), {'OBJECT': 'synthetic', 'OBSERVER': "O'Hara"})
src('i16neg', (rng.normal(0, 2000, base.shape)).astype(np.int16))
src('u8', (128 + 100 * np.sin(x / 4.0) + rng.normal(0, 5, base.shape)).clip(0, 255).astype(np.uint8))
src('i32', (base * 1000 + rng.normal(0, 5000, base.shape)).astype(np.int32))
src('u16', (30000 + base * 20 + rng.normal(0, 50, base.shape)).astype(np.uint16))
mask = np.zeros(base.shape, np.int32); mask[5:20, 10:30] = 3; mask[25:30, 40:52] = 70000; mask[0, 0] = 1
src('mask', mask)
f = (base / 10 + rng.normal(0, 3, base.shape)).astype(np.float32); f[3, 4] = np.nan; f[10, 11:15] = 0.0
src('f32', f)
src('f64', (base / 10 + rng.normal(0, 3, base.shape)).astype(np.float64))
cube = np.stack([(base + i * 100).astype(np.int16) for i in range(3)])
src('cube', cube)
runs = [
  ('i16_rice', 'i16', ['-r']), ('i16_rice_t16', 'i16', ['-r', '-t', '16,16']),
  ('i16_gzip1', 'i16', ['-g']), ('i16_gzip2', 'i16', ['-g2']),
  ('i16_hcomp', 'i16', ['-h']), ('i16_hcomp_s4', 'i16', ['-h', '-s', '4']),
  ('i16neg_rice', 'i16neg', ['-r']), ('i16neg_hcomp', 'i16neg', ['-h']),
  ('u8_rice', 'u8', ['-r']), ('u8_gzip2', 'u8', ['-g2']), ('u8_plio', 'u8', ['-p']), ('u8_hcomp', 'u8', ['-h']),
  ('i32_rice', 'i32', ['-r']), ('i32_gzip2', 'i32', ['-g2']), ('i32_hcomp', 'i32', ['-h']), ('i32_hcomp_s8', 'i32', ['-h', '-s', '8']),
  ('u16_rice', 'u16', ['-r']), ('u16_plio', 'u16', ['-p']),
  ('mask_plio', 'mask', ['-p']),
  ('f32_rice_d1', 'f32', ['-r', '-q', '4']), ('f32_rice_d2', 'f32', ['-r', '-qz', '4']), ('f32_gzip_nodither', 'f32', ['-g', '-qt', '-q', '4']),
  ('f32_gzip_lossless', 'f32', ['-g', '-q0']), ('f32_hcomp', 'f32', ['-h', '-q', '4']),
  ('f64_rice', 'f64', ['-r', '-q', '8']), ('f64_gzip2_lossless', 'f64', ['-g2', '-q0']),
  ('cube_rice', 'cube', ['-r']),
]
for name, source, args in runs:
    if os.path.exists(name + '.fz'): os.remove(name + '.fz')
    r = subprocess.run(['fpack', '-O', name + '.fz'] + args + [source + '.fits'], capture_output=True, text=True)
    if r.returncode: print('FPACK FAIL', name, r.stderr); continue
    ref = name + '.ref.fits'
    if os.path.exists(ref): os.remove(ref)
    subprocess.run(['funpack', '-O', ref, name + '.fz'], check=True)
    d = fits.open(ref, do_not_scale_image_data=True)
    hdu = d[0] if d[0].data is not None else d[1]
    arr = hdu.data
    if arr.dtype.kind == 'f': arr = np.where(np.isnan(arr), np.nan, arr).astype(arr.dtype)
    raw = arr.astype(arr.dtype.newbyteorder('>')).tobytes()
    c = fits.open(name + '.fz', disable_image_compression=True)[1].header
    print(name, os.path.getsize(name + '.fz'), c['ZCMPTYPE'], c.get('ZQUANTIZ'), hdu.header['BITPIX'], hashlib.sha256(raw).hexdigest())
# fpack 1.7.0 of CFITSIO 4.08 cannot write dithered floats (it rejects its own placeholder
# ZDITHER0), so the floating-point fixtures are written by astropy's CompImageHDU instead.
fruns = [
  ('f32_rice_d1', 'f32', dict(compression_type='RICE_1', quantize_level=4, quantize_method=1, dither_seed=17)),
  ('f32_rice_d2', 'f32', dict(compression_type='RICE_1', quantize_level=4, quantize_method=2, dither_seed=9999)),
  ('f32_gzip_nodither', 'f32', dict(compression_type='GZIP_1', quantize_level=4, quantize_method=-1)),
  ('f32_gzip_lossless', 'f32', dict(compression_type='GZIP_1', quantize_level=0)),
  ('f32_hcomp', 'f32', dict(compression_type='HCOMPRESS_1', quantize_level=4, quantize_method=1, dither_seed=500, tile_shape=(16, 16))),
  ('f64_rice', 'f64', dict(compression_type='RICE_1', quantize_level=8, quantize_method=1, dither_seed=1234)),
  ('f64_gzip2_lossless', 'f64', dict(compression_type='GZIP_2', quantize_level=0)),
]
for name, source, kw in fruns:
    data = fits.getdata(source + '.fits')
    fits.HDUList([fits.PrimaryHDU(), fits.CompImageHDU(data, **kw)]).writeto(name + '.fz', overwrite=True)
    ref = name + '.ref.fits'
    if os.path.exists(ref): os.remove(ref)
    r = subprocess.run(['funpack', '-O', ref, name + '.fz'], capture_output=True, text=True)
    if r.returncode: print('FUNPACK FAIL', name, r.stderr); continue
    d = fits.open(ref, do_not_scale_image_data=True)
    hdu = d[0] if d[0].data is not None else d[1]
    arr = hdu.data
    if arr.dtype.kind == 'f': arr = np.where(np.isnan(arr), np.nan, arr).astype(arr.dtype)
    raw = arr.astype(arr.dtype.newbyteorder('>')).tobytes()
    a = fits.getdata(name + '.fz')
    agree = np.array_equal(a.astype('>f8'), hdu.data.astype('>f8'), equal_nan=True)
    c = fits.open(name + '.fz', disable_image_compression=True)[1].header
    print(name, os.path.getsize(name + '.fz'), c['ZCMPTYPE'], c.get('ZQUANTIZ'), hdu.header['BITPIX'], hashlib.sha256(raw).hexdigest(), 'astropy==funpack' if agree else 'ASTROPY DIFFERS')

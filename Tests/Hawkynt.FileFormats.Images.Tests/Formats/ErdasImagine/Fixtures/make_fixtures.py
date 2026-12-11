"""Writes the GDAL-made ERDAS IMAGINE fixtures.

Run with GDAL's Python bindings; the output directory is the only argument. Every file is written
by GDAL's own HFA driver from a deterministic pattern, so the reader is held to files a reference
implementation produced rather than to this package's writer.
"""
import sys, os
import numpy as np
from osgeo import gdal, osr

gdal.UseExceptions()
gdal.SetConfigOption('GDAL_PAM_ENABLED', 'NO')
out = sys.argv[1]
UTM32_WKT = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'utm32.wkt')).read().strip()
W, H = 70, 45
S = dict(w=40, h=20)  # two blocks across, one down: partial blocks on both edges


def pattern(dtype, w=W, h=H, lo=0, hi=255, flat=True):
    y, x = np.mgrid[0:h, 0:w]
    v = (x * 7 + y * 13 + (x * y) % 11).astype(np.float64)
    v = lo + (v % (hi - lo + 1))
    if flat:
        v[10:30, 5:40] = lo + 3  # a long run for RLE
    return v.astype(dtype)


def utm(ds):
    ds.SetProjection(UTM32_WKT)
    ds.SetGeoTransform([500000.0, 30.0, 0.0, 5300000.0, 0.0, -30.0])


def write(name, gdt, bands, options=(), nodata=None, georef=True, ct=None, md=None):
    path = os.path.join(out, name)
    ds = gdal.GetDriverByName('HFA').Create(path, bands[0].shape[1], bands[0].shape[0], len(bands), gdt, list(options))
    if georef:
        utm(ds)
    for i, a in enumerate(bands):
        b = ds.GetRasterBand(i + 1)
        b.WriteArray(a)
        if nodata is not None:
            b.SetNoDataValue(nodata)
        if ct is not None:
            b.SetColorTable(ct)
    if md:
        ds.SetMetadata(md)
    ds = None


# The issue's own cases.
write('rgb_rle.img', gdal.GDT_Byte,
      [pattern(np.uint8), pattern(np.uint8)[::-1].copy(), np.flipud(np.fliplr(pattern(np.uint8))).copy()],
      ['COMPRESSED=YES'])
write('u4.img', gdal.GDT_Byte, [pattern(np.uint8, lo=0, hi=15)], ['NBITS=4'])
write('u4_rle.img', gdal.GDT_Byte, [pattern(np.uint8, lo=0, hi=15)], ['NBITS=4', 'COMPRESSED=YES'])
write('u2.img', gdal.GDT_Byte, [pattern(np.uint8, lo=0, hi=3)], ['NBITS=2'])
write('u1.img', gdal.GDT_Byte, [pattern(np.uint8, lo=0, hi=1)], ['NBITS=1'], georef=False)
write('u16_rle.img', gdal.GDT_UInt16, [pattern(np.uint16, lo=1000, hi=1300)], ['COMPRESSED=YES'])
write('s8.img', gdal.GDT_Int8, [pattern(np.int8, lo=-100, hi=100)])
write('s16.img', gdal.GDT_Int16, [pattern(np.int16, lo=-3000, hi=3000)], ['BLOCKSIZE=32'], nodata=-3000)
write('u32.img', gdal.GDT_UInt32, [pattern(np.uint32, lo=70000, hi=90000, **S)], ['BLOCKSIZE=32'])
write('s32_rle.img', gdal.GDT_Int32, [pattern(np.int32, lo=-50000, hi=50000)], ['COMPRESSED=YES'])
write('f32.img', gdal.GDT_Float32, [pattern(np.float32, lo=0, hi=500, **S) / np.float32(7)], ['BLOCKSIZE=32'], nodata=-9999.0)
write('f64.img', gdal.GDT_Float64, [pattern(np.float64, lo=0, hi=500, **S) / 3.0], ['BLOCKSIZE=32'])
c = pattern(np.float64, lo=0, hi=90, **S)
write('c64.img', gdal.GDT_CFloat32, [(c + 1j * c[::-1]).astype(np.complex64)], ['BLOCKSIZE=32'])
write('c128.img', gdal.GDT_CFloat64, [(c / 3 - 1j * c).astype(np.complex128)], ['BLOCKSIZE=32'])

ct = gdal.ColorTable()
for i in range(16):
    ct.SetColorEntry(i, (i * 17, 255 - i * 16, (i * 53) % 256, 255 if i else 0))
write('pct_u8.img', gdal.GDT_Byte, [pattern(np.uint8, lo=0, hi=15)], ['COMPRESSED=YES'], ct=ct)

write('spill_rgb.img', gdal.GDT_Byte,
      [pattern(np.uint8), pattern(np.uint8, lo=20, hi=200), pattern(np.uint8, lo=5, hi=99)], ['USE_SPILL=YES'])
write('meta.img', gdal.GDT_Byte, [pattern(np.uint8)], georef=True,
      md={'Title': 'Fixture with dataset metadata', 'Author': 'PNGCrushCS test suite'})

# An internal overview level and one in a .rrd, each written by GDAL itself.
ov = os.path.join(out, 'ovr_internal.img')
write('ovr_internal.img', gdal.GDT_Byte, [pattern(np.uint8, w=100, h=70)])
ds = gdal.Open(ov, gdal.GA_Update)
ds.BuildOverviews('NEAREST', [2])
ds = None
write('ovr_rrd.img', gdal.GDT_Byte, [pattern(np.uint8, w=100, h=70)])
with gdal.config_options({'HFA_USE_RRD': 'YES'}):
    ds = gdal.Open(os.path.join(out, 'ovr_rrd.img'), gdal.GA_Update)
    ds.BuildOverviews('AVERAGE', [2, 4])
    ds = None

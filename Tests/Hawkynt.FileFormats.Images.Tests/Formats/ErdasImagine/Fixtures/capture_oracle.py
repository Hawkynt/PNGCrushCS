"""Records what GDAL decodes from every ERDAS IMAGINE fixture.

Run with GDAL's Python bindings: capture_oracle.py <fixture-dir> > expected.tsv. Each line is
file, key, value separated by tabs. Band samples are recorded as the SHA-256 of the array GDAL
returns, little-endian, one element per pixel (u1/u2/u4 as one byte each, complex as re,im pairs).
"""
import sys, os, hashlib
import numpy as np
from osgeo import gdal

gdal.UseExceptions()
gdal.SetConfigOption('GDAL_PAM_ENABLED', 'NO')
root = sys.argv[1]


def emit(name, key, value):
    print(f"{name}\t{key}\t{value}")


def digest(a):
    return hashlib.sha256(np.ascontiguousarray(a).astype(a.dtype.newbyteorder('<')).tobytes()).hexdigest()


for name in sorted(os.listdir(root)):
    if not name.lower().endswith(('.img', '.aux')):
        continue
    path = os.path.join(root, name)
    try:
        ds = gdal.Open(path)
    except Exception as e:
        emit(name, 'open', 'refused')
        continue
    emit(name, 'size', f"{ds.RasterXSize}x{ds.RasterYSize}x{ds.RasterCount}")
    gt = ds.GetGeoTransform(can_return_null=True)
    if gt is not None:
        emit(name, 'geotransform', ' '.join(repr(v) for v in gt))
    srs = ds.GetSpatialRef()
    if srs is not None:
        emit(name, 'crs.name', srs.GetName())
        emit(name, 'crs.semimajor', repr(srs.GetSemiMajor()))
        emit(name, 'crs.invflattening', repr(srs.GetInvFlattening()))
    for k, v in sorted((ds.GetMetadata() or {}).items()):
        emit(name, 'metadata.' + k, v)
    for i in range(1, ds.RasterCount + 1):
        b = ds.GetRasterBand(i)
        p = f"band{i}."
        emit(name, p + 'type', gdal.GetDataTypeName(b.DataType))
        emit(name, p + 'name', b.GetDescription())
        nbits = b.GetMetadataItem('NBITS', 'IMAGE_STRUCTURE')
        if nbits:
            emit(name, p + 'nbits', nbits)
        comp = b.GetMetadataItem('COMPRESSION', 'IMAGE_STRUCTURE')
        if comp:
            emit(name, p + 'compression', comp)
        nd = b.GetNoDataValue()
        if nd is not None:
            emit(name, p + 'nodata', repr(nd))
        for k in ('LAYER_TYPE', 'STATISTICS_MINIMUM', 'STATISTICS_MAXIMUM', 'STATISTICS_MEAN', 'STATISTICS_STDDEV', 'STATISTICS_HISTONUMBINS'):
            v = b.GetMetadataItem(k)
            if v is not None:
                emit(name, p + k, v)
        ct = b.GetColorTable()
        if ct is not None:
            entries = np.array([ct.GetColorEntry(j) for j in range(ct.GetCount())], dtype=np.uint8)
            emit(name, p + 'colortable', f"{ct.GetCount()} {hashlib.sha256(entries.tobytes()).hexdigest()}")
        try:
            a = b.ReadAsArray()
            emit(name, p + 'sha256', digest(a))
            if np.iscomplexobj(a):
                emit(name, p + 'first', repr(complex(a.flat[0])))
            else:
                emit(name, p + 'min', repr(a.min().item()))
                emit(name, p + 'max', repr(a.max().item()))
        except Exception as e:
            emit(name, p + 'read', 'refused')
        for o in range(b.GetOverviewCount()):
            ov = b.GetOverview(o)
            emit(name, p + f'overview{o}.size', f"{ov.XSize}x{ov.YSize}")
            try:
                emit(name, p + f'overview{o}.sha256', digest(ov.ReadAsArray()))
            except Exception:
                emit(name, p + f'overview{o}.read', 'refused')

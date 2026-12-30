# TIA series (.ser)

FEI/Thermo Fisher TIA (ES Vision, Emispec) series files. Source: the Emispec *Series File Format*
page with FEI's changes, as reproduced by Dr Chris Boothroyd ("TIA (Emispec) file format"). All
numbers little-endian.

## Header (offset 0)

| Offset | Size | Name | Use |
|---|---|---|---|
| 0 | 2 | ByteOrder | 0x4949 'II' |
| 2 | 2 | SeriesID | 0x0197 |
| 4 | 2 | SeriesVersion | 0x0210 (4-byte offsets) or 0x0220 (8-byte offsets) |
| 6 | 4 | DataTypeID | 0x4120 1-D elements, 0x4122 2-D elements |
| 10 | 4 | TagTypeID | 0x4152 time, 0x4142 time and position |
| 14 | 4 | TotalNumberElements | product of the dimension sizes |
| 18 | 4 | ValidNumberElements | elements written |
| 22 | 4/8 | OffsetArrayOffset | where the data offset array starts |
| 26/30 | 4 | NumberDimensions | scan dimensions |

## Dimension array (offset 30/34)

Per dimension: DimensionSize (4), CalibrationOffset (8, float), CalibrationDelta (8, float),
CalibrationElement (4), DescriptionLength (4), Description, UnitsLength (4), Units.

## Offset arrays

At OffsetArrayOffset: TotalNumberElements data offsets, then TotalNumberElements tag offsets,
4 or 8 bytes each.

## Elements

1-D: CalibrationOffset (8), CalibrationDelta (8), CalibrationElement (4), DataType (2),
ArrayLength (4), data. 2-D: the calibration for X (20 bytes) and Y (20 bytes), DataType (2),
ArraySizeX (4), ArraySizeY (4), data.

| DataType | Sample |
|---|---|
| 1, 2, 3 | unsigned 1, 2, 4-byte integer |
| 4, 5, 6 | signed 1, 2, 4-byte integer |
| 7, 8 | 4, 8-byte float |
| 9, 10 | 8, 16-byte complex (two floats) |

Rows of a 2-D element are stored bottom first: ncempy and RosettaSciIO both flip them.

## Tags

TagTypeID read as a 4-byte word (the "two undocumented bytes" are its upper half, as ncempy reads
it), Time (4, seconds since 1970), then for 0x4142 PositionX and PositionY (8 bytes each). A tag
whose ID differs from the header's is ignored, as ncempy does.

## .emi

Undocumented binary with an `<ObjectInfo>` XML block; `name.emi` sits beside `name_1.ser`.
The block is kept as text, as ncempy reads it.

## What this package does

Reads both versions; every valid element is a page (a spectrum is one row high); a series of
mixed data types is refused. No writer: no oracle reads written series back with the .emi.

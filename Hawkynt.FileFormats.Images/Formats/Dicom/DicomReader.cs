using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Dicom;

/// <summary>Reads DICOM files from bytes, streams, or file paths, in any transfer syntax <see cref="DicomTransferSyntax"/> lists.</summary>
public static class DicomReader {

  private const int _MIN_FILE_SIZE = 16;
  private const int _MAX_LUT_ENTRIES = 65536;

  private const uint _SAMPLES_PER_PIXEL = 0x00280002;
  private const uint _PHOTOMETRIC = 0x00280004;
  private const uint _PLANAR_CONFIGURATION = 0x00280006;
  private const uint _NUMBER_OF_FRAMES = 0x00280008;
  private const uint _ROWS = 0x00280010;
  private const uint _COLUMNS = 0x00280011;
  private const uint _BITS_ALLOCATED = 0x00280100;
  private const uint _BITS_STORED = 0x00280101;
  private const uint _PIXEL_REPRESENTATION = 0x00280103;
  private const uint _WINDOW_CENTER = 0x00281050;
  private const uint _WINDOW_WIDTH = 0x00281051;
  private const uint _RESCALE_INTERCEPT = 0x00281052;
  private const uint _RESCALE_SLOPE = 0x00281053;
  private const uint _RED_DESCRIPTOR = 0x00281101;
  private const uint _RED_DATA = 0x00281201;
  private const uint _RED_SEGMENTED = 0x00281221;
  private const uint _FLOAT_PIXEL_DATA = 0x7FE00008;
  private const uint _DOUBLE_PIXEL_DATA = 0x7FE00009;

  public static DicomFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DICOM file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static DicomFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static DicomFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DicomFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _MIN_FILE_SIZE)
      throw new InvalidDataException("Data too small for a valid DICOM file.");

    var dataset = DicomDataset.Parse(data.ToArray());
    var syntax = DicomTransferSyntaxes.FromUid(dataset.TransferSyntaxUid)
      ?? (dataset.ImplicitVr ? DicomTransferSyntax.ImplicitVrLittleEndian : DicomTransferSyntax.ExplicitVrLittleEndian);

    if (dataset.PixelDataOffset < 0 && dataset.Fragments == null) {
      if (dataset.Has(_FLOAT_PIXEL_DATA) || dataset.Has(_DOUBLE_PIXEL_DATA))
        throw new NotSupportedException("DICOM Float / Double Float Pixel Data is not supported.");

      throw new InvalidDataException("The DICOM file has no pixel data.");
    }

    var bitsAllocated = dataset.UInt16(_BITS_ALLOCATED) ?? 0;
    var photometric = _ParsePhotometric(dataset.Text(_PHOTOMETRIC));
    var frames = (int)Math.Clamp(dataset.Decimal(_NUMBER_OF_FRAMES) ?? 1, 0, int.MaxValue);
    var geometry = new DicomImageGeometry(
      dataset.UInt16(_ROWS) ?? 0,
      dataset.UInt16(_COLUMNS) ?? 0,
      dataset.UInt16(_SAMPLES_PER_PIXEL) ?? 1,
      bitsAllocated,
      dataset.UInt16(_BITS_STORED) ?? bitsAllocated,
      dataset.UInt16(_PIXEL_REPRESENTATION) ?? 0,
      dataset.UInt16(_PLANAR_CONFIGURATION) ?? 0,
      photometric,
      Math.Max(1, frames));

    var decoded = DicomPixelDecoder.Decode(dataset, syntax, geometry);
    var (red, green, blue, first, paletteBits) = photometric == DicomPhotometricInterpretation.PaletteColor
      ? _ReadPalettes(dataset)
      : (null, null, null, 0, 0);

    return new DicomFile {
      Width = geometry.Columns,
      Height = geometry.Rows,
      BitsAllocated = geometry.BitsAllocated,
      BitsStored = geometry.BitsStored,
      SamplesPerPixel = geometry.SamplesPerPixel,
      PhotometricInterpretation = decoded.Photometric,
      PixelData = decoded.PixelData,
      WindowCenter = dataset.Decimal(_WINDOW_CENTER) ?? 0.0,
      WindowWidth = dataset.Decimal(_WINDOW_WIDTH) ?? 0.0,
      NumberOfFrames = geometry.Frames,
      PixelRepresentation = geometry.PixelRepresentation,
      TransferSyntax = syntax,
      RescaleSlope = dataset.Decimal(_RESCALE_SLOPE),
      RescaleIntercept = dataset.Decimal(_RESCALE_INTERCEPT),
      RedPalette = red,
      GreenPalette = green,
      BluePalette = blue,
      PaletteFirstMapped = first,
      PaletteBits = paletteBits,
    };
  }

  /// <summary>The three Palette Color LUTs (PS3.3 C.7.6.3.1.5/6), plain or segmented (C.7.9.2).</summary>
  private static (ushort[]? Red, ushort[]? Green, ushort[]? Blue, int First, int Bits) _ReadPalettes(DicomDataset dataset) {
    var descriptor = dataset.UInt16s(_RED_DESCRIPTOR);
    if (descriptor.Length < 3)
      throw new InvalidDataException("A PALETTE COLOR image has no Red Palette Color Lookup Table Descriptor.");

    var entries = descriptor[0] == 0 ? _MAX_LUT_ENTRIES : descriptor[0];

    // The first mapped value is US or SS, as the stored pixels are.
    int first = dataset.Vr(_RED_DESCRIPTOR) == "SS" ? (short)descriptor[1] : descriptor[1];
    var bits = descriptor[2];
    var tables = new ushort[3][];
    for (var c = 0; c < 3; ++c) {
      var data = dataset.Bytes(_RED_DATA + (uint)c);
      if (!data.IsEmpty) {
        // The entry size follows from the data: some files say 16 bits and store one byte an entry.
        var bytesPerEntry = data.Length >= entries * 2 ? 2 : 1;
        if (bytesPerEntry == 1)
          bits = 8;

        var table = new ushort[Math.Min(entries, data.Length / bytesPerEntry)];
        var words = bytesPerEntry == 2 ? dataset.Words(_RED_DATA + (uint)c) : null;
        for (var i = 0; i < table.Length; ++i)
          table[i] = words != null ? words[i] : data[i];

        tables[c] = table;
        continue;
      }

      var segmented = dataset.Words(_RED_SEGMENTED + (uint)c);
      if (segmented.Length == 0)
        throw new InvalidDataException("A PALETTE COLOR image lacks one of its Palette Color Lookup Tables.");

      tables[c] = _ExpandSegmented(segmented, entries);
    }

    return (tables[0], tables[1], tables[2], first, bits > 8 ? 16 : 8);
  }

  /// <summary>Expands a Segmented Palette Color LUT: discrete, linear and indirect segments (PS3.3 C.7.9.2).</summary>
  private static ushort[] _ExpandSegmented(ushort[] data, int entries) {
    var lut = new List<ushort>(entries);
    _ExpandSegments(data, 0, int.MaxValue, lut, entries, 0);
    return lut.ToArray();
  }

  private static void _ExpandSegments(ushort[] data, int offset, int segmentLimit, List<ushort> lut, int entries, int depth) {
    if (depth > 8)
      throw new InvalidDataException("Segmented palette indirection is nested too deeply.");

    for (var segment = 0; segment < segmentLimit && offset + 1 < data.Length && lut.Count <= entries; ++segment) {
      var opcode = data[offset];
      var length = data[offset + 1];
      offset += 2;
      switch (opcode) {
        case 0:
          for (var i = 0; i < length && offset < data.Length; ++i)
            lut.Add(data[offset++]);
          break;

        case 1: {
          if (lut.Count == 0 || offset >= data.Length)
            throw new InvalidDataException("A linear palette segment has no value to start from.");

          double y0 = lut[^1];
          double y1 = data[offset++];
          var step = (y1 - y0) / length;
          var start = y0 + step;
          for (var i = 0; i < length; ++i) {
            var value = length == 1 ? y1 : start + i * (y1 - start) / (length - 1);
            lut.Add((ushort)Math.Clamp(Math.Round(value, MidpointRounding.ToEven), 0, 65535));
          }

          break;
        }

        case 2: {
          if (lut.Count == 0 || offset + 1 >= data.Length)
            throw new InvalidDataException("An indirect palette segment has nothing to copy.");

          var target = data[offset] | data[offset + 1] << 16;
          offset += 2;
          if (target < 0 || target >= data.Length)
            throw new InvalidDataException("An indirect palette segment points outside the table.");

          _ExpandSegments(data, target, length, lut, entries, depth + 1);
          break;
        }

        default:
          throw new InvalidDataException($"Unknown segmented palette opcode {opcode}.");
      }
    }

    if (lut.Count > entries)
      lut.RemoveRange(entries, lut.Count - entries);
  }

  private static DicomPhotometricInterpretation _ParsePhotometric(string? value) => value switch {
    "MONOCHROME1" => DicomPhotometricInterpretation.Monochrome1,
    "MONOCHROME2" => DicomPhotometricInterpretation.Monochrome2,
    "RGB" => DicomPhotometricInterpretation.Rgb,
    "PALETTE COLOR" => DicomPhotometricInterpretation.PaletteColor,
    "YBR_FULL" => DicomPhotometricInterpretation.YbrFull,
    "YBR_FULL_422" => DicomPhotometricInterpretation.YbrFull422,
    "YBR_PARTIAL_422" => DicomPhotometricInterpretation.YbrPartial422,
    "YBR_PARTIAL_420" => DicomPhotometricInterpretation.YbrPartial420,
    "YBR_ICT" => DicomPhotometricInterpretation.YbrIct,
    "YBR_RCT" => DicomPhotometricInterpretation.YbrRct,
    null or "" => DicomPhotometricInterpretation.Monochrome2,
    _ => throw new NotSupportedException($"DICOM photometric interpretation '{value}' is not supported."),
  };
}

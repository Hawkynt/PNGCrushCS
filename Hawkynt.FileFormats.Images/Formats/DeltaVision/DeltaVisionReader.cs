using System;
using System.IO;
using FileFormat.Codecs.Samples;

namespace FileFormat.DeltaVision;

/// <summary>Reads DeltaVision files.</summary>
public static class DeltaVisionReader {

  /// <summary>Reads a file.</summary>
  public static DeltaVisionFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DeltaVision file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads bytes.</summary>
  public static DeltaVisionFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads bytes.</summary>
  public static DeltaVisionFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < DeltaVisionHeader.Size)
      throw new InvalidDataException($"A DeltaVision header takes {DeltaVisionHeader.Size} bytes; there are {data.Length}.");
    if (!DeltaVisionHeader.TryOrder(data, out var isBigEndian))
      throw new InvalidDataException("Not a DeltaVision file: no dvid -16224 at byte 96, or sizes that make no sense.");

    var type = DeltaVisionHeader.Int(data, DeltaVisionHeader.PixelType, isBigEndian);
    if (type == 101)
      throw new InvalidDataException("4-bit Priism samples (pixel type 101) are not supported.");
    if (!DeltaVisionPixelTypes.IsKnown(type))
      throw new InvalidDataException($"Pixel type {type} is not a Priism pixel type.");

    var width = DeltaVisionHeader.Int(data, DeltaVisionHeader.NumCol, isBigEndian);
    var height = DeltaVisionHeader.Int(data, DeltaVisionHeader.NumRow, isBigEndian);
    var sections = DeltaVisionHeader.Int(data, DeltaVisionHeader.NumSections, isBigEndian);
    var next = DeltaVisionHeader.Int(data, DeltaVisionHeader.Next, isBigEndian);
    var waves = Math.Max((short)1, DeltaVisionHeader.Short(data, DeltaVisionHeader.NumWaves, isBigEndian));
    var times = Math.Max((short)1, DeltaVisionHeader.Short(data, DeltaVisionHeader.NumTimes, isBigEndian));
    var sequence = DeltaVisionHeader.Short(data, DeltaVisionHeader.ImgSequence, isBigEndian);
    if (sequence is < 0 or > 2)
      throw new InvalidDataException($"Image sequence {sequence} is not ZTW (0), WZT (1) or ZWT (2).");
    if (sections % (waves * times) != 0)
      throw new InvalidDataException($"{sections} sections cannot be {waves} wavelengths x {times} times x z.");

    var pixelType = (DeltaVisionPixelType)type;
    var bytes = (long)width * height * sections * MeasuredSamples.SizeOf(DeltaVisionPixelTypes.SampleType(pixelType));
    var start = (long)DeltaVisionHeader.Size + next;
    if (start + bytes > data.Length)
      throw new InvalidDataException($"{sections} sections of {width} x {height} {pixelType} after {next} bytes of extended header need {start + bytes} bytes; the file has {data.Length}.");

    return new() {
      Width = width,
      Height = height,
      Sections = sections,
      PixelType = pixelType,
      Wavelengths = waves,
      Times = times,
      Sequence = (DeltaVisionSequence)sequence,
      IsBigEndian = isBigEndian,
      Header = new(data[..DeltaVisionHeader.Size].ToArray(), isBigEndian),
      ExtendedIntegers = Math.Max((short)0, DeltaVisionHeader.Short(data, DeltaVisionHeader.NumIntegers, isBigEndian)),
      ExtendedFloats = Math.Max((short)0, DeltaVisionHeader.Short(data, DeltaVisionHeader.NumFloats, isBigEndian)),
      ExtendedHeader = data[DeltaVisionHeader.Size..(int)start].ToArray(),
      Voxels = data[(int)start..(int)(start + bytes)].ToArray(),
      TrailingData = data[(int)(start + bytes)..].ToArray(),
    };
  }
}

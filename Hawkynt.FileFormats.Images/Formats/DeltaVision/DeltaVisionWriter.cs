using System;
using System.IO;
using FileFormat.Codecs.Samples;

namespace FileFormat.DeltaVision;

/// <summary>Writes DeltaVision files.</summary>
public static class DeltaVisionWriter {

  /// <summary>Writes the file in the byte order it has.</summary>
  /// <remarks>
  /// A header that was read is kept byte for byte but for the sizes, the pixel type, <c>next</c>, <c>dvid</c>, the
  /// extended header counts, the sequence and the numbers of times and wavelengths. A new file gets a header with the
  /// sampling, the cell angles and axes the IVE library writes by default, and the range of each wavelength.
  /// </remarks>
  public static byte[] ToBytes(DeltaVisionFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.Validate();
    if (file.Header is { } kept && kept.IsBigEndian != file.IsBigEndian)
      throw new InvalidDataException("The header that was read and the samples must be in the same byte order.");

    var total = checked((long)DeltaVisionHeader.Size + file.ExtendedHeader.Length + file.Voxels.Length + file.TrailingData.Length);
    if (total > Array.MaxLength)
      throw new InvalidDataException($"A DeltaVision file of {total} bytes is too large to write.");

    var result = new byte[total];
    var header = result.AsSpan(0, DeltaVisionHeader.Size);
    var e = file.IsBigEndian;
    if (file.Header != null)
      file.Header.Bytes.CopyTo(header);
    else
      _NewHeader(header, file);

    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.NumCol, e, file.Width);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.NumRow, e, file.Height);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.NumSections, e, file.Sections);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.PixelType, e, (int)file.PixelType);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.Next, e, file.ExtendedHeader.Length);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.DvId, e, DeltaVisionHeader.Id);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.NumIntegers, e, (short)file.ExtendedIntegers);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.NumFloats, e, (short)file.ExtendedFloats);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.NumTimes, e, (short)file.Times);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.ImgSequence, e, (short)file.Sequence);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.NumWaves, e, (short)file.Wavelengths);

    file.ExtendedHeader.CopyTo(result, DeltaVisionHeader.Size);
    file.Voxels.CopyTo(result, DeltaVisionHeader.Size + file.ExtendedHeader.Length);
    file.TrailingData.CopyTo(result, DeltaVisionHeader.Size + file.ExtendedHeader.Length + file.Voxels.Length);
    return result;
  }

  private static void _NewHeader(Span<byte> header, DeltaVisionFile file) {
    var e = file.IsBigEndian;
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.Mx, e, file.Width);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.My, e, file.Height);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.Mz, e, file.ZSections);
    foreach (var at in (ReadOnlySpan<int>)[DeltaVisionHeader.Dx, DeltaVisionHeader.Dy, DeltaVisionHeader.Dz])
      DeltaVisionHeader.SetFloat(header, at, e, 1);
    foreach (var at in (ReadOnlySpan<int>)[DeltaVisionHeader.Alpha, DeltaVisionHeader.Beta, DeltaVisionHeader.Gamma])
      DeltaVisionHeader.SetFloat(header, at, e, 90);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.MapC, e, 1);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.MapR, e, 2);
    DeltaVisionHeader.SetInt(header, DeltaVisionHeader.MapS, e, 3);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.Sub, e, 1);
    DeltaVisionHeader.SetShort(header, DeltaVisionHeader.ZFactor, e, 1);

    // The range of each of the first five wavelengths, and the mean of the first.
    var type = file.SampleType;
    var size = MeasuredSamples.SizeOf(type);
    var sectionBytes = file.Width * file.Height * size;
    for (var wave = 0; wave < Math.Min(5, file.Wavelengths); ++wave) {
      double lowest = double.PositiveInfinity, highest = double.NegativeInfinity, sum = 0;
      long count = 0;
      for (var section = 0; section < file.Sections; ++section) {
        if (file.CoordinatesOf(section).Wavelength != wave)
          continue;

        var samples = file.Voxels.AsSpan(section * sectionBytes, sectionBytes);
        for (var at = 0; at < sectionBytes; at += size) {
          var value = MeasuredSamples.Value(samples[at..], type, e);
          lowest = Math.Min(lowest, value);
          highest = Math.Max(highest, value);
          sum += value;
          ++count;
        }
      }

      if (count == 0)
        continue;

      var rangeAt = DeltaVisionHeader.WaveRangeAt(wave);
      DeltaVisionHeader.SetFloat(header, rangeAt, e, (float)lowest);
      DeltaVisionHeader.SetFloat(header, rangeAt + 4, e, (float)highest);
      if (wave == 0)
        DeltaVisionHeader.SetFloat(header, DeltaVisionHeader.Mean, e, (float)(sum / count));
    }
  }
}

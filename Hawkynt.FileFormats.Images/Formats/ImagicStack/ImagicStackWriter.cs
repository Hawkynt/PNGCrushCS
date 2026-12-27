using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Codecs.Samples;

namespace FileFormat.ImagicStack;

/// <summary>Writes IMAGIC .hed/.img pairs.</summary>
public static class ImagicStackWriter {

  /// <summary>The half the file names: the .hed, or the .img where <see cref="ImagicStackFile.MainFileIsImage"/> says so.</summary>
  public static byte[] ToBytes(ImagicStackFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.MainFileIsImage ? ImageBytes(file) : HeaderBytes(file);
  }

  /// <summary>Writes the other half beside <paramref name="target"/>.</summary>
  public static void WriteCompanions(ImagicStackFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    var isImage = ImagicStackReader.IsImageHalf(target);
    File.WriteAllBytes(ImagicStackReader.Companion(target), isImage ? HeaderBytes(file) : ImageBytes(file));
  }

  /// <summary>The .img file: the densities and whatever followed them.</summary>
  public static byte[] ImageBytes(ImagicStackFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.Validate();
    return [.. file.Voxels, .. file.TrailingData];
  }

  /// <summary>The .hed file: one record per section, the records the file came with where it has them.</summary>
  public static byte[] HeaderBytes(ImagicStackFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.Validate();

    var big = file.IsBigEndian;
    var recordBytes = file.HeaderBlocks * ImagicStackHeader.BlockSize;
    var sectionBytes = file.Width * file.Height * ImagicStackDataTypes.SizeOf(file.DataType);
    var result = new byte[checked((long)file.Sections * recordBytes)];
    var now = DateTime.Now;
    var code = Encoding.ASCII.GetBytes(ImagicStackDataTypes.Code(file.DataType));
    for (var k = 0; k < file.Sections; ++k) {
      var at = k * recordBytes;
      var isNew = file.Headers.Count == 0;
      if (!isNew)
        file.Headers[k].Bytes.CopyTo(result, at);

      void Set(int word, int value) => ImagicStackHeader.SetWord(result.AsSpan(at, recordBytes), word, big, value);
      var record = result.AsSpan(at, recordBytes);
      Set(ImagicStackHeader.Imn, k + 1);
      if (k == 0 || isNew)
        Set(ImagicStackHeader.Ifol, k == 0 ? file.Sections - 1 : 0);
      Set(ImagicStackHeader.NBlocks, file.HeaderBlocks);
      Set(ImagicStackHeader.Ixlp, file.Height);
      Set(ImagicStackHeader.Iylp, file.Width);
      code.CopyTo(record[((ImagicStackHeader.Type - 1) * 4)..]);
      Set(ImagicStackHeader.RealType, big ? ImagicStackHeader.SgiIbm : ImagicStackHeader.LinuxWindows);
      if (k == 0 || isNew) {
        Set(ImagicStackHeader.Izlp, file.Depth);
        Set(ImagicStackHeader.I4lp, file.Objects);
      }

      if (!isNew)
        continue;

      // A new record: the time it was made, the size and the densities of its section.
      Set(ImagicStackHeader.CMonth, now.Month);
      Set(ImagicStackHeader.CDay, now.Day);
      Set(ImagicStackHeader.CYear, now.Year);
      Set(ImagicStackHeader.CHour, now.Hour);
      Set(ImagicStackHeader.CMinute, now.Minute);
      Set(ImagicStackHeader.CSecond, now.Second);
      Set(ImagicStackHeader.RSize, sectionBytes);
      var (average, sigma, highest, lowest) = _Densities(file.Voxels.AsSpan(k * sectionBytes, sectionBytes), file.SampleType, big);
      ImagicStackHeader.SetReal(record, ImagicStackHeader.AvDens, big, average);
      ImagicStackHeader.SetReal(record, ImagicStackHeader.Sigma, big, sigma);
      ImagicStackHeader.SetReal(record, ImagicStackHeader.DensMax, big, highest);
      ImagicStackHeader.SetReal(record, ImagicStackHeader.DensMin, big, lowest);
      record.Slice((ImagicStackHeader.Name - 1) * 4, ImagicStackHeader.NameLength).Fill((byte)' ');
    }

    return result;
  }

  private static (float, float, float, float) _Densities(ReadOnlySpan<byte> section, MeasuredSampleType type, bool big) {
    var size = MeasuredSamples.SizeOf(type);
    var count = section.Length / size;
    double sum = 0, squares = 0, highest = double.MinValue, lowest = double.MaxValue;
    for (var i = 0; i < count; ++i) {
      var value = MeasuredSamples.Value(section.Slice(i * size, size), type, big);
      sum += value;
      squares += value * value;
      highest = Math.Max(highest, value);
      lowest = Math.Min(lowest, value);
    }

    var average = sum / count;
    return ((float)average, (float)Math.Sqrt(Math.Max(0, squares / count - average * average)), (float)highest, (float)lowest);
  }
}

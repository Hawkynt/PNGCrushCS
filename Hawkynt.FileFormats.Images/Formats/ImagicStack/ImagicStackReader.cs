using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.ImagicStack;

/// <summary>Reads IMAGIC .hed/.img pairs.</summary>
public static class ImagicStackReader {

  /// <summary>More header blocks per section than this are taken for something else.</summary>
  internal const int MostHeaderBlocks = 64;

  /// <summary>What the first header record says.</summary>
  internal readonly record struct First(bool IsBigEndian, int Blocks, int Width, int Height, int Sections, int Depth, ImagicStackDataType Type);

  /// <summary>Whether the path names the .img half.</summary>
  internal static bool IsImageHalf(FileInfo file) => file.Extension.Equals(".img", StringComparison.OrdinalIgnoreCase);

  /// <summary>The other half of the pair, with the case of the extension the file has.</summary>
  internal static string Companion(FileInfo file) {
    var isImage = IsImageHalf(file);
    var upper = file.Extension.Length > 1 && char.IsUpper(file.Extension[1]);
    var extension = isImage ? ".hed" : ".img";
    return Path.ChangeExtension(file.FullName, upper ? extension.ToUpperInvariant() : extension);
  }

  /// <summary>Whether the file is either half of an IMAGIC pair: both are there and the header adds up.</summary>
  public static bool IsPair(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists || !(IsImageHalf(file) || file.Extension.Equals(".hed", StringComparison.OrdinalIgnoreCase)))
      return false;

    var header = IsImageHalf(file) ? Companion(file) : file.FullName;
    var image = IsImageHalf(file) ? file.FullName : Companion(file);
    if (!File.Exists(header) || !File.Exists(image))
      return false;

    Span<byte> first = stackalloc byte[ImagicStackHeader.BlockSize];
    using var stream = File.OpenRead(header);
    var read = stream.ReadAtLeast(first, first.Length, false);
    return TryReadFirst(first[..read], out _);
  }

  public static ImagicStackFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("IMAGIC file not found.", file.FullName);

    var headerPath = IsImageHalf(file) ? Companion(file) : file.FullName;
    var imagePath = IsImageHalf(file) ? file.FullName : Companion(file);
    if (!File.Exists(headerPath))
      throw new FileNotFoundException("The .hed header of the IMAGIC pair is not there.", headerPath);
    if (!File.Exists(imagePath))
      throw new FileNotFoundException("The .img densities of the IMAGIC pair are not there.", imagePath);

    var parsed = FromPair(File.ReadAllBytes(headerPath), File.ReadAllBytes(imagePath));
    return IsImageHalf(file) ? _AsImageHalf(parsed) : parsed;
  }

  /// <summary>An IMAGIC header alone cannot be read: its densities are in the .img beside it.</summary>
  public static ImagicStackFile FromSpan(ReadOnlySpan<byte> data) {
    if (TryReadFirst(data, out _))
      throw new InvalidDataException("An IMAGIC header needs its .img densities and must be opened by file path.");

    throw new InvalidDataException("These bytes are not an IMAGIC header record.");
  }

  /// <summary>Reads a pair from the bytes of its two files.</summary>
  public static ImagicStackFile FromPair(ReadOnlySpan<byte> hed, ReadOnlySpan<byte> img) {
    if (!TryReadFirst(hed, out var first))
      throw new InvalidDataException("The .hed file does not start with an IMAGIC header record.");

    var recordBytes = first.Blocks * ImagicStackHeader.BlockSize;
    if ((long)first.Sections * recordBytes > hed.Length)
      throw new InvalidDataException($"{first.Sections} sections need {(long)first.Sections * recordBytes} header bytes; the .hed has {hed.Length}.");
    if (first.Sections % first.Depth != 0)
      throw new InvalidDataException($"{first.Sections} sections are not whole volumes of {first.Depth} planes (IZLP).");

    var headers = new List<ImagicStackHeader>(first.Sections);
    for (var k = 0; k < first.Sections; ++k) {
      var record = hed.Slice(k * recordBytes, recordBytes);
      if (ImagicStackDataTypes.Of(record.Slice((ImagicStackHeader.Type - 1) * 4, 4)) != first.Type
          || ImagicStackHeader.Word(record, ImagicStackHeader.Iylp, first.IsBigEndian) != first.Width
          || ImagicStackHeader.Word(record, ImagicStackHeader.Ixlp, first.IsBigEndian) != first.Height)
        throw new InvalidDataException($"Section {k + 1} is not {first.Width} x {first.Height} {first.Type} like the first; this package reads stacks of one size and type.");

      headers.Add(new(record.ToArray(), first.IsBigEndian));
    }

    var bytes = (long)first.Width * first.Height * first.Sections * ImagicStackDataTypes.SizeOf(first.Type);
    if (bytes > img.Length)
      throw new InvalidDataException($"{first.Sections} sections of {first.Width} x {first.Height} {first.Type} need {bytes} bytes; the .img has {img.Length}.");

    return new() {
      Width = first.Width,
      Height = first.Height,
      Sections = first.Sections,
      Depth = first.Depth,
      DataType = first.Type,
      IsBigEndian = first.IsBigEndian,
      HeaderBlocks = first.Blocks,
      Headers = headers,
      Voxels = img[..(int)bytes].ToArray(),
      TrailingData = img[(int)bytes..].ToArray(),
    };
  }

  /// <summary>Reads the first header record: the byte order from NBLOCKS, then sizes, type, time and REALTYPE that add up.</summary>
  internal static bool TryReadFirst(ReadOnlySpan<byte> hed, out First first) {
    first = default;
    if (hed.Length < 64)
      return false;

    bool? order = null;
    foreach (var big in (ReadOnlySpan<bool>)[false, true])
      if (ImagicStackHeader.Word(hed, ImagicStackHeader.NBlocks, big) is >= 1 and <= MostHeaderBlocks
          && ImagicStackHeader.Word(hed, ImagicStackHeader.Imn, big) == 1) {
        order = big;
        break;
      }

    if (order is not { } isBig)
      return false;

    if (ImagicStackDataTypes.Of(hed.Slice((ImagicStackHeader.Type - 1) * 4, 4)) is not { } type)
      return false;

    // EMAN2 writes the month from 0, IMAGIC from 1.
    if (ImagicStackHeader.Word(hed, ImagicStackHeader.Ifol, isBig) is < 0 or >= int.MaxValue || ImagicStackHeader.Word(hed, ImagicStackHeader.CMonth, isBig) is < 0 or > 12 || ImagicStackHeader.Word(hed, ImagicStackHeader.CDay, isBig) is < 0 or > 31
        || ImagicStackHeader.Word(hed, ImagicStackHeader.CHour, isBig) is < 0 or > 23 || ImagicStackHeader.Word(hed, ImagicStackHeader.CMinute, isBig) is < 0 or > 59 || ImagicStackHeader.Word(hed, ImagicStackHeader.CSecond, isBig) is < 0 or > 60)
      return false;

    var width = ImagicStackHeader.Word(hed, ImagicStackHeader.Iylp, isBig);
    var height = ImagicStackHeader.Word(hed, ImagicStackHeader.Ixlp, isBig);
    if (width < 1 || height < 1)
      return false;

    var depth = 1;
    if (hed.Length >= ImagicStackHeader.RealType * 4) {
      var stamp = ImagicStackHeader.Word(hed, ImagicStackHeader.RealType, isBig);
      if (stamp is not (0 or ImagicStackHeader.LinuxWindows or ImagicStackHeader.SgiIbm or ImagicStackHeader.VaxVms))
        return false;
      // VAX floating point is not IEEE.
      if (stamp == ImagicStackHeader.VaxVms && ImagicStackDataTypes.IsFloatingPoint(type))
        return false;

      depth = Math.Max(1, ImagicStackHeader.Word(hed, ImagicStackHeader.Izlp, isBig));
    }

    first = new(isBig, ImagicStackHeader.Word(hed, ImagicStackHeader.NBlocks, isBig), width, height, ImagicStackHeader.Word(hed, ImagicStackHeader.Ifol, isBig) + 1, depth, type);
    return true;
  }

  private static ImagicStackFile _AsImageHalf(ImagicStackFile file) => new() {
    Width = file.Width, Height = file.Height, Sections = file.Sections, Depth = file.Depth, DataType = file.DataType,
    IsBigEndian = file.IsBigEndian, HeaderBlocks = file.HeaderBlocks, Headers = file.Headers, Voxels = file.Voxels,
    TrailingData = file.TrailingData, MainFileIsImage = true,
  };
}

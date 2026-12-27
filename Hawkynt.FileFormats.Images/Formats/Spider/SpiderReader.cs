using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Spider;

/// <summary>Reads SPIDER images, volumes and stacks.</summary>
public static class SpiderReader {

  /// <summary>What the first header says, before anything else is read.</summary>
  internal readonly record struct Parsed(
    bool IsBigEndian, int Width, int Height, int Depth, SpiderForm Form, int HeaderBytes, SpiderLayout Layout, int Images, int IndexBytes);

  /// <summary>Reads a file.</summary>
  public static SpiderFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SPIDER file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads bytes.</summary>
  public static SpiderFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads bytes.</summary>
  public static SpiderFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < SpiderHeader.EssentialSize)
      throw new InvalidDataException($"A SPIDER header takes at least {SpiderHeader.EssentialSize} bytes; there are {data.Length}.");
    if (!TryReadHeader(data, out var parsed))
      throw new InvalidDataException("Not a SPIDER file: the header words do not add up in either byte order.");

    var imageBytes = (long)parsed.Width * parsed.Height * parsed.Depth * 4;
    var headerBytes = parsed.HeaderBytes;
    if (headerBytes > data.Length)
      throw new InvalidDataException($"The SPIDER header takes {headerBytes} bytes; the file has {data.Length}.");

    var header = new SpiderHeader(data[..headerBytes].ToArray(), parsed.IsBigEndian);
    if (parsed.Layout == SpiderLayout.Simple) {
      _Need(data, headerBytes + imageBytes, "image");
      return new() {
        Width = parsed.Width, Height = parsed.Height, Depth = parsed.Depth, Form = parsed.Form, IsBigEndian = parsed.IsBigEndian,
        Header = header, Images = [new(null, data.Slice(headerBytes, (int)imageBytes).ToArray())],
      };
    }

    // A stack: the overall header, index records if indexed, then each image behind its own header.
    var start = (long)headerBytes + parsed.IndexBytes;
    var stride = headerBytes + imageBytes;
    _Need(data, start + stride * parsed.Images, $"stack of {parsed.Images} images");

    var images = new List<SpiderImage>(parsed.Images);
    for (var k = 0; k < parsed.Images; ++k) {
      var at = (int)(start + stride * k);
      var own = data.Slice(at, headerBytes);
      if (!SpiderHeader.Fits(own, parsed.IsBigEndian) || (int)SpiderHeader.Word(own, SpiderHeader.NX, parsed.IsBigEndian) != parsed.Width
          || (int)SpiderHeader.Word(own, SpiderHeader.NY, parsed.IsBigEndian) != parsed.Height)
        throw new InvalidDataException($"The header of image {k + 1} of the stack does not match the overall header.");

      images.Add(new(new(own.ToArray(), parsed.IsBigEndian), data.Slice(at + headerBytes, (int)imageBytes).ToArray()));
    }

    return new() {
      Width = parsed.Width, Height = parsed.Height, Depth = parsed.Depth, Form = parsed.Form, IsBigEndian = parsed.IsBigEndian,
      Layout = parsed.Layout, Header = header, Images = images,
      IndexRecords = data.Slice(headerBytes, parsed.IndexBytes).ToArray(),
    };
  }

  private static void _Need(ReadOnlySpan<byte> data, long end, string what) {
    if (end > data.Length)
      throw new InvalidDataException($"The SPIDER {what} ends at byte {end}; the file has {data.Length}.");
  }

  /// <summary>Reads the first header, trying little-endian first.</summary>
  internal static bool TryReadHeader(ReadOnlySpan<byte> data, out Parsed parsed) {
    parsed = default;
    bool isBigEndian;
    if (SpiderHeader.Fits(data, false))
      isBigEndian = false;
    else if (SpiderHeader.Fits(data, true))
      isBigEndian = true;
    else
      return false;

    var width = (int)SpiderHeader.Word(data, SpiderHeader.NX, isBigEndian);
    var height = (int)SpiderHeader.Word(data, SpiderHeader.NY, isBigEndian);
    var depth = Math.Max(1, (int)SpiderHeader.Word(data, SpiderHeader.NZ, isBigEndian));
    var form = (SpiderForm)(int)SpiderHeader.Word(data, SpiderHeader.IFORM, isBigEndian);
    var headerBytes = (int)SpiderHeader.Word(data, SpiderHeader.LABBYT, isBigEndian);
    var stack = (int)SpiderHeader.Word(data, SpiderHeader.ISTACK, isBigEndian);
    if (form < 0 && width % 2 != 0)
      return false;

    if (stack == 0) {
      parsed = new(isBigEndian, width, height, depth, form, headerBytes, SpiderLayout.Simple, 1, 0);
      return true;
    }

    var images = (int)SpiderHeader.Word(data, SpiderHeader.MAXIM, isBigEndian);
    if (images < 1)
      return false;

    var indexBytes = 0;
    if (stack < 0) {
      // ceil(MAXINDX / NX) records of NX numbers.
      var records = ((long)-stack + width - 1) / width;
      if (records * width * 4 > int.MaxValue)
        return false;

      indexBytes = (int)(records * width * 4);
    }

    parsed = new(isBigEndian, width, height, depth, form, headerBytes, stack < 0 ? SpiderLayout.IndexedStack : SpiderLayout.Stack, images, indexBytes);
    return true;
  }
}

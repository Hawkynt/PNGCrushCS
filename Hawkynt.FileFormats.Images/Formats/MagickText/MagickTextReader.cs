using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.MagickText;

/// <summary>Reads ImageMagick's pixel enumeration.</summary>
public static class MagickTextReader {

  internal const int MaxMetaChannels = 117;

  /// <summary>Pixels a file may have for every byte, as ImageMagick allows them; each meta channel counts as another.</summary>
  private const int _PIXELS_PER_BYTE = 8;

  /// <summary>Pixels a file may have however short it is, since pixels may be missing.</summary>
  private const int _PIXELS_IN_ANY_FILE = 1 << 20;

  private static readonly Dictionary<string, MagickTextColorSpace> _Spaces = _NameSpaces();

  internal static ReadOnlySpan<byte> Magic => "# ImageMagick pixel enumeration:"u8;

  public static MagickTextFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Pixel enumeration not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static MagickTextFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return FromBytes(copy.ToArray());
  }

  public static MagickTextFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <exception cref="InvalidDataException">This is no pixel enumeration, or it is damaged or cut off.</exception>
  public static MagickTextFile FromSpan(ReadOnlySpan<byte> data) {
    var images = new List<MagickTextImage>();
    var budget = Math.Max(_PIXELS_IN_ANY_FILE, (long)data.Length * _PIXELS_PER_BYTE);
    var rest = data;
    var line = _NextLine(ref rest);
    do {
      var header = Header.Parse(line);
      budget -= (long)header.Width * header.Height * (1 + header.MetaChannels);
      if (budget < 0)
        throw new InvalidDataException($"A picture of {header.Width}x{header.Height} is larger than a file of {data.Length} bytes can describe.");

      images.Add(_ReadPixels(header, ref rest, out line));
    } while (line.StartsWith(Magic));

    return new() { Images = images };
  }

  internal static ImageInfo ReadInfo(ReadOnlySpan<byte> data) {
    var rest = data;
    var first = Header.Parse(_NextLine(ref rest)).ToImage([]);
    var count = 1;
    while (!rest.IsEmpty)
      if (_NextLine(ref rest).StartsWith(Magic))
        ++count;

    return new(first.Width, first.Height, first.DrawnChannels * (first.IsDeep ? 16 : 8), first.ColorSpace + (first.HasAlpha ? " with alpha" : ""), "None", count);
  }

  /// <summary>Reads the lines of one picture, and gives the line behind them.</summary>
  private static MagickTextImage _ReadPixels(Header header, ref ReadOnlySpan<byte> rest, out ReadOnlySpan<byte> line) {
    var pixelCount = header.Width * header.Height;
    var image = header.ToImage(null);
    var samples = image.Samples;
    var channels = image.Channels;
    Span<uint> pixel = stackalloc uint[channels];

    // Whether the lines so far are the first pixels, one after the other: if the file then ends, it was cut off.
    var inOrder = true;
    var count = 0;
    line = default;
    while (!rest.IsEmpty) {
      line = _NextLine(ref rest);
      if (line.StartsWith(Magic))
        return image;
      if (line.IsEmpty || line[0] == '#')
        continue;
      if (count == pixelCount)
        return image;

      var (x, y) = header.ReadPixel(line, image, pixel);
      inOrder &= x == count % header.Width && y == count / header.Width;
      ++count;
      if (x >= 0 && x < header.Width && y >= 0 && y < header.Height)
        pixel.CopyTo(samples.AsSpan((y * header.Width + x) * channels));
    }

    line = default;
    if (inOrder && count < pixelCount)
      throw new InvalidDataException($"The file ends after {count} of the {pixelCount} pixels.");

    return image;
  }

  private static ReadOnlySpan<byte> _NextLine(ref ReadOnlySpan<byte> rest) {
    var end = rest.IndexOf((byte)'\n');
    var line = end < 0 ? rest : rest[..end];
    rest = end < 0 ? default : rest[(end + 1)..];
    return line.Trim(" \t\r"u8);
  }

  private static string _Show(ReadOnlySpan<byte> text) => Encoding.Latin1.GetString(text[..Math.Min(text.Length, 60)]);

  private static Dictionary<string, MagickTextColorSpace> _NameSpaces() {
    var result = Enum.GetValues<MagickTextColorSpace>().ToDictionary(space => space.ToString(), StringComparer.OrdinalIgnoreCase);
    result["Lab"] = MagickTextColorSpace.CieLab;
    return result;
  }

  /// <summary>The first line of a picture.</summary>
  private readonly record struct Header(int Width, int Height, int Depth, MagickTextColorSpace Space, bool HasAlpha, int MetaChannels, bool IsOld) {

    public static Header Parse(ReadOnlySpan<byte> line) {
      if (!line.StartsWith(Magic))
        throw new InvalidDataException("Not a pixel enumeration of ImageMagick.");

      var fields = Encoding.Latin1.GetString(line[Magic.Length..]).Split(',', 6, StringSplitOptions.TrimEntries);
      if (fields.Length is not (4 or 5))
        throw new InvalidDataException($"The header \"{_Show(line)}\" does not have four or five fields.");

      var isOld = fields.Length == 4;
      if (!_TryParseCount(fields[0], out var width) || !_TryParseCount(fields[1], out var height) || width == 0 || height == 0 || (long)width * height > int.MaxValue)
        throw new InvalidDataException($"The size {fields[0]}x{fields[1]} is impossible.");

      var metaChannels = 0;
      if (!isOld && (!_TryParseCount(fields[2], out metaChannels) || metaChannels > MaxMetaChannels))
        throw new InvalidDataException($"The number of meta channels, {fields[2]}, is impossible.");

      if (!double.TryParse(fields[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var maximum) || !(maximum > 0))
        throw new InvalidDataException($"The maximum {fields[^2]} is impossible.");
      if (maximum > 1L << 32)
        throw new InvalidDataException($"Samples up to {fields[^2]} are not supported; at most 32 bits are.");

      var depth = 1;
      while (1L << depth < maximum)
        ++depth;

      var name = fields[^1];
      var hasAlpha = false;
      if (!_Spaces.TryGetValue(name, out var space)) {
        hasAlpha = name.EndsWith('a') || name.EndsWith('A');
        if (!hasAlpha || !_Spaces.TryGetValue(name[..^1], out space))
          throw new InvalidDataException($"The colour space \"{_Show(Encoding.Latin1.GetBytes(name))}\" is unknown.");
      }

      // ImageMagick called sRGB so before 6.7.7, and headers of four fields are from that time or not much later.
      if (isOld && space == MagickTextColorSpace.Rgb)
        space = MagickTextColorSpace.Srgb;

      return new(width, height, depth, space, hasAlpha, metaChannels, isOld);
    }

    private static bool _TryParseCount(string text, out int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    /// <summary>Makes the picture, white where no sample is given.</summary>
    /// <param name="samples">The samples, or <c>null</c> for a blank picture.</param>
    public MagickTextImage ToImage(uint[]? samples) {
      var image = new MagickTextImage {
        Width = this.Width, Height = this.Height, Depth = this.Depth, ColorSpace = this.Space,
        HasAlpha = this.HasAlpha, MetaChannels = this.MetaChannels, Samples = samples ?? [],
      };
      if (samples != null)
        return image;

      var channels = image.Channels;
      var total = (long)this.Width * this.Height * channels;
      if (total > Array.MaxLength)
        throw new InvalidDataException($"A picture of {this.Width}x{this.Height} with {channels} channels is too large.");

      var blank = new uint[total];
      var isCmyk = this.Space == MagickTextColorSpace.Cmyk;
      if (this.MetaChannels == 0 && !isCmyk)
        Array.Fill(blank, image.Maximum);
      else {
        var white = blank.AsSpan(0, channels);
        white[(isCmyk ? image.ColorChannels : 0)..(channels - this.MetaChannels)].Fill(image.Maximum);
        for (var i = channels; i < blank.Length; i += channels)
          white.CopyTo(blank.AsSpan(i));
      }

      return image with { Samples = blank };
    }

    /// <summary>Reads a line: <c>x,y: (samples)</c>, or with a name in front of the samples.</summary>
    public (int X, int Y) ReadPixel(ReadOnlySpan<byte> line, MagickTextImage image, Span<uint> pixel) {
      var text = line;
      if (!_TryReadNumber(ref text, out var x) || !_TrySkip(ref text, ',') || !_TryReadNumber(ref text, out var y) || !_TrySkip(ref text, ':'))
        throw _Unreadable(line);

      var open = text.IndexOf((byte)'(');
      if (open < 0)
        throw _Unreadable(line);

      var name = text[..open].Trim((byte)' ');
      if (!name.IsEmpty && !_IsPlainName(name))
        throw new InvalidDataException($"The notation \"{_Show(name)}\" of a pixel is not supported.");

      text = text[(open + 1)..];
      Span<double> values = stackalloc double[pixel.Length + 2];
      var percent = 0UL;
      var count = 0;
      for (;;) {
        if (!_TryReadNumber(ref text, out var value))
          throw _Unreadable(line);

        var isPercent = _TrySkip(ref text, '%');
        if (count < values.Length) {
          values[count] = isPercent ? value * image.Maximum / 100 : value;
          if (isPercent && count < 64)
            percent |= 1UL << count;
          ++count;
        }

        if (_TrySkip(ref text, ')'))
          break;
        if (!_TrySkip(ref text, ','))
          throw _Unreadable(line);
      }

      // ImageMagick 6 writes grey as red, green and blue.
      var colors = image.ColorChannels;
      var alphas = this.HasAlpha ? 1 : 0;
      if (this.IsOld && colors == 1 && count == 3 + alphas) {
        if (this.HasAlpha) {
          values[1] = values[3];
          percent = percent & 1 | percent >> 2 & 2;
        }

        count = pixel.Length;
      }

      if (count < pixel.Length)
        throw new InvalidDataException($"The line \"{_Show(line)}\" has {count} samples where there should be {pixel.Length}.");

      if (this.HasAlpha && (percent >> colors & 1) == 0 && ((percent & 1) != 0 || !name.IsEmpty))
        values[colors] *= image.Maximum;

      for (var i = 0; i < pixel.Length; ++i)
        pixel[i] = (uint)Math.Clamp(Math.Round(values[i], MidpointRounding.AwayFromZero), 0, image.Maximum);

      return (_ToPlace(x), _ToPlace(y));
    }

    /// <summary>A coordinate; one that no picture has becomes -1.</summary>
    private static int _ToPlace(double value) => value is >= 0 and < int.MaxValue ? (int)value : -1;

    private static bool _IsPlainName(ReadOnlySpan<byte> name) {
      if (name[^1] is (byte)'a' or (byte)'A')
        name = name[..^1];

      return Ascii.EqualsIgnoreCase(name, "srgb"u8) || Ascii.EqualsIgnoreCase(name, "rgb"u8)
        || Ascii.EqualsIgnoreCase(name, "gray"u8) || Ascii.EqualsIgnoreCase(name, "cmyk"u8);
    }

    private static InvalidDataException _Unreadable(ReadOnlySpan<byte> line) => new($"The line \"{_Show(line)}\" does not describe a pixel.");

    private static bool _TrySkip(ref ReadOnlySpan<byte> text, char expected) {
      text = text.TrimStart((byte)' ');
      if (text.IsEmpty || text[0] != expected)
        return false;

      text = text[1..];
      return true;
    }

    private static bool _TryReadNumber(ref ReadOnlySpan<byte> text, out double value) {
      text = text.TrimStart((byte)' ');
      if (!Utf8Parser.TryParse(text, out value, out int length) || !double.IsFinite(value))
        return false;

      text = text[length..];
      return true;
    }
  }
}

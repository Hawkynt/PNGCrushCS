using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Icns;
using FileFormat.Pict;

namespace FileFormat.MacResource;

/// <summary>Finds and draws the pictures among resources.</summary>
internal static class MacResourceDecoder {

  internal const string TypeKey = "macos-resource-type", IdKey = "macos-resource-id", NameKey = "macos-resource-name", HotSpotKey = "macos-resource-hotspot";

  internal const int PatternSize = 8, SmallIconExtent = 16, SmallIconSize = 32, CursorSize = 68, ColorCursorSize = 96, ColorIconSize = 82, ColorPatternSize = 28;

  /// <summary>The bytes of the head of a pixmap with the address it opens with.</summary>
  internal const int PixMapSize = 50;

  /// <summary>What all the PICTs of a file may have, of which a few bytes can claim a lot; real files have a tenth.</summary>
  private const long _MOST_PIXELS = 1L << 30;

  /// <summary>Lists the pictures that can be drawn. What only looks like one is left out, and stays in the file.</summary>
  public static IReadOnlyList<MacResourcePicture> List(MacResourceFile file) {
    var result = new List<MacResourcePicture>();
    var pixels = 0L;
    foreach (var resource in file.Resources.Where(static r => !r.IsCompressed)) {
      try {
        if (resource.Type == "PICT") {
          var picture = PictReader.ReadPicture(resource.Data.Span, out var isComplete);
          pixels += (long)picture.Width * picture.Height;
          if (isComplete)
            result.Add(new(resource, 0, picture.Width, picture.Height, picture.BitsPerPixel));
        } else
          result.AddRange(_List(resource));
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or OverflowException or EndOfStreamException) {
        // A program is free to keep something else under one of these types, and a broken picture hides no other.
      }

      if (pixels > _MOST_PIXELS)
        throw new InvalidDataException($"The file claims pictures of more than {_MOST_PIXELS} pixels.");
    }

    return result;
  }

  public static RawImage Draw(MacResourceFile file, MacResourcePicture picture) {
    var resource = picture.Resource;
    var data = resource.Data.Span;
    var (image, hotSpot) = resource.Type switch {
      "PICT" => (_DrawPicture(data), null),
      "icns" => (IcnsFile.ToRawImage(IcnsReader.FromSpan(data), picture.Index), null),
      "SICN" => (_TwoColors(data.Slice(picture.Index * SmallIconSize, SmallIconSize), SmallIconExtent, SmallIconExtent), null),
      "PAT " => (_TwoColors(data, PatternSize, PatternSize), null),
      "PAT#" => (_TwoColors(data.Slice(2 + picture.Index * PatternSize, PatternSize), PatternSize, PatternSize), null),
      "ppat" => (_ColorPattern(data), null),
      "ppt#" => (_ColorPattern(_PatternAt(data, picture.Index)), null),
      "cicn" => (_ColorIcon(data), null),
      "CURS" => (_Icon(data[..32], data.Slice(32, 32), MacSystemPalette.One, SmallIconExtent, SmallIconExtent, 1), _HotSpot(data[64..])),
      "crsr" => (_ColorCursor(data), _HotSpot(data[84..])),
      _ => (_FamilyIcon(file, resource), (string?)null),
    };

    var texts = new List<TextMetadataEntry>(image.Metadata?.TextEntries ?? []) {
      new(TypeKey, resource.Type),
      new(IdKey, resource.Id.ToString(CultureInfo.InvariantCulture)),
    };
    if (!string.IsNullOrEmpty(resource.Name))
      texts.Add(new(NameKey, resource.Name));
    if (hotSpot != null)
      texts.Add(new(HotSpotKey, hotSpot));

    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = image.Format,
      PixelData = image.PixelData,
      Palette = image.Palette,
      PaletteCount = image.PaletteCount,
      AlphaTable = image.AlphaTable,
      Metadata = new() { TextEntries = texts },
    };
  }

  private static IEnumerable<MacResourcePicture> _List(MacResource resource) {
    var data = resource.Data.Span;
    if (MacIconKind.All.TryGetValue(resource.Type, out var kind))
      return data.Length >= kind.PixelSize ? [new(resource, 0, kind.Width, kind.Height, kind.Bits)] : [];

    switch (resource.Type) {
      case "SICN":
        return _Several(resource, data.Length / SmallIconSize, SmallIconExtent);

      case "PAT ":
        return data.Length == PatternSize ? _Several(resource, 1, PatternSize) : [];

      case "PAT#":
        var patterns = data.Length >= 2 ? new QuickDrawReader(data).U16() : 0;
        return data.Length >= 2 + patterns * PatternSize ? _Several(resource, patterns, PatternSize) : [];

      case "CURS":
        return data.Length >= CursorSize ? _Several(resource, 1, SmallIconExtent) : [];

      case "ppt#":
        var result = new List<MacResourcePicture>();
        for (int i = 0, count = new QuickDrawReader(data).U16(); i < count; ++i)
          result.Add(_Pattern(resource, i, _PatternAt(data, i)));

        return result;

      case "ppat":
        return [_Pattern(resource, 0, data)];

      case "cicn":
        var (icon, _, _, _) = _ReadColorIcon(data);
        return [new(resource, 0, icon.Bounds.Width, icon.Bounds.Height, icon.PixelSize)];

      case "crsr":
        var cursor = _ReadColorCursor(data).Map;
        return [new(resource, 0, cursor.Bounds.Width, cursor.Bounds.Height, cursor.PixelSize)];

      case "icns":
        return _ListIcns(resource, IcnsReader.FromSpan(data));

      default:
        return [];
    }
  }

  private static IEnumerable<MacResourcePicture> _Several(MacResource resource, int count, int extent)
    => Enumerable.Range(0, count).Select(i => new MacResourcePicture(resource, i, extent, extent, 1));

  private static List<MacResourcePicture> _ListIcns(MacResource resource, IcnsFile icons) {
    var result = new List<MacResourcePicture>();
    for (int i = 0, count = IcnsFile.ImageCount(icons); i < count; ++i) {
      var image = IcnsFile.ToRawImage(icons, i);
      result.Add(new(resource, i, image.Width, image.Height, RawImage.BitsPerPixel(image.Format)));
    }

    return result;
  }

  private static RawImage _DrawPicture(ReadOnlySpan<byte> data) => PictFile.ToRawImage(PictReader.ReadPicture(data, out _));

  /// <summary>Stored down before across, as every point of QuickDraw.</summary>
  private static string _HotSpot(ReadOnlySpan<byte> data) {
    var reader = new QuickDrawReader(data);
    var (y, x) = (reader.I16(), reader.I16());
    return string.Create(CultureInfo.InvariantCulture, $"{x},{y}");
  }

  // ------------------------------------------------------------------------------------------
  // Icons without a head
  // ------------------------------------------------------------------------------------------

  private static RawImage _FamilyIcon(MacResourceFile file, MacResource resource) {
    var kind = MacIconKind.All[resource.Type];
    var owner = kind.MaskType == null ? null
      : kind.MaskType == resource.Type ? resource
      : file.Resources.FirstOrDefault(r => r.Type == kind.MaskType && r.Id == resource.Id && !r.IsCompressed);
    var mask = owner?.Data.Length >= 2 * kind.MaskSize ? owner.Data.Span.Slice(kind.MaskSize, kind.MaskSize) : default;
    return _Icon(resource.Data.Span[..kind.PixelSize], mask, kind.Colors, kind.Width, kind.Height, kind.Bits);
  }

  private static RawImage _Icon(ReadOnlySpan<byte> data, ReadOnlySpan<byte> mask, byte[] colors, int width, int height, int bits) {
    var pixels = _Unpack(data, width, height, bits);
    return mask.IsEmpty ? _Indexed(width, height, pixels, colors) : _Masked(width, height, pixels, colors, _Unpack(mask, width, height, 1));
  }

  private static RawImage _TwoColors(ReadOnlySpan<byte> data, int width, int height) => _Icon(data, default, MacSystemPalette.One, width, height, 1);

  private static byte[] _Unpack(ReadOnlySpan<byte> data, int width, int height, int bits) {
    var result = new byte[width * height];
    QuickDrawPixMap.UnpackRow(data, bits, result);
    return result;
  }

  private static RawImage _Indexed(int width, int height, byte[] pixels, byte[] colors) => new() {
    Width = width,
    Height = height,
    Format = PixelFormat.Indexed8,
    PixelData = pixels,
    Palette = [.. colors],
    PaletteCount = colors.Length / 3,
  };

  /// <summary>Colours keep their value where the mask hides them: cursors invert what is under such a pixel.</summary>
  private static RawImage _Masked(int width, int height, byte[] pixels, byte[] colors, byte[] mask) {
    var result = new byte[4 * pixels.Length];
    for (int i = 0, to = 0; i < pixels.Length; ++i, to += 4) {
      colors.AsSpan(3 * pixels[i], 3).CopyTo(result.AsSpan(to));
      result[to + 3] = mask[i] != 0 ? byte.MaxValue : (byte)0;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = result };
  }

  // ------------------------------------------------------------------------------------------
  // Icons, cursors and patterns with a pixmap
  // ------------------------------------------------------------------------------------------

  private static QuickDrawPixMap _ReadMap(ref QuickDrawReader reader, bool hasColors) {
    reader.Skip(4); // an address
    var result = QuickDrawPixMap.ReadFrom(ref reader);
    return result.HasColors == hasColors && (result.ValidateIndexed() is not { } error || !hasColors && result.RowBytes == 0)
      ? result
      : throw new InvalidDataException("A pixmap of a resource is not one with a colour table.");
  }

  /// <summary>Reads the heads of a <c>cicn</c>; the pixels follow in another order than the heads do.</summary>
  private static (QuickDrawPixMap Icon, QuickDrawPixMap Mask, int MaskOffset, int TableOffset) _ReadColorIcon(ReadOnlySpan<byte> data) {
    var reader = new QuickDrawReader(data);
    var icon = _ReadMap(ref reader, true);
    var mask = _ReadMap(ref reader, false);
    var bitmap = _ReadMap(ref reader, false);
    reader.Skip(4);
    if (mask.Bounds.Width != icon.Bounds.Width || mask.Bounds.Height != icon.Bounds.Height)
      throw new InvalidDataException("The mask of a colour icon is of another size than its pixels.");

    var maskOffset = reader.Position;
    reader.Skip((long)mask.RowBytes * mask.Bounds.Height);
    reader.Skip((long)bitmap.RowBytes * Math.Max(0, bitmap.Bounds.Height));
    var table = reader.Position;
    QuickDrawPixMap.ReadColorTable(ref reader);
    reader.Skip((long)icon.RowBytes * icon.Bounds.Height);
    return (icon, mask, maskOffset, table);
  }

  private static RawImage _ColorIcon(ReadOnlySpan<byte> data) {
    var (icon, mask, maskOffset, tableOffset) = _ReadColorIcon(data);
    var reader = new QuickDrawReader(data);
    reader.MoveTo(maskOffset);
    var opacity = mask.ReadIndexed(ref reader);
    reader.MoveTo(tableOffset);
    var colors = QuickDrawPixMap.ReadColorTable(ref reader);
    return _Masked(icon.Bounds.Width, icon.Bounds.Height, icon.ReadIndexed(ref reader), colors, opacity);
  }

  private static (QuickDrawPixMap Map, byte[] Pixels, byte[] Colors) _ReadPlaced(ReadOnlySpan<byte> data, uint mapOffset, uint pixelOffset) {
    var reader = new QuickDrawReader(data);
    reader.MoveTo(mapOffset);
    var map = _ReadMap(ref reader, true);
    reader.MoveTo(pixelOffset);
    var pixels = map.ReadIndexed(ref reader);

    // Where the table is not placed it follows the pixels.
    if (map.TableOffset > 0 && map.TableOffset < data.Length)
      reader.MoveTo(map.TableOffset);

    return (map, pixels, QuickDrawPixMap.ReadColorTable(ref reader));
  }

  private static (QuickDrawPixMap Map, byte[] Pixels, byte[] Colors) _ReadColorCursor(ReadOnlySpan<byte> data) {
    const int IN_COLOR = 0x8001, IN_BLACK_AND_WHITE = 0x8000;
    if (data.Length < ColorCursorSize)
      throw new InvalidDataException($"A colour cursor of {data.Length} bytes is too short.");

    var reader = new QuickDrawReader(data);
    if (reader.U16() is not (IN_COLOR or IN_BLACK_AND_WHITE))
      throw new InvalidDataException("A colour cursor is of no known kind.");

    var result = _ReadPlaced(data, reader.U32(), reader.U32());
    return result.Map.Bounds is { Width: SmallIconExtent, Height: SmallIconExtent }
      ? result
      : throw new InvalidDataException("A colour cursor is not 16 pixels wide and high.");
  }

  private static RawImage _ColorCursor(ReadOnlySpan<byte> data) {
    var (map, pixels, colors) = _ReadColorCursor(data);
    return _Masked(map.Bounds.Width, map.Bounds.Height, pixels, colors, _Unpack(data.Slice(52, 32), SmallIconExtent, SmallIconExtent, 1));
  }

  private static ReadOnlySpan<byte> _PatternAt(ReadOnlySpan<byte> data, int index) {
    var reader = new QuickDrawReader(data);
    var count = reader.U16();
    reader.Skip(4L * index);
    var start = reader.U32();
    var end = index + 1 < count ? reader.U32() : (uint)data.Length;
    return start <= end && end <= data.Length ? data[(int)start..(int)end] : throw new InvalidDataException($"Pattern {index} is not within its list.");
  }

  private static (QuickDrawPixMap? Map, byte[] Pixels, byte[] Colors) _ReadColorPattern(ReadOnlySpan<byte> data) {
    const int BLACK_AND_WHITE = 0, IN_COLOR = 1;
    if (data.Length < ColorPatternSize)
      throw new InvalidDataException($"A colour pattern of {data.Length} bytes is too short.");

    var reader = new QuickDrawReader(data);
    switch (reader.U16()) {
      case BLACK_AND_WHITE:
        return (null, _Unpack(data.Slice(20, PatternSize), PatternSize, PatternSize, 1), MacSystemPalette.One);
      case IN_COLOR:
        return _ReadPlaced(data, reader.U32(), reader.U32());
      default:
        throw new NotSupportedException("Only patterns in black and white and with a pixmap are known as resources.");
    }
  }

  private static MacResourcePicture _Pattern(MacResource resource, int index, ReadOnlySpan<byte> data)
    => _ReadColorPattern(data).Map is { } map
      ? new(resource, index, map.Bounds.Width, map.Bounds.Height, map.PixelSize)
      : new(resource, index, PatternSize, PatternSize, 1);

  private static RawImage _ColorPattern(ReadOnlySpan<byte> data) {
    var (map, pixels, colors) = _ReadColorPattern(data);
    return _Indexed(map?.Bounds.Width ?? PatternSize, map?.Bounds.Height ?? PatternSize, pixels, colors);
  }
}

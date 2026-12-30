using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Emf;

/// <summary>Finds the picture in a metafile that does nothing but show one.</summary>
internal static class EmfWrappedPicture {

  /// <summary>The picture, or nothing where the file draws anything else or shows only part of it.</summary>
  public static RawImage? TryRead(ReadOnlySpan<byte> file) {
    var plain = default(ReadOnlySpan<byte>);
    var plainType = 0u;
    var plus = default(ReadOnlySpan<byte>);
    var picture = default(ReadOnlySpan<byte>);
    var pictureNumber = -1;
    var plusNumber = 0;
    var isPlus = false;
    foreach (var record in new EmfRecords(file)) {
      var part = record.Type == EmfRecord.Comment ? EmfPlayer.PlusPart(record.Data) : default;
      if (!part.IsEmpty) {
        while (EmfPlayer.NextPlus(ref part, out var type, out var flags, out var data))
          switch (type) {
            case EmfPlusRecord.Header:
              isPlus = true;
              break;
            case EmfPlusRecord.Object when pictureNumber < 0 && flags >> 8 == 5:
              picture = data;
              pictureNumber = flags & 0xFF;
              break;
            case EmfPlusRecord.DrawImage when plus.IsEmpty:
              plus = data;
              plusNumber = flags & 0x40FF;
              break;
            case EmfPlusRecord.SetPageTransform when (flags & 0xFF) is 1 or 2:
            case EmfPlusRecord.EndOfFile:
            case EmfPlusRecord.Comment:
            case >= 0x401E and <= 0x4022 or 0x4024: // settings of quality
              break;
            default:
              return null;
          }

        continue;
      }

      if (isPlus)
        continue;

      switch (record.Type) {
        case EmfRecord.StretchDIBits or EmfRecord.SetDIBitsToDevice when plain.IsEmpty:
          plain = record.Data;
          plainType = record.Type;
          break;
        case EmfRecord.Header or EmfRecord.EndOfFile or EmfRecord.Comment or EmfRecord.SaveDC or EmfRecord.RestoreDC:
        case >= EmfRecord.SetWindowExtEx and <= EmfRecord.SetBrushOrgEx:
        case >= 16 and <= EmfRecord.SetBkColor:
        case EmfRecord.SelectObject or EmfRecord.DeleteObject or 98: // 98 sets the colour management
          break;
        default:
          return null;
      }
    }

    if (isPlus)
      return pictureNumber >= 0 && pictureNumber == (plusNumber & 0xFF) && !plus.IsEmpty ? _Plus(EmfFrame.Read(file), picture, plus, (plusNumber & 0x4000) != 0) : null;

    return plain.IsEmpty ? null : _Plain(plain, plainType);
  }

  /// <summary>The picture, where all of it is spread over the whole frame; with a margin round it the margin counts too.</summary>
  private static RawImage? _Plus(EmfFrame frame, ReadOnlySpan<byte> picture, ReadOnlySpan<byte> place, bool small) {
    var draw = new EmfCursor(place);
    draw.Skip(8);
    var (x, y, width, height) = (draw.F32(), draw.F32(), draw.F32(), draw.F32());
    var (left, top) = small ? (draw.I16(), draw.I16()) : (draw.F32(), draw.F32());
    var (targetWidth, targetHeight) = small ? (draw.I16(), draw.I16()) : (draw.F32(), draw.F32());
    if (x != 0 || y != 0 || !_Meets(left, frame.Left) || !_Meets(top, frame.Top) || !_Meets(targetWidth, frame.Width) || !_Meets(targetHeight, frame.Height))
      return null;

    var data = new EmfCursor(picture);
    var image = EmfPlusImage.Read(ref data);
    return image.Pixels is { } pixels && pixels.Width == width && pixels.Height == height ? pixels : null;
  }

  /// <summary>Whether two edges are the same but for the rounding of a frame to hundredths of a millimetre.</summary>
  private static bool _Meets(double value, double edge) => Math.Abs(value - edge) <= 1.5;

  /// <summary>Reads the bitmap record as this library wrote it at first, with all from the header's place on eight bytes too late.</summary>
  private static RawImage? _Displaced(ReadOnlySpan<byte> record) {
    var data = new EmfCursor(record);
    data.Skip(40);
    if (data.U32() != 0 || data.U32() != 0 || data.U32() != 80 || data.U32() != 40 || data.U32() != 120)
      return null;

    return EmfBitmaps.Decode(EmfGdiPlayer.Part(record, 80, 40), EmfGdiPlayer.Part(record, 120, data.I32()));
  }

  private static RawImage? _Plain(ReadOnlySpan<byte> record, uint type) {
    var data = new EmfCursor(record);
    data.Skip(24);
    if (type == EmfRecord.StretchDIBits && _Displaced(record) is { } displaced)
      return displaced;

    var ((x, y), (width, height)) = (data.Point(), data.Point());
    var picture = data;
    data.Skip(16);
    var usage = data.U32();
    if (usage != 0 || x != 0 || y != 0)
      return null;

    if (type == EmfRecord.StretchDIBits) {
      var copies = data.U32() >> 16 == EmfRasterPaint.SourceCopy;
      var (targetWidth, targetHeight) = data.Point();
      if (!copies || targetWidth <= 0 || targetHeight <= 0)
        return null;
    } else if (data.U32() != 0 || data.U32() < height)
      return null;

    var header = EmfGdiPlayer.Part(record, picture.U32(), picture.I32());
    if (header.IsEmpty)
      return null;

    var image = EmfBitmaps.Decode(header, EmfGdiPlayer.Part(record, picture.U32(), picture.I32()));
    return image.Width == width && image.Height == height ? image : null;
  }
}

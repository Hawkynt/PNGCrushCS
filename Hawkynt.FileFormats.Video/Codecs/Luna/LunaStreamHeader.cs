using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>The stream description a Luna encoder hands its container: a plain 40-byte BITMAPINFOHEADER.</summary>
internal static class LunaStreamHeader {

  public static MediaStreamInfo Describe(MediaStreamInfo requested, CodecTag tag, int bitsPerPixel) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: requested.Width,
      Height: requested.Height,
      Planes: 1,
      BitsPerPixel: (short)bitsPerPixel,
      Compression: unchecked((int)tag.Value),
      ImageSize: 0,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);

    return new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = bitsPerPixel,
      CodecPrivateData = format,
      Language = requested.Language,
      Name = requested.Name,
    };
  }
}

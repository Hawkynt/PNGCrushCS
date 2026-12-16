using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Ilda;

namespace FileFormat.Codecs;

/// <summary>Orthographic RGB preview of ILDA scanner points; native point data remains in the packet.</summary>
public sealed class IldaVideoDecoder : IVideoCodecDecoder<IldaVideoDecoder> {

  // ILDA IDTF revision 011, Appendix A, table 1 (RGB).
  private static ReadOnlySpan<byte> _DefaultColors => [
    255,0,0, 255,16,0, 255,32,0, 255,48,0, 255,64,0, 255,80,0, 255,96,0, 255,112,0,
    255,128,0, 255,144,0, 255,160,0, 255,176,0, 255,192,0, 255,208,0, 255,224,0, 255,240,0,
    255,255,0, 224,255,0, 192,255,0, 160,255,0, 128,255,0, 96,255,0, 64,255,0, 32,255,0,
    0,255,0, 0,255,36, 0,255,73, 0,255,109, 0,255,146, 0,255,182, 0,255,219, 0,255,255,
    0,227,255, 0,198,255, 0,170,255, 0,142,255, 0,113,255, 0,85,255, 0,56,255, 0,28,255,
    0,0,255, 32,0,255, 64,0,255, 96,0,255, 128,0,255, 160,0,255, 192,0,255, 224,0,255,
    255,0,255, 255,32,255, 255,64,255, 255,96,255, 255,128,255, 255,160,255, 255,192,255, 255,224,255,
    255,255,255, 255,224,224, 255,192,192, 255,160,160, 255,128,128, 255,96,96, 255,64,64, 255,32,32,
  ];

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _palette = new byte[256 * 3];

  private IldaVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._palette.AsSpan().Fill(255);
    _DefaultColors.CopyTo(this._palette);
  }

  public static string CodecName => "ILDA Image Data Transfer Format";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(IldaSection.Tag);

  public static IldaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var width = stream.Width == 0 ? 1024 : stream.Width;
    var height = stream.Height == 0 ? 1024 : stream.Height;
    if (width is < 1 or > 4096 || height is < 1 or > 4096)
      throw new NotSupportedException("ILDA preview dimensions must be between 1 and 4096 pixels.");
    return new(width, height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var section = IldaSection.ReadPacket(data);
    var records = data[IldaSection.HeaderSize..];
    if (section.IsPalette) {
      this._palette.AsSpan().Fill(255);
      records.CopyTo(this._palette);
      frame = null!;
      return false;
    }

    var pixels = new byte[this._width * this._height * 3];
    var previous = this._Position(records);
    Span<byte> rgb = stackalloc byte[3];
    for (var i = 1; i < section.Count; ++i) {
      var point = records.Slice(i * section.RecordSize, section.RecordSize);
      var current = this._Position(point);
      var status = section.StatusOffset;
      if ((point[status] & 0x40) == 0) {
        if (section.IsTrueColor) {
          rgb[0] = point[status + 3];
          rgb[1] = point[status + 2];
          rgb[2] = point[status + 1];
        } else
          this._palette.AsSpan(point[status + 1] * 3, 3).CopyTo(rgb);
        this._Draw(pixels, previous, current, rgb);
      }
      previous = current;
    }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = pixels };
    return true;
  }

  private (int X, int Y) _Position(ReadOnlySpan<byte> point)
    => ((BinaryPrimitives.ReadInt16BigEndian(point) + 32768) * this._width / 65536,
      (32767 - BinaryPrimitives.ReadInt16BigEndian(point[2..])) * this._height / 65536);

  private void _Draw(Span<byte> pixels, (int X, int Y) from, (int X, int Y) to, ReadOnlySpan<byte> rgb) {
    // Integer interpolation on the dominant axis; nearest pixel along the minor axis.
    var dx = to.X - from.X;
    var dy = to.Y - from.Y;
    var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
    if (steps == 0) {
      for (var y = Math.Max(0, from.Y - 1); y <= from.Y; ++y)
        for (var x = Math.Max(0, from.X - 1); x <= from.X; ++x)
          rgb.CopyTo(pixels.Slice((y * this._width + x) * 3, 3));
      return;
    }
    for (var i = 0; i <= steps; ++i) {
      var x = from.X + Math.Sign(dx) * ((Math.Abs(dx) * i + (steps - 1) / 2) / steps);
      var y = from.Y + Math.Sign(dy) * ((Math.Abs(dy) * i + (steps - 1) / 2) / steps);
      rgb.CopyTo(pixels.Slice((y * this._width + x) * 3, 3));
    }
  }
}

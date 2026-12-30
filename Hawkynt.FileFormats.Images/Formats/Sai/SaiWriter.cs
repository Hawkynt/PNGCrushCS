using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FileFormat.Core;

namespace FileFormat.Sai;

/// <summary>Assembles PaintTool SAI documents (<c>.sai</c>).</summary>
public static class SaiWriter {

  internal const int ThumbnailHeaderSize = 12;

  private const uint _LayerId = 2;
  private const string _LayerName = "Layer1";
  private const double _DefaultDpi = 72;
  private const int _Full = SaiTiles.Full >> 2;

  /// <summary>The first moment of 2000, in steps of 100 ns since 1601. The same picture always makes the same file.</summary>
  private const ulong _Time = 125911584000000000;

  private const ulong _Salt = 0x5A17_3D26_4B8C_90E1;

  /// <summary>A small picture is no shorter than this along its longer edge, unless the picture is.</summary>
  private const int _ThumbnailEdge = 97;

  private const int _LargestThumbnailStep = 16;

  public static byte[] ToBytes(SaiFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Data.AsSpan().ToArray();
  }

  /// <summary>Writes a picture as a document of one layer.</summary>
  internal static byte[] Assemble(RawImage image) {
    var pixels = (image.Format == PixelFormat.Rgba32 ? image : PixelConverter.Convert(image, PixelFormat.Rgba32)).PixelData;
    var (columns, rows) = (_TilesFor(image.Width), _TilesFor(image.Height));
    return SaiVolumeWriter.Write([
      (SaiDocument.CanvasPath, _Canvas(image)),
      (SaiDocument.LayerTablePath, _Bytes(target => {
        _Put(target, 1);
        _Put(target, _LayerId);
        _PutShort(target, (ushort)SaiLayerKind.Raster);
        _PutShort(target, (ushort)rows);
      })),
      (SaiDocument.LayerFolder, []),
      ($"{SaiDocument.LayerFolder}{_LayerId:x8}", _Layer(pixels, image.Width, image.Height, columns, rows)),
      (SaiDocument.ThumbnailPath, _Thumbnail(pixels, image.Width, image.Height))
    ], _Time, _Salt);
  }

  private static byte[] _Canvas(RawImage image) => _Bytes(target => {
    _Put(target, SaiDocument.CanvasVersion);
    _Put(target, (uint)image.Width);
    _Put(target, (uint)image.Height);
    var dpi = image.Metadata?.DpiX is > 0 and < 32768 and var known ? known : _DefaultDpi;
    _PutField(target, "reso", new byte[8], value => BinaryPrimitives.WriteUInt32LittleEndian(value, (uint)Math.Round(dpi * 65536)));
    _PutField(target, "lyid", new byte[4], static value => BinaryPrimitives.WriteUInt32LittleEndian(value, _LayerId));
    _PutField(target, "layr", new byte[4], static value => BinaryPrimitives.WriteUInt32LittleEndian(value, _LayerId));
    _Put(target, 0);
  });

  private static byte[] _Layer(byte[] pixels, int width, int height, int columns, int rows) {
    var tiles = new byte[]?[columns * rows];
    Parallel.For(0, tiles.Length, i => tiles[i] = _Tile(pixels, width, height, i % columns * SaiTiles.Edge - SaiDocument.Border, i / columns * SaiTiles.Edge - SaiDocument.Border));
    return _Bytes(target => {
      _Put(target, (uint)SaiLayerKind.Raster);
      _Put(target, _LayerId);
      _Put(target, 0);
      _Put(target, 0);
      _Put(target, (uint)(columns * SaiTiles.Edge));
      _Put(target, (uint)(rows * SaiTiles.Edge));
      _Put(target, 0);
      target.Write([100, 1, 0, 0, 0]);
      _PutTag(target, SaiDocument.BlendTags.First(static known => known.Mode == SaiBlendMode.Normal).Tag);
      _PutField(target, "lorg", new byte[8]);
      _PutField(target, "name", new byte[SaiDocument.NameSize], static value => Encoding.ASCII.GetBytes(_LayerName, value));
      _PutField(target, "texp", [100, 0, 20]);
      _PutField(target, "peff", [0, 100, 1]);
      _PutField(target, "vmrk", new byte[1]);
      _Put(target, 0);
      foreach (var tile in tiles)
        target.WriteByte(tile == null ? (byte)0 : (byte)1);
      foreach (var tile in tiles)
        if (tile != null)
          target.Write(tile);
    });
  }

  /// <summary>Packs one tile, or null where the picture is clear.</summary>
  private static byte[]? _Tile(byte[] pixels, int width, int height, int left, int top) {
    var planes = new byte[8 * SaiTiles.Pixels];
    var isClear = true;
    for (var y = Math.Max(0, -top); y < SaiTiles.Edge && top + y < height; ++y)
      for (var x = Math.Max(0, -left); x < SaiTiles.Edge && left + x < width; ++x) {
        var pixel = pixels.AsSpan(((top + y) * width + left + x) * 4, 4);
        if (pixel[3] == 0)
          continue;

        isClear = false;
        var at = y * SaiTiles.Edge + x;
        var opacity = _Widen(pixel[3]);
        Set(at, 3, opacity);
        for (var channel = 0; channel < 3; ++channel)
          Set(at, 2 - channel, _Premultiply(pixel[channel], opacity));
      }

    return isClear ? null : _Bytes(target => {
      using var packed = new MemoryStream();
      for (var plane = 0; plane < 8; ++plane) {
        packed.SetLength(0);
        SaiTiles.Pack(planes.AsSpan(plane * SaiTiles.Pixels, SaiTiles.Pixels), packed);
        _PutShort(target, (ushort)packed.Length);
        packed.WriteTo(target);
      }
    });

    void Set(int at, int channel, int value) {
      planes[channel * SaiTiles.Pixels + at] = (byte)(value >> 6);
      planes[(channel + 4) * SaiTiles.Pixels + at] = (byte)(value << 2);
    }
  }

  /// <summary>Makes 14 bits of 8, whose upper 8 are the same.</summary>
  private static int _Widen(int value) => (value * _Full + 127) / 255;

  /// <summary>A colour times its opacity. It starts from the middle of the 64 values that become the same 8 bits, so that rounding does not lead out of them.</summary>
  private static int _Premultiply(int value, int opacity)
    => opacity == _Full ? _Widen(value) : Math.Min(opacity, (int)(((value * 64L + 32) * opacity + _Full / 2) / _Full));

  /// <summary>The small picture on white, with an edge halved until it would be too short.</summary>
  private static byte[] _Thumbnail(byte[] pixels, int width, int height) {
    var step = _LargestThumbnailStep;
    while (step > 1 && Math.Max(width, height) / step < _ThumbnailEdge)
      step /= 2;

    var (columns, rows) = (Math.Max(1, width / step), Math.Max(1, height / step));
    var result = new byte[ThumbnailHeaderSize + columns * rows * 4];
    BinaryPrimitives.WriteInt32LittleEndian(result, columns);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), rows);
    "BM32"u8.CopyTo(result.AsSpan(8));
    for (var row = 0; row < rows; ++row)
      for (var column = 0; column < columns; ++column) {
        var (right, bottom) = (Math.Min(width, (column + 1) * step), Math.Min(height, (row + 1) * step));
        var (red, green, blue, count) = (0, 0, 0, 0);
        for (var y = row * step; y < bottom; ++y)
          for (var x = column * step; x < right; ++x, ++count) {
            var from = (y * width + x) * 4;
            var opacity = pixels[from + 3];
            red += pixels[from] * opacity + 255 * (255 - opacity);
            green += pixels[from + 1] * opacity + 255 * (255 - opacity);
            blue += pixels[from + 2] * opacity + 255 * (255 - opacity);
          }

        var to = ThumbnailHeaderSize + (row * columns + column) * 4;
        (result[to], result[to + 1], result[to + 2], result[to + 3]) = ((byte)(blue / (count * 255)), (byte)(green / (count * 255)), (byte)(red / (count * 255)), 255);
      }

    return result;
  }

  private static int _TilesFor(int edge) => (edge + 2 * SaiDocument.Border + SaiTiles.Edge - 1) / SaiTiles.Edge;

  private static byte[] _Bytes(Action<MemoryStream> write) {
    using var target = new MemoryStream();
    write(target);
    return target.ToArray();
  }

  private static void _PutField(Stream target, string tag, byte[] value, Action<byte[]>? fill = null) {
    fill?.Invoke(value);
    _PutTag(target, tag);
    _Put(target, (uint)value.Length);
    target.Write(value);
  }

  private static void _PutTag(Stream target, string tag) => target.Write([(byte)tag[3], (byte)tag[2], (byte)tag[1], (byte)tag[0]]);

  private static void _Put(Stream target, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    target.Write(bytes);
  }

  private static void _PutShort(Stream target, ushort value) => target.Write([(byte)value, (byte)(value >> 8)]);
}

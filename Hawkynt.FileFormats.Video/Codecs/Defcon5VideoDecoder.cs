using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Defcon5;

namespace FileFormat.Codecs;

/// <summary>Decodes Defcon 5's square-painted indexed pictures and palette updates.</summary>
/// <remarks>Square offsets count pixel pairs and VGA components widen by bit replication, as NihAV Game
/// Tool 0.6.0 decodes them; see Formats/Defcon5/DEFCON5-VID.md.</remarks>
public sealed class Defcon5VideoDecoder : IVideoCodecDecoder<Defcon5VideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _squareSizes;
  private byte[] _palette;

  private Defcon5VideoDecoder(int width, int height, byte[] squareSizes, byte[] palette) {
    this._width = width;
    this._height = height;
    this._squareSizes = squareSizes;
    this._palette = palette;
  }

  public static string CodecName => "Defcon 5 Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.Value == 0 && stream.CodecId == "defcon5";
  }

  public static Defcon5VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Defcon 5 video.");
    Defcon5Picture.ValidateGeometry(stream.Width, stream.Height);
    var sizes = ReadSquareSizes(stream.CodecPrivateData.Span);
    var palette = new byte[256 * 3];
    _ApplyPalette(stream.CodecPrivateData.Span[..Defcon5Container.PaletteSize], palette, 0);
    return new(stream.Width, stream.Height, sizes, palette);
  }

  /// <summary>Validates codec private data (the 768-byte initial VGA palette, a size count and the
  /// square sizes) and returns the sizes.</summary>
  internal static byte[] ReadSquareSizes(ReadOnlySpan<byte> data) {
    const int paletteLength = Defcon5Container.PaletteSize;
    if (data.Length <= paletteLength || data[paletteLength] == 0 || data[paletteLength] != data.Length - paletteLength - 1)
      throw new InvalidDataException("Defcon 5 video palette or square-size table is missing or truncated.");
    var sizes = data[(paletteLength + 1)..].ToArray();
    foreach (var size in sizes)
      if (size == 0)
        throw new InvalidDataException("Defcon 5 video contains a zero square size.");
    return sizes;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var paletteLength = Defcon5Picture.ReadPaletteLength(data);
    var palette = (byte[])this._palette.Clone();
    _ApplyPalette(data[4..paletteLength], palette, BinaryPrimitives.ReadUInt16LittleEndian(data));
    var indices = Defcon5Picture.DecodeIndices(data[paletteLength..], this._width, this._height, this._squareSizes);
    this._palette = palette;

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = indices,
      Palette = (byte[])palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private static void _ApplyPalette(ReadOnlySpan<byte> colours, Span<byte> palette, int first) {
    var start = first * 3;
    for (var i = 0; i < colours.Length; ++i) {
      var value = colours[i];
      if (value > 63)
        throw new InvalidDataException("Defcon 5 video palette contains a component outside VGA's six-bit range.");
      palette[start + i] = (byte)((value << 2) | (value >> 4));
    }
  }
}

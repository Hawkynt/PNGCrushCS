using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Trs80;

namespace FileFormat.MagicDraw;

/// <summary>MagicDraw SHR: a PGC-style byte-run compressed TRS-80 high-resolution screen.</summary>
/// <remarks>
/// Decoding stops once 19200 bytes are out, as RECOIL's does: all four archived samples carry 68 to
/// 316 bytes after the last packet, so an exact-length rule refused every real file. That leaves
/// nothing distinctive in the bytes, so content detection makes no claim and <c>.shr</c> reaches
/// this reader after the Apple IIgs formats that share the extension.
/// </remarks>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct MagicDrawFile
  : IImageFormatReader<MagicDrawFile>, IImageToRawImage<MagicDrawFile>,
    IImageFromRawImage<MagicDrawFile>, IImageFormatWriter<MagicDrawFile>, IImageInfoReader<MagicDrawFile> {
  static string IImageFormatMetadata<MagicDrawFile>.PrimaryExtension => ".shr";
  static string[] IImageFormatMetadata<MagicDrawFile>.FileExtensions => [".shr"];
  static VideoMode[] IImageFormatMetadata<MagicDrawFile>.VideoModes => [
    new("TRS-80", [(Trs80File.PixelWidth, Trs80File.PixelHeight)], [2])
  ];

  public int Width => Trs80File.PixelWidth;
  public int Height => Trs80File.PixelHeight;
  public byte[] RawData { get; init; }

  private static bool _Decode(ReadOnlySpan<byte> data, Span<byte> output) {
    // The stream has no signature; refuse the common foreign ones outright.
    if (data.StartsWith("BM"u8) || data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        || data.StartsWith(new byte[] { 255, 216, 255 }))
      return false;
    var at = 0;
    var position = 0;
    while (position < Trs80File.FileSize) {
      if (at >= data.Length)
        return false;
      var command = data[at++];
      // A packet running past the end of the screen is cut short, as RECOIL does.
      var count = Math.Min(command & 127, Trs80File.FileSize - position);
      if ((command & 128) != 0) {
        if (at >= data.Length)
          return false;
        var value = data[at++];
        if (!output.IsEmpty)
          output.Slice(position, count).Fill(value);
      } else {
        if (count > data.Length - at)
          return false;
        if (!output.IsEmpty)
          data.Slice(at, count).CopyTo(output[position..]);
        at += command & 127;
      }
      position += count;
    }
    return true;
  }

  /// <summary>
  /// Whether the file is a MagicDraw stream and nothing else: it expands to the screen with no empty
  /// packet on the way, and no more than a block of padding is left after it.
  /// </summary>
  /// <remarks>
  /// The stream decodes from almost any bytes, so <c>.shr</c>, which the Apple IIgs formats share,
  /// needs more than <see cref="_Decode"/> to tell them apart. MagicDraw's own encoder never writes an
  /// empty packet and its files end within a few hundred bytes of the screen; an Apple IIgs picture
  /// read this way leaves thousands of bytes over and is full of empty packets.
  /// </remarks>
  static bool? IImageFormatMetadata<MagicDrawFile>.MatchesContent(ReadOnlySpan<byte> data) {
    if (!_Decode(data, default))
      return false;

    var at = 0;
    for (var position = 0; position < Trs80File.FileSize;) {
      var command = data[at++];
      if ((command & 127) == 0)
        return false;

      at += (command & 128) != 0 ? 1 : command & 127;
      position += command & 127;
    }

    return data.Length - at <= _MAX_TRAILING;
  }

  private const int _MAX_TRAILING = 512;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _Decode(header, default) ? new ImageInfo(Trs80File.PixelWidth, Trs80File.PixelHeight, 1, "Monochrome", "RLE") : null;

  public static MagicDrawFile FromSpan(ReadOnlySpan<byte> data) {
    var raw = new byte[Trs80File.FileSize];
    if (!_Decode(data, raw))
      throw new InvalidDataException("MagicDraw SHR must expand to 19200 bitmap bytes.");
    return new() { RawData = raw };
  }

  public static RawImage ToRawImage(MagicDrawFile file)
    => Trs80File.ToRawImage(new() { RawData = file.RawData });

  public static MagicDrawFile FromRawImage(RawImage image)
    => new() { RawData = Trs80File.FromRawImage(image).RawData };

  private static int _RunLength(ReadOnlySpan<byte> data, int at) {
    var count = 1;
    while (count < 127 && at + count < data.Length && data[at + count] == data[at])
      ++count;
    return count;
  }

  public static byte[] ToBytes(MagicDrawFile file) {
    if (file.RawData is not { Length: Trs80File.FileSize })
      throw new ArgumentException("MagicDraw requires a 19200-byte bitmap.", nameof(file));
    var data = file.RawData.AsSpan();
    using var output = new MemoryStream();
    for (var at = 0; at < data.Length;) {
      var run = _RunLength(data, at);
      if (run >= 3) {
        output.WriteByte((byte)(128 | run));
        output.WriteByte(data[at]);
        at += run;
        continue;
      }
      var start = at++;
      while (at < data.Length && at - start < 127 && _RunLength(data, at) < 3)
        ++at;
      output.WriteByte((byte)(at - start));
      output.Write(data[start..at]);
    }
    return output.ToArray();
  }
}

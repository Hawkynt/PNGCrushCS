using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Trs80;

namespace FileFormat.MagicDraw;

/// <summary>MagicDraw SHR: a PGC-style byte-run compressed TRS-80 high-resolution screen.</summary>
[FormatDetectionPriority(2000)]
public readonly record struct MagicDrawFile
  : IImageFormatReader<MagicDrawFile>, IImageToRawImage<MagicDrawFile>,
    IImageFromRawImage<MagicDrawFile>, IImageFormatWriter<MagicDrawFile>, IImageInfoReader<MagicDrawFile> {
  static string IImageFormatMetadata<MagicDrawFile>.PrimaryExtension => ".shr";
  static string[] IImageFormatMetadata<MagicDrawFile>.FileExtensions => [".shr"];
  static VideoMode[] IImageFormatMetadata<MagicDrawFile>.VideoModes => [
    new("TRS-80", [(Trs80File.PixelWidth, Trs80File.PixelHeight)], [2])
  ];
  static bool? IImageFormatMetadata<MagicDrawFile>.MatchesSignature(ReadOnlySpan<byte> header) => _Decode(header, default);

  public int Width => Trs80File.PixelWidth;
  public int Height => Trs80File.PixelHeight;
  public byte[] RawData { get; init; }

  private static bool _Decode(ReadOnlySpan<byte> data, Span<byte> output) {
    // The stream has no signature: require exact decoded length and complete packets.
    if (data.StartsWith("BM"u8) || data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
        || data.StartsWith(new byte[] { 255, 216, 255 }))
      return false;
    var at = 0;
    var position = 0;
    while (at < data.Length) {
      var command = data[at++];
      var count = command & 127;
      if (count > Trs80File.FileSize - position)
        return false;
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
        at += count;
      }
      position += count;
    }
    return position == Trs80File.FileSize;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _Decode(header, default) ? new ImageInfo(Trs80File.PixelWidth, Trs80File.PixelHeight, 1, "Monochrome", "RLE") : null;

  public static MagicDrawFile FromSpan(ReadOnlySpan<byte> data) {
    var raw = new byte[Trs80File.FileSize];
    if (!_Decode(data, raw))
      throw new InvalidDataException("MagicDraw SHR must expand to exactly 19200 bitmap bytes.");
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

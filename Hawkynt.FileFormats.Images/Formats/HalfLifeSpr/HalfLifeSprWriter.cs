using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.HalfLifeSpr;

/// <summary>Writes Half-Life (IDSP version 2) sprites in the layout of the SDK's sprgen.</summary>
public static class HalfLifeSprWriter {

  public static byte[] ToBytes(HalfLifeSprFile file) {
    if (file.Frames is not { Count: > 0 } frames)
      throw new ArgumentException("A sprite needs at least one frame.", nameof(file));

    var palette = file.Palette ?? [];
    var colours = Math.Clamp(palette.Length / 3, 0, 256);
    if (colours == 0)
      throw new ArgumentException("A Half-Life sprite carries its palette; none was given.", nameof(file));

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[HalfLifeSprFile.HeaderSize];
    BinaryPrimitives.WriteUInt32LittleEndian(header, HalfLifeSprFile.Magic);
    BinaryPrimitives.WriteInt32LittleEndian(header[4..], HalfLifeSprFile.Version);
    BinaryPrimitives.WriteInt32LittleEndian(header[8..], file.SpriteType);
    BinaryPrimitives.WriteInt32LittleEndian(header[12..], (int)file.TextureFormat);
    BinaryPrimitives.WriteSingleLittleEndian(header[16..], file.BoundingRadius);
    BinaryPrimitives.WriteInt32LittleEndian(header[20..], file.MaxWidth);
    BinaryPrimitives.WriteInt32LittleEndian(header[24..], file.MaxHeight);
    BinaryPrimitives.WriteInt32LittleEndian(header[28..], frames.Count);
    BinaryPrimitives.WriteSingleLittleEndian(header[32..], file.BeamLength);
    BinaryPrimitives.WriteInt32LittleEndian(header[36..], file.SyncType);
    output.Write(header);

    Span<byte> word = stackalloc byte[4];
    Span<byte> head = stackalloc byte[16];
    BinaryPrimitives.WriteInt16LittleEndian(word, (short)colours);
    output.Write(word[..2]);
    output.Write(palette.AsSpan(0, colours * 3));

    foreach (var frame in frames) {
      BinaryPrimitives.WriteInt32LittleEndian(word, (int)frame.Type);
      output.Write(word);
      if (frame.Type != HalfLifeSprFrameType.Single) {
        BinaryPrimitives.WriteInt32LittleEndian(word, frame.Pictures.Length);
        output.Write(word);
        for (var i = 0; i < frame.Pictures.Length; ++i) {
          BinaryPrimitives.WriteSingleLittleEndian(word, i < frame.Intervals.Length ? frame.Intervals[i] : 0.1f * (i + 1));
          output.Write(word);
        }
      } else if (frame.Pictures.Length != 1) {
        throw new ArgumentException("A single frame holds exactly one picture.", nameof(file));
      }

      foreach (var picture in frame.Pictures) {
        BinaryPrimitives.WriteInt32LittleEndian(head, picture.OriginX);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], picture.OriginY);
        BinaryPrimitives.WriteInt32LittleEndian(head[8..], picture.Width);
        BinaryPrimitives.WriteInt32LittleEndian(head[12..], picture.Height);
        output.Write(head);
        output.Write(picture.Pixels.AsSpan(0, picture.Width * picture.Height));
      }
    }

    return output.ToArray();
  }
}

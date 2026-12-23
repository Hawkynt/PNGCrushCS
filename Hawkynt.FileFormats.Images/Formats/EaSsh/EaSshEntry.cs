using System.Collections.Generic;

namespace FileFormat.EaSsh;

/// <summary>An attachment after an image: a palette, a name, a comment, a hot spot and the like, kept as stored.</summary>
/// <param name="Id">The record id, 0x21–0x2D for palettes, 0x70 for a name, 0x6F for a comment.</param>
/// <param name="Body">Everything after the four-byte id and link, header fields included.</param>
public sealed record EaSshAttachment(byte Id, byte[] Body);

/// <summary>One image of an SSH archive with what follows it.</summary>
public sealed class EaSshEntry {

  /// <summary>Four-character tag from the directory.</summary>
  public string Tag { get; init; } = "img0";

  /// <summary>The image type without the compression bit: 0x01 PAL4, 0x02 PAL8, 0x03 RGBA5551, 0x04 RGB888, 0x05 RGBA8888.</summary>
  public byte Type { get; init; }

  /// <summary>Whether the image data was RefPack compressed in the file.</summary>
  public bool Compressed { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }
  public short CenterX { get; init; }
  public short CenterY { get; init; }

  /// <summary>Default x position in the low 12 bits, then the referenced, swizzled and transposed flags.</summary>
  public ushort ShapeX { get; init; }

  /// <summary>Default y position in the low 12 bits, the mip-map count in the high 4.</summary>
  public ushort ShapeY { get; init; }

  /// <summary>The image data as stored (swizzled where flagged), decompressed, mip-maps included.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The attachments in file order.</summary>
  public IReadOnlyList<EaSshAttachment> Attachments { get; init; } = [];

  /// <summary>The flag in <see cref="ShapeX"/> marking swizzled pixels; on a palette attachment, a CSM1-ordered palette.</summary>
  public const ushort SwizzledFlag = 0x2000;

  public bool IsSwizzled => (this.ShapeX & SwizzledFlag) != 0;

  public int MipMapCount => this.ShapeY >> 12;
}

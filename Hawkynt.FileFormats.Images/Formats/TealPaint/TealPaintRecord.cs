using System;
using System.Buffers.Binary;

namespace FileFormat.TealPaint;

/// <summary>One record of a TealPaint database, kept byte for byte with its directory attributes.</summary>
/// <param name="Attributes">The directory entry's attribute byte.</param>
/// <param name="UniqueId">The directory entry's 24-bit unique ID.</param>
/// <param name="Data">Everything from the record's offset up to the next record or the end of the file.</param>
public sealed record TealPaintRecord(byte Attributes, int UniqueId, byte[] Data) {

  /// <summary>The size of a header that carries the depth field.</summary>
  public const int HeaderSize = 28;

  public const byte TemplateFlag = 1;
  public const byte MemoFlag = 2;
  public const byte ColorThumbnailFlag = 4;

  private uint _U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(this.Data.AsSpan(at));

  public uint ThumbnailOffset => this._U32(0);
  public uint ThumbnailSize => this._U32(4);
  public uint BodyOffset => this._U32(8);
  public uint BodySize => this._U32(12);
  public uint NameOffset => this._U32(16);
  public byte Flags => this.Data[20];
  public byte Compression => this.Data[21];
  public int Width => BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(22));
  public int Height => BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(24));

  /// <summary>Bits per pixel; a header too short to hold the field is an early 1-bit record.</summary>
  public int Depth => this.ThumbnailOffset >= 28 ? BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(26)) : 1;

  /// <summary>The NUL-terminated name, read as Latin-1.</summary>
  public string Name {
    get {
      var start = (int)this.NameOffset;
      var end = Array.IndexOf(this.Data, (byte)0, start);
      return System.Text.Encoding.Latin1.GetString(this.Data, start, end - start);
    }
  }

  public ReadOnlySpan<byte> Body => this.Data.AsSpan((int)this.BodyOffset, (int)this.BodySize);
}

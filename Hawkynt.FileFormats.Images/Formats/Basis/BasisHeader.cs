using System;
using System.Buffers.Binary;

namespace FileFormat.Basis;

/// <summary>The 77-byte .basis file header (<c>basis_file_header</c>), its fields packed little-endian at odd widths.</summary>
internal readonly record struct BasisHeader(
  int Signature,
  int Version,
  int HeaderSize,
  int HeaderCrc16,
  uint DataSize,
  int DataCrc16,
  int TotalSlices,
  int TotalImages,
  int TextureFormat,
  int Flags,
  int TextureType,
  int MicrosecondsPerFrame,
  uint Reserved,
  uint UserData0,
  uint UserData1,
  int TotalEndpoints,
  uint EndpointCodebookOffset,
  int EndpointCodebookSize,
  int TotalSelectors,
  uint SelectorCodebookOffset,
  int SelectorCodebookSize,
  uint TablesOffset,
  uint TablesSize,
  uint SliceDescriptorsOffset,
  uint ExtendedOffset,
  uint ExtendedSize) {

  public const int Size = 77;
  public const int SignatureValue = ('B' << 8) | 's';

  /// <summary>The only version the current transcoder reads (<c>BASISD_SUPPORTED_BASIS_VERSION</c>).</summary>
  public const int SupportedVersion = 0x13;

  /// <summary>Where the part of the header the header CRC covers starts (<c>m_data_size</c>).</summary>
  public const int CrcCoveredStart = 8;

  public static BasisHeader Read(ReadOnlySpan<byte> d) => new(
    ReadPacked(d, 0, 2), ReadPacked(d, 2, 2), ReadPacked(d, 4, 2), ReadPacked(d, 6, 2),
    (uint)ReadPacked(d, 8, 4), ReadPacked(d, 12, 2), ReadPacked(d, 14, 3), ReadPacked(d, 17, 3),
    ReadPacked(d, 20, 1), ReadPacked(d, 21, 2), ReadPacked(d, 23, 1), ReadPacked(d, 24, 3),
    (uint)ReadPacked(d, 27, 4), (uint)ReadPacked(d, 31, 4), (uint)ReadPacked(d, 35, 4),
    ReadPacked(d, 39, 2), (uint)ReadPacked(d, 41, 4), ReadPacked(d, 45, 3),
    ReadPacked(d, 48, 2), (uint)ReadPacked(d, 50, 4), ReadPacked(d, 54, 3),
    (uint)ReadPacked(d, 57, 4), (uint)ReadPacked(d, 61, 4),
    (uint)ReadPacked(d, 65, 4), (uint)ReadPacked(d, 69, 4), (uint)ReadPacked(d, 73, 4));

  public void Write(Span<byte> d) {
    WritePacked(d, 0, 2, (uint)this.Signature); WritePacked(d, 2, 2, (uint)this.Version); WritePacked(d, 4, 2, (uint)this.HeaderSize); WritePacked(d, 6, 2, (uint)this.HeaderCrc16);
    WritePacked(d, 8, 4, this.DataSize); WritePacked(d, 12, 2, (uint)this.DataCrc16); WritePacked(d, 14, 3, (uint)this.TotalSlices); WritePacked(d, 17, 3, (uint)this.TotalImages);
    WritePacked(d, 20, 1, (uint)this.TextureFormat); WritePacked(d, 21, 2, (uint)this.Flags); WritePacked(d, 23, 1, (uint)this.TextureType); WritePacked(d, 24, 3, (uint)this.MicrosecondsPerFrame);
    WritePacked(d, 27, 4, this.Reserved); WritePacked(d, 31, 4, this.UserData0); WritePacked(d, 35, 4, this.UserData1);
    WritePacked(d, 39, 2, (uint)this.TotalEndpoints); WritePacked(d, 41, 4, this.EndpointCodebookOffset); WritePacked(d, 45, 3, (uint)this.EndpointCodebookSize);
    WritePacked(d, 48, 2, (uint)this.TotalSelectors); WritePacked(d, 50, 4, this.SelectorCodebookOffset); WritePacked(d, 54, 3, (uint)this.SelectorCodebookSize);
    WritePacked(d, 57, 4, this.TablesOffset); WritePacked(d, 61, 4, this.TablesSize);
    WritePacked(d, 65, 4, this.SliceDescriptorsOffset); WritePacked(d, 69, 4, this.ExtendedOffset); WritePacked(d, 73, 4, this.ExtendedSize);
  }

  internal static int ReadPacked(ReadOnlySpan<byte> d, int offset, int width) {
    var v = 0u;
    for (var i = 0; i < width; ++i)
      v |= (uint)d[offset + i] << (8 * i);
    return (int)v;
  }

  internal static void WritePacked(Span<byte> d, int offset, int width, uint value) {
    for (var i = 0; i < width; ++i)
      d[offset + i] = (byte)(value >> (8 * i));
  }
}

/// <summary>One 23-byte slice descriptor (<c>basis_slice_desc</c>).</summary>
internal readonly record struct BasisSliceDescriptor(
  int ImageIndex,
  int LevelIndex,
  int Flags,
  int OriginalWidth,
  int OriginalHeight,
  int BlocksX,
  int BlocksY,
  uint FileOffset,
  uint FileSize,
  int Crc16) {

  public const int Size = 23;
  public const int FlagHasAlpha = 1;
  public const int FlagIsIFrame = 2;

  public bool IsAlpha => (this.Flags & FlagHasAlpha) != 0;

  public static BasisSliceDescriptor Read(ReadOnlySpan<byte> d) => new(
    BasisHeader.ReadPacked(d, 0, 3), BasisHeader.ReadPacked(d, 3, 1), BasisHeader.ReadPacked(d, 4, 1),
    BasisHeader.ReadPacked(d, 5, 2), BasisHeader.ReadPacked(d, 7, 2), BasisHeader.ReadPacked(d, 9, 2), BasisHeader.ReadPacked(d, 11, 2),
    (uint)BasisHeader.ReadPacked(d, 13, 4), (uint)BasisHeader.ReadPacked(d, 17, 4), BasisHeader.ReadPacked(d, 21, 2));

  public void Write(Span<byte> d) {
    BasisHeader.WritePacked(d, 0, 3, (uint)this.ImageIndex); BasisHeader.WritePacked(d, 3, 1, (uint)this.LevelIndex); BasisHeader.WritePacked(d, 4, 1, (uint)this.Flags);
    BasisHeader.WritePacked(d, 5, 2, (uint)this.OriginalWidth); BasisHeader.WritePacked(d, 7, 2, (uint)this.OriginalHeight);
    BasisHeader.WritePacked(d, 9, 2, (uint)this.BlocksX); BasisHeader.WritePacked(d, 11, 2, (uint)this.BlocksY);
    BasisHeader.WritePacked(d, 13, 4, this.FileOffset); BasisHeader.WritePacked(d, 17, 4, this.FileSize); BasisHeader.WritePacked(d, 21, 2, (uint)this.Crc16);
  }
}

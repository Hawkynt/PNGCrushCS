using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.Ecat;

/// <summary>One matrix of an ECAT 7 image file: a volume of a frame (or gate, or bed position), with its image subheader.</summary>
/// <remarks>
/// Only the fields below are taken apart; <see cref="Subheader"/> keeps all 512 bytes so that a frame read and
/// written again keeps the rest. Offsets follow nibabel's <c>subheader_dtd</c>, everything big-endian.
/// </remarks>
public sealed record EcatFrame {

  /// <summary>Bytes of a subheader block.</summary>
  public const int SubheaderSize = 512;

  /// <summary>The matrix number: frame, plane, gate, data and bed packed as <see cref="EncodeMatrix"/> does.</summary>
  public int MatrixId { get; init; }

  /// <summary>How the numbers are stored.</summary>
  public EcatDataType DataType { get; init; } = EcatDataType.SunInt16;

  public int Width { get; init; } = 1;
  public int Height { get; init; } = 1;
  public int Depth { get; init; } = 1;

  /// <summary>What every stored number is multiplied by, before the main header's calibration factor.</summary>
  public float ScaleFactor { get; init; } = 1;

  /// <summary>The size of a voxel along x, y and z, in centimetres.</summary>
  public float[] PixelSize { get; init; } = [0.1f, 0.1f, 0.1f];

  /// <summary>Where the centre of the volume is, in centimetres.</summary>
  public float[] Offset { get; init; } = [0, 0, 0];

  /// <summary>When the frame starts, in milliseconds after the scan started.</summary>
  public uint FrameStartTime { get; init; }

  /// <summary>How long the frame lasts, in milliseconds.</summary>
  public uint FrameDuration { get; init; }

  /// <summary>The annotation text, 40 bytes at most.</summary>
  public string Annotation { get; init; } = "";

  /// <summary>The whole subheader as read; <c>null</c> for a frame made here.</summary>
  public byte[]? Subheader { get; init; }

  /// <summary>The numbers as the file stores them, x fastest, then y, then z.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>How many voxels the frame has.</summary>
  public long VoxelCount => (long)this.Width * this.Height * this.Depth;

  /// <summary>Bytes a stored number takes.</summary>
  public static int BytesPer(EcatDataType type) => type switch {
    EcatDataType.Byte => 1,
    EcatDataType.VaxInt16 or EcatDataType.SunInt16 => 2,
    EcatDataType.VaxInt32 or EcatDataType.VaxFloat32 or EcatDataType.IeeeFloat32 or EcatDataType.SunInt32 => 4,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No ECAT data type."),
  };

  /// <summary>The stored number of a voxel.</summary>
  public double this[long index] {
    get {
      var at = checked((int)(index * BytesPer(this.DataType)));
      var data = this.Data.AsSpan(at);
      return this.DataType switch {
        EcatDataType.Byte => data[0],
        EcatDataType.VaxInt16 => BinaryPrimitives.ReadInt16LittleEndian(data),
        EcatDataType.VaxInt32 => BinaryPrimitives.ReadInt32LittleEndian(data),
        EcatDataType.VaxFloat32 => FromVax(data),
        EcatDataType.IeeeFloat32 => BinaryPrimitives.ReadSingleBigEndian(data),
        EcatDataType.SunInt16 => BinaryPrimitives.ReadInt16BigEndian(data),
        EcatDataType.SunInt32 => BinaryPrimitives.ReadInt32BigEndian(data),
        _ => throw new InvalidOperationException(),
      };
    }
  }

  /// <summary>The stored number at a voxel.</summary>
  public double this[int x, int y, int z] {
    get {
      ArgumentOutOfRangeException.ThrowIfNegative(x);
      ArgumentOutOfRangeException.ThrowIfNegative(y);
      ArgumentOutOfRangeException.ThrowIfNegative(z);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, this.Width);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, this.Height);
      ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(z, this.Depth);
      return this[((long)z * this.Height + y) * this.Width + x];
    }
  }

  /// <summary>A VAX F-floating number: the two 16-bit halves little-endian, high half first; the exponent biased by 128, the fraction 0.1f.</summary>
  /// <remarks>The value is 0.1f × 2^(e − 128) = 1.f × 2^(e − 129); an exponent of 0 is zero.</remarks>
  public static double FromVax(ReadOnlySpan<byte> data) {
    var bits = (uint)(data[1] << 24 | data[0] << 16 | data[3] << 8 | data[2]);
    var exponent = (int)(bits >> 23) & 0xFF;
    if (exponent == 0)
      return 0;

    var value = Math.ScaleB(1 + (bits & 0x7FFFFF) / (double)(1 << 23), exponent - 129);
    return (bits & 0x80000000) != 0 ? -value : value;
  }

  /// <summary>Packs a matrix number as the CTI matrix library does.</summary>
  public static int EncodeMatrix(int frame, int plane = 1, int gate = 1, int data = 0, int bed = 0)
    => (frame & 0x1FF) | ((bed & 0xF) << 12) | ((plane & 0xFF) << 16) | (((plane & 0x300) >> 8) << 9) | ((gate & 0x3F) << 24) | ((data & 0x3) << 30) | ((data & 0x4) << 9);

  /// <summary>The frame number in a matrix number.</summary>
  public int FrameNumber => this.MatrixId & 0x1FF;

  /// <summary>The subheader written for this frame: the one read, with the fields above put in.</summary>
  internal byte[] BuildSubheader() {
    var block = this.Subheader is { Length: SubheaderSize } kept ? kept.AsSpan().ToArray() : new byte[SubheaderSize];
    var span = block.AsSpan();
    BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)this.DataType);
    BinaryPrimitives.WriteUInt16BigEndian(span[2..], 3);
    BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)this.Width);
    BinaryPrimitives.WriteUInt16BigEndian(span[6..], (ushort)this.Height);
    BinaryPrimitives.WriteUInt16BigEndian(span[8..], (ushort)this.Depth);
    for (var i = 0; i < 3; ++i) {
      BinaryPrimitives.WriteSingleBigEndian(span[(10 + 4 * i)..], this.Offset[i]);
      BinaryPrimitives.WriteSingleBigEndian(span[(34 + 4 * i)..], this.PixelSize[i]);
    }

    BinaryPrimitives.WriteSingleBigEndian(span[26..], this.ScaleFactor);
    var (lowest, highest) = (double.MaxValue, double.MinValue);
    for (long i = 0; i < this.VoxelCount; ++i) {
      lowest = Math.Min(lowest, this[i]);
      highest = Math.Max(highest, this[i]);
    }

    BinaryPrimitives.WriteInt16BigEndian(span[30..], (short)Math.Clamp(Math.Round(this.VoxelCount == 0 ? 0 : lowest), short.MinValue, short.MaxValue));
    BinaryPrimitives.WriteInt16BigEndian(span[32..], (short)Math.Clamp(Math.Round(this.VoxelCount == 0 ? 0 : highest), short.MinValue, short.MaxValue));
    BinaryPrimitives.WriteUInt32BigEndian(span[46..], this.FrameDuration);
    BinaryPrimitives.WriteUInt32BigEndian(span[50..], this.FrameStartTime);
    span.Slice(122, 40).Clear();
    Encoding.Latin1.GetBytes(this.Annotation.AsSpan(0, Math.Min(40, this.Annotation.Length)), span.Slice(122, 40));
    return block;
  }

  /// <summary>Takes the fields of a subheader apart.</summary>
  internal static EcatFrame Parse(ReadOnlySpan<byte> block, int matrixId) {
    var type = (EcatDataType)BinaryPrimitives.ReadUInt16BigEndian(block);
    var annotation = block.Slice(122, 40);
    var end = annotation.IndexOf((byte)0);
    return new() {
      MatrixId = matrixId,
      DataType = type,
      Width = BinaryPrimitives.ReadUInt16BigEndian(block[4..]),
      Height = BinaryPrimitives.ReadUInt16BigEndian(block[6..]),
      Depth = BinaryPrimitives.ReadUInt16BigEndian(block[8..]),
      Offset = [BinaryPrimitives.ReadSingleBigEndian(block[10..]), BinaryPrimitives.ReadSingleBigEndian(block[14..]), BinaryPrimitives.ReadSingleBigEndian(block[18..])],
      ScaleFactor = BinaryPrimitives.ReadSingleBigEndian(block[26..]),
      PixelSize = [BinaryPrimitives.ReadSingleBigEndian(block[34..]), BinaryPrimitives.ReadSingleBigEndian(block[38..]), BinaryPrimitives.ReadSingleBigEndian(block[42..])],
      FrameDuration = BinaryPrimitives.ReadUInt32BigEndian(block[46..]),
      FrameStartTime = BinaryPrimitives.ReadUInt32BigEndian(block[50..]),
      Annotation = Encoding.Latin1.GetString(end < 0 ? annotation : annotation[..end]).TrimEnd(),
      Subheader = block[..SubheaderSize].ToArray(),
    };
  }
}

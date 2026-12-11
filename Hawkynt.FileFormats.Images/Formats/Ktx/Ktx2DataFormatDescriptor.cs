using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Ktx;

/// <summary>One sample of a Khronos basic data format descriptor block.</summary>
public readonly record struct Ktx2DfdSample(
  int BitOffset,
  int BitLength,
  int ChannelType,
  int Qualifiers,
  uint SamplePositions,
  uint SampleLower,
  uint SampleUpper
) {

  /// <summary>Channel id 0..15 (the low nibble of the channel type byte).</summary>
  public int ChannelId => this.ChannelType & 0x0F;
}

/// <summary>
/// The first (basic, vendor 0, type 0, version 2) block of a KTX2 data format descriptor, per the
/// Khronos Data Format Specification 1.3 section 5. Further blocks are kept verbatim in the file's raw DFD.
/// </summary>
public sealed record Ktx2DataFormatDescriptor {

  /// <summary>KHR_DF_MODEL_RGBSDA: plain colour channels.</summary>
  public const int ModelRgbsda = 1;

  /// <summary>KHR_DF_MODEL_ASTC.</summary>
  public const int ModelAstc = 162;

  /// <summary>KHR_DF_MODEL_ETC1S: BasisLZ-supercompressed ETC1S.</summary>
  public const int ModelEtc1s = 163;

  /// <summary>KHR_DF_MODEL_UASTC: UASTC LDR 4x4.</summary>
  public const int ModelUastc = 166;

  /// <summary>KHR_DF_MODEL_UASTC_HDR_4X4 (basisu writes it for UASTC HDR 4x4, which is ASTC HDR 4x4 data).</summary>
  public const int ModelUastcHdr4x4 = 167;

  /// <summary>KHR_DF_MODEL_UASTC_HDR_6X6 (basisu's intermediate UASTC HDR 6x6 stream).</summary>
  public const int ModelUastcHdr6x6 = 168;

  /// <summary>KHR_DF_TRANSFER_LINEAR.</summary>
  public const int TransferLinear = 1;

  /// <summary>KHR_DF_TRANSFER_SRGB.</summary>
  public const int TransferSrgb = 2;

  /// <summary>KHR_DF_PRIMARIES_BT709.</summary>
  public const int PrimariesBt709 = 1;

  /// <summary>Channel id of ETC1S/UASTC "RGB" data.</summary>
  public const int ChannelRgb = 0;

  /// <summary>Channel id of UASTC "RGBA" data.</summary>
  public const int ChannelRgba = 3;

  /// <summary>Channel id of ETC1S "AAA" (alpha slice) data.</summary>
  public const int ChannelAaa = 15;

  private const int _BLOCK_HEADER_SIZE = 24;
  private const int _SAMPLE_SIZE = 16;
  private const int _VERSION = 2;

  public int ColorModel { get; init; }
  public int ColorPrimaries { get; init; } = PrimariesBt709;
  public int TransferFunction { get; init; } = TransferSrgb;
  public int Flags { get; init; }

  /// <summary>Texel block dimensions minus one, x, y, z, t.</summary>
  public byte[] TexelBlockDimensions { get; init; } = new byte[4];

  /// <summary>Bytes per plane, planes 0..7.</summary>
  public byte[] BytesPlane { get; init; } = new byte[8];

  public IReadOnlyList<Ktx2DfdSample> Samples { get; init; } = [];

  /// <summary>Whether a sample carries alpha: an ETC1S AAA slice, UASTC RGBA, or an RGBSDA alpha channel (id 15).</summary>
  public bool HasAlpha {
    get {
      foreach (var sample in this.Samples)
        if (sample.ChannelId == ChannelAaa || (this.ColorModel == ModelUastc && sample.ChannelId == ChannelRgba))
          return true;
      return false;
    }
  }

  /// <summary>Parses the DFD (starting with its uint32 total size) and returns its basic block.</summary>
  public static Ktx2DataFormatDescriptor Parse(ReadOnlySpan<byte> dfd) {
    if (dfd.Length < 4 + _BLOCK_HEADER_SIZE)
      throw new InvalidDataException("KTX2 data format descriptor is too short for a basic block.");

    var totalSize = BinaryPrimitives.ReadUInt32LittleEndian(dfd);
    if (totalSize != dfd.Length)
      throw new InvalidDataException($"KTX2 data format descriptor says it is {totalSize} bytes but occupies {dfd.Length}.");

    var block = dfd[4..];
    var vendorAndType = BinaryPrimitives.ReadUInt32LittleEndian(block);
    var versionAndSize = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
    var version = (int)(versionAndSize & 0xFFFF);
    var blockSize = (int)(versionAndSize >> 16);
    if (vendorAndType != 0)
      throw new InvalidDataException("KTX2 data format descriptor does not start with a Khronos basic block.");
    if (version != _VERSION)
      throw new InvalidDataException($"KTX2 basic data format descriptor version {version} is not 2.");
    if (blockSize < _BLOCK_HEADER_SIZE || (blockSize - _BLOCK_HEADER_SIZE) % _SAMPLE_SIZE != 0 || blockSize > block.Length)
      throw new InvalidDataException($"KTX2 basic data format descriptor block size {blockSize} is invalid.");

    var samples = new Ktx2DfdSample[(blockSize - _BLOCK_HEADER_SIZE) / _SAMPLE_SIZE];
    for (var i = 0; i < samples.Length; ++i) {
      var s = block.Slice(_BLOCK_HEADER_SIZE + i * _SAMPLE_SIZE, _SAMPLE_SIZE);
      samples[i] = new Ktx2DfdSample(
        BinaryPrimitives.ReadUInt16LittleEndian(s),
        s[2] + 1,
        s[3] & 0x0F,
        s[3] >> 4,
        BinaryPrimitives.ReadUInt32LittleEndian(s[4..]),
        BinaryPrimitives.ReadUInt32LittleEndian(s[8..]),
        BinaryPrimitives.ReadUInt32LittleEndian(s[12..]));
    }

    return new Ktx2DataFormatDescriptor {
      ColorModel = block[8],
      ColorPrimaries = block[9],
      TransferFunction = block[10],
      Flags = block[11],
      TexelBlockDimensions = block.Slice(12, 4).ToArray(),
      BytesPlane = block.Slice(16, 8).ToArray(),
      Samples = samples,
    };
  }

  /// <summary>Serialises this basic block as a complete DFD (total size, then the block).</summary>
  public byte[] ToBytes() {
    var blockSize = _BLOCK_HEADER_SIZE + _SAMPLE_SIZE * this.Samples.Count;
    var result = new byte[4 + blockSize];
    var span = result.AsSpan();
    BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)result.Length);
    var block = span[4..];
    BinaryPrimitives.WriteUInt32LittleEndian(block[4..], (uint)(_VERSION | (blockSize << 16)));
    block[8] = (byte)this.ColorModel;
    block[9] = (byte)this.ColorPrimaries;
    block[10] = (byte)this.TransferFunction;
    block[11] = (byte)this.Flags;
    this.TexelBlockDimensions.AsSpan(0, 4).CopyTo(block[12..]);
    this.BytesPlane.AsSpan(0, 8).CopyTo(block[16..]);
    for (var i = 0; i < this.Samples.Count; ++i) {
      var sample = this.Samples[i];
      var s = block.Slice(_BLOCK_HEADER_SIZE + i * _SAMPLE_SIZE, _SAMPLE_SIZE);
      BinaryPrimitives.WriteUInt16LittleEndian(s, (ushort)sample.BitOffset);
      s[2] = (byte)(sample.BitLength - 1);
      s[3] = (byte)((sample.ChannelType & 0x0F) | (sample.Qualifiers << 4));
      BinaryPrimitives.WriteUInt32LittleEndian(s[4..], sample.SamplePositions);
      BinaryPrimitives.WriteUInt32LittleEndian(s[8..], sample.SampleLower);
      BinaryPrimitives.WriteUInt32LittleEndian(s[12..], sample.SampleUpper);
    }

    return result;
  }

  /// <summary>The descriptor basisu writes for ETC1S: one RGB sample, plus an AAA sample when there are alpha slices.</summary>
  public static Ktx2DataFormatDescriptor ForEtc1s(bool hasAlpha, bool srgb) => new() {
    ColorModel = ModelEtc1s,
    TransferFunction = srgb ? TransferSrgb : TransferLinear,
    TexelBlockDimensions = [3, 3, 0, 0],
    BytesPlane = hasAlpha ? [8, 8, 0, 0, 0, 0, 0, 0] : [8, 0, 0, 0, 0, 0, 0, 0],
    Samples = hasAlpha
      ? [new(0, 64, ChannelRgb, 0, 0, 0, uint.MaxValue), new(64, 64, ChannelAaa, 0, 0, 0, uint.MaxValue)]
      : [new(0, 64, ChannelRgb, 0, 0, 0, uint.MaxValue)],
  };

  /// <summary>The descriptor basisu writes for UASTC LDR 4x4: one 128-bit RGB or RGBA sample.</summary>
  public static Ktx2DataFormatDescriptor ForUastc(bool hasAlpha, bool srgb) => new() {
    ColorModel = ModelUastc,
    TransferFunction = srgb ? TransferSrgb : TransferLinear,
    TexelBlockDimensions = [3, 3, 0, 0],
    BytesPlane = [16, 0, 0, 0, 0, 0, 0, 0],
    Samples = [new(0, 128, hasAlpha ? ChannelRgba : ChannelRgb, 0, 0, 0, uint.MaxValue)],
  };

  /// <summary>
  /// The descriptor for 8-bit-per-channel RGB or RGBA texels (VK_FORMAT_R8G8B8[A8]_UNORM or _SRGB), as
  /// KTX-Software's <c>vk2dfd</c> builds it: an sRGB alpha channel is marked linear.
  /// </summary>
  public static Ktx2DataFormatDescriptor ForUnorm8(int channels, bool srgb) {
    var samples = new Ktx2DfdSample[channels];
    for (var c = 0; c < channels; ++c) {
      var id = c == 3 ? ChannelAaa : c;
      var qualifiers = c == 3 && srgb ? 1 : 0; // KHR_DF_SAMPLE_DATATYPE_LINEAR
      samples[c] = new Ktx2DfdSample(c * 8, 8, id, qualifiers, 0, 0, 255);
    }

    return new Ktx2DataFormatDescriptor {
      ColorModel = ModelRgbsda,
      TransferFunction = srgb ? TransferSrgb : TransferLinear,
      TexelBlockDimensions = [0, 0, 0, 0],
      BytesPlane = [(byte)channels, 0, 0, 0, 0, 0, 0, 0],
      Samples = samples,
    };
  }
}

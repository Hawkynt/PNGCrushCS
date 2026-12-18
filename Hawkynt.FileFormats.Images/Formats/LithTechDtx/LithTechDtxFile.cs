using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.LithTechDtx;

/// <summary>A Monolith LithTech texture (<c>.dtx</c>), versions -2 (LithTech 1.0), -3 (1.5) and -5 (2.x / Talon / Jupiter).</summary>
/// <remarks>
/// A resource type of 0, the version, then the base size, mip-map and section counts, two flag
/// words and twelve bytes of extra data — texture group, mip-maps to use, pixel format, two mip
/// offsets, priority, detail scale and angle — and, from version -3, a 128-byte command string.
/// The mip-maps follow from the largest down. Versions -2 and -3 are always 8-bit palettized,
/// whatever the format byte says; a cube map stores six faces with a section header after the
/// first. See SPEC.md.
/// </remarks>
public readonly record struct LithTechDtxFile
  : IImageFormatReader<LithTechDtxFile>, IImageToRawImage<LithTechDtxFile>, IImageFromRawImage<LithTechDtxFile>,
    IImageFormatWriter<LithTechDtxFile>, IMultiImageFileFormat<LithTechDtxFile>, IImageInfoReader<LithTechDtxFile> {

  /// <summary>LithTech 1.0 (Shogo, Blood 2).</summary>
  public const int VersionLithTech1 = -2;

  /// <summary>LithTech 1.5.</summary>
  public const int VersionLithTech15 = -3;

  /// <summary>LithTech 2.x and later, the version the released engine source writes.</summary>
  public const int VersionLithTech2 = -5;

  /// <summary>Bytes of the header before the command string.</summary>
  public const int BaseHeaderSize = 36;

  /// <summary>Bytes of the command string in versions -3 and -5.</summary>
  public const int CommandStringLength = 128;

  /// <summary>Bytes of an engine <c>SectionHeader</c>: 15-byte type, 10-byte name, padding, 32-bit length.</summary>
  public const int SectionHeaderSize = 32;

  /// <summary>The most mip-maps the engine accepts.</summary>
  public const int MaxMipMaps = 8;

  /// <summary>Flag: six cube faces, the last five after a section header.</summary>
  public const uint CubeMapFlag = 1 << 10;

  /// <summary>Flag: set in every texture written since the section count was fixed.</summary>
  public const uint SectionsFixedFlag = 1 << 3;

  static string IImageFormatMetadata<LithTechDtxFile>.PrimaryExtension => ".dtx";
  static string[] IImageFormatMetadata<LithTechDtxFile>.FileExtensions => [".dtx"];
  static FormatCapability IImageFormatMetadata<LithTechDtxFile>.Capabilities => FormatCapability.MultiImage;
  static LithTechDtxFile IImageFormatReader<LithTechDtxFile>.FromSpan(ReadOnlySpan<byte> data) => LithTechDtxReader.FromSpan(data);
  static byte[] IImageFormatWriter<LithTechDtxFile>.ToBytes(LithTechDtxFile file) => LithTechDtxWriter.ToBytes(file);

  /// <summary>Resource type 0, a known version, a non-empty base size and 1 to 8 mip-maps.</summary>
  static bool? IImageFormatMetadata<LithTechDtxFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < BaseHeaderSize)
      return null;

    return BinaryPrimitives.ReadUInt32LittleEndian(header) == 0
      && BinaryPrimitives.ReadInt32LittleEndian(header[4..]) is VersionLithTech1 or VersionLithTech15 or VersionLithTech2
      && BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) > 0
      && BinaryPrimitives.ReadUInt16LittleEndian(header[10..]) > 0
      && BinaryPrimitives.ReadUInt16LittleEndian(header[12..]) is >= 1 and <= MaxMipMaps;
  }

  public int Version { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public int MipMapCount { get; init; }
  public int SectionCount { get; init; }
  public uint Flags { get; init; }
  public uint UserFlags { get; init; }

  /// <summary>The twelve extra bytes as stored: group, mips to use, format, two mip offsets, priority, detail scale and angle.</summary>
  public byte[] Extra { get; init; }

  /// <summary>The command string, empty in version -2.</summary>
  public byte[] CommandString { get; init; }

  /// <summary>Everything after the header, mip-maps, sections and all, kept for writing back.</summary>
  public byte[] Payload { get; init; }

  /// <summary>How the pixels are stored, after the version and the engine's reading of a stored 0.</summary>
  public LithTechDtxPixelFormat PixelFormat => this.Version != VersionLithTech2
    ? LithTechDtxPixelFormat.Palettized8
    : this.Extra[2] == 0 ? LithTechDtxPixelFormat.Bgra32 : (LithTechDtxPixelFormat)this.Extra[2];

  public bool IsCubeMap => (this.Flags & CubeMapFlag) != 0;

  public int TextureGroup => this.Extra[0];

  /// <summary>The detail texture scale; the file stores it less one so that old zeros read 1.</summary>
  public float DetailTextureScale => BinaryPrimitives.ReadSingleLittleEndian(this.Extra.AsSpan(6)) + 1f;

  public short DetailTextureAngle => BinaryPrimitives.ReadInt16LittleEndian(this.Extra.AsSpan(10));

  public static int ImageCount(LithTechDtxFile file) => file.IsCubeMap ? 6 : 1;

  public static RawImage ToRawImage(LithTechDtxFile file) => ToRawImage(file, 0);

  /// <summary>The top mip-map of a face (always 0 unless a cube map: +x, -x, +y, -y, +z, -z).</summary>
  public static RawImage ToRawImage(LithTechDtxFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var layout = LithTechDtxReader.Layout(file.Version, file.PixelFormat, file.Width, file.Height, file.MipMapCount, file.IsCubeMap);
    var width = file.Width;
    var height = file.Height;
    var at = layout.FaceOffsets[index];
    var payload = file.Payload.AsSpan();
    switch (file.PixelFormat) {
      case LithTechDtxPixelFormat.Bgra32:
        return new() {
          Width = width, Height = height, Format = Core.PixelFormat.Bgra32,
          PixelData = payload.Slice(at, width * height * 4).ToArray(),
        };
      case LithTechDtxPixelFormat.Dxt1:
      case LithTechDtxPixelFormat.Dxt3:
      case LithTechDtxPixelFormat.Dxt5: {
        var rgba = new byte[width * height * 4];
        var blocks = payload[at..];
        switch (file.PixelFormat) {
          case LithTechDtxPixelFormat.Dxt1: Bc1Decoder.DecodeImage(blocks, width, height, rgba); break;
          case LithTechDtxPixelFormat.Dxt3: Bc2Decoder.DecodeImage(blocks, width, height, rgba); break;
          default: Bc3Decoder.DecodeImage(blocks, width, height, rgba); break;
        }

        return new() { Width = width, Height = height, Format = Core.PixelFormat.Rgba32, PixelData = rgba };
      }
      case LithTechDtxPixelFormat.Palettized8: {
        // An 8-byte palette header, then 256 entries stored as a byte the engine does not draw by
        // (0xFF in nearly all of them) and red, green, blue.
        var palette = new byte[768];
        for (var i = 0; i < 256; ++i)
          payload.Slice(8 + i * 4 + 1, 3).CopyTo(palette.AsSpan(i * 3));

        return new() {
          Width = width, Height = height, Format = Core.PixelFormat.Indexed8,
          PixelData = payload.Slice(at, width * height).ToArray(), Palette = palette, PaletteCount = 256,
        };
      }
      case LithTechDtxPixelFormat.Palettized32: {
        // 256 little-endian words, alpha in the top byte, then red, green, blue.
        var palette = new byte[768];
        var alpha = new byte[256];
        for (var i = 0; i < 256; ++i) {
          var argb = BinaryPrimitives.ReadUInt32LittleEndian(payload[(layout.PaletteOffset + i * 4)..]);
          palette[i * 3] = (byte)(argb >> 16);
          palette[i * 3 + 1] = (byte)(argb >> 8);
          palette[i * 3 + 2] = (byte)argb;
          alpha[i] = (byte)(argb >> 24);
        }

        return new() {
          Width = width, Height = height, Format = Core.PixelFormat.Indexed8,
          PixelData = payload.Slice(at, width * height).ToArray(), Palette = palette, PaletteCount = 256, AlphaTable = alpha,
        };
      }
      default:
        throw new NotSupportedException($"LithTech DTX pixel format {file.PixelFormat} is not supported.");
    }
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < BaseHeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(header) != 0)
      return null;

    var version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
    if (version is not (VersionLithTech1 or VersionLithTech15 or VersionLithTech2))
      return null;

    var format = version != VersionLithTech2 ? LithTechDtxPixelFormat.Palettized8 : header[26] == 0 ? LithTechDtxPixelFormat.Bgra32 : (LithTechDtxPixelFormat)header[26];
    var cube = (BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) & CubeMapFlag) != 0;
    return new(BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), BinaryPrimitives.ReadUInt16LittleEndian(header[10..]),
      format switch { LithTechDtxPixelFormat.Bgra32 => 32, LithTechDtxPixelFormat.Dxt1 => 4, LithTechDtxPixelFormat.Dxt3 or LithTechDtxPixelFormat.Dxt5 => 8, _ => 8 },
      format.ToString(), format is LithTechDtxPixelFormat.Dxt1 or LithTechDtxPixelFormat.Dxt3 or LithTechDtxPixelFormat.Dxt5 ? "S3TC" : "None", cube ? 6 : 1);
  }

  /// <summary>A version -5, 32-bit texture of the picture with its full chain of box-filtered mip-maps, up to eight.</summary>
  public static LithTechDtxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(image), "DTX dimensions must fit in unsigned 16-bit words.");

    var levels = 1;
    while (levels < MaxMipMaps && image.Width >> levels > 0 && image.Height >> levels > 0)
      ++levels;

    var bgra = image.ToBgra32();
    using var payload = new MemoryStream();
    var (width, height) = (image.Width, image.Height);
    var level = bgra[..(width * height * 4)];
    for (var l = 0; l < levels; ++l) {
      payload.Write(level);
      if (l + 1 < levels)
        (level, width, height) = (_HalveBgra(level, width, height), width >> 1, height >> 1);
    }

    var extra = new byte[12];
    extra[2] = (byte)LithTechDtxPixelFormat.Bgra32;
    return new() {
      Version = VersionLithTech2,
      Width = image.Width,
      Height = image.Height,
      MipMapCount = levels,
      Flags = SectionsFixedFlag,
      Extra = extra,
      CommandString = new byte[CommandStringLength],
      Payload = payload.ToArray(),
    };
  }

  private static byte[] _HalveBgra(byte[] source, int width, int height) {
    var w = width >> 1;
    var h = height >> 1;
    var result = new byte[w * h * 4];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x)
        for (var c = 0; c < 4; ++c) {
          var a = ((2 * y) * width + 2 * x) * 4 + c;
          var b = ((2 * y + 1) * width + 2 * x) * 4 + c;
          result[(y * w + x) * 4 + c] = (byte)((source[a] + source[a + 4] + source[b] + source[b + 4] + 2) >> 2);
        }

    return result;
  }
}

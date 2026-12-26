using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using System.Text;

namespace FileFormat.Arriraw;

/// <summary>A legacy version-3 ARRIRAW or bounded direct-HDE frame, with original metadata and opaque image payload.</summary>
public sealed class ArrirawFrame {
  private const int _HEADER_SIZE = 4096;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _imageOffset;
  private readonly int _imageSize;

  private ArrirawFrame(ReadOnlyMemory<byte> data, int width, int height, int offset, int size, bool isHde) {
    this._data = data;
    this.Width = width;
    this.Height = height;
    this._imageOffset = offset;
    this._imageSize = size;
    this.IsHde = isHde;
  }

  /// <summary>Stored image width in photosites.</summary>
  public int Width { get; }
  /// <summary>Stored image height in photosites.</summary>
  public int Height { get; }
  /// <summary>Whether the frame carries a direct HDE bitstream rather than packed photosites.</summary>
  public bool IsHde { get; }
  /// <summary>Original 4096-byte header, including unrecognized metadata.</summary>
  public ReadOnlyMemory<byte> Header => this._data[.._HEADER_SIZE];
  /// <summary>Opaque packed photosites or HDE bitstream, without the header or look curve.</summary>
  public ReadOnlyMemory<byte> ImageData => this._data.Slice(this._imageOffset, this._imageSize);
  /// <summary>White-balance color temperature, in kelvin, if stated.</summary>
  public uint? WhiteBalanceKelvin => this._Field(84, 8);
  /// <summary>Camera exposure index, if stated.</summary>
  public uint? ExposureIndex => this._Field(84, 32);
  /// <summary>Sensor frame rate in thousandths of a frame per second, if stated.</summary>
  public uint? SensorFramesPerSecondMilli => this._Field(352, 64);
  /// <summary>Project frame rate in thousandths of a frame per second, if stated.</summary>
  public uint? ProjectFramesPerSecondMilli => this._Field(352, 68);
  /// <summary>Original packed master timecode word, if stated.</summary>
  public uint? MasterTimecode => this._Field(352, 72);
  /// <summary>Master timecode frame counter, if stated.</summary>
  public uint? MasterTimecodeFrameCounter => this._Field(352, 76);
  /// <summary>Original master timecode base field, if stated.</summary>
  public uint? MasterTimecodeBase => this._Field(352, 80);
  /// <summary>Original master timecode drop-frame field, if stated.</summary>
  public uint? MasterTimecodeDropFrame => this._Field(352, 84);
  /// <summary>Lens focus distance unit, if stated.</summary>
  public uint? FocusUnit => this._Field(880, 4);
  /// <summary>Lens focus distance; <see cref="uint.MaxValue"/> means infinity, null means unknown.</summary>
  public uint? FocusDistance => this._Field(880, 8, allowMaximum: true) is > 0 and var distance ? distance : null;
  /// <summary>Lens focal length in micrometers, if stated.</summary>
  public uint? FocalLengthMicrometers => this._Field(880, 12) is > 0 and var length ? length : null;
  /// <summary>Lens model as recorded by the camera, if stated.</summary>
  public string? LensModel {
    get {
      if (_U32(this.Header.Span, 880) is < 72 or uint.MaxValue)
        return null;
      var value = this.Header.Span.Slice(920, 32);
      var end = value.IndexOf((byte)0);
      if (end >= 0)
        value = value[..end];
      return value.IsEmpty || value[0] == 255 ? null : Encoding.UTF8.GetString(value);
    }
  }

  /// <summary>Green/magenta tint, if stated.</summary>
  public float? Tint => this._FloatField(84, 12);
  /// <summary>Red photosite white-balance multiplier, if stated.</summary>
  public float? WhiteBalanceRedFactor => this._FloatField(84, 16);
  /// <summary>Green photosite white-balance multiplier, if stated.</summary>
  public float? WhiteBalanceGreenFactor => this._FloatField(84, 20);
  /// <summary>Blue photosite white-balance multiplier, if stated.</summary>
  public float? WhiteBalanceBlueFactor => this._FloatField(84, 24);
  /// <summary>Row-major 3x4 color matrix, or null if incomplete or unset.</summary>
  public float[]? ColorMatrix {
    get {
      var result = new float[12];
      for (var i = 0; i < result.Length; ++i) {
        if (this._FloatField(84, 44 + i * 4) is not { } value)
          return null;
        result[i] = value;
      }
      return result;
    }
  }

  /// <summary>Original optional look curve bytes.</summary>
  public ReadOnlyMemory<byte> LookCurve { get; private init; }

  internal byte[] ToBytes() => this._data.ToArray();

  internal ReadOnlyMemory<byte> ContainerBytes {
    get {
      var end = this._imageOffset + this._imageSize;
      if (end == this._data.Length)
        return this._data[..this._imageOffset];
      var bytes = new byte[this._data.Length - this._imageSize];
      this._data.Span[..this._imageOffset].CopyTo(bytes);
      this._data.Span[end..].CopyTo(bytes.AsSpan(this._imageOffset));
      return bytes;
    }
  }

  /// <summary>Builds a new version-3 frame file: the payload follows a 4096-byte header that states only
  /// the stored geometry, the image interval and a stored-raster crop.</summary>
  /// <remarks>RDD 30 section 6.1: all-one bits mark unset metadata, so no camera settings, look curve or
  /// calibration are invented. A direct HDE bitstream gets the CDXA magic of the ARX frame header.</remarks>
  internal static byte[] Compose(int width, int height, ReadOnlySpan<byte> payload, bool isHde) {
    var bytes = new byte[checked(_HEADER_SIZE + payload.Length)];
    bytes.AsSpan(0, _HEADER_SIZE).Fill(0xFF);
    (isHde ? "CDXA\x12\x34\x56\x78"u8 : "ARRI\x12\x34\x56\x78"u8).CopyTo(bytes);
    _Put(bytes, 8, _HEADER_SIZE);
    _Put(bytes, 12, 3);
    _Put(bytes, 16, 60);
    _Put(bytes, 20, (uint)width);
    _Put(bytes, 24, (uint)height);
    _Put(bytes, 28, 1);
    _Put(bytes, 32, 1);
    foreach (var offset in new[] { 36, 52 }) {
      _Put(bytes, offset, 0);
      _Put(bytes, offset + 4, 0);
      _Put(bytes, offset + 8, (uint)width);
      _Put(bytes, offset + 12, (uint)height);
    }
    _Put(bytes, 68, _HEADER_SIZE);
    _Put(bytes, 72, (uint)payload.Length);
    _Put(bytes, 84, 224);
    _Put(bytes, 88, 4);
    _Put(bytes, 236, 0);
    payload.CopyTo(bytes.AsSpan(_HEADER_SIZE));
    return bytes;
  }

  private static void _Put(Span<byte> data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);

  internal static bool Matches(ReadOnlySpan<byte> data)
    => data.Length >= 8 && (data[..8].SequenceEqual("ARRI\x12\x34\x56\x78"u8) || data[..8].SequenceEqual("CDXA\x12\x34\x56\x78"u8));

  internal static ArrirawFrame Parse(ReadOnlyMemory<byte> data) {
    var bytes = data.Span;
    if (bytes.Length < _HEADER_SIZE)
      throw new InvalidDataException("Truncated ARRIRAW header.");
    var (width, height, offset, size, isHde) = _ReadImageHeader(bytes);
    if ((ulong)offset + size > (ulong)bytes.Length)
      throw new InvalidDataException("ARRIRAW image extends outside the file.");
    if (isHde)
      ArrirawHdeFrameBounds.Validate(bytes.Slice((int)offset, (int)size), width, height);

    _CheckSubheader(bytes, 84, 268);
    _CheckSubheader(bytes, 352, 528);
    _CheckSubheader(bytes, 880, 200);
    ReadOnlyMemory<byte> curve = default;
    if (_U32(bytes, 84) is >= 156 and <= 268 && _U32(bytes, 236) == 1) {
      if (_U32(bytes, 84) < 164)
        throw new InvalidDataException("ARRIRAW look curve is declared without its offset and size.");
      var curveOffset = _U32(bytes, 240);
      var curveSize = _U32(bytes, 244);
      if (curveOffset < _HEADER_SIZE || curveSize == 0 ||
          (ulong)curveOffset + curveSize > (ulong)bytes.Length ||
          (curveOffset < (ulong)offset + size && offset < (ulong)curveOffset + curveSize))
        throw new InvalidDataException("ARRIRAW look curve is outside the file or overlaps the image.");
      curve = data.Slice((int)curveOffset, (int)curveSize);
    }

    return new(data, (int)width, (int)height, (int)offset, (int)size, isHde) { LookCurve = curve };
  }

  internal static ImageInfo? ReadAriInfo(ReadOnlySpan<byte> header) {
    if (header.Length < 76 || !header.StartsWith("ARRI"u8))
      return null;
    try {
      var (width, height, _, _, _) = _ReadImageHeader(header);
      return new((int)width, (int)height, 12, "GRBG CFA", "Packed uncompressed");
    } catch (InvalidDataException) {
      return null;
    } catch (NotSupportedException) {
      return null;
    }
  }

  private static (uint Width, uint Height, uint Offset, uint Size, bool IsHde) _ReadImageHeader(ReadOnlySpan<byte> bytes) {
    if (bytes.Length < 76 || !Matches(bytes))
      throw new InvalidDataException("Invalid ARRIRAW signature or byte-order marker.");
    var isHde = bytes[..4].SequenceEqual("CDXA"u8);
    if (_U32(bytes, 8) != _HEADER_SIZE)
      throw new InvalidDataException("ARRIRAW header must be 4096 bytes.");
    if (_U32(bytes, 12) != 3)
      throw new NotSupportedException($"ARRIRAW header version {_U32(bytes, 12)} is not supported.");
    if (_U32(bytes, 16) is < 60 or > 68)
      throw new InvalidDataException("Invalid ARRIRAW image-information length.");
    if (_U32(bytes, 28) != 1)
      throw new NotSupportedException($"ARRIRAW image-information version {_U32(bytes, 28)} is not supported.");
    if (_U32(bytes, 32) != 1)
      throw new NotSupportedException($"ARRIRAW data space {_U32(bytes, 32)} is not supported.");

    var width = _U32(bytes, 20);
    var height = _U32(bytes, 24);
    var offset = _U32(bytes, 68);
    var size = _U32(bytes, 72);
    var pixels = (ulong)width * height;
    if (width == 0 || height == 0 || pixels > (ulong)Array.MaxLength / 2)
      throw new InvalidDataException("Invalid or oversized ARRIRAW image geometry.");
    if (!isHde && (pixels % 8 != 0 || pixels / 8 * 12 != size))
      throw new InvalidDataException("ARRIRAW geometry does not match the packed image size.");
    if (offset < _HEADER_SIZE || size == 0 || (ulong)offset + size > (ulong)Array.MaxLength)
      throw new InvalidDataException("ARRIRAW image interval is invalid or too large.");
    return (width, height, offset, size, isHde);
  }

  private static void _CheckSubheader(ReadOnlySpan<byte> bytes, int start, uint capacity) {
    var length = _U32(bytes, start);
    if (length != 0 && length != uint.MaxValue && (length < 4 || length > capacity))
      throw new InvalidDataException($"Invalid ARRIRAW subheader length at byte {start}.");
  }

  private uint? _Field(int start, int offset, bool allowMaximum = false) {
    var bytes = this.Header.Span;
    var length = _U32(bytes, start);
    if (length == uint.MaxValue || length < offset + 4)
      return null;
    var value = _U32(bytes, start + offset);
    return value == uint.MaxValue && !allowMaximum ? null : value;
  }

  private float? _FloatField(int start, int offset)
    => this._Field(start, offset) is { } bits && BitConverter.UInt32BitsToSingle(bits) is var value && float.IsFinite(value) ? value : null;

  private static uint _U32(ReadOnlySpan<byte> bytes, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}

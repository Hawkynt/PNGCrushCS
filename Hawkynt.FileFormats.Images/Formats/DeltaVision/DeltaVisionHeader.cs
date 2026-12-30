using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.DeltaVision;

/// <summary>The 1024-byte Priism/IVE header of a DeltaVision file, kept as the file has it.</summary>
public sealed class DeltaVisionHeader {

  /// <summary>How long the header is.</summary>
  public const int Size = 1024;

  /// <summary>The value of <c>dvid</c> at byte 96, read in the file's byte order.</summary>
  internal const short Id = -16224;

  internal const int NumCol = 0, NumRow = 4, NumSections = 8, PixelType = 12, Mx = 28, My = 32, Mz = 36, Dx = 40, Dy = 44, Dz = 48,
    Alpha = 52, Beta = 56, Gamma = 60, MapC = 64, MapR = 68, MapS = 72, Min1 = 76, Max1 = 80, Mean = 84, Next = 92, DvId = 96,
    NumIntegers = 128, NumFloats = 130, Sub = 132, ZFactor = 134, Min2 = 136, ImageTypeAt = 160, LensNumberAt = 162, Min5 = 172,
    NumTimes = 180, ImgSequence = 182, NumWaves = 196, Wave1 = 198, Z0 = 208, X0 = 212, Y0 = 216, NumTitles = 220, Titles = 224;

  private const int _TITLE_LENGTH = 80, _MAX_TITLES = 10, _MAX_WAVES = 5;

  internal DeltaVisionHeader(byte[] bytes, bool isBigEndian) {
    this.Bytes = bytes;
    this.IsBigEndian = isBigEndian;
  }

  internal byte[] Bytes { get; }

  internal bool IsBigEndian { get; }

  internal static int Int(ReadOnlySpan<byte> header, int at, bool isBigEndian)
    => isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(header[at..]) : BinaryPrimitives.ReadInt32LittleEndian(header[at..]);

  internal static short Short(ReadOnlySpan<byte> header, int at, bool isBigEndian)
    => isBigEndian ? BinaryPrimitives.ReadInt16BigEndian(header[at..]) : BinaryPrimitives.ReadInt16LittleEndian(header[at..]);

  internal static float Float(ReadOnlySpan<byte> header, int at, bool isBigEndian)
    => isBigEndian ? BinaryPrimitives.ReadSingleBigEndian(header[at..]) : BinaryPrimitives.ReadSingleLittleEndian(header[at..]);

  internal static void SetInt(Span<byte> header, int at, bool isBigEndian, int value) {
    if (isBigEndian) BinaryPrimitives.WriteInt32BigEndian(header[at..], value); else BinaryPrimitives.WriteInt32LittleEndian(header[at..], value);
  }

  internal static void SetShort(Span<byte> header, int at, bool isBigEndian, short value) {
    if (isBigEndian) BinaryPrimitives.WriteInt16BigEndian(header[at..], value); else BinaryPrimitives.WriteInt16LittleEndian(header[at..], value);
  }

  internal static void SetFloat(Span<byte> header, int at, bool isBigEndian, float value) {
    if (isBigEndian) BinaryPrimitives.WriteSingleBigEndian(header[at..], value); else BinaryPrimitives.WriteSingleLittleEndian(header[at..], value);
  }

  /// <summary>Pixel spacing in x, y and z (µm for light microscopes).</summary>
  public (float X, float Y, float Z) PixelSpacing
    => (Float(this.Bytes, Dx, this.IsBigEndian), Float(this.Bytes, Dy, this.IsBigEndian), Float(this.Bytes, Dz, this.IsBigEndian));

  /// <summary>The origin in x, y and z.</summary>
  public (float X, float Y, float Z) Origin
    => (Float(this.Bytes, X0, this.IsBigEndian), Float(this.Bytes, Y0, this.IsBigEndian), Float(this.Bytes, Z0, this.IsBigEndian));

  /// <summary>The image type: 0 normal, 1 tilt series, 2 stereo tilt series, 3 averaged, 4 averaged stereo pairs, 5 EM tomography, 20 multi-position, 8000 pupil function.</summary>
  public short ImageType => Short(this.Bytes, ImageTypeAt, this.IsBigEndian);

  /// <summary>The lens identification number.</summary>
  public short LensNumber => Short(this.Bytes, LensNumberAt, this.IsBigEndian);

  /// <summary>The wavelengths in nm, as many as the header has room for (five).</summary>
  public IReadOnlyList<short> Wavelengths {
    get {
      var count = Math.Clamp((int)Short(this.Bytes, NumWaves, this.IsBigEndian), 0, _MAX_WAVES);
      var result = new short[count];
      for (var i = 0; i < count; ++i)
        result[i] = Short(this.Bytes, Wave1 + i * 2, this.IsBigEndian);
      return result;
    }
  }

  /// <summary>The lowest and highest intensity of a wavelength, 0 to 4, as the header states them.</summary>
  public (float Min, float Max) IntensityRange(int wave) {
    ArgumentOutOfRangeException.ThrowIfNegative(wave);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(wave, _MAX_WAVES);
    var at = WaveRangeAt(wave);
    return (Float(this.Bytes, at, this.IsBigEndian), Float(this.Bytes, at + 4, this.IsBigEndian));
  }

  /// <summary>Where the minimum of a wavelength is; its maximum follows. Wavelength 5 is not beside the others.</summary>
  internal static int WaveRangeAt(int wave) => wave switch {
    0 => Min1,
    4 => Min5,
    _ => Min2 + (wave - 1) * 8,
  };

  /// <summary>The titles, up to ten.</summary>
  public IReadOnlyList<string> TitleLines {
    get {
      var count = Math.Clamp(Int(this.Bytes, NumTitles, this.IsBigEndian), 0, _MAX_TITLES);
      var result = new string[count];
      for (var i = 0; i < count; ++i)
        result[i] = Encoding.Latin1.GetString(this.Bytes, Titles + i * _TITLE_LENGTH, _TITLE_LENGTH).TrimEnd('\0', ' ');
      return result;
    }
  }

  /// <summary>Whether these bytes start a DeltaVision file, and in which byte order.</summary>
  /// <remarks>
  /// <c>dvid</c> must read -16224 in one byte order, the sizes must be positive and the pixel type known. An MRC2014
  /// file has <c>MAP</c> at byte 208, where DeltaVision keeps its z origin; such a file is MRC, as Bio-Formats has it.
  /// </remarks>
  internal static bool TryOrder(ReadOnlySpan<byte> header, out bool isBigEndian) {
    isBigEndian = false;
    if (header.Length < Z0 + 4)
      return false;

    if (Short(header, DvId, false) == Id)
      isBigEndian = false;
    else if (Short(header, DvId, true) == Id)
      isBigEndian = true;
    else
      return false;

    if (header[Z0] == 'M' && header[Z0 + 1] == 'A' && header[Z0 + 2] == 'P')
      return false;

    return Int(header, NumCol, isBigEndian) > 0 && Int(header, NumRow, isBigEndian) > 0 && Int(header, NumSections, isBigEndian) > 0
           && Int(header, Next, isBigEndian) >= 0;
  }
}

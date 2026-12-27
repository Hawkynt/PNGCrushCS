using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.Ecat;

/// <summary>An ECAT 7 image file (<c>.v</c>) of Siemens/CTI PET scanners: volumes of one or more frames.</summary>
/// <remarks>
/// A 512-byte main header, a directory of matrices from block 2 on, and every matrix a 512-byte subheader with its
/// voxels after it, all big-endian. The layout of the headers and the directory is nibabel's (<c>ecat.py</c>,
/// MIT); nibabel 5.5 read every fixture and every file written here.
/// <para/>
/// Every z-slice of every frame is a picture, the frames in the order of their matrix numbers. A picture shows the
/// stored numbers times the frame's scale factor and the calibration factor, as <see cref="VolumeSamples"/>
/// describes. Only image files are read (file types 2, 6, 7 and 10); sinograms and normalisations have other
/// subheaders. ECAT 6 files, which have no <c>MATRIX</c> magic, are not read.
/// </remarks>
[FormatMagicBytes([0x4D, 0x41, 0x54, 0x52, 0x49, 0x58, 0x37])]
[VerifiedBy(ConformanceOracle.Nibabel)]
public sealed class EcatFile
  : IImageFormatReader<EcatFile>, IImageToRawImage<EcatFile>, IImageFromRawImage<EcatFile>,
    IImageFormatWriter<EcatFile>, IImageInfoReader<EcatFile>, IMultiImageFileFormat<EcatFile> {

  /// <summary>Bytes of a block, the unit every position in the file is counted in.</summary>
  public const int BlockSize = 512;

  /// <summary>What the text entries carrying type and range start with.</summary>
  private const string _PREFIX = "ECAT.";

  private VolumeSamples.Range? _range;

  static string IImageFormatMetadata<EcatFile>.PrimaryExtension => ".v";
  static string[] IImageFormatMetadata<EcatFile>.FileExtensions => [".v"];
  static EcatFile IImageFormatReader<EcatFile>.FromSpan(ReadOnlySpan<byte> data) => EcatReader.FromSpan(data);
  static byte[] IImageFormatWriter<EcatFile>.ToBytes(EcatFile file) => EcatWriter.ToBytes(file);

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith("MATRIX7"u8) ? true : null;

  /// <summary>The main header as read; <c>null</c> for a file made here. The writer keeps what it does not set.</summary>
  public byte[]? MainHeader { get; init; }

  /// <summary>The magic text, such as <c>MATRIX72v</c> or <c>MATRIX7011</c>.</summary>
  public string Magic { get; init; } = "MATRIX72v";

  /// <summary>The software version (72, 73 or 74 for ECAT 7).</summary>
  public ushort SoftwareVersion { get; init; } = 72;

  /// <summary>The scanner model.</summary>
  public ushort SystemType { get; init; }

  /// <summary>What the file holds.</summary>
  public EcatFileType FileType { get; init; } = EcatFileType.Volume16;

  /// <summary>The factor every scaled number is multiplied by, to Bq/ml or whatever the file's units are.</summary>
  public float CalibrationFactor { get; init; } = 1;

  /// <summary>The isotope, such as <c>F-18</c>.</summary>
  public string IsotopeName { get; init; } = "";

  /// <summary>The half-life of the isotope in seconds.</summary>
  public float IsotopeHalfLife { get; init; }

  public string PatientId { get; init; } = "";
  public string PatientName { get; init; } = "";

  /// <summary>How the patient lay: 0–7 feet or head first, prone, supine or decubitus; 8 unknown.</summary>
  public ushort PatientOrientation { get; init; } = 8;

  /// <summary>The frames, in the order of their matrix numbers.</summary>
  public IReadOnlyList<EcatFrame> Frames { get; init; } = [];

  /// <summary>A number after the frame's scale factor and the calibration factor.</summary>
  public double ValueAt(int frame, int x, int y, int z) => this.Frames[frame][x, y, z] * this.Frames[frame].ScaleFactor * this.CalibrationFactor;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = EcatReader.FromSpan(header, true);
      var frame = file.Frames.FirstOrDefault();
      if (frame == null)
        return null;

      return new(frame.Width, frame.Height, frame.DataType == EcatDataType.Byte && frame.ScaleFactor * file.CalibrationFactor == 1 ? 8 : 16, "Grayscale", "None",
        file.Frames.Sum(static f => f.Depth));
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Every slice of every frame.</summary>
  public static int ImageCount(EcatFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Frames.Sum(static f => f.Depth);
  }

  public static RawImage ToRawImage(EcatFile file) => ToRawImage(file, 0);

  /// <summary>Draws a slice: the slices of the first frame, then of the second, and so on.</summary>
  public static RawImage ToRawImage(EcatFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var frameIndex = 0;
    while (index >= file.Frames[frameIndex].Depth)
      index -= file.Frames[frameIndex++].Depth;

    var frame = file.Frames[frameIndex];
    var isScaled = file.Frames.Any(f => f.ScaleFactor * file.CalibrationFactor != 1);
    var types = file.Frames.Select(static f => f.DataType).Distinct().ToArray();
    var type = types.Length == 1 ? _SampleType(types[0]) : VolumeSampleType.Float64;
    var range = file._range ??= VolumeSamples.Range.Of(type, file.Frames.SelectMany(f => _Values(f, file.CalibrationFactor)), isScaled);
    var first = (long)index * frame.Width * frame.Height;
    var scale = frame.ScaleFactor * file.CalibrationFactor;
    return VolumeSamples.Render(frame.Width, frame.Height, i => frame[first + i] * scale, range, _PREFIX, frame.DataType.ToString());
  }

  private static IEnumerable<double> _Values(EcatFrame frame, float calibration) {
    var scale = frame.ScaleFactor * calibration;
    for (long i = 0; i < frame.VoxelCount; ++i)
      yield return frame[i] * scale;
  }

  private static VolumeSampleType _SampleType(EcatDataType type) => type switch {
    EcatDataType.Byte => VolumeSampleType.UInt8,
    EcatDataType.VaxInt16 or EcatDataType.SunInt16 => VolumeSampleType.Int16,
    EcatDataType.VaxInt32 or EcatDataType.SunInt32 => VolumeSampleType.Int32,
    _ => VolumeSampleType.Float32,
  };

  /// <summary>Makes a one-frame, one-slice file from a picture's grey samples.</summary>
  /// <remarks>
  /// Bytes stay bytes (a <c>Volume8</c> file); whole numbers that fit 16 bits become big-endian 16-bit numbers,
  /// larger ones 32-bit, and floating-point samples IEEE single precision. A picture that came from an ECAT file
  /// gets its type back where its numbers fit it.
  /// </remarks>
  public static EcatFile FromRawImage(RawImage image) {
    var (type, values) = VolumeSamples.Gather(image, _PREFIX, static text => Enum.TryParse<EcatDataType>(text, true, out var t) && Enum.IsDefined(t) ? _SampleType(t) : null);
    var lowest = values.Length == 0 ? 0 : values.Min();
    var highest = values.Length == 0 ? 0 : values.Max();
    var dataType = type switch {
      VolumeSampleType.UInt8 or VolumeSampleType.Bit => EcatDataType.Byte,
      VolumeSampleType.Float32 or VolumeSampleType.Float64 => EcatDataType.IeeeFloat32,
      _ when lowest >= short.MinValue && highest <= short.MaxValue => EcatDataType.SunInt16,
      _ when lowest >= int.MinValue && highest <= int.MaxValue => EcatDataType.SunInt32,
      _ => EcatDataType.IeeeFloat32,
    };

    var size = EcatFrame.BytesPer(dataType);
    var data = new byte[values.Length * size];
    for (var i = 0; i < values.Length; ++i) {
      var span = data.AsSpan(i * size);
      switch (dataType) {
        case EcatDataType.Byte: span[0] = (byte)Math.Clamp(Math.Round(values[i]), 0, 255); break;
        case EcatDataType.SunInt16: BinaryPrimitives.WriteInt16BigEndian(span, (short)Math.Round(values[i])); break;
        case EcatDataType.SunInt32: BinaryPrimitives.WriteInt32BigEndian(span, (int)Math.Round(values[i])); break;
        default: BinaryPrimitives.WriteSingleBigEndian(span, (float)values[i]); break;
      }
    }

    return new() {
      FileType = dataType == EcatDataType.Byte ? EcatFileType.Volume8 : EcatFileType.Volume16,
      Frames = [new() { MatrixId = EcatFrame.EncodeMatrix(1), DataType = dataType, Width = image.Width, Height = image.Height, Depth = 1, Data = data }],
    };
  }

  internal static string Text(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? field : field[..end]).TrimEnd();
  }
}

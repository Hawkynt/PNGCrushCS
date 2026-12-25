using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// A parsed Dirac / VC-2 sequence header: parse parameters, the base video format and every override
/// of it, and the picture coding mode.
/// </summary>
/// <remarks>
/// SMPTE ST 2042-1:2022 clause 11 and the Dirac Specification 2.2.3 clause 10 describe the same syntax;
/// the 2022 revision extends the preset tables (frame rates 11 to 16, signal ranges 5 to 8, colour
/// specifications 5 to 7, base formats 21 and 22), which are accepted here. The field order is
/// FFmpeg's <c>libavcodec/dirac.c</c>; the defaults are ST 2042-1 Annex B.
/// </remarks>
internal sealed record DiracSequenceHeader {

  internal const int MaximumDimension = 16384;

  internal int MajorVersion { get; init; }
  internal int MinorVersion { get; init; }
  internal int Profile { get; init; }
  internal int Level { get; init; }
  internal int BaseVideoFormat { get; init; }
  internal int Width { get; init; }
  internal int Height { get; init; }

  /// <summary>0 for 4:4:4, 1 for 4:2:2, 2 for 4:2:0 (ST 2042-1 Table 7).</summary>
  internal int ChromaFormat { get; init; }

  internal bool Interlaced { get; init; }
  internal bool TopFieldFirst { get; init; }
  internal int FrameRateNumerator { get; init; }
  internal int FrameRateDenominator { get; init; }
  internal int AspectNumerator { get; init; }
  internal int AspectDenominator { get; init; }
  internal int CleanWidth { get; init; }
  internal int CleanHeight { get; init; }
  internal int LeftOffset { get; init; }
  internal int TopOffset { get; init; }
  internal int LumaOffset { get; init; }
  internal int LumaExcursion { get; init; }
  internal int ChromaOffset { get; init; }
  internal int ChromaExcursion { get; init; }
  internal int ColorPrimaries { get; init; }
  internal int ColorMatrix { get; init; }
  internal int TransferFunction { get; init; }

  /// <summary>0 when each picture is a frame, 1 when each picture is a field (ST 2042-1 11.5).</summary>
  internal int PictureCodingMode { get; init; }

  /// <summary>ST 2042-1 11.6.3: the sample depth, <c>intlog2(excursion + 1)</c>.</summary>
  internal int LumaDepth => _IntLog2(this.LumaExcursion + 1L);

  internal int ChromaDepth => _IntLog2(this.ChromaExcursion + 1L);

  internal int ChromaShiftX => this.ChromaFormat == 0 ? 0 : 1;
  internal int ChromaShiftY => this.ChromaFormat == 2 ? 1 : 0;

  /// <summary>Picture height: the frame height, or half of it when each picture is a field.</summary>
  internal int PictureHeight => this.PictureCodingMode == 1 ? this.Height / 2 : this.Height;

  private static int _IntLog2(long value) => value <= 1 ? 0 : 64 - BitOperations.LeadingZeroCount((ulong)(value - 1));

  /// <summary>Parses the payload of a sequence header data unit (the bytes after the parse info).</summary>
  internal static DiracSequenceHeader Parse(byte[] data, int offset, int length) {
    var bits = new DiracBitReader(data, offset, length, onesPastEnd: false);
    var major = bits.ReadUIntAsInt();
    var minor = bits.ReadUIntAsInt();
    var profile = bits.ReadUIntAsInt();
    var level = bits.ReadUIntAsInt();
    var baseFormat = bits.ReadUIntAsInt();
    if (baseFormat >= DiracTables.BaseVideoFormats.Length)
      throw new InvalidDataException($"A Dirac/VC-2 sequence header names base video format {baseFormat}, which ST 2042-1 Annex B does not define.");

    var preset = DiracTables.BaseVideoFormats[baseFormat];
    var range = DiracTables.PresetSignalRanges[preset.SignalRangeIndex];
    var header = new DiracSequenceHeader {
      MajorVersion = major,
      MinorVersion = minor,
      Profile = profile,
      Level = level,
      BaseVideoFormat = baseFormat,
      Width = preset.Width,
      Height = preset.Height,
      ChromaFormat = preset.ChromaFormat,
      Interlaced = preset.Interlaced,
      TopFieldFirst = preset.TopFieldFirst,
      FrameRateNumerator = preset.FrameRateNumerator,
      FrameRateDenominator = preset.FrameRateDenominator,
      AspectNumerator = preset.AspectNumerator,
      AspectDenominator = preset.AspectDenominator,
      CleanWidth = preset.CleanWidth,
      CleanHeight = preset.CleanHeight,
      LeftOffset = preset.LeftOffset,
      TopOffset = preset.TopOffset,
      LumaOffset = range.LumaOffset,
      LumaExcursion = range.LumaExcursion,
      ChromaOffset = range.ChromaOffset,
      ChromaExcursion = range.ChromaExcursion,
      ColorPrimaries = preset.ColorPrimaries,
      ColorMatrix = preset.ColorMatrix,
      TransferFunction = preset.TransferFunction,
    };

    header = _ParseSourceParameters(bits, header);
    var codingMode = bits.ReadUIntAsInt();
    if (codingMode > 1)
      throw new InvalidDataException($"A Dirac/VC-2 sequence header states picture coding mode {codingMode}; only 0 (frames) and 1 (fields) exist.");

    header = header with { PictureCodingMode = codingMode };
    header._Validate();
    return header;
  }

  private static DiracSequenceHeader _ParseSourceParameters(DiracBitReader bits, DiracSequenceHeader header) {
    if (bits.ReadBool())
      header = header with { Width = bits.ReadUIntAsInt(), Height = bits.ReadUIntAsInt() };

    if (bits.ReadBool()) {
      var chroma = bits.ReadUIntAsInt();
      if (chroma > 2)
        throw new InvalidDataException($"A Dirac/VC-2 sequence header names colour difference format {chroma}; ST 2042-1 Table 7 defines 0 to 2.");
      header = header with { ChromaFormat = chroma };
    }

    if (bits.ReadBool()) {
      var sampling = bits.ReadUIntAsInt();
      if (sampling > 1)
        throw new InvalidDataException($"A Dirac/VC-2 sequence header states source sampling {sampling}; only 0 and 1 exist.");
      header = header with { Interlaced = sampling == 1 };
    }

    if (bits.ReadBool()) {
      var index = bits.ReadUIntAsInt();
      if (index == 0)
        header = header with { FrameRateNumerator = bits.ReadUIntAsInt(), FrameRateDenominator = bits.ReadUIntAsInt() };
      else if (index < DiracTables.PresetFrameRates.Length) {
        var rate = DiracTables.PresetFrameRates[index];
        header = header with { FrameRateNumerator = rate.Numerator, FrameRateDenominator = rate.Denominator };
      } else
        throw new InvalidDataException($"A Dirac/VC-2 sequence header names frame rate preset {index}; ST 2042-1 Table 8 ends at 16.");
    }

    if (bits.ReadBool()) {
      var index = bits.ReadUIntAsInt();
      if (index == 0)
        header = header with { AspectNumerator = bits.ReadUIntAsInt(), AspectDenominator = bits.ReadUIntAsInt() };
      else if (index < DiracTables.PresetAspectRatios.Length) {
        var ratio = DiracTables.PresetAspectRatios[index];
        header = header with { AspectNumerator = ratio.Numerator, AspectDenominator = ratio.Denominator };
      } else
        throw new InvalidDataException($"A Dirac/VC-2 sequence header names pixel aspect ratio preset {index}; ST 2042-1 Table 9 ends at 6.");
    }

    if (bits.ReadBool())
      header = header with {
        CleanWidth = bits.ReadUIntAsInt(), CleanHeight = bits.ReadUIntAsInt(),
        LeftOffset = bits.ReadUIntAsInt(), TopOffset = bits.ReadUIntAsInt(),
      };

    if (bits.ReadBool()) {
      var index = bits.ReadUIntAsInt();
      if (index == 0)
        header = header with {
          LumaOffset = bits.ReadUIntAsInt(), LumaExcursion = bits.ReadUIntAsInt(),
          ChromaOffset = bits.ReadUIntAsInt(), ChromaExcursion = bits.ReadUIntAsInt(),
        };
      else if (index < DiracTables.PresetSignalRanges.Length) {
        var range = DiracTables.PresetSignalRanges[index];
        header = header with {
          LumaOffset = range.LumaOffset, LumaExcursion = range.LumaExcursion,
          ChromaOffset = range.ChromaOffset, ChromaExcursion = range.ChromaExcursion,
        };
      } else
        throw new InvalidDataException($"A Dirac/VC-2 sequence header names signal range preset {index}; ST 2042-1 Table 10 ends at 8.");
    }

    if (bits.ReadBool()) {
      var index = bits.ReadUIntAsInt();
      if (index >= DiracTables.PresetColorSpecs.Length)
        throw new InvalidDataException($"A Dirac/VC-2 sequence header names colour specification preset {index}; ST 2042-1 Table 11 ends at 7.");

      var spec = DiracTables.PresetColorSpecs[index];
      header = header with { ColorPrimaries = spec.Primaries, ColorMatrix = spec.Matrix, TransferFunction = spec.Transfer };
      if (index == 0) {
        if (bits.ReadBool())
          header = header with { ColorPrimaries = bits.ReadUIntAsInt() };
        if (bits.ReadBool())
          header = header with { ColorMatrix = bits.ReadUIntAsInt() };
        if (bits.ReadBool())
          header = header with { TransferFunction = bits.ReadUIntAsInt() };
      }
    }

    return header;
  }

  private void _Validate() {
    if (this.Width <= 0 || this.Height <= 0 || this.Width > MaximumDimension || this.Height > MaximumDimension)
      throw new InvalidDataException(
        $"A Dirac/VC-2 sequence header states a {this.Width}x{this.Height} frame; this decoder takes 1 to {MaximumDimension} samples each way.");

    if (this.Width % (1 << this.ChromaShiftX) != 0 || this.Height % (1 << this.ChromaShiftY) != 0)
      throw new InvalidDataException(
        $"A Dirac/VC-2 sequence header states a {this.Width}x{this.Height} frame, which is not a whole number of colour difference samples.");

    if (this.PictureCodingMode == 1 && this.Height % (2 << this.ChromaShiftY) != 0)
      throw new InvalidDataException(
        $"A field-coded Dirac/VC-2 sequence states a frame height of {this.Height}, which does not divide into two fields of whole colour difference rows.");

    if (this.FrameRateDenominator == 0 && this.FrameRateNumerator != 0)
      throw new InvalidDataException("A Dirac/VC-2 sequence header states a frame rate with a zero denominator.");
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.JpegXt;

/// <summary>A decorrelation transformation index as JPEG XT states it (ISO/IEC 18477-3 Table C.2).</summary>
internal enum JpegXtTransform : byte {
  /// <summary>No transformation; the internal default when no residual exists.</summary>
  Zero = 0,
  Identity = 1,
  YCbCr = 2,
  /// <summary>The JPEG-LS colour transformation; never valid here.</summary>
  JpegLs = 3,
  /// <summary>The reversible colour transformation of ISO/IEC 18477-8.</summary>
  Rct = 4,
  /// <summary>Not stated in the codestream.</summary>
  Undefined = 0xFF,
}

/// <summary>The DCT process a merging specification selects (LDCT / RDCT boxes).</summary>
internal enum JpegXtDct : byte {
  /// <summary>The ordinary fixed-point DCT.</summary>
  FixedPoint = 0,
  /// <summary>The integer-to-integer lifting DCT of ISO/IEC 18477-8.</summary>
  Integer = 2,
  /// <summary>No DCT: the residual is quantised in the spatial domain.</summary>
  Bypass = 3,
}

/// <summary>A parametric curve (CURV box, ISO/IEC 18477-3 Annex C).</summary>
internal sealed record JpegXtCurve(int TableIndex, int Type, int E, float P1, float P2, float P3, float P4) {

  public const int Zero = 0;
  public const int Constant = 1;
  public const int Identity = 2;
  public const int Gamma = 4;
  public const int Linear = 5;
  public const int Exponential = 6;
  public const int Logarithmic = 7;
  public const int GammaOffset = 8;

  /// <summary>The curve's value at <paramref name="v"/>.</summary>
  /// <remarks>
  /// Evaluated in double precision, with the differences of two parameters taken in single precision
  /// first, because that is how the reference arrives at the tables its encoder was built against; a
  /// table entry one off changes every sample that indexes it.
  /// </remarks>
  public double Value(double v) => this.Type switch {
    Zero => 0.0,
    Constant => 1.0,
    Identity => v,
    Gamma => v >= this.P1
      ? Math.Pow((v + this.P3) / (1.0 + this.P3), this.P2)
      : Math.Pow((double)(this.P1 + this.P3) / (1.0 + this.P3), this.P2) * v / this.P1,
    Linear => v * (double)(this.P2 - this.P1) + this.P1,
    Exponential => this.P3 * Math.Exp(v * (double)(this.P2 - this.P1) + this.P1) + this.P4,
    Logarithmic => this.P1 > 0
      ? (v > 0 || (this.P3 > 0 && v >= 0) ? Math.Log(Math.Pow(this.P1 * v, this.P2) + this.P3) + this.P4 : double.NegativeInfinity)
      : (v > 0 || (this.P3 > 0 && v >= 0) ? -Math.Log(Math.Pow(-this.P1 * v, this.P2) + this.P3) + this.P4 : double.PositiveInfinity),
    GammaOffset => v > 0 ? (double)(this.P2 - this.P1) * Math.Pow(v, this.P3) + this.P1 : this.P1,
    _ => throw new InvalidDataException($"JPEG XT curve type {this.Type} is not defined."),
  };

  /// <summary>The integer lookup table this curve gives between two bit depths (ISO/IEC 18477-3 C.3).</summary>
  /// <param name="inputBits">Integer bits of the table index.</param>
  /// <param name="outputBits">Integer bits of the table value.</param>
  /// <param name="inputFraction">Fractional bits of the index.</param>
  /// <param name="outputFraction">Fractional bits of the value.</param>
  public int[] ScaledTable(int inputBits, int outputBits, int inputFraction, int outputFraction) {
    if (inputBits + inputFraction > 20 || outputBits > 16)
      throw new InvalidDataException("JPEG XT curve requested at an unsupported bit depth.");

    var entries = 1 << (inputBits + inputFraction);
    var inScale = inputBits > 1 ? 1.0 / (((1L << inputBits) - this.E) << inputFraction) : 1.0 / (1 << inputFraction);
    var outScale = outputBits > 1 ? 1.0 * (((1L << outputBits) - this.E) << outputFraction) : 1.0 * (1 << outputFraction);
    var table = new int[entries];
    for (var i = 0; i < entries; ++i)
      table[i] = (int)Math.Floor(outScale * this.Value(i * inScale) + 0.5);

    return table;
  }
}

/// <summary>An inverse tone mapping lookup table (TONE box).</summary>
/// <param name="TableIndex">The index merging specifications refer to it by.</param>
/// <param name="ResidualBits">How many bits beyond eight its values carry.</param>
/// <param name="Values">One value per index.</param>
internal sealed record JpegXtToneTable(int TableIndex, int ResidualBits, int[] Values);

/// <summary>
/// A merging specification (SPEC box for the image, ASPC box for the alpha channel), the
/// sub-boxes of ISO/IEC 18477-3 Annex C and 18477-9 that say how the legacy picture and its
/// extension layers combine.
/// </summary>
internal sealed class JpegXtSpec {

  /// <summary>Refinement bits hidden below the legacy DCT coefficients (RSPC, high nibble).</summary>
  public int HiddenBits { get; private set; }

  /// <summary>Refinement bits hidden below the residual DCT coefficients (RSPC, low nibble).</summary>
  public int HiddenResidualBits { get; private set; }

  /// <summary>Bits added to eight in the spatial domain, R_b (OCON).</summary>
  public int ResidualBits { get; private set; }

  /// <summary>Whether reconstruction is lossless and wraps around rather than clamps (OCON).</summary>
  public bool Lossless { get; private set; }

  /// <summary>Whether output samples are half-float bit patterns (OCON).</summary>
  public bool CastToFloat { get; private set; }

  /// <summary>Whether output is clamped to its range (OCON).</summary>
  public bool Clamping { get; private set; }

  /// <summary>Whether an output lookup is applied (OCON); only used by the floating-point profiles.</summary>
  public bool OutputLookup { get; private set; }

  public JpegXtDct BaseDct { get; private set; }
  public JpegXtDct ResidualDct { get; private set; }
  public bool NoiseShaping { get; private set; }

  public JpegXtTransform BaseTransform { get; private set; } = JpegXtTransform.Undefined;
  public JpegXtTransform ResidualTransform { get; private set; } = JpegXtTransform.Undefined;
  public JpegXtTransform ColorTransform { get; private set; } = JpegXtTransform.Undefined;
  public JpegXtTransform ResidualColorTransform { get; private set; } = JpegXtTransform.Undefined;
  public JpegXtTransform PrescalingTransform { get; private set; } = JpegXtTransform.Undefined;

  /// <summary>Table index per component of the base non-linearity (LPTS), or null when absent.</summary>
  public int[]? BaseTables { get; private set; }

  /// <summary>Table index per component of the residual non-linearity (QPTS), or null when absent.</summary>
  public int[]? ResidualTables { get; private set; }

  /// <summary>Table index per component of the secondary residual non-linearity (RPTS), or null when absent.</summary>
  public int[]? SecondaryResidualTables { get; private set; }

  /// <summary>Sub-boxes that select the floating-point profiles A and B, or other features not reconstructed here.</summary>
  public List<string> Unsupported { get; } = [];

  /// <summary>Parametric curves defined inside this specification.</summary>
  public List<JpegXtCurve> Curves { get; } = [];

  /// <summary>Alpha composition method (AMUL), or -1 when absent.</summary>
  public int AlphaMode { get; private set; } = -1;

  /// <summary>Matte colour of the alpha composition (AMUL).</summary>
  public (int R, int G, int B) Matte { get; private set; }

  /// <summary>Parses the sub-boxes of a SPEC or ASPC superbox.</summary>
  public static JpegXtSpec Parse(byte[] payload, bool isAlpha) {
    var spec = new JpegXtSpec();
    var pos = 0;
    while (pos < payload.Length) {
      if (payload.Length - pos < 8)
        throw new InvalidDataException("JPEG XT merging specification ends inside a sub-box header.");

      long length = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(pos));
      var type = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(pos + 4));
      var header = 8;
      if (length == 1) {
        if (payload.Length - pos < 16)
          throw new InvalidDataException("JPEG XT merging specification ends inside an extended sub-box header.");

        length = (long)BinaryPrimitives.ReadUInt64BigEndian(payload.AsSpan(pos + 8));
        header = 16;
      }

      if (length < header || length > payload.Length - pos)
        throw new InvalidDataException($"JPEG XT sub-box '{JpegXtBoxes.Name(type)}' has an invalid length.");

      spec._Apply(type, payload.AsSpan(pos + header, (int)length - header), isAlpha);
      pos += (int)length;
    }

    return spec;
  }

  private void _Apply(uint type, ReadOnlySpan<byte> body, bool isAlpha) {
    switch (JpegXtBoxes.Name(type)) {
      case "RSPC":
        _RequireSize(body, 1, "RSPC");
        this.HiddenBits = body[0] >> 4;
        this.HiddenResidualBits = body[0] & 0x0F;
        if (this.HiddenBits > 4 || this.HiddenResidualBits > 4)
          throw new InvalidDataException("JPEG XT refinement specification states more than four hidden bits.");
        break;
      case "OCON":
        _RequireSize(body, 3, "OCON");
        this.ResidualBits = body[0] >> 4;
        if (this.ResidualBits > 8)
          throw new InvalidDataException("JPEG XT output conversion states more than 16 bits per sample.");
        this.Lossless = (body[0] & 0x08) != 0;
        this.CastToFloat = (body[0] & 0x04) != 0;
        this.Clamping = (body[0] & 0x02) != 0;
        this.OutputLookup = (body[0] & 0x01) != 0;
        break;
      case "LDCT":
        this.BaseDct = _Dct(body, "LDCT", out _);
        break;
      case "RDCT":
        this.ResidualDct = _Dct(body, "RDCT", out var shaping);
        this.NoiseShaping = shaping;
        break;
      case "LTRF":
        this.BaseTransform = _Transform(body, "LTRF");
        break;
      case "RTRF":
        this.ResidualTransform = _Transform(body, "RTRF");
        break;
      case "CTRF":
        this.ColorTransform = _Transform(body, "CTRF");
        break;
      case "DTRF":
        this.ResidualColorTransform = _Transform(body, "DTRF");
        break;
      case "STRF":
        this.PrescalingTransform = _Transform(body, "STRF");
        this.Unsupported.Add("STRF (prescaling transformation of profiles A and B)");
        break;
      case "LPTS":
        this.BaseTables = _Tables(body, "LPTS");
        break;
      case "QPTS":
        this.ResidualTables = _Tables(body, "QPTS");
        break;
      case "RPTS":
        this.SecondaryResidualTables = _Tables(body, "RPTS");
        break;
      case "CPTS":
      case "DPTS":
      case "SPTS":
      case "PPTS":
        _Tables(body, JpegXtBoxes.Name(type));
        this.Unsupported.Add($"{JpegXtBoxes.Name(type)} (non-linearity of the floating-point profiles A and B)");
        break;
      case "CURV":
        this.Curves.Add(ParseCurve(body));
        break;
      case "MTRX":
      case "FTRX":
        this.Unsupported.Add($"{JpegXtBoxes.Name(type)} (free-form linear transformation)");
        break;
      case "AMUL":
        if (!isAlpha)
          throw new InvalidDataException("JPEG XT alpha composition box found outside the alpha specification.");
        _RequireSize(body, 10, "AMUL");
        this.AlphaMode = body[0] >> 4;
        if (this.AlphaMode > 3 || (body[0] & 0x0F) != 0 || body[1] != 0)
          throw new InvalidDataException("JPEG XT alpha composition method is invalid.");
        this.Matte = (BinaryPrimitives.ReadUInt16BigEndian(body[2..]), BinaryPrimitives.ReadUInt16BigEndian(body[4..]), BinaryPrimitives.ReadUInt16BigEndian(body[6..]));
        break;
      default:
        // Unknown sub-boxes are skipped, as the standard requires of a decoder.
        break;
    }
  }

  /// <summary>Parses the body of a CURV box.</summary>
  public static JpegXtCurve ParseCurve(ReadOnlySpan<byte> body) {
    _RequireSize(body, 18, "CURV");
    var type = body[0] & 0x0F;
    if (type is 3 or > 8)
      throw new InvalidDataException($"JPEG XT curve type {type} is invalid.");
    if ((body[1] & 0x0F) != 0 || body[1] >> 4 > 1)
      throw new InvalidDataException("JPEG XT curve rounding parameter is invalid.");

    return new(body[0] >> 4, type, body[1] >> 4,
      BinaryPrimitives.ReadSingleBigEndian(body[2..]), BinaryPrimitives.ReadSingleBigEndian(body[6..]),
      BinaryPrimitives.ReadSingleBigEndian(body[10..]), BinaryPrimitives.ReadSingleBigEndian(body[14..]));
  }

  /// <summary>Parses the body of a TONE box.</summary>
  public static JpegXtToneTable ParseTone(byte[] body) {
    if (body.Length < 1 + 256 * 2 || (body.Length & 1) == 0)
      throw new InvalidDataException("JPEG XT inverse tone mapping table has an invalid size.");

    var index = body[0] >> 4;
    var residualBits = body[0] & 0x0F;
    var wide = residualBits > 8;
    var entrySize = wide ? 4 : 2;
    if ((body.Length - 1) % entrySize != 0)
      throw new InvalidDataException("JPEG XT inverse tone mapping table has an invalid size.");

    var entries = (body.Length - 1) / entrySize;
    if ((entries & (entries - 1)) != 0 || entries > 65536)
      throw new InvalidDataException("JPEG XT inverse tone mapping table length must be a power of two.");

    var values = new int[entries];
    for (var i = 0; i < entries; ++i)
      values[i] = wide
        ? (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(1 + i * 4))
        : BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(1 + i * 2));

    return new(index, residualBits, values);
  }

  private static JpegXtDct _Dct(ReadOnlySpan<byte> body, string name, out bool noiseShaping) {
    _RequireSize(body, 1, name);
    var type = body[0] >> 4;
    var shaping = body[0] & 0x0F;
    if (type is not (0 or 2 or 3) || shaping > 1 || (shaping == 1 && type != 3))
      throw new InvalidDataException($"JPEG XT {name} box states an invalid DCT process.");

    noiseShaping = shaping == 1;
    return (JpegXtDct)type;
  }

  private static JpegXtTransform _Transform(ReadOnlySpan<byte> body, string name) {
    _RequireSize(body, 1, name);
    if ((body[0] & 0x0F) != 0)
      throw new InvalidDataException($"JPEG XT {name} box has a non-zero reserved field.");

    return (JpegXtTransform)(body[0] >> 4);
  }

  private static int[] _Tables(ReadOnlySpan<byte> body, string name) {
    _RequireSize(body, 2, name);
    return [body[0] >> 4, body[0] & 0x0F, body[1] >> 4, body[1] & 0x0F];
  }

  private static void _RequireSize(ReadOnlySpan<byte> body, int size, string name) {
    if (body.Length != size)
      throw new InvalidDataException($"JPEG XT {name} box must hold {size} bytes, not {body.Length}.");
  }
}

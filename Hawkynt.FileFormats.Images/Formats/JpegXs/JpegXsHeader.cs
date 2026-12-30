using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.JpegXs;

/// <summary>Everything a codestream states before its first slice.</summary>
internal sealed record JpegXsHeader {

  internal const ushort Soc = 0xFF10, Eoc = 0xFF11, Pih = 0xFF12, Cdt = 0xFF13, Wgt = 0xFF14, Com = 0xFF15, Nlt = 0xFF16,
    Cwd = 0xFF17, Cts = 0xFF18, Crg = 0xFF19, Slh = 0xFF20, Sli = 0xFF21, Cap = 0xFF50;

  private const int _CapStarTetrix = 0x4000, _CapVerticalSubsampling = 0x0800, _CapLossless = 0x0200, _CapRawPerPacket = 0x0080;

  /// <summary>The capability bit of temporal prediction, which refers to the previous picture.</summary>
  private const int _CapFrameBuffer = 0x0040;

  private const int _PihLength = 26;

  public int Profile { get; init; }
  public int Level { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }

  /// <summary>The length the header states for the codestream, 0 when it states none.</summary>
  public uint CodestreamLength { get; init; }

  /// <summary>Precinct width in units of eight coefficients of the lowest band, 0 for the whole line.</summary>
  public int PrecinctWidthUnits { get; init; }

  /// <summary>Precinct rows per slice.</summary>
  public required int SliceRows { get; init; }

  /// <summary>Bits of a coefficient before the transform (Bw).</summary>
  public required int WaveletBits { get; init; }

  /// <summary>Fractional bits the coefficients lose before they are coded (Fq).</summary>
  public required int FractionBits { get; init; }

  /// <summary>Bits of a bit-plane count in a raw packet (Br).</summary>
  public int RawCountBits { get; init; } = 4;

  public JpegXsColorTransform ColorTransform { get; init; }
  public required int LevelsX { get; init; }
  public required int LevelsY { get; init; }

  /// <summary>Whether packet headers are long even in a narrow picture (Lh).</summary>
  public bool LongHeaders { get; init; }

  /// <summary>Whether every packet states itself if its counts are raw (Rl).</summary>
  public bool RawPerPacket { get; init; }

  /// <summary>Whether coefficients are rebuilt by the uniform rather than the dead-zone rule (Qpih).</summary>
  public bool UniformQuantizer { get; init; }

  /// <summary>Whether signs follow the magnitudes in a part of their own (Fs).</summary>
  public bool SeparateSigns { get; init; }

  /// <summary>Whether an insignificant run means "no bit planes" rather than "as predicted" (Rm).</summary>
  public bool RunsAreZero { get; init; }

  public required JpegXsComponent[] Components { get; init; }

  /// <summary>Gain and priority for every existing band, in coding order.</summary>
  public required byte[] Weights { get; init; }

  public JpegXsCurve Curve { get; init; }

  /// <summary>Trailing components that are coded without a wavelet transform (Sd).</summary>
  public int UntransformedComponents { get; init; }

  /// <summary>Star-Tetrix: 3 when a line pair must not refer outside itself, else 0.</summary>
  public int TetrixReach { get; init; }
  public int TetrixExponent1 { get; init; }
  public int TetrixExponent2 { get; init; }

  /// <summary>Component registration: X and Y of every component in 1/65536 of a sampling period.</summary>
  public ushort[]? Registration { get; init; }

  /// <summary>Comment segments: the kind and the bytes.</summary>
  public IReadOnlyList<(int Kind, byte[] Data)> Comments { get; init; } = [];

  /// <summary>Where the first slice header stands.</summary>
  public int SlicesAt { get; init; }

  public int ComponentWidth(int component) => this.Width / this.Components[component].SubsamplingX;
  public int ComponentHeight(int component) => this.Height / this.Components[component].SubsamplingY;

  public bool UsesLongPacketHeaders => this.LongHeaders || this.Width * this.Components.Length >= 32752;

  /// <summary>Reads the markers up to the first slice header.</summary>
  /// <exception cref="InvalidDataException">The stream is damaged or asks for something no still picture has.</exception>
  public static JpegXsHeader Parse(ReadOnlySpan<byte> data) {
    if (data.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(data) != Soc)
      throw new InvalidDataException("Not a JPEG XS codestream: it does not start with an SOC marker.");
    if (BinaryPrimitives.ReadUInt16BigEndian(data[2..]) != Cap)
      throw new InvalidDataException("A JPEG XS codestream has no capabilities marker behind its SOC marker.");

    JpegXsHeader? header = null;
    JpegXsComponent[]? components = null;
    byte[]? weights = null;
    ushort[]? registration = null;
    var curve = default(JpegXsCurve);
    int untransformed = 0, reach = 0, exponent1 = 0, exponent2 = 0;
    var hasTetrix = false;
    List<(int, byte[])> comments = [];
    var at = 2;
    while (true) {
      if (data.Length - at < 2)
        throw new InvalidDataException("A JPEG XS codestream ends before its first slice.");

      var marker = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
      if (marker == Slh)
        break;
      if (marker == Sli)
        throw new NotSupportedException("JPEG XS slices with temporal prediction (TDC profiles) need the previous picture of a video.");
      if (marker < 0xFF00 || marker is Soc or Eoc)
        throw new InvalidDataException($"A JPEG XS codestream has {marker:X4} where a header marker belongs.");
      if (data.Length - at < 4)
        throw new InvalidDataException("A JPEG XS header marker is cut off.");

      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
      if (length < 2 || length > data.Length - at - 2)
        throw new InvalidDataException($"JPEG XS marker {marker:X4} runs past the end of the codestream.");

      var body = data.Slice(at + 4, length - 2);
      if (header == null && marker is not (Cap or Pih))
        throw new InvalidDataException($"JPEG XS marker {marker:X4} stands before the picture header.");

      switch (marker) {
        case Cap when body.Length > 0 && (body.Length > 1 ? BinaryPrimitives.ReadUInt16BigEndian(body) : body[0] << 8) is var bits && (bits & _CapFrameBuffer) != 0:
          throw new NotSupportedException("JPEG XS temporal differential coding (TDC profiles) needs the previous picture of a video.");
        case Pih when header != null:
          throw new InvalidDataException("A JPEG XS codestream has two picture headers.");
        case Pih:
          header = _Picture(body);
          break;
        case Cdt:
          components = _Components(body, header!);
          break;
        case Wgt:
          weights = body.ToArray();
          break;
        case Nlt:
          curve = _Curve(body, header!.WaveletBits);
          break;
        case Cwd when body.Length == 1:
          untransformed = body[0];
          break;
        case Cts when body.Length == 2:
          reach = body[0] & 15;
          exponent1 = body[1] >> 4;
          exponent2 = body[1] & 15;
          hasTetrix = true;
          break;
        case Crg when body.Length == 4 * header!.Components.Length:
          registration = new ushort[body.Length / 2];
          for (var i = 0; i < registration.Length; ++i)
            registration[i] = BinaryPrimitives.ReadUInt16BigEndian(body[(2 * i)..]);
          break;
        case Cwd or Cts or Crg:
          throw new InvalidDataException($"JPEG XS marker {marker:X4} has a length of {length}.");
        case Com when body.Length >= 2:
          comments.Add((BinaryPrimitives.ReadUInt16BigEndian(body), body[2..].ToArray()));
          break;
      }

      at += 2 + length;
    }

    if (header == null || components == null || weights == null)
      throw new InvalidDataException("A JPEG XS codestream lacks its picture header, component table or weight table.");
    if (untransformed > 0 && (untransformed >= components.Length || components.Length <= 3))
      throw new InvalidDataException($"A JPEG XS picture of {components.Length} components cannot leave {untransformed} untransformed.");
    if (header.ColorTransform == JpegXsColorTransform.StarTetrix && (!hasTetrix || registration == null))
      throw new InvalidDataException("A JPEG XS Star-Tetrix picture lacks its CTS or CRG marker.");
    if (reach is not (0 or 3) || exponent1 > 3 || exponent2 > 3)
      throw new InvalidDataException($"JPEG XS Star-Tetrix parameters {reach}, {exponent1}, {exponent2} are reserved.");

    return header with {
      Components = components, Weights = weights, Curve = curve, UntransformedComponents = untransformed,
      TetrixReach = reach, TetrixExponent1 = exponent1, TetrixExponent2 = exponent2, Registration = registration,
      Comments = comments, SlicesAt = at,
    };
  }

  /// <summary>The markers up to the first slice header.</summary>
  /// <param name="codestreamLength">The length to state for the whole codestream.</param>
  public byte[] ToBytes(uint codestreamLength) {
    using var stream = new MemoryStream();
    void Word(int value) {
      stream.WriteByte((byte)(value >> 8));
      stream.WriteByte((byte)value);
    }

    void Segment(ushort marker, ReadOnlySpan<byte> body) {
      Word(marker);
      Word(body.Length + 2);
      stream.Write(body);
    }

    var capabilities = 0;
    if (this.ColorTransform == JpegXsColorTransform.StarTetrix)
      capabilities |= _CapStarTetrix;
    foreach (var component in this.Components)
      if (component.SubsamplingY > 1)
        capabilities |= _CapVerticalSubsampling;
    if (this.FractionBits == 0)
      capabilities |= _CapLossless;
    if (this.RawPerPacket)
      capabilities |= _CapRawPerPacket;

    Word(Soc);
    Segment(Cap, capabilities switch {
      0 => [],
      _ when (capabilities & 0xFF) == 0 => [(byte)(capabilities >> 8)],
      _ => [(byte)(capabilities >> 8), (byte)capabilities],
    });

    var picture = new byte[_PihLength - 2];
    BinaryPrimitives.WriteUInt32BigEndian(picture, codestreamLength);
    BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(4), (ushort)this.Profile);
    BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(6), (ushort)this.Level);
    BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(8), (ushort)this.Width);
    BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(10), (ushort)this.Height);
    BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(12), (ushort)this.PrecinctWidthUnits);
    BinaryPrimitives.WriteUInt16BigEndian(picture.AsSpan(14), (ushort)this.SliceRows);
    picture[16] = (byte)this.Components.Length;
    picture[17] = 4;
    picture[18] = 8;
    picture[19] = (byte)this.WaveletBits;
    picture[20] = (byte)(this.FractionBits << 4 | this.RawCountBits);
    picture[21] = (byte)this.ColorTransform;
    picture[22] = (byte)(this.LevelsX << 4 | this.LevelsY);
    picture[23] = (byte)((this.LongHeaders ? 0x80 : 0) | (this.RawPerPacket ? 0x40 : 0) | (this.UniformQuantizer ? 0x10 : 0)
      | (this.SeparateSigns ? 4 : 0) | (this.RunsAreZero ? 1 : 0));
    Segment(Pih, picture);

    var table = new byte[2 * this.Components.Length];
    for (var i = 0; i < this.Components.Length; ++i) {
      var component = this.Components[i];
      table[2 * i] = (byte)component.BitDepth;
      table[2 * i + 1] = (byte)(component.SubsamplingX << 4 | component.SubsamplingY);
    }

    Segment(Cdt, table);
    Segment(Wgt, this.Weights);
    if (this.ColorTransform == JpegXsColorTransform.StarTetrix)
      Segment(Cts, [(byte)this.TetrixReach, (byte)(this.TetrixExponent1 << 4 | this.TetrixExponent2)]);
    if (this.Registration is { } registration) {
      var positions = new byte[2 * registration.Length];
      for (var i = 0; i < registration.Length; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(positions.AsSpan(2 * i), registration[i]);
      Segment(Crg, positions);
    }

    foreach (var (kind, data) in this.Comments)
      Segment(Com, [(byte)(kind >> 8), (byte)kind, .. data]);
    return stream.ToArray();
  }

  private static JpegXsHeader _Picture(ReadOnlySpan<byte> body) {
    if (body.Length != _PihLength - 2)
      throw new InvalidDataException($"A JPEG XS picture header of {body.Length + 2} bytes is not {_PihLength} long.");

    var width = BinaryPrimitives.ReadUInt16BigEndian(body[8..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(body[10..]);
    var sliceRows = BinaryPrimitives.ReadUInt16BigEndian(body[14..]);
    int count = body[16], groupSize = body[17], runSize = body[18], waveletBits = body[19];
    int fractionBits = body[20] >> 4, rawBits = body[20] & 15;
    int order = body[21] >> 4, transform = body[21] & 15;
    int levelsX = body[22] >> 4, levelsY = body[22] & 15, flags = body[23];
    if (width == 0 || height == 0 || sliceRows == 0)
      throw new InvalidDataException($"A JPEG XS picture of {width}x{height} with {sliceRows} precinct rows per slice is empty.");
    if (groupSize != 4 || runSize != 8)
      throw new InvalidDataException($"JPEG XS groups of {groupSize} coefficients in runs of {runSize} are reserved.");
    if (order != 0)
      throw new InvalidDataException($"The JPEG XS slice mode and progression order {order} is reserved.");
    if (count is 0 or > 8)
      throw new InvalidDataException($"A JPEG XS picture has 1 to 8 components, not {count}.");
    if (rawBits is not (4 or 5))
      throw new InvalidDataException($"JPEG XS raw bit-plane counts have 4 or 5 bits, not {rawBits}.");
    if (levelsX is 0 or > 8 || levelsY > levelsX || levelsY > 6)
      throw new InvalidDataException($"JPEG XS wavelet levels {levelsX}/{levelsY} are reserved.");
    if (!(waveletBits == 20 && fractionBits == 8 || waveletBits == 18 && fractionBits == 6 || waveletBits is >= 8 and <= 16 && fractionBits == 0))
      throw new InvalidDataException($"JPEG XS coefficients of {waveletBits} bits with {fractionBits} fractional bits are reserved.");
    if (transform is not (0 or 1 or 3) || transform == 1 && count < 3 || transform == 3 && count != 4)
      throw new InvalidDataException($"The JPEG XS colour transform {transform} does not go with {count} components.");
    if ((flags >> 4 & 3) > 1 || (flags >> 2 & 3) > 1 || (flags & 3) > 1)
      throw new InvalidDataException($"The JPEG XS coding flags {flags:X2} are reserved.");

    return new() {
      CodestreamLength = BinaryPrimitives.ReadUInt32BigEndian(body),
      Profile = BinaryPrimitives.ReadUInt16BigEndian(body[4..]),
      Level = BinaryPrimitives.ReadUInt16BigEndian(body[6..]),
      Width = width, Height = height, PrecinctWidthUnits = BinaryPrimitives.ReadUInt16BigEndian(body[12..]), SliceRows = sliceRows,
      WaveletBits = waveletBits, FractionBits = fractionBits, RawCountBits = rawBits,
      ColorTransform = (JpegXsColorTransform)transform, LevelsX = levelsX, LevelsY = levelsY,
      LongHeaders = (flags & 0x80) != 0, RawPerPacket = (flags & 0x40) != 0, UniformQuantizer = (flags & 0x10) != 0,
      SeparateSigns = (flags & 4) != 0, RunsAreZero = (flags & 1) != 0,
      Components = new JpegXsComponent[count], Weights = [],
    };
  }

  private static JpegXsComponent[] _Components(ReadOnlySpan<byte> body, JpegXsHeader header) {
    var components = new JpegXsComponent[header.Components.Length];
    if (body.Length != 2 * components.Length)
      throw new InvalidDataException($"A JPEG XS component table of {body.Length} bytes does not describe {components.Length} components.");

    for (var i = 0; i < components.Length; ++i) {
      int depth = body[2 * i], sx = body[2 * i + 1] >> 4, sy = body[2 * i + 1] & 15;
      if (depth is < 8 or > 16 || sx is not (1 or 2) || sy is not (1 or 2) || i == 0 && (sx != 1 || sy != 1))
        throw new InvalidDataException($"JPEG XS component {i} with {depth} bits, sub-sampled {sx}x{sy}, is not supported by the format.");
      if (header.FractionBits == 0 && depth > header.WaveletBits)
        throw new InvalidDataException($"JPEG XS component {i} has {depth} bits, its coefficients only {header.WaveletBits}.");
      if (sy == 2 && header.LevelsY == 0)
        throw new InvalidDataException("A vertically sub-sampled JPEG XS component needs a vertical wavelet level.");
      if (header.ColorTransform != JpegXsColorTransform.None && i < (header.ColorTransform == JpegXsColorTransform.Reversible ? 3 : 4) && (sx != 1 || sy != 1))
        throw new InvalidDataException("A JPEG XS colour transform cannot run over sub-sampled components.");
      if (header.Width < sx || header.Height < sy)
        throw new InvalidDataException($"JPEG XS component {i} of a {header.Width}x{header.Height} picture is empty.");

      components[i] = new(depth, sx, sy);
    }

    return components;
  }

  private static JpegXsCurve _Curve(ReadOnlySpan<byte> body, int waveletBits) {
    switch (body) {
      case [1, _, _]:
        var word = BinaryPrimitives.ReadUInt16BigEndian(body[1..]);
        return new(1, (word & 0x7FFF) - (word & 0x8000));
      case [2, _, _, _, _, _, _, _, _, var exponent]:
        var low = BinaryPrimitives.ReadUInt32BigEndian(body[1..]);
        var high = BinaryPrimitives.ReadUInt32BigEndian(body[5..]);
        if (low == 0 || low >= high || high >= 1u << waveletBits || exponent is 0 or > 4)
          throw new InvalidDataException($"The JPEG XS extended curve {low}, {high}, {exponent} is out of range.");
        return new(2, 0, low, high, exponent);
      default:
        throw new InvalidDataException("A JPEG XS NLT marker states an unknown curve.");
    }
  }
}

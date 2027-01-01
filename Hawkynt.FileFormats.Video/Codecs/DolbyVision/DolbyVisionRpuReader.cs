using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H265;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>The metadata of one picture: how it is composed, and what it says to displays.</summary>
internal sealed record DolbyVisionRpu(
  int BaseBitDepth, int EnhancementBitDepth, DolbyVisionMapping Mapping, DolbyVisionColour Colour, DolbyVisionMetadata Metadata);

/// <summary>
/// Reads the metadata of picture after picture. A picture may take over the mapping or the colour part of an earlier one,
/// which is why the reader keeps them.
/// </summary>
internal sealed class DolbyVisionRpuReader {

  private const int _PREFIX = 25;
  private const int _TERMINATOR = 0x80;
  private const int _MAX_PIECES = 8;

  /// <summary>The checksum and the terminator behind the metadata.</summary>
  private const int _TRAILER_LENGTH = 5;

  private static readonly uint[] _CrcTable = _BuildCrcTable();

  private readonly DolbyVisionMapping?[] _mappings = new DolbyVisionMapping?[16];
  private DolbyVisionColour? _colour;
  private List<DolbyVisionDisplayBlock> _staticBlocks = [];

  /// <summary>Reads the payload of an HEVC NAL unit of type 62, emulation prevention already removed.</summary>
  internal DolbyVisionRpu ReadNalPayload(ReadOnlySpan<byte> payload)
    => payload is [_PREFIX, .. var metadata]
      ? this._Read(metadata)
      : throw new InvalidDataException("Dolby Vision metadata does not begin with its prefix, 25.");

  /// <summary>Reads the message of an AV1 metadata unit, from its country code on. Null where it is somebody else's.</summary>
  internal DolbyVisionRpu? ReadT35Message(ReadOnlySpan<byte> message) {
    if (message is not [0xB5, 0x00, 0x3B, 0x00, 0x00, 0x08, 0x00, .. var container])
      return null;

    var reader = new H265BitReader(container);
    // The header of the container has one legal value: version 0, key 6, payload 31 extended by 225, no options.
    if (reader.ReadBits(27) != 0x1BE6841)
      throw new InvalidDataException("The container of Dolby Vision metadata in an AV1 stream has an unknown header.");

    var length = reader.ReadBits(8);
    while (reader.ReadFlag()) {
      if (length > 0xFF)
        throw new InvalidDataException("The container of Dolby Vision metadata in an AV1 stream states an impossible length.");
      length = ((length + 1) << 8) | reader.ReadBits(8);
    }

    if (length * 8 > reader.BitsRemaining)
      throw new InvalidDataException("Dolby Vision metadata in an AV1 stream is cut short.");

    var metadata = new byte[length];
    for (var i = 0; i < length; ++i)
      metadata[i] = (byte)reader.ReadBits(8);

    return this._Read(metadata);
  }

  private DolbyVisionRpu _Read(ReadOnlySpan<byte> data) {
    data = data.TrimEnd((byte)0);
    if (data.Length <= _TRAILER_LENGTH || data[^1] != _TERMINATOR)
      throw new InvalidDataException("Dolby Vision metadata does not end with its terminator.");
    if (_Crc(data[..^1]) != 0)
      throw new InvalidDataException("The checksum of Dolby Vision metadata is wrong.");

    var end = (data.Length - _TRAILER_LENGTH) * 8;
    var reader = new H265BitReader(data[..^_TRAILER_LENGTH]);

    var type = reader.ReadBits(6);
    if (type != 2)
      throw new NotSupportedException($"Dolby Vision metadata of type {type} is unknown; 2 is the only one described.");

    var format = reader.ReadBits(11);
    var rpuProfile = reader.ReadBits(4);
    reader.Skip(4); // level
    if (!reader.ReadFlag() || (format & 0x700) != 0)
      throw new NotSupportedException($"Dolby Vision metadata of format 0x{format:X} without a sequence part is not described anywhere.");

    reader.Skip(1); // explicit filter for chroma
    var isFloat = reader.ReadBits(2) switch {
      0 => false,
      1 => true,
      var other => throw new InvalidDataException($"Dolby Vision metadata states coefficients of unknown type {other}."),
    };
    var fraction = isFloat ? 0 : (int)reader.ReadUnsignedExpGolomb();
    if (!isFloat && fraction is < 13 or > 32)
      throw new InvalidDataException($"Dolby Vision metadata states coefficients of {fraction} fractional bits.");

    reader.Skip(2); // normalisation
    var isFullRange = reader.ReadFlag();
    var baseDepth = _ReadDepth(ref reader, 0xFF);
    var enhancementDepth = _ReadDepth(ref reader, 0xFFFF);
    var signalDepth = _ReadDepth(ref reader, 0xFF);
    reader.Skip(1); // filter for the base layer
    var compression = reader.ReadBits(3);
    var isEnhancementResampled = reader.ReadFlag();
    var hasResidual = !reader.ReadFlag();
    var hasColour = reader.ReadFlag();
    if (compression > 1)
      throw new NotSupportedException($"Dolby Vision metadata compressed by method {compression} is not described anywhere.");
    if (compression != 0 && !hasColour)
      throw new InvalidDataException("Dolby Vision metadata states a compressed display part and holds none.");

    DolbyVisionMapping mapping;
    if (reader.ReadFlag()) {
      var id = _ReadId(ref reader);
      mapping = this._mappings[id] ?? this._mappings[0]
        ?? throw new InvalidDataException("Dolby Vision metadata refers to the mapping of an earlier picture, and there was none.");
    } else {
      var id = _ReadId(ref reader);
      mapping = _ReadMapping(ref reader, isFloat ? null : fraction, baseDepth, hasResidual ? enhancementDepth : 0);
      this._mappings[id] = mapping;
    }

    var profile = (rpuProfile, isFullRange) switch {
      (0, true) => 5,
      (1, _) when isEnhancementResampled && hasResidual => signalDepth == 12 ? 7 : 4,
      (1, _) => 8,
      _ => 0,
    };
    if (profile == 5 && hasResidual)
      throw new InvalidDataException("Dolby Vision metadata of profile 5 states a residual, which that profile has not.");

    var colour = DolbyVisionColour.Default;
    var blocks = new List<DolbyVisionDisplayBlock>();
    if (hasColour) {
      colour = this._ReadColour(ref reader, compression != 0, profile == 4 ? 1 << 30 : 1 << 28);
      DolbyVisionDisplayBlockReader.Read(ref reader, end, blocks);

      // A second list follows where there is room for a block: two counts, a level and a checksum with its terminator.
      if (end - reader.BitPosition >= 12)
        DolbyVisionDisplayBlockReader.Read(ref reader, end, blocks);

      // Compressed metadata leaves out the blocks that hold for the whole film.
      if (compression == 0)
        this._staticBlocks = blocks.FindAll(static block => block.Level is 6 or 10 or 254 or 255);
      else
        blocks.InsertRange(0, this._staticBlocks);
    } else {
      this._colour = null;
      this._staticBlocks = [];
    }

    return new(
      baseDepth, enhancementDepth, mapping, colour, new(profile, colour.SourceMinimum, colour.SourceMaximum, blocks));
  }

  private static int _ReadDepth(ref H265BitReader reader, int mask) {
    var value = (long)reader.ReadUnsignedExpGolomb();
    // The upper byte of the depth of the enhancement layer is a mapping for extended base layers.
    return value <= mask && (value & 0xFF) <= 8
      ? 8 + (int)(value & 0xFF)
      : throw new InvalidDataException($"Dolby Vision metadata states a depth of {value} bits above eight.");
  }

  private static int _ReadId(ref H265BitReader reader) {
    var id = (long)reader.ReadUnsignedExpGolomb();
    return id < 16 ? (int)id : throw new InvalidDataException($"Dolby Vision metadata states the number {id}; 15 is the highest.");
  }

  private static DolbyVisionMapping _ReadMapping(ref H265BitReader reader, int? fraction, int baseDepth, int residualDepth) {
    reader.ReadUnsignedExpGolomb(); // colour space
    reader.ReadUnsignedExpGolomb(); // chroma format

    var pivots = new int[3][];
    for (var component = 0; component < 3; ++component) {
      var pieces = (long)reader.ReadUnsignedExpGolomb() + 1;
      if (pieces > _MAX_PIECES)
        throw new InvalidDataException($"A Dolby Vision curve has {pieces} pieces; {_MAX_PIECES} are the most.");

      var curve = pivots[component] = new int[pieces + 1];
      var pivot = 0;
      for (var i = 0; i < curve.Length; ++i)
        curve[i] = pivot += reader.ReadBits(baseDepth);
    }

    if (residualDepth > 0) {
      var method = reader.ReadBits(3);
      if (method != 0)
        throw new NotSupportedException($"A Dolby Vision residual quantised by method {method} is not described anywhere.");
      reader.Skip(2 * baseDepth); // its pivots, which span all codes
    }

    if (reader.ReadUnsignedExpGolomb() != 0 | reader.ReadUnsignedExpGolomb() != 0)
      throw new NotSupportedException("Dolby Vision metadata that divides a picture into parts is not described anywhere.");

    var curves = new DolbyVisionCurve[3];
    for (var component = 0; component < 3; ++component) {
      var pieces = new DolbyVisionPiece[pivots[component].Length - 1];
      for (var i = 0; i < pieces.Length; ++i)
        pieces[i] = reader.ReadUnsignedExpGolomb() switch {
          0 => _ReadPolynomial(ref reader, fraction),
          1 => _ReadRegression(ref reader, fraction),
          var other => throw new InvalidDataException($"A Dolby Vision curve is of unknown kind {other}."),
        };
      curves[component] = new(pivots[component], pieces);
    }

    if (residualDepth == 0)
      return new(curves, null);

    var residuals = new DolbyVisionResidual[3];
    for (var component = 0; component < 3; ++component)
      residuals[component] = new(
        reader.ReadBits(residualDepth), _ReadUnsigned(ref reader, fraction), _ReadUnsigned(ref reader, fraction), _ReadUnsigned(ref reader, fraction));
    return new(curves, residuals);
  }

  private static DolbyVisionPiece _ReadPolynomial(ref H265BitReader reader, int? fraction) {
    var order = reader.ReadUnsignedExpGolomb() + 1;
    if (order > 2)
      throw new InvalidDataException($"A Dolby Vision curve is a polynomial of order {order}; 2 is the highest.");
    if (order == 1 && reader.ReadFlag())
      throw new NotSupportedException("A Dolby Vision curve given by its end points is not described anywhere.");

    var factors = new double[3];
    for (var i = 0; i <= order; ++i)
      factors[i] = _ReadSigned(ref reader, fraction);
    return new(factors, 0, []);
  }

  private static DolbyVisionPiece _ReadRegression(ref H265BitReader reader, int? fraction) {
    var order = reader.ReadBits(2) + 1;
    if (order > 3)
      throw new InvalidDataException("A Dolby Vision curve is a regression of order 4; 3 is the highest.");

    var constant = _ReadSigned(ref reader, fraction);
    var factors = new double[order][];
    for (var i = 0; i < order; ++i) {
      factors[i] = new double[7];
      for (var j = 0; j < 7; ++j)
        factors[i][j] = _ReadSigned(ref reader, fraction);
    }

    return new(null, constant, factors);
  }

  private DolbyVisionColour _ReadColour(ref H265BitReader reader, bool isCompressed, int oneOffset) {
    var affected = _ReadId(ref reader);
    var current = _ReadId(ref reader);
    if (affected != current)
      throw new NotSupportedException($"Dolby Vision metadata {current} that changes the metadata {affected} is not described anywhere.");

    reader.ReadUnsignedExpGolomb(); // whether a scene begins
    if (isCompressed)
      return this._colour ?? throw new InvalidDataException("Compressed Dolby Vision metadata comes before any complete one.");

    var toNonlinear = _ReadMatrix(ref reader, 1 << 13);
    var offsets = new double[3];
    for (var i = 0; i < 3; ++i)
      offsets[i] = reader.ReadBitsLong(32) / (double)oneOffset;
    var toCone = _ReadMatrix(ref reader, 1 << 14);

    reader.Skip(16 * 3 + 32 + 5 + 2 * 3); // transfer curve, depth, colour space, chroma format and range of the signal
    var minimum = reader.ReadBits(12);
    var maximum = reader.ReadBits(12);
    reader.Skip(10); // diagonal of the mastering display
    return this._colour = new(toNonlinear, offsets, toCone, minimum, maximum);
  }

  private static double[] _ReadMatrix(ref H265BitReader reader, int one) {
    var result = new double[9];
    for (var i = 0; i < 9; ++i)
      result[i] = (short)reader.ReadBits(16) / (double)one;
    return result;
  }

  /// <summary>Reads a coefficient: a whole part and a fraction beside it, or a float.</summary>
  private static double _ReadSigned(ref H265BitReader reader, int? fraction)
    => fraction is { } bits ? reader.ReadSignedExpGolomb() + _ReadFraction(ref reader, bits) : _ReadFloat(ref reader);

  private static double _ReadUnsigned(ref H265BitReader reader, int? fraction)
    => fraction is { } bits ? reader.ReadUnsignedExpGolomb() + _ReadFraction(ref reader, bits) : _ReadFloat(ref reader);

  private static double _ReadFraction(ref H265BitReader reader, int bits) => reader.ReadBitsLong(bits) / (double)(1L << bits);

  private static double _ReadFloat(ref H265BitReader reader) {
    var value = BitConverter.Int32BitsToSingle(reader.ReadBits(32));
    return float.IsFinite(value) ? value : throw new InvalidDataException("A Dolby Vision coefficient is not a number.");
  }

  /// <summary>CRC-32 with the most significant bit first. Over data that ends with its own checksum it is zero.</summary>
  private static uint _Crc(ReadOnlySpan<byte> data) {
    var crc = uint.MaxValue;
    foreach (var value in data)
      crc = (crc << 8) ^ _CrcTable[(crc >> 24) ^ value];
    return crc;
  }

  private static uint[] _BuildCrcTable() {
    var table = new uint[256];
    for (var i = 0u; i < 256; ++i) {
      var value = i << 24;
      for (var bit = 0; bit < 8; ++bit)
        value = (value << 1) ^ ((value & 0x80000000) != 0 ? 0x04C11DB7u : 0);
      table[i] = value;
    }

    return table;
  }
}

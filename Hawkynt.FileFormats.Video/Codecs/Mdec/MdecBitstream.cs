using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Mdec;

/// <summary>Which of the bitstreams made for the PlayStation's motion decoder a picture is written in.</summary>
internal enum MdecVariant {

  /// <summary>Version 0, <i>Serial Experiments Lain</i>: its own codewords, one quantiser scale for luma and one for chroma.</summary>
  Lain,

  /// <summary>Versions 1 and 2: every DC coefficient in ten bits.</summary>
  Version2,

  /// <summary>Version 3: every DC coefficient as a difference to the one before it.</summary>
  Version3,

  /// <summary>IKI: quantiser scale and DC coefficient of every block packed in front of the bitstream.</summary>
  Iki,
}

/// <summary>What the header of a picture states.</summary>
internal readonly record struct MdecHeader(MdecVariant Variant, int LumaScale, int ChromaScale, int DataOffset);

/// <summary>Takes a coded picture apart into the blocks the motion decoder is fed with; see <c>SPEC.md</c>.</summary>
internal ref struct MdecBitstream {

  internal const ushort Marker = 0x3800;
  internal const int HeaderLength = 8;
  internal const int BlocksPerMacroblock = 6;

  private const int _CAMERA_LENGTH = 40;
  private const int _IKI_HEADER_LENGTH = 10;

  private readonly MdecHeader _header;
  private readonly int[] _codes;
  private readonly byte[]? _starts;
  private MdecBitReader _reader;
  private int _block;
  private int _lastY, _lastCb, _lastCr;

  internal MdecBitstream(ReadOnlySpan<byte> packet, int width, int height) {
    packet = _WithoutCamera(packet);
    this._header = ReadHeader(packet, width, height);
    this._codes = this._header.Variant == MdecVariant.Lain ? MdecTables.LainCodes : MdecTables.Codes;

    var blocks = checked((width + 15) / 16 * ((height + 15) / 16) * BlocksPerMacroblock);
    var body = packet[this._header.DataOffset..];
    // The shortest block is IKI's, which is an end code of two bits.
    if (body.Length * 8L < blocks * 2L)
      throw new InvalidDataException($"An MDEC picture of {width}x{height} cannot fit into {packet.Length} bytes.");
    if (this._header.Variant == MdecVariant.Iki)
      this._starts = _UnpackIki(packet[_IKI_HEADER_LENGTH..this._header.DataOffset], blocks * 2);
    this._reader = MdecBitReader.Open(body, this._header.Variant != MdecVariant.Lain);
  }

  /// <summary>Reads the header of a picture and tells the variants apart.</summary>
  internal static MdecHeader ReadHeader(ReadOnlySpan<byte> packet, int width, int height) {
    if (packet.Length < HeaderLength)
      throw new InvalidDataException($"An MDEC picture is at least {HeaderLength} bytes; this one is {packet.Length}.");

    var marker = BinaryPrimitives.ReadUInt16LittleEndian(packet[2..]);
    var scale = BinaryPrimitives.ReadUInt16LittleEndian(packet[4..]);
    var version = BinaryPrimitives.ReadUInt16LittleEndian(packet[6..]);

    if (marker == Marker && scale == width && version == height && packet.Length >= _IKI_HEADER_LENGTH) {
      var packed = BinaryPrimitives.ReadUInt16LittleEndian(packet[8..]);
      if (_IKI_HEADER_LENGTH + packed > packet.Length)
        throw new InvalidDataException($"An IKI picture states {packed} bytes of block starts and holds {packet.Length} bytes.");
      return new(MdecVariant.Iki, 0, 0, _IKI_HEADER_LENGTH + packed);
    }

    // Lain's last film has the number of the picture where the marker is.
    if (version == 0 && packet[0] is > 0 and < 64 && packet[1] is > 0 and < 64)
      return new(MdecVariant.Lain, packet[0], packet[1], HeaderLength);

    if (marker != Marker)
      throw new InvalidDataException($"An MDEC picture states 0x{Marker:X4} in its second word; this one states 0x{marker:X4}.");
    if (version is < 1 or > 3)
      throw new NotSupportedException($"MDEC bitstream version {version} is not known.");
    if (scale > 63)
      throw new InvalidDataException($"An MDEC picture states a quantiser scale of {scale}, above 63.");
    return new(version == 3 ? MdecVariant.Version3 : MdecVariant.Version2, scale, scale, HeaderLength);
  }

  /// <summary>Some films of <i>Final Fantasy VII</i> have forty bytes in front of every picture, which are not part of it.</summary>
  private static ReadOnlySpan<byte> _WithoutCamera(ReadOnlySpan<byte> packet)
    => packet.Length >= _CAMERA_LENGTH + HeaderLength
       && BinaryPrimitives.ReadUInt16LittleEndian(packet[2..]) != Marker
       && BinaryPrimitives.ReadUInt16LittleEndian(packet[(_CAMERA_LENGTH + 2)..]) == Marker
       && BinaryPrimitives.ReadUInt16LittleEndian(packet[(_CAMERA_LENGTH + 6)..]) is >= 1 and <= 3
      ? packet[_CAMERA_LENGTH..]
      : packet;

  /// <summary>Starts the next block: Cr, Cb, then the four of luma, macroblock after macroblock.</summary>
  /// <returns>The quantiser scale and the DC coefficient, ten bits and signed.</returns>
  internal (int Scale, int Dc) ReadStart() {
    var index = this._block++;
    if (this._starts is { } starts) {
      var start = (starts[index] << 8) | starts[starts.Length / 2 + index];
      return (start >> 10, start << 22 >> 22);
    }

    var component = index % BlocksPerMacroblock;
    var scale = component < 2 ? this._header.ChromaScale : this._header.LumaScale;
    if (this._header.Variant != MdecVariant.Version3)
      return (scale, this._reader.ReadSigned(10));

    return (scale, 4 * (component switch {
      0 => this._lastCr += this._ReadDifference(MdecTables.ChromaSizes),
      1 => this._lastCb += this._ReadDifference(MdecTables.ChromaSizes),
      _ => this._lastY += this._ReadDifference(MdecTables.LumaSizes),
    }));
  }

  /// <summary>Reads the next coefficient of a block; false at its end.</summary>
  /// <param name="run">How many zeros come before it.</param>
  /// <param name="level">Its value, which an escape may state as zero.</param>
  /// <param name="escaped">Whether it was written out and not as a codeword.</param>
  internal bool TryReadCoefficient(out int run, out int level, out bool escaped) {
    var entry = this._codes[this._reader.Peek(16)];
    this._reader.Skip((entry >> 16) & 0x1F);
    run = (entry >> 8) & 0xFF;
    level = entry & 0xFF;
    escaped = false;
    switch (entry & MdecTables.KindMask) {
      case MdecTables.Coefficient:
        if (this._reader.Read(1) != 0)
          level = -level;
        return true;
      case MdecTables.EndOfBlock:
        return false;
      case MdecTables.Escape:
        escaped = true;
        run = this._reader.Read(6);
        level = this._header.Variant == MdecVariant.Lain ? this._ReadLainLevel() : this._reader.ReadSigned(10);
        return true;
      default:
        throw new InvalidDataException("An MDEC picture holds a codeword that does not exist.");
    }
  }

  /// <summary>An escaped level as MPEG-1 writes it: eight bits, or sixteen where eight do not reach.</summary>
  private int _ReadLainLevel() => this._reader.ReadSigned(8) switch {
    0 => this._reader.Read(8),
    -128 => this._reader.Read(8) - 256,
    var level => level,
  };

  private int _ReadDifference(int[] sizes) {
    var entry = sizes[this._reader.Peek(16)];
    if (entry == 0)
      throw new InvalidDataException("An MDEC picture holds a DC codeword that does not exist.");
    this._reader.Skip((entry >> 16) & 0x1F);
    var size = entry & 0xFF;
    if (size == 0)
      return 0;
    var bits = this._reader.Read(size);
    return bits >> (size - 1) != 0 ? bits : bits - (1 << size) + 1;
  }

  /// <summary>Unpacks the block starts of an IKI picture: first all high bytes, then all low bytes.</summary>
  private static byte[] _UnpackIki(ReadOnlySpan<byte> packed, int length) {
    var output = new byte[length];
    var at = 0;
    var written = 0;
    while (written < length) {
      int flags = _Next(packed, ref at);
      for (var bit = 0; bit < 8 && written < length; ++bit, flags >>= 1) {
        if ((flags & 1) == 0) {
          output[written++] = _Next(packed, ref at);
          continue;
        }

        var count = _Next(packed, ref at) + 3;
        int distance = _Next(packed, ref at);
        if ((distance & 0x80) != 0)
          distance = ((distance & 0x7F) << 8) | _Next(packed, ref at);
        ++distance;
        if (distance > written)
          throw new InvalidDataException("An IKI picture copies block starts from in front of the first one.");
        for (; count > 0 && written < length; --count, ++written)
          output[written] = output[written - distance];
      }
    }

    return output;
  }

  private static byte _Next(ReadOnlySpan<byte> packed, ref int at)
    => at < packed.Length ? packed[at++] : throw new InvalidDataException("The block starts of an IKI picture end too early.");
}

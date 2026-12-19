using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Codecs.Pvw2;

/// <summary>What one plane's PIC2 header says about how that plane is coded.</summary>
/// <param name="Width">Coded plane width, before padding.</param>
/// <param name="Height">Coded plane height, before padding.</param>
/// <param name="Levels">Wavelet decomposition levels.</param>
/// <param name="Skipped">Finest levels whose detail bands are not coded.</param>
/// <param name="Quantiser">Quantiser used when a frame states none of its own.</param>
/// <param name="QuantiserPerFrame">Whether every plane record opens on its own 16-bit quantiser.</param>
/// <param name="MinimumStep">The smallest step size the header's codec version allows.</param>
internal sealed record Pvw2PlaneHeader(
  int Width, int Height, int Levels, int Skipped, int Quantiser, bool QuantiserPerFrame, float MinimumStep);

/// <summary>The stream-wide settings carried after the BITMAPINFOHEADER, with the three plane headers resolved.</summary>
internal sealed record Pvw2StreamHeader(
  int Width, int Height, int ChromaClass, int DeltaMethod, Pvw2PlaneHeader Luma, Pvw2PlaneHeader Blue, Pvw2PlaneHeader Red) {

  public int ChromaWidthFactor => Pvw2StreamFormat.WidthFactor(this.ChromaClass);
  public int ChromaHeightFactor => Pvw2StreamFormat.HeightFactor(this.ChromaClass);
}

/// <summary>
/// The PVW2 extradata: a settings record, the image geometry, a base PIC2 header for the luma plane and
/// header deltas for the two chroma planes, closed by a CRC-32 (<c>SPEC.md</c> section 4).
/// </summary>
internal static class Pvw2StreamFormat {

  /// <summary>The fixed part of the extradata, up to where the base header starts.</summary>
  public const int FixedLength = 0xAC;

  /// <summary>The largest picture side read or written here.</summary>
  public const int MaximumSide = 4096;

  private const int _MAXIMUM_LEVELS = 8;
  private const int _HEADER_VERSION = 4;
  private const int _CRC_LENGTH = 4;
  private const int _CHANNEL_RECORD = 26;
  private const int _CODEC_HEADER_FIXED = 14;
  private const uint _UNTIL_END = 0xFFFFFFFF;

  // Settings-record field offsets, relative to the start of the extradata.
  private const int _KEYFRAME_INTERVAL = 0x08;
  private const int _COLOUR_SPACE = 0x0C;
  private const int _SUBSAMPLING = 0x10;
  private const int _DELTA_METHOD = 0x14;
  private const int _IMAGE_WIDTH = 0x44;
  private const int _IMAGE_HEIGHT = 0x48;
  private const int _INPUT_DEPTH = 0x4C;
  private const int _VERSION = 0x50;
  private const int _BASE_LENGTH = 0x54;
  private const int _BASE_OFFSET = 0x58;
  private const int _BLUE_OFFSET = 0x5C;
  private const int _RED_OFFSET = 0x60;
  private const int _INPUT_FORMAT = 0x84;

  // Packet types of a PIC2 header.
  private const byte _PACKET_VERSION = 1;
  private const byte _PACKET_KIND = 5;
  private const byte _PACKET_CHANNELS = 0x22;
  private const byte _PACKET_GEOMETRY = 0x13;
  private const byte _PACKET_DATA = 6;

  private const int _ENCRYPTED_FLAG = 0x10;

  /// <summary>Horizontal chroma decimation for chroma class <paramref name="chromaClass"/>: 4:4:4, 4:2:2, 4:2:0, 4:1:0.</summary>
  public static int WidthFactor(int chromaClass) => chromaClass switch { 0 => 1, 1 => 2, 2 => 2, _ => 4 };

  /// <summary>Vertical chroma decimation for chroma class <paramref name="chromaClass"/>.</summary>
  public static int HeightFactor(int chromaClass) => chromaClass switch { 0 => 1, 1 => 1, 2 => 2, _ => 4 };

  /// <summary>Reads and checks the extradata that follows the 40-byte BITMAPINFOHEADER.</summary>
  public static Pvw2StreamHeader Parse(ReadOnlySpan<byte> extradata) {
    if (extradata.Length < FixedLength + _CRC_LENGTH)
      throw new InvalidDataException(
        $"PVW2 extradata holds {extradata.Length} bytes, fewer than the {FixedLength + _CRC_LENGTH} of its fixed part and CRC.");

    var declared = BinaryPrimitives.ReadUInt32LittleEndian(extradata);
    if (declared > (uint)(extradata.Length - 4) || declared + 4 < FixedLength + _CRC_LENGTH)
      throw new InvalidDataException(
        $"PVW2 extradata states {declared} bytes after its length field where {extradata.Length - 4} are present.");

    var data = extradata[..(int)(declared + 4)];
    if (Crc(data[4..]) != 0)
      throw new InvalidDataException("PVW2 extradata fails its CRC-32.");

    var version = _U32(data, _VERSION);
    if (version != _HEADER_VERSION)
      throw new NotSupportedException($"PVW2 extradata version {version} is not read; only version {_HEADER_VERSION} is.");

    var depth = _U32(data, _INPUT_DEPTH);
    var colourSpace = _U32(data, _COLOUR_SPACE);
    if (depth == 8)
      throw new NotSupportedException("PVW2 8-bit gray streams are not decoded.");
    if (colourSpace == 1)
      throw new NotSupportedException("PVW2 RGB mode (one three-channel wavelet image) is not decoded.");
    if (colourSpace != 3)
      throw new InvalidDataException($"PVW2 extradata states colour space {colourSpace}.");

    var subsampling = _U32(data, _SUBSAMPLING);
    if ((subsampling & 2) != 0)
      throw new NotSupportedException("PVW2 downsampled mode (planes coded at half size) is not decoded.");

    var deltaMethod = _U32(data, _DELTA_METHOD);
    if (deltaMethod > 2)
      throw new InvalidDataException($"PVW2 extradata states delta method {deltaMethod}.");

    var width = _U32(data, _IMAGE_WIDTH);
    var height = _U32(data, _IMAGE_HEIGHT);
    if (width is 0 or > MaximumSide || height is 0 or > MaximumSide)
      throw new NotSupportedException(
        $"PVW2 extradata states a picture of {width}x{height}; sides from 1 to {MaximumSide} are read.");

    var end = data.Length - _CRC_LENGTH;
    var baseLength = _U32(data, _BASE_LENGTH);
    var baseOffset = _U32(data, _BASE_OFFSET);
    var blueOffset = _U32(data, _BLUE_OFFSET);
    var redOffset = _U32(data, _RED_OFFSET);
    if (baseOffset < FixedLength || baseOffset > end || baseLength > end - baseOffset
        || blueOffset < FixedLength || redOffset < blueOffset || redOffset > end)
      throw new InvalidDataException("PVW2 extradata places its plane headers outside itself.");

    var baseHeader = data.Slice((int)baseOffset, (int)baseLength);
    var blueHeader = redOffset > blueOffset ? ApplyDelta(data[(int)blueOffset..(int)redOffset], baseHeader) : baseHeader.ToArray();
    var redHeader = end > redOffset ? ApplyDelta(data[(int)redOffset..end], baseHeader) : blueHeader;

    var chromaClass = (int)(subsampling >> 2 & 3);
    var luma = ParsePlaneHeader(baseHeader);
    var blue = ParsePlaneHeader(blueHeader);
    var red = ParsePlaneHeader(redHeader);
    var chromaWidth = ((int)width + WidthFactor(chromaClass) - 1) / WidthFactor(chromaClass);
    var chromaHeight = ((int)height + HeightFactor(chromaClass) - 1) / HeightFactor(chromaClass);
    if (luma.Width < width || luma.Height < height)
      throw new InvalidDataException($"PVW2 luma plane of {luma.Width}x{luma.Height} is smaller than its {width}x{height} picture.");
    foreach (var chroma in (ReadOnlySpan<Pvw2PlaneHeader>)[blue, red])
      if (chroma.Width < chromaWidth || chroma.Height < chromaHeight)
        throw new InvalidDataException(
          $"PVW2 chroma plane of {chroma.Width}x{chroma.Height} is smaller than the {chromaWidth}x{chromaHeight} its picture needs.");

    return new((int)width, (int)height, chromaClass, (int)deltaMethod, luma, blue, red);
  }

  /// <summary>Reads the parts of one plane's PIC2 header that decide its decoding, refusing what is not decoded here.</summary>
  public static Pvw2PlaneHeader ParsePlaneHeader(ReadOnlySpan<byte> header) {
    if (header.Length < 4 || !header[..4].SequenceEqual("PIC2"u8))
      throw new InvalidDataException("A PVW2 plane header does not open on \"PIC2\".");

    var position = 4;
    var sawKind = false;
    ReadOnlySpan<byte> payload = default;
    var found = false;
    while (position < header.Length) {
      if (header.Length - position < 5)
        throw new InvalidDataException("A PVW2 plane header ends inside a packet head.");

      var type = header[position];
      var length = BinaryPrimitives.ReadUInt32LittleEndian(header[(position + 1)..]);
      position += 5;
      ReadOnlySpan<byte> body;
      if (length == _UNTIL_END)
        body = header[position..];
      else if (length > (uint)(header.Length - position))
        throw new InvalidDataException($"A PVW2 header packet of type {type} runs past its header.");
      else
        body = header.Slice(position, (int)length);

      switch (type) {
        case _PACKET_VERSION when body.Length >= 4:
          if ((BinaryPrimitives.ReadUInt16LittleEndian(body[2..]) & _ENCRYPTED_FLAG) != 0)
            throw new NotSupportedException("PVW2 encrypted planes are not decoded.");
          break;
        case _PACKET_KIND:
          sawKind = body.Length >= 4 && body[..4].SequenceEqual("WAVE"u8);
          break;
        case _PACKET_DATA:
          payload = body;
          found = true;
          break;
      }

      if (length == _UNTIL_END || found)
        break;
      position += (int)length;
    }

    if (!sawKind || !found)
      throw new InvalidDataException("A PVW2 plane header lacks its wavelet tag or its data packet.");
    if (payload.Length < 1)
      throw new InvalidDataException("A PVW2 plane header's data packet is empty.");

    var lead = payload[0];
    var codecLength = lead & 0x7F;
    if (codecLength < _CODEC_HEADER_FIXED + _CHANNEL_RECORD || codecLength > payload.Length - 1)
      throw new InvalidDataException($"A PVW2 codec header of {codecLength} bytes does not fit its plane header.");

    var codec = payload.Slice(1, codecLength);
    if (codec[0] != 0xD1 || codec[1] != 0x51)
      throw new InvalidDataException("A PVW2 codec header does not open on its D1 51 signature.");

    int major = codec[2], minor = codec[3];
    if (major < 25)
      throw new NotSupportedException($"PVW2 codec version {major}.{minor} (before 25) is not decoded.");

    var mode = codec[6];
    if (mode == 1)
      throw new NotSupportedException("PVW2 RGB mode (three channels in one wavelet image) is not decoded.");
    if (mode is not (0 or 5))
      throw new NotSupportedException($"PVW2 output mode {mode} (16-bit samples) is not decoded.");

    var width = BinaryPrimitives.ReadUInt16LittleEndian(codec[8..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(codec[10..]);
    if (width is 0 or > MaximumSide || height is 0 or > MaximumSide)
      throw new NotSupportedException($"A PVW2 plane of {width}x{height} is outside the 1 to {MaximumSide} sides read here.");

    var channel = codec.Slice(_CODEC_HEADER_FIXED, _CHANNEL_RECORD);
    int skipped = channel[0], levels = channel[1];
    if (levels is 0 or > _MAXIMUM_LEVELS || skipped > levels)
      throw new InvalidDataException($"A PVW2 plane states {levels} levels with {skipped} skipped.");

    if (_Name(channel.Slice(8, 5)).Length != 0)
      throw new NotSupportedException($"PVW2 band weighting table \"{_Name(channel.Slice(8, 5))}\" is not decoded.");

    var horizontal = _Name(channel.Slice(14, 6));
    var vertical = _Name(channel.Slice(20, 6));
    foreach (var filter in (ReadOnlySpan<string>)[horizontal, vertical])
      if (!filter.Equals("b09", StringComparison.OrdinalIgnoreCase))
        throw new NotSupportedException($"PVW2 wavelet filter \"{filter}\" is not decoded; only b09 is.");

    var quantiser = BinaryPrimitives.ReadUInt16LittleEndian(channel[4..]);
    var minimumStep = major > 27 || major == 27 && minor >= 104 ? 0.125f : 1f;
    return new(width, height, levels, skipped, quantiser, (lead & 0x80) != 0, minimumStep);
  }

  /// <summary>Rebuilds a plane header from its delta against <paramref name="baseHeader"/> (<c>SPEC.md</c> section 4.1).</summary>
  public static byte[] ApplyDelta(ReadOnlySpan<byte> delta, ReadOnlySpan<byte> baseHeader) {
    if (delta.Length == 0 || delta[0] != 0)
      return delta.ToArray();

    var output = new List<byte>(baseHeader.Length);
    var from = 0;
    for (var i = 1; i < delta.Length;) {
      var control = delta[i++];
      var copy = control & 63;
      var literal = control >> 6;
      if (copy > baseHeader.Length - from || literal > delta.Length - i)
        throw new InvalidDataException("A PVW2 header delta reaches past its base header or its own end.");

      _Append(output, baseHeader.Slice(from, copy));
      _Append(output, delta.Slice(i, literal));
      i += literal;
      from = Math.Min(baseHeader.Length, from + copy + literal);
    }

    _Append(output, baseHeader[from..]);
    return [.. output];
  }

  /// <summary>
  /// A delta of <paramref name="header"/> against <paramref name="baseHeader"/>, both the same length: copy runs
  /// of up to 63 bytes, each followed by up to three literal bytes.
  /// </summary>
  public static byte[] MakeDelta(ReadOnlySpan<byte> header, ReadOnlySpan<byte> baseHeader) {
    if (header.Length != baseHeader.Length)
      throw new ArgumentException("A PVW2 header delta needs headers of equal length.", nameof(header));

    var last = header.Length - 1;
    while (last >= 0 && header[last] == baseHeader[last])
      --last;

    var output = new List<byte> { 0 };
    for (var i = 0; i <= last;) {
      var copy = 0;
      while (copy < 63 && i + copy <= last && header[i + copy] == baseHeader[i + copy])
        ++copy;
      var literal = Math.Min(3, last - (i + copy) + 1);
      output.Add((byte)(copy | literal << 6));
      _Append(output, header.Slice(i + copy, literal));
      i += copy + literal;
    }

    return [.. output];
  }

  /// <summary>CRC-32 with generator 0x04C11DB7, most significant bit first, initial value all ones, no final inversion.</summary>
  public static uint Crc(ReadOnlySpan<byte> data) {
    var crc = 0xFFFFFFFFu;
    foreach (var value in data) {
      crc ^= (uint)value << 24;
      for (var bit = 0; bit < 8; ++bit)
        crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
    }

    return crc;
  }

  /// <summary>
  /// Builds the extradata of a key-frame-only stream: a <paramref name="width"/> x <paramref name="height"/>
  /// picture coded at <paramref name="quality"/> (1 to 10) with chroma class <paramref name="chromaClass"/>.
  /// </summary>
  public static byte[] Build(int width, int height, int quality, int chromaClass, int lumaQuantiser, int chromaQuantiser,
    int chromaTable, out (int Width, int Height, int Levels, int Skipped)[] planes) {
    var chromaWidth = (width + WidthFactor(chromaClass) - 1) / WidthFactor(chromaClass);
    var chromaHeight = (height + HeightFactor(chromaClass) - 1) / HeightFactor(chromaClass);
    var chromaSkipped = chromaClass == 0 ? 1 : 0;
    planes = [
      (width, height, EncoderLevels(width, height), 0),
      (chromaWidth, chromaHeight, EncoderLevels(chromaWidth, chromaHeight), chromaSkipped),
      (chromaWidth, chromaHeight, EncoderLevels(chromaWidth, chromaHeight), chromaSkipped),
    ];

    var lumaHeader = _PlaneHeader(width, height, planes[0].Levels, 0, lumaQuantiser);
    var chromaHeader = _PlaneHeader(chromaWidth, chromaHeight, planes[1].Levels, chromaSkipped, chromaQuantiser);
    var chromaDelta = MakeDelta(chromaHeader, lumaHeader);

    var total = FixedLength + lumaHeader.Length + chromaDelta.Length + _CRC_LENGTH;
    var data = new byte[total];
    var span = data.AsSpan();
    BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)(total - 4));

    // Settings record: key frames only, YUV with the chroma class given, no delta coding, filter b09.
    BinaryPrimitives.WriteUInt32LittleEndian(span[_KEYFRAME_INTERVAL..], 1);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_COLOUR_SPACE..], 3);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_SUBSAMPLING..], (uint)(chromaClass << 2));
    BinaryPrimitives.WriteUInt32LittleEndian(span[_DELTA_METHOD..], 0);
    "b09"u8.CopyTo(span[0x18..]);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x28..], (uint)quality);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x2C..], 0);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x30..], 5);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x34..], (uint)lumaQuantiser);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x38..], chromaTable < 2 ? 2u : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x3C..], 5);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x40..], (uint)chromaQuantiser);

    BinaryPrimitives.WriteUInt32LittleEndian(span[_IMAGE_WIDTH..], (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_IMAGE_HEIGHT..], (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_INPUT_DEPTH..], 24);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_VERSION..], _HEADER_VERSION);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_BASE_LENGTH..], (uint)lumaHeader.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_BASE_OFFSET..], FixedLength);
    BinaryPrimitives.WriteUInt32LittleEndian(span[_BLUE_OFFSET..], (uint)(FixedLength + lumaHeader.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(span[_RED_OFFSET..], (uint)(FixedLength + lumaHeader.Length + chromaDelta.Length));

    // The encoder's own input format: 24-bit bottom-up RGB, rows padded to four bytes.
    var input = span[_INPUT_FORMAT..];
    BinaryPrimitives.WriteUInt32LittleEndian(input, 40);
    BinaryPrimitives.WriteInt32LittleEndian(input[4..], width);
    BinaryPrimitives.WriteInt32LittleEndian(input[8..], height);
    BinaryPrimitives.WriteUInt16LittleEndian(input[12..], 1);
    BinaryPrimitives.WriteUInt16LittleEndian(input[14..], 24);
    BinaryPrimitives.WriteUInt32LittleEndian(input[20..], (uint)(((width * 3 + 3) & ~3) * height));

    lumaHeader.CopyTo(span[FixedLength..]);
    chromaDelta.CopyTo(span[(FixedLength + lumaHeader.Length)..]);
    BinaryPrimitives.WriteUInt32BigEndian(span[^_CRC_LENGTH..], Crc(span[4..^_CRC_LENGTH]));
    return data;
  }

  /// <summary>The level count the vendor encoder picks for a plane, from its shorter side.</summary>
  public static int EncoderLevels(int width, int height) => Math.Min(width, height) switch {
    < 8 => 1,
    < 64 => 2,
    < 128 => 3,
    _ => 4,
  };

  /// <summary>A one-channel PIC2 header for a plane coded with filter b09 and a per-frame quantiser.</summary>
  private static byte[] _PlaneHeader(int width, int height, int levels, int skipped, int quantiser) {
    var header = new List<byte>(128);
    _Append(header, "PIC2"u8);

    Span<byte> version = stackalloc byte[8];
    version.Clear();
    BinaryPrimitives.WriteUInt16LittleEndian(version, 100);
    _Packet(header, _PACKET_VERSION, version);

    Span<byte> kind = stackalloc byte[8];
    kind.Clear();
    "WAVE"u8.CopyTo(kind);
    BinaryPrimitives.WriteUInt16LittleEndian(kind[4..], 0x6E);
    _Packet(header, _PACKET_KIND, kind);

    Span<byte> channels = stackalloc byte[36];
    channels.Clear();
    var record = channels[8..];
    BinaryPrimitives.WriteUInt16LittleEndian(record, (ushort)quantiser);
    "b09"u8.CopyTo(record[2..]);
    "b09"u8.CopyTo(record[11..]);
    record[20] = (byte)skipped;
    record[21] = (byte)levels;
    _Packet(header, _PACKET_CHANNELS, channels);

    Span<byte> geometry = stackalloc byte[16];
    geometry.Clear();
    geometry[4] = 2;
    geometry[5] = 8;
    BinaryPrimitives.WriteUInt16LittleEndian(geometry[6..], (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(geometry[8..], (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(geometry[10..], (ushort)((width + 3) & ~3));
    _Packet(header, _PACKET_GEOMETRY, geometry);

    header.Add(_PACKET_DATA);
    _Append(header, [0xFF, 0xFF, 0xFF, 0xFF]);
    const int codecLength = _CODEC_HEADER_FIXED + _CHANNEL_RECORD;
    header.Add(0x80 | codecLength);

    Span<byte> codec = stackalloc byte[codecLength];
    codec.Clear();
    codec[0] = 0xD1;
    codec[1] = 0x51;
    codec[2] = 27;
    codec[3] = 104;
    BinaryPrimitives.WriteUInt16LittleEndian(codec[4..], codecLength);
    codec[6] = 5;
    BinaryPrimitives.WriteUInt16LittleEndian(codec[8..], (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(codec[10..], (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(codec[12..], (ushort)width);
    var channel = codec[_CODEC_HEADER_FIXED..];
    channel[0] = (byte)skipped;
    channel[1] = (byte)levels;
    BinaryPrimitives.WriteUInt16LittleEndian(channel[4..], (ushort)quantiser);
    BinaryPrimitives.WriteUInt16LittleEndian(channel[6..], (ushort)quantiser);
    "b09"u8.CopyTo(channel[14..]);
    "b09"u8.CopyTo(channel[20..]);
    _Append(header, codec);
    return [.. header];
  }

  private static void _Packet(List<byte> header, byte type, ReadOnlySpan<byte> body) {
    header.Add(type);
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)body.Length);
    _Append(header, length);
    _Append(header, body);
  }

  private static void _Append(List<byte> list, ReadOnlySpan<byte> bytes) {
    foreach (var value in bytes)
      list.Add(value);
  }

  private static string _Name(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? field : field[..end]);
  }

  private static uint _U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}

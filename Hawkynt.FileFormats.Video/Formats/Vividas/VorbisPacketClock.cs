using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Vividas;

/// <summary>Works out how many samples each Vorbis audio packet adds, from the identification and setup headers.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/vorbis_parser.c (LGPL-2.1-or-later): the two block sizes come from the
/// identification header, the per-mode block flags are found by reading the setup header backwards
/// from its framing bit, and a packet lasts a quarter of its own block size plus its predecessor's. A
/// header packet (odd first byte) lasts nothing. See THIRD-PARTY-NOTICE.FFmpeg-Vividas.txt.
/// </remarks>
internal sealed class VorbisPacketClock {

  private readonly int[] _blockSize = new int[2];
  private readonly bool[] _modeLong = new bool[64];
  private readonly int _modeCount;
  private readonly int _modeMask;
  private readonly int _previousMask;
  private int _previousBlockSize;

  private VorbisPacketClock(ReadOnlySpan<byte> identification, ReadOnlySpan<byte> setup) {
    if (identification.Length < 30 || identification[0] != 1 || !identification.Slice(1, 6).SequenceEqual("vorbis"u8)
        || (identification[29] & 1) == 0)
      throw new InvalidDataException("The Vorbis identification header is malformed.");

    this._blockSize[0] = 1 << (identification[28] & 0x0F);
    this._blockSize[1] = 1 << (identification[28] >> 4);

    if (setup.Length < 7 || setup[0] != 5 || !setup.Slice(1, 6).SequenceEqual("vorbis"u8))
      throw new InvalidDataException("The Vorbis setup header is malformed.");

    // Read the setup header backwards: the last bit written is the framing bit, and before it, in
    // reverse, every mode's 40 bits (window, transform, mapping) and its block flag.
    var reversed = new byte[setup.Length];
    for (var i = 0; i < setup.Length; ++i)
      reversed[i] = setup[setup.Length - 1 - i];

    var bits = new _ReverseBits(reversed);
    var framing = 0;
    while (bits.Left > 97)
      if (bits.Read(1) != 0) {
        framing = bits.Position;
        break;
      }

    if (framing == 0)
      throw new InvalidDataException("The Vorbis setup header has no framing bit.");

    var modeCount = 0;
    var lastModeCount = 0;
    while (bits.Left >= 97) {
      if (bits.Read(8) > 63 || bits.Read(16) != 0 || bits.Read(16) != 0)
        break;
      bits.Skip(1);
      if (++modeCount > 64)
        break;
      var probe = bits;
      if (probe.Read(6) + 1 == modeCount)
        lastModeCount = modeCount;
    }

    if (lastModeCount == 0)
      throw new InvalidDataException("The Vorbis setup header's mode list could not be found.");

    this._modeCount = lastModeCount;
    var modeBits = 0;
    while ((1 << modeBits) < lastModeCount)
      ++modeBits;
    this._modeMask = ((1 << modeBits) - 1) << 1;
    this._previousMask = (this._modeMask | 1) + 1;

    bits = new(reversed);
    bits.Skip(framing);
    for (var i = lastModeCount - 1; i >= 0; --i) {
      bits.Skip(40);
      this._modeLong[i] = bits.Read(1) != 0;
    }

    this._previousBlockSize = this._blockSize[this._modeLong[0] ? 1 : 0];
  }

  /// <summary>A clock for the stream whose headers are packed in <paramref name="laced"/> (Xiph lacing, as Matroska and Ogg here state them).</summary>
  public static VorbisPacketClock FromLacedHeaders(ReadOnlySpan<byte> laced) {
    var headers = SplitLaced(laced);
    if (headers.Count != 3)
      throw new InvalidDataException($"Vorbis needs three header packets; the codec private data holds {headers.Count}.");
    return new(laced.Slice(headers[0].Offset, headers[0].Length), laced.Slice(headers[2].Offset, headers[2].Length));
  }

  /// <summary>A clock from separately held identification and setup headers.</summary>
  public static VorbisPacketClock FromHeaders(ReadOnlySpan<byte> identification, ReadOnlySpan<byte> setup) => new(identification, setup);

  /// <summary>The samples <paramref name="packet"/> adds; zero for a header packet.</summary>
  public int Samples(ReadOnlySpan<byte> packet) {
    if (packet.IsEmpty || (packet[0] & 1) != 0)
      return 0;

    var mode = this._modeCount == 1 ? 0 : (packet[0] & this._modeMask) >> 1;
    if (mode >= this._modeCount)
      throw new InvalidDataException($"A Vorbis packet names mode {mode} of {this._modeCount}.");

    var previous = this._previousBlockSize;
    if (this._modeLong[mode])
      previous = this._blockSize[(packet[0] & this._previousMask) != 0 ? 1 : 0];

    var current = this._blockSize[this._modeLong[mode] ? 1 : 0];
    this._previousBlockSize = current;
    return (previous + current) >> 2;
  }

  /// <summary>The (offset, length) of each packet in a Xiph-laced block: a count less one, the lengths of all
  /// but the last as runs of 255 plus a remainder, then the packets end to end.</summary>
  public static List<(int Offset, int Length)> SplitLaced(ReadOnlySpan<byte> laced) {
    if (laced.IsEmpty)
      throw new InvalidDataException("The Xiph-laced block is empty.");

    var count = laced[0] + 1;
    var at = 1;
    var lengths = new List<int>(count);
    for (var i = 0; i < count - 1; ++i) {
      var length = 0;
      while (true) {
        if (at >= laced.Length)
          throw new InvalidDataException("The Xiph lacing runs past the end of its block.");
        var b = laced[at++];
        length += b;
        if (b != 255)
          break;
      }
      lengths.Add(length);
    }

    var result = new List<(int, int)>(count);
    foreach (var length in lengths) {
      if (length > laced.Length - at)
        throw new InvalidDataException("A Xiph-laced packet runs past the end of its block.");
      result.Add((at, length));
      at += length;
    }

    result.Add((at, laced.Length - at));
    return result;
  }

  /// <summary>Packs packets with Xiph lacing.</summary>
  public static byte[] Lace(IReadOnlyList<ReadOnlyMemory<byte>> packets) {
    if (packets.Count is 0 or > 256)
      throw new InvalidDataException($"Xiph lacing packs 1 to 256 packets; {packets.Count} were given.");

    var output = new List<byte> { (byte)(packets.Count - 1) };
    for (var i = 0; i < packets.Count - 1; ++i) {
      var length = packets[i].Length;
      for (; length >= 255; length -= 255)
        output.Add(255);
      output.Add((byte)length);
    }

    foreach (var packet in packets)
      output.AddRange(packet.ToArray());
    return [.. output];
  }

  /// <summary>Reads bits most-significant first out of a byte array (the reversed setup header).</summary>
  private struct _ReverseBits(byte[] data) {
    private readonly byte[] _data = data;
    public int Position { get; private set; }
    public readonly int Left => this._data.Length * 8 - this.Position;

    public int Read(int count) {
      var value = 0;
      for (var i = 0; i < count; ++i) {
        var bit = this.Position < this._data.Length * 8 ? (this._data[this.Position >> 3] >> (7 - (this.Position & 7))) & 1 : 0;
        value = (value << 1) | bit;
        ++this.Position;
      }

      return value;
    }

    public void Skip(int count) => this.Position += count;
  }
}

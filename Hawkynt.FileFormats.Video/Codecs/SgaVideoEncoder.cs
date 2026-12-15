using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes lossless LZSS C6 or raw C1 pictures in Digital Pictures SGA's representable indexed color space.</summary>
/// <remarks>The LZSS word format and literal tail are defined by FFmpeg's decoder; independent execution is pending.</remarks>
[VerifiedBy] // No external tool has yet verified this encoder's output.
public sealed class SgaVideoEncoder : IVideoCodecEncoder<SgaVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private SgaVideoEncoder(MediaStreamInfo stream) => this._stream = stream;

  public static string CodecName => SgaVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("SGA ");
  public static bool Accepts(MediaStreamInfo stream) => SgaVideoDecoder.Accepts(stream);

  public static SgaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("SGA encodes only eight-bit indexed video.");
    if (stream.Width is < 8 or > 2040 || stream.Height is < 8 or > 2040
      || stream.Width % 8 != 0 || stream.Height % 8 != 0)
      throw new NotSupportedException("SGA dimensions must be whole 8x8 tiles, at most 255 tiles on each axis.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
    CodecId = "sga_video", Width = this._stream.Width, Height = this._stream.Height, BitsPerPixel = 8,
    TimeBase = this._stream.TimeBase, FrameRate = this._stream.FrameRate,
    DeclaredFrameCount = this._stream.DeclaredFrameCount, Language = this._stream.Language, Name = this._stream.Name,
  };

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("SGA picture geometry or pixel buffer is invalid.");
    if (frame.Format != PixelFormat.Indexed8 || frame.PaletteCount is < 1 or > 256 || frame.HasAlpha
      || frame.Palette == null || frame.Palette.Length < frame.PaletteCount * 3)
      throw new NotSupportedException("SGA needs Indexed8 pictures with up to 64 opaque palette entries (or a black, unused padding tail).");

    var palette = frame.Palette;
    var paletteCount = Math.Min(64, frame.PaletteCount);
    for (var i = paletteCount * 3; i < frame.PaletteCount * 3; ++i)
      if (palette[i] != 0)
        throw new NotSupportedException("SGA palette entries above index 63 must be unused black padding.");
    const int banks = 4; // Every keyframe replaces the whole hardware palette.
    var cells = width / 8 * (height / 8);
    const int bankBits = 2;
    var mapLength = (cells * bankBits + 7) / 8;
    var tiles = new byte[cells * 32];
    var tileBanks = new byte[cells];
    var packedPalette = new byte[banks * 18];

    for (var index = 0; index < paletteCount; ++index)
      for (var channel = 0; channel < 3; ++channel) {
        var value = palette[index * 3 + channel];
        if (value % 36 != 0 || value > 252)
          throw new NotSupportedException("SGA palette channels must be exact multiples of 36 (0 through 252).");
        for (var bit = 0; bit < 3; ++bit)
          if (((value / 36) & (1 << bit)) != 0)
            _SetBit(packedPalette.AsSpan(index / 16 * 18, 18), (channel * 3 + bit) * 16 + 15 - index % 16);
      }

    for (var cell = 0; cell < cells; ++cell) {
      var origin = cell / (width / 8) * 8 * width + cell % (width / 8) * 8;
      var bank = frame.PixelData[origin] / 16;
      tileBanks[cell] = (byte)bank;
      for (var y = 0; y < 8; ++y)
        for (var x = 0; x < 8; ++x) {
          var index = frame.PixelData[origin + y * width + x];
          if (index >= paletteCount || index / 16 != bank)
            throw new NotSupportedException("SGA each tile must use a single palette bank and defined indices.");
          tiles[cell * 32 + y * 4 + x / 2] |= (byte)((index & 15) << ((x & 1) == 0 ? 4 : 0));
        }
    }

    var payloadLength = (tiles.Length + packedPalette.Length + mapLength + 1) & ~1;
    byte[] data;
    if (12 + payloadLength - 4 <= ushort.MaxValue) {
      var raw = new byte[payloadLength];
      tiles.CopyTo(raw, 0);
      packedPalette.CopyTo(raw, tiles.Length);
      var map = raw.AsSpan(tiles.Length + packedPalette.Length, mapLength);
      for (var cell = 0; cell < cells; ++cell)
        for (var bit = 0; bit < bankBits; ++bit)
          if ((tileBanks[cell] & (1 << (bankBits - 1 - bit))) != 0)
            _SetBit(map, cell * bankBits + bit);

      var compressed = payloadLength <= 65536 - 12 ? _Compress(raw) : null;
      var useCompressed = compressed != null && compressed.Length < raw.Length;
      var payload = useCompressed ? compressed! : raw;
      data = new byte[12 + payload.Length];
      data[0] = useCompressed ? (byte)0xC6 : (byte)0xC1;
      data[8] = 4;
      payload.CopyTo(data, 12);
    } else
      data = _EncodeMapped(tiles, tileBanks, packedPalette);

    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)(data.Length - 4));
    data[9] = (byte)banks;
    data[10] = (byte)(width / 8);
    data[11] = (byte)(height / 8);

    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static byte[]? _Compress(ReadOnlySpan<byte> raw) {
    // Latest matching two-byte prefix, bounded to the 13-bit byte displacement.
    // A reference costs a word, so only use it for four or more bytes.
    var last = new int[4096];
    var result = new byte[raw.Length];
    var input = 0;
    var output = 0;

    static int Hash(ReadOnlySpan<byte> bytes, int position) =>
      (bytes[position] * 257 + bytes[position + 1]) & 4095;

    while (true) {
      if (result.Length - output < 2)
        return null;
      var flagPosition = output;
      output += 2;
      ushort flags = 0;

      for (var bit = 15; bit >= 0; --bit) {
        // Keep a literal tail, including the last two bytes, so the reference
        // decoder never has to read a literal at its exact output-buffer limit.
        if (raw.Length - input <= 2) {
          if (result.Length - output < 2 + raw.Length - input)
            return null;
          flags |= (ushort)(1 << bit);
          output += 2; // zero reference terminator
          raw[input..].CopyTo(result.AsSpan(output));
          output += raw.Length - input;
          BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(flagPosition), flags);
          return result.AsSpan(0, output).ToArray();
        }

        if (result.Length - output < 2)
          return null;
        var candidate = last[Hash(raw, input)] - 1;
        var distance = input - candidate;
        var count = 0;
        if (candidate >= 0 && distance is > 0 and <= 8191) {
          var limit = Math.Min(14, raw.Length - input - 2);
          while (count < limit && raw[input + count] == raw[candidate + count])
            ++count;
          count &= ~1;
        }

        if (count >= 4) {
          flags |= (ushort)(1 << bit);
          BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(output), (ushort)(((count / 2) << 13) | distance));
        } else {
          count = 2;
          raw.Slice(input, 2).CopyTo(result.AsSpan(output));
        }

        output += 2;
        for (var i = 0; i < count; ++i)
          if (input + i + 1 < raw.Length)
            last[Hash(raw, input + i)] = input + i + 1;
        input += count;
      }

      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(flagPosition), flags);
    }
  }

  private static byte[] _EncodeMapped(byte[] tiles, byte[] banks, byte[] palette) {
    // Identical nibble patterns share a tile even when their palette banks differ.
    // FFmpeg uses a nine-bit, one-based tile index.
    var dictionary = new Dictionary<(ulong, ulong, ulong, ulong), int>();
    var unique = new byte[511 * 32];
    var map = new byte[banks.Length * 2];
    for (var cell = 0; cell < banks.Length; ++cell) {
      var tile = tiles.AsSpan(cell * 32, 32);
      var key = (
        BinaryPrimitives.ReadUInt64LittleEndian(tile),
        BinaryPrimitives.ReadUInt64LittleEndian(tile[8..]),
        BinaryPrimitives.ReadUInt64LittleEndian(tile[16..]),
        BinaryPrimitives.ReadUInt64LittleEndian(tile[24..]));
      if (!dictionary.TryGetValue(key, out var index)) {
        if (dictionary.Count == 511)
          throw new NotSupportedException("SGA large picture requires more than 511 distinct mapped tiles.");
        index = dictionary.Count + 1;
        dictionary.Add(key, index);
        tile.CopyTo(unique.AsSpan((index - 1) * 32));
      }

      BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(cell * 2), (ushort)(index | banks[cell] << 13));
    }

    var tileLength = dictionary.Count * 32;
    var length = 14 + tileLength + palette.Length + map.Length;
    if (length - 4 > ushort.MaxValue)
      throw new NotSupportedException("SGA mapped picture exceeds its 16-bit chunk length.");

    var data = new byte[length];
    data[0] = 0xC1;
    data[8] = 0x84;
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), (ushort)dictionary.Count);
    unique.AsSpan(0, tileLength).CopyTo(data.AsSpan(14));
    palette.CopyTo(data, 14 + tileLength);
    map.CopyTo(data, 14 + tileLength + palette.Length);
    return data;
  }

  private static void _SetBit(Span<byte> data, int position) =>
    data[position / 8] |= (byte)(1 << (7 - position % 8));
}

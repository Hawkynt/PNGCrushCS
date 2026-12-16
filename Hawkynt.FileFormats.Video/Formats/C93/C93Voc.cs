using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.C93;

internal readonly record struct C93Pcm(int Rate, int Channels, int Bits) {

  internal int Alignment => this.Channels * (this.Bits / 8);

  internal MediaStreamInfo Describe() {
    var wave = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(wave, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(2), (ushort)this.Channels);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), (uint)this.Rate);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(8), (uint)(this.Rate * this.Alignment));
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(12), (ushort)this.Alignment);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(14), (ushort)this.Bits);
    return new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      CodecId = this.Bits == 8 ? "pcm_u8" : "pcm_s16le",
      TimeBase = new(1, this.Rate), SampleRate = this.Rate, Channels = this.Channels,
      BitsPerSample = this.Bits, CodecPrivateData = wave,
    };
  }
}

/// <summary>Recognises the PCM subset without interpreting or discarding other VOC block types.</summary>
internal static class C93Voc {

  internal static bool TryPcm(ReadOnlySpan<byte> voc, out C93Pcm format, out int offset, out int length) {
    format = default;
    offset = length = 0;
    if (voc.Length < 26 || !voc[..19].SequenceEqual("Creative Voice File"u8) || voc[19] != 0x1A)
      return false;
    var at = (int)BinaryPrimitives.ReadUInt16LittleEndian(voc[20..]);
    if (at < 26 || at > voc.Length - 4)
      return false;
    var extendedRate = 0;
    var channels = 1;
    if (voc[at] == 8) {
      if (at > voc.Length - 8 || _Length(voc[(at + 1)..]) != 4 || voc[at + 6] != 0)
        return false;
      channels = voc[at + 7] + 1;
      extendedRate = 256000000 / (channels * (65536 - BinaryPrimitives.ReadUInt16LittleEndian(voc[(at + 4)..])));
      at += 8;
    }

    if (at > voc.Length - 4)
      return false;
    var type = voc[at];
    var size = _Length(voc[(at + 1)..]);
    at += 4;
    if (size > voc.Length - at)
      return false;
    var end = at + size;
    if (type == 1 && size > 2 && voc[at + 1] == 0) {
      format = new(extendedRate == 0 ? 1000000 / (256 - voc[at]) : extendedRate, channels, 8);
      at += 2;
    } else if (type == 9 && extendedRate == 0 && size > 12) {
      var rate = BinaryPrimitives.ReadUInt32LittleEndian(voc[at..]);
      var bits = voc[at + 4];
      channels = voc[at + 5];
      var codec = BinaryPrimitives.ReadUInt16LittleEndian(voc[(at + 6)..]);
      if (rate is 0 or > 1000000 || channels == 0 || !((codec == 0 && bits == 8) || (codec == 4 && bits == 16)))
        return false;
      format = new((int)rate, channels, bits);
      at += 12;
    } else
      return false;

    // A terminator (or EOF) ends the self-contained block; other data stays opaque.
    for (var i = end; i < voc.Length; ++i)
      if (voc[i] != 0)
        return false;
    if (format.Rate is <= 0 or > 1000000 || format.Channels is <= 0 or > 255 || (end - at) % format.Alignment != 0)
      return false;
    offset = at;
    length = end - at;
    return true;
  }

  private static int _Length(ReadOnlySpan<byte> bytes) => bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);

  internal static byte[] Wrap(ReadOnlySpan<byte> samples, C93Pcm format) {
    if (samples.IsEmpty || samples.Length > ushort.MaxValue - 43 || samples.Length % format.Alignment != 0)
      throw new InvalidDataException("C93 PCM samples do not fit a complete VOC field.");
    var voc = new byte[43 + samples.Length];
    "Creative Voice File"u8.CopyTo(voc);
    voc[19] = 0x1A;
    voc[20] = 26;
    BinaryPrimitives.WriteUInt16LittleEndian(voc.AsSpan(22), 0x0114);
    BinaryPrimitives.WriteUInt16LittleEndian(voc.AsSpan(24), 0x111F);
    voc[26] = 9;
    var size = samples.Length + 12;
    voc[27] = (byte)size;
    voc[28] = (byte)(size >> 8);
    voc[29] = (byte)(size >> 16);
    BinaryPrimitives.WriteUInt32LittleEndian(voc.AsSpan(30), (uint)format.Rate);
    voc[34] = (byte)format.Bits;
    voc[35] = (byte)format.Channels;
    voc[36] = (byte)(format.Bits == 8 ? 0 : 4);
    samples.CopyTo(voc.AsSpan(42));
    return voc;
  }
}

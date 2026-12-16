using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ascon;

/// <summary>The documented fields of an AN15 V0.9 animation header, independent of chunk framing.</summary>
internal readonly record struct AsconHeader(
  uint VideoFrameCount, uint AudioChunkCount, uint VideoIndexOffset, uint AudioIndexOffset, uint Rate) {

  internal const int MinimumLength = 68;
  internal Rational FrameRate => new(this.Rate, 100);
  internal Rational TimeBase => new(100, this.Rate);

  internal static bool MatchesSignature(ReadOnlySpan<byte> data)
    => data.Length >= 8 && data[..4].SequenceEqual("AN15"u8) && AsconFields.U32(data, 4) == 64;

  internal static AsconHeader Parse(ReadOnlySpan<byte> data) {
    if (data.Length < MinimumLength)
      throw new InvalidDataException("AN15 is truncated before the end of the documented file header.");
    if (!MatchesSignature(data))
      throw new NotSupportedException("Expected AN15 with size 64.");
    if (!data.Slice(16, 4).SequenceEqual("V0.9"u8))
      throw new NotSupportedException("Only the documented AN15 V0.9 header is supported.");
    if (AsconFields.U32(data, 12) != 64)
      throw new InvalidDataException("AN15's two header size fields disagree.");
    var rate = AsconFields.U32(data, 60);
    if (rate == 0)
      throw new InvalidDataException("AN15 states a zero frame rate.");
    return new(AsconFields.U32(data, 20), AsconFields.U32(data, 24),
      AsconFields.U32(data, 32), AsconFields.U32(data, 36), rate);
  }
}

/// <summary>Codec-owned BILD picture header. Plane lengths are retained without assigning packet boundaries.</summary>
internal readonly record struct AsconPictureHeader(
  int HeaderLength, int Width, int Height, int CompressionMode, uint LumaSize,
  uint FirstChromaSize, uint SecondChromaSize, int LumaPrecision) {

  internal static AsconPictureHeader Parse(ReadOnlySpan<byte> data) {
    var length = AsconFields.HeaderLength(data, "BILD"u8, 34);
    var width = AsconFields.U16(data, 16);
    var height = AsconFields.U16(data, 18);
    if (width == 0 || height == 0)
      throw new InvalidDataException("BILD states a zero picture dimension.");

    var precision = 5;
    if (length > 34) {
      if (length < 46)
        throw new InvalidDataException("BILD's extended header does not reach the luma precision field.");
      precision = data[53] == 0 ? 5 : data[53];
      if (precision is not (5 or 6))
        throw new NotSupportedException($"BILD luma precision {precision} is not documented.");
    }

    return new(length, width, height, AsconFields.U16(data, 20),
      AsconFields.U32(data, 22), AsconFields.U32(data, 26), AsconFields.U32(data, 30), precision);
  }
}

/// <summary>PCM geometry from a SAMP header; the outer chunk determines the payload extent.</summary>
internal readonly record struct AsconAudioHeader(int HeaderLength, int SampleRate, int Channels, int BitsPerSample) {

  internal static AsconAudioHeader Parse(ReadOnlySpan<byte> data) {
    var length = AsconFields.HeaderLength(data, "SAMP"u8, 15);
    var rate = data[16] | (data[17] << 8) | (data[18] << 16);
    var channels = data[19];
    var bits = data[20];
    if (rate == 0 || channels == 0 || bits == 0)
      throw new InvalidDataException("SAMP states a zero sample rate, channel count or precision.");
    return new(length, rate, channels, bits);
  }
}

/// <summary>The absolute frame offsets in BPTR and SPTR, with bounds checked against the containing file.</summary>
internal static class AsconIndex {

  internal static uint[] Read(ReadOnlySpan<byte> file, uint offset, bool audio) {
    if (file.Length < 16 || offset < AsconHeader.MinimumLength || offset > (uint)(file.Length - 16))
      throw new InvalidDataException("AN15 index pointer does not reach a complete index header.");

    var index = file[(int)offset..];
    var tag = audio ? "SPTR"u8 : "BPTR"u8;
    var target = audio ? "SAMP"u8 : "BILD"u8;
    if (!index[..4].SequenceEqual(tag))
      throw new InvalidDataException(audio ? "AN15 audio index does not point to SPTR." : "AN15 video index does not point to BPTR.");

    var count = AsconFields.U32(index, 12);
    if (count > (uint)((index.Length - 16) / 4))
      throw new InvalidDataException("AN15 index entry count exceeds the remaining file.");

    // Check the whole table before allocating its result. No allocation uses an unbounded file field.
    for (var i = 0; i < (int)count; ++i) {
      var pointer = AsconFields.U32(index, 16 + 4 * i);
      if (pointer < AsconHeader.MinimumLength || pointer > (uint)(file.Length - 4)
          || !file.Slice((int)pointer, 4).SequenceEqual(target))
        throw new InvalidDataException(audio ? "SPTR entry does not point to SAMP." : "BPTR entry does not point to BILD.");
    }

    var offsets = new uint[(int)count];
    for (var i = 0; i < offsets.Length; ++i)
      offsets[i] = AsconFields.U32(index, 16 + 4 * i);
    return offsets;
  }
}

/// <summary>Palette and opaque YUV lookup bytes from an already bounded PALT chunk.</summary>
internal readonly record struct AsconPalette(ReadOnlyMemory<byte> Palette, ReadOnlyMemory<byte> LookupTable) {

  internal static AsconPalette Parse(ReadOnlyMemory<byte> chunk) {
    const int paletteOffset = 16;
    const int paletteLength = 256 * 3;
    const int lookupOffset = paletteOffset + paletteLength;
    if (chunk.Length < lookupOffset || !chunk.Span[..4].SequenceEqual("PALT"u8))
      throw new InvalidDataException("Expected a complete PALT header and 256 VGA palette entries.");

    return new(chunk.Slice(paletteOffset, paletteLength), chunk[lookupOffset..]);
  }
}

internal static class AsconFields {

  internal static uint U32(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

  internal static ushort U16(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

  internal static int HeaderLength(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tag, int minimum) {
    if (data.Length < 16)
      throw new InvalidDataException("AN15 chunk is truncated before its header length.");
    if (!data[..4].SequenceEqual(tag))
      throw new InvalidDataException("AN15 chunk type does not match the requested header.");
    var length = U32(data, 12);
    if (length < minimum || length > (uint)(data.Length - 8))
      throw new InvalidDataException("AN15 chunk header length is outside the available bytes.");
    return (int)length;
  }
}

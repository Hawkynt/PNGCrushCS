using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Dxa;

/// <summary>RIFF envelope of the optional DXA audio track.</summary>
internal static class DxaWave {

  internal static (ReadOnlyMemory<byte> Format, int Start, int Length) Read(ReadOnlyMemory<byte> wave, bool envelope = false) {
    var data = wave.Span;
    if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
      throw new InvalidDataException("DXA WAVE section is not a RIFF/WAVE file.");
    var riffLength = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var at = 12;
    ReadOnlyMemory<byte> format = default;
    while (data.Length - at >= 8) {
      var tag = data.Slice(at, 4);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]);
      at += 8;
      if (tag.SequenceEqual("data"u8)) {
        if (format.IsEmpty || length > int.MaxValue
            || (!envelope && length > data.Length - at)
            || (ulong)riffLength + 8 != (ulong)data.Length + (envelope ? length : 0))
          throw new InvalidDataException("Invalid DXA WAVE data chunk or RIFF length.");
        return (format, at, (int)length);
      }
      var padded = (long)length + (length & 1);
      if (padded > data.Length - at)
        throw new InvalidDataException("Truncated DXA WAVE chunk.");
      if (tag.SequenceEqual("fmt "u8)) {
        if (length < 16)
          throw new InvalidDataException("Truncated DXA WAVE format.");
        format = wave.Slice(at, (int)length);
      }
      at += (int)padded;
    }
    throw new InvalidDataException("DXA WAVE has no data chunk.");
  }

  internal static int SamplesPerBlock(ReadOnlySpan<byte> format) {
    var tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
    return tag switch {
      1 or 3 or 6 or 7 => 1,
      2 or 17 when format.Length >= 20 => BinaryPrimitives.ReadUInt16LittleEndian(format[18..]),
      _ => 0,
    };
  }

  internal static byte[] Build(MediaStreamInfo stream, byte[] payload) {
    if (!stream.ContainerPrivateData.IsEmpty) {
      var envelope = stream.ContainerPrivateData;
      var (originalFormat, start, length) = Read(envelope, envelope: true);
      if (length != payload.Length || !originalFormat.Span.SequenceEqual(stream.CodecPrivateData.Span))
        throw new NotSupportedException("DXA WAVE packet-copy requires unchanged audio size and format.");
      return [.. envelope.Span[..start], .. payload, .. envelope.Span[start..]];
    }

    var format = stream.CodecPrivateData.ToArray();
    if (format.Length == 0) {
      if (stream.Codec.Value != 1 || stream.Channels is <= 0 or > ushort.MaxValue
          || stream.SampleRate <= 0 || stream.BitsPerSample is not (8 or 16 or 24 or 32))
        throw new NotSupportedException("New DXA audio needs PCM geometry or a WAVEFORMAT description.");
      var alignment = (long)stream.Channels * (stream.BitsPerSample / 8);
      if (alignment > ushort.MaxValue || alignment * stream.SampleRate > uint.MaxValue)
        throw new NotSupportedException("DXA PCM geometry does not fit WAVEFORMAT.");
      format = new byte[16];
      BinaryPrimitives.WriteUInt16LittleEndian(format, 1);
      BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(2), (ushort)stream.Channels);
      BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(4), (uint)stream.SampleRate);
      BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(8), (uint)(alignment * stream.SampleRate));
      BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), (ushort)alignment);
      BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), (ushort)stream.BitsPerSample);
    }
    if (format.Length < 16 || BinaryPrimitives.ReadUInt16LittleEndian(format) != stream.Codec.Value)
      throw new NotSupportedException("DXA WAVE format does not match the audio codec.");
    var block = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(12));
    if (block == 0 || payload.Length % block != 0)
      throw new InvalidDataException("DXA WAVE audio must contain complete sample blocks.");

    using var output = new MemoryStream();
    output.Write("RIFF"u8);
    ContainerWriterTools.WriteUInt32LittleEndian(output, checked((uint)(20L + format.Length + (format.Length & 1) + payload.Length + (payload.Length & 1))));
    output.Write("WAVE"u8);
    ContainerWriterTools.WriteRiffChunk(output, "fmt ", format);
    ContainerWriterTools.WriteRiffChunk(output, "data", payload);
    return output.ToArray();
  }
}

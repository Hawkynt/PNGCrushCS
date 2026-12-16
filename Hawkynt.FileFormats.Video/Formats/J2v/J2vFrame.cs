using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.J2v;

/// <summary>Four logical frame fragments, independent of their compressed physical chunk boundaries.</summary>
internal sealed class J2vFrame {
  internal const int PaletteSize = 1024;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("J2V ");

  internal required byte[][] Parts { get; init; }
  internal required bool Key { get; init; }

  internal static void ValidateGeometry(int width, int height) {
    if (width <= 0 || height <= 0 || (long)width * height > 16_000_000)
      throw new NotSupportedException("J2V geometry is outside the managed frame size limit.");
  }

  internal static J2vFrame Read(Stream[] streams, int width, int height, byte[]? pixels = null, byte[]? previous = null, byte[]? palette = null) {
    using var ops = new MemoryStream();
    using var xs = new MemoryStream();
    using var ys = new MemoryStream();
    using var colors = new MemoryStream();
    MemoryStream[] parts = [ops, xs, ys, colors];

    int Byte(int part) {
      var value = streams[part].ReadByte();
      if (value < 0)
        throw new InvalidDataException($"J2V stream {part} ends inside a frame.");
      parts[part].WriteByte((byte)value);
      return value;
    }

    int Word(int part) => Byte(part) | (Byte(part) << 8);

    void CopyColors(Span<byte> destination) {
      try {
        streams[3].ReadExactly(destination);
      } catch (EndOfStreamException e) {
        throw new InvalidDataException("J2V color stream ends inside a frame.", e);
      }
      colors.Write(destination);
    }

    var flag = Byte(0);
    if (flag is not (0 or 1))
      throw new InvalidDataException("J2V invalid palette flag.");
    if (flag == 1) {
      var entries = palette ?? new byte[PaletteSize];
      CopyColors(entries);
    }

    var key = flag == 1;
    var scratch = pixels == null ? new byte[width] : null;
    for (var y = 0; y < height; ++y) {
      var x = 0;
      while (true) {
        var op = Byte(0);
        if (op == 128) {
          if (x != width)
            key = false;
          break;
        }
        var predicted = op > 128;
        var count = op is 0 or 129 ? Word(0) : predicted ? op - 106 : op;
        if (count <= 0 || count > width - x)
          throw new InvalidDataException("J2V run exceeds its row or has zero length.");
        if (predicted) {
          key = false;
          var source = (long)(y + Byte(2) - 127) * width + Word(1);
          if (source < 0 || source + count > (long)width * height)
            throw new InvalidDataException("J2V run references pixels outside the previous frame.");
          if (pixels != null)
            previous!.AsSpan((int)source, count).CopyTo(pixels.AsSpan(y * width + x, count));
        } else
          CopyColors(pixels == null ? scratch!.AsSpan(0, count) : pixels.AsSpan(y * width + x, count));
        x += count;
      }
    }

    return new() { Parts = [ops.ToArray(), xs.ToArray(), ys.ToArray(), colors.ToArray()], Key = key };
  }

  internal CodedPacket Packet(long frame) {
    var offsets = new int[4];
    var size = 0;
    for (var i = 0; i < 4; ++i) {
      offsets[i] = size;
      size = checked(size + this.Parts[i].Length);
    }
    var data = new byte[size];
    for (var i = 0; i < 4; ++i)
      this.Parts[i].CopyTo(data, offsets[i]);
    return new(0, data, frame, frame, 1, this.Key, offsets);
  }

  internal static J2vFrame FromPacket(CodedPacket packet, int width, int height, byte[]? pixels = null, byte[]? previous = null, byte[]? palette = null) {
    var offsets = packet.Fragments;
    if (packet.StreamIndex != 0 || offsets.Count != 4 || offsets[0] != 0)
      throw new InvalidDataException("J2V packets require stream zero and four logical fragments.");
    var streams = new Stream[4];
    try {
      for (var i = 0; i < 4; ++i) {
        var end = i == 3 ? packet.Data.Length : offsets[i + 1];
        if (offsets[i] < 0 || end < offsets[i] || end > packet.Data.Length)
          throw new InvalidDataException("J2V packet fragment offsets are invalid.");
        streams[i] = new MemoryStream(packet.Data.Slice(offsets[i], end - offsets[i]).ToArray(), false);
      }
      var result = Read(streams, width, height, pixels, previous, palette);
      foreach (var stream in streams)
        if (stream.Position != stream.Length)
          throw new InvalidDataException("J2V packet contains trailing fragment data.");
      return result;
    } finally {
      foreach (var stream in streams)
        stream?.Dispose();
    }
  }
}

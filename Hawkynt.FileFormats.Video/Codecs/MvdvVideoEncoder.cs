using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes MidiVid VQ as vector-codebook pictures with optional LZSS and inter updates.</summary>
/// <remarks>Exact for native YUV444 pictures with at most 256 distinct vectors; otherwise lossy.
/// The first 256 distinct vectors form the codebook and later vectors select the nearest entry.
/// FFmpeg interoperability is a pending measurement, not an established claim.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class MvdvVideoEncoder : IVideoCodecEncoder<MvdvVideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MVDV");
  private readonly MediaStreamInfo _stream;
  private readonly int _planeSize;
  private byte[]? _previous;
  private int _keyInterval;

  private MvdvVideoEncoder(MediaStreamInfo stream) {
    this._planeSize = MvdvVideoDecoder._CheckGeometry(stream);
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format, TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => MvdvVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static MvdvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("MVDV source picture has invalid geometry or pixel data.");

    var image = frame.Format == PixelFormat.Yuv444P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv444P8);
    var pixels = image.PixelData;
    var book = new byte[256 * 12];
    var indices = new byte[this._planeSize / 4];
    var known = new Dictionary<(ulong, uint), byte>();
    Span<byte> vector = stackalloc byte[12];
    var count = 0;
    var index = 0;
    for (var y = height - 1; y > 0; y -= 2)
    for (var x = 0; x < width; x += 2) {
      var bottom = y * width + x;
      for (var plane = 0; plane < 3; ++plane) {
        var offset = plane * this._planeSize + bottom;
        vector[plane] = pixels[offset];
        vector[plane + 3] = pixels[offset + 1];
        vector[plane + 6] = pixels[offset - width];
        vector[plane + 9] = pixels[offset - width + 1];
      }

      var key = (BinaryPrimitives.ReadUInt64LittleEndian(vector), BinaryPrimitives.ReadUInt32LittleEndian(vector[8..]));
      if (!known.TryGetValue(key, out var selected)) {
        if (count < 256) {
          selected = (byte)count++;
          vector.CopyTo(book.AsSpan(selected * 12));
          known.Add(key, selected);
        } else {
          selected = _Nearest(vector, book);
          // A bounded memo of repeated out-of-book vectors avoids rescanning flat areas.
          if (known.Count < 4096)
            known.Add(key, selected);
        }
      }

      indices[index++] = selected;
    }

    var current = new byte[this._planeSize * 3];
    for (var i = 0; i < indices.Length; ++i)
      book.AsSpan(indices[i] * 12, 12).CopyTo(current.AsSpan(i * 12, 12));

    var data = _Packet(book, count, indices, default, true);
    var keyFrame = true;
    if (this._previous != null && this._keyInterval != 0) {
      var previous = this._previous;
      var stride = width / 2;
      var maskStride = (width + 31) / 32;
      var mask = new byte[maskStride * (height / 4)];
      var updated = 0;
      for (var y = 0; y < height / 4; ++y)
      for (var x = 0; x < width / 4; ++x) {
        var top = (y * 2 * stride + x * 2) * 12;
        var bottom = top + stride * 12;
        if (current.AsSpan(top, 24).SequenceEqual(previous.AsSpan(top, 24))
            && current.AsSpan(bottom, 24).SequenceEqual(previous.AsSpan(bottom, 24)))
          continue;
        mask[y * maskStride + x / 8] |= (byte)(1 << (x & 7));
        updated += 4;
      }

      if (updated != indices.Length) {
        var changed = new byte[updated];
        var at = 0;
        for (var row = 0; row < height / 2; ++row)
        for (var col = 0; col < stride; ++col) {
          var group = col / 2;
          if ((mask[row / 2 * maskStride + group / 8] & (1 << (group & 7))) != 0)
            changed[at++] = indices[row * stride + col];
        }

        var delta = _Packet(book, updated == 0 ? 0 : count, changed, mask, false);
        if (delta.Length < data.Length) {
          data = delta;
          keyFrame = false;
        }
      }
    }

    this._previous = current;
    this._keyInterval = (this._keyInterval + 1) % 30;
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: keyFrame);
    return true;
  }

  private static byte[] _Packet(byte[] book, int count, ReadOnlySpan<byte> indices, ReadOnlySpan<byte> mask, bool intra) {
    var header = intra ? 4 : 8 + mask.Length;
    var payload = new byte[header + count * 12 + indices.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)count);
    BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), intra ? (ushort)1 : (ushort)0);
    if (!intra) {
      BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), (uint)indices.Length);
      mask.CopyTo(payload.AsSpan(8));
    }
    book.AsSpan(0, count * 12).CopyTo(payload.AsSpan(header));
    indices.CopyTo(payload.AsSpan(header + count * 12));

    var compressed = _Compress(payload);
    var raw = compressed.Length >= payload.Length;
    var body = raw ? payload : compressed;
    var data = new byte[12 + body.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), raw ? 1u : 0u);
    body.CopyTo(data, 12);
    return data;
  }

  // A bounded last-occurrence hash dictionary finds overlapping LZSS matches within 4095 bytes.
  // Flag words precede groups of up to sixteen tokens; the final group need not be padded.
  private static byte[] _Compress(ReadOnlySpan<byte> input) {
    var last = new int[65536];
    using var output = new MemoryStream();
    Span<byte> group = stackalloc byte[32];
    var pos = 0;
    while (pos < input.Length) {
      ushort flags = 0;
      var used = 0;
      for (var bit = 0; bit < 16 && pos < input.Length; ++bit) {
        var length = 0;
        var distance = 0;
        if (pos + 2 < input.Length) {
          var hash = _Hash(input, pos);
          var candidate = last[hash] - 1;
          distance = pos - candidate;
          if (candidate >= 0 && distance <= 4095)
            while (length < 18 && pos + length < input.Length
                && input[candidate + length] == input[pos + length])
              ++length;
        }

        if (length >= 3) {
          flags |= (ushort)(1 << bit);
          group[used++] = (byte)(((distance >> 8) << 4) | (length - 3));
          group[used++] = (byte)distance;
        } else {
          length = 1;
          group[used++] = input[pos];
        }

        for (var end = pos + length; pos < end; ++pos)
          if (pos + 2 < input.Length)
            last[_Hash(input, pos)] = pos + 1;
      }
      output.WriteByte((byte)flags);
      output.WriteByte((byte)(flags >> 8));
      output.Write(group[..used]);
      if (output.Length >= input.Length)
        return input.ToArray(); // no possible saving
    }
    return output.ToArray();
  }

  private static int _Hash(ReadOnlySpan<byte> bytes, int pos)
    => ((bytes[pos] * 251 + bytes[pos + 1]) * 251 + bytes[pos + 2]) & 65535;

  private static byte _Nearest(ReadOnlySpan<byte> vector, ReadOnlySpan<byte> book) {
    var best = int.MaxValue;
    byte selected = 0;
    for (var i = 0; i < 256; ++i) {
      var error = 0;
      for (var j = 0; j < 12; ++j) {
        var delta = vector[j] - book[i * 12 + j];
        error += delta * delta;
        if (error >= best)
          break;
      }
      if (error >= best)
        continue;
      best = error;
      selected = (byte)i;
    }
    return selected;
  }
}

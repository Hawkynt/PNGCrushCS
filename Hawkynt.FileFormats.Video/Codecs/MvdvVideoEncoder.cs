using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes MidiVid VQ as independent raw vector-codebook pictures.</summary>
/// <remarks>Exact for native YUV444 pictures with at most 256 distinct vectors; otherwise lossy.
/// The first 256 distinct vectors form the codebook and later vectors select the nearest entry.
/// FFmpeg interoperability is a pending measurement, not an established claim.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class MvdvVideoEncoder : IVideoCodecEncoder<MvdvVideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MVDV");
  private readonly MediaStreamInfo _stream;
  private readonly int _planeSize;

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

    var data = new byte[16 + count * 12 + indices.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), (ushort)count);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 1);
    book.AsSpan(0, count * 12).CopyTo(data.AsSpan(16));
    indices.CopyTo(data, 16 + count * 12);
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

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

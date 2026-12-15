using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent Delphine CIN mode-9 pictures with a complete palette.</summary>
/// <remarks>Only colours representable without quantisation are accepted. External verification is pending.</remarks>
public sealed class DelphineCinVideoEncoder : IVideoCodecEncoder<DelphineCinVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private DelphineCinVideoEncoder(MediaStreamInfo stream) => this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = DelphineCinVideoDecoder.Id,
    Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
    TimeBase = stream.TimeBase.IsKnown ? stream.TimeBase : new Rational(1, 12),
    FrameRate = stream.FrameRate.IsKnown ? stream.FrameRate : new Rational(12, 1),
    DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
  };

  public static string CodecName => DelphineCinVideoDecoder.CodecName;
  public static CodecTag Codec => DelphineCinVideoDecoder.Tag;

  public static DelphineCinVideoEncoder Create(MediaStreamInfo stream) {
    DelphineCinVideoDecoder.ValidateGeometry(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Delphine CIN source picture has invalid geometry or pixel data.");

    var (palette, indices) = _Prepare(frame);
    var bitmap = new byte[indices.Length];
    for (var y = 0; y < frame.Height; ++y)
      indices.AsSpan(y * frame.Width, frame.Width)
        .CopyTo(bitmap.AsSpan((frame.Height - y - 1) * frame.Width, frame.Width));

    using var output = new MemoryStream(772 + bitmap.Length + (bitmap.Length + 127) / 128);
    output.WriteByte(0);
    output.WriteByte(0);
    output.WriteByte(1);
    output.WriteByte(9);
    for (var i = 0; i < 768; i += 3) {
      output.WriteByte(palette[i + 2]);
      output.WriteByte(palette[i + 1]);
      output.WriteByte(palette[i]);
    }

    var pos = 0;
    while (pos < bitmap.Length) {
      var run = _Run(bitmap, pos);
      if (run >= 3) {
        output.WriteByte((byte)(127 + run));
        output.WriteByte(bitmap[pos]);
        pos += run;
        continue;
      }

      var start = pos++;
      while (pos < bitmap.Length && pos - start < 128 && _Run(bitmap, pos) < 3)
        ++pos;
      output.WriteByte((byte)(pos - start - 1));
      output.Write(bitmap, start, pos - start);
    }

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static int _Run(byte[] data, int position) {
    var count = 1;
    while (count < 128 && count < data.Length - position && data[position + count] == data[position])
      ++count;
    return count;
  }

  private static (byte[] Palette, byte[] Indices) _Prepare(RawImage frame) {
    var count = frame.Width * frame.Height;
    var palette = new byte[768];
    var indices = new byte[count];
    if (frame.Format == PixelFormat.Indexed8) {
      if (frame.PaletteCount is <= 0 or > 256 || frame.Palette is not { } source ||
          source.Length < frame.PaletteCount * 3)
        throw new InvalidDataException("Delphine CIN requires a valid RGB palette.");
      if (frame.AlphaTable is { } alpha)
        foreach (var value in alpha)
          if (value != 255)
            throw new NotSupportedException("Delphine CIN cannot store palette transparency.");
      source.AsSpan(0, frame.PaletteCount * 3).CopyTo(palette);
      frame.PixelData.AsSpan(0, count).CopyTo(indices);
      foreach (var index in indices)
        if (index >= frame.PaletteCount)
          throw new InvalidDataException("Delphine CIN source index is outside the palette.");
      return (palette, indices);
    }

    if (frame.Format is not (PixelFormat.Rgb24 or PixelFormat.Bgr24))
      throw new NotSupportedException($"Delphine CIN cannot losslessly encode {frame.Format}.");
    var rgb = frame.ToRgb24();
    var slots = new Dictionary<int, byte>(256);
    for (var i = 0; i < count; ++i) {
      var offset = i * 3;
      var key = rgb[offset] << 16 | rgb[offset + 1] << 8 | rgb[offset + 2];
      if (!slots.TryGetValue(key, out var slot)) {
        if (slots.Count == 256)
          throw new NotSupportedException("Delphine CIN cannot losslessly encode more than 256 colours.");
        slot = (byte)slots.Count;
        slots.Add(key, slot);
        rgb.AsSpan(offset, 3).CopyTo(palette.AsSpan(slot * 3, 3));
      }
      indices[i] = slot;
    }
    return (palette, indices);
  }
}

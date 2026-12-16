using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent lossless ARBC RGB24 key frames using the pixel-resolution tile mode.</summary>
/// <remarks>
/// The simple writer is limited to 1024 pixels per axis and 65535 colour segments per picture.
/// It does not quantize colours, and alpha is discarded because ARBC has no alpha channel.
/// FFmpeg is the interoperability oracle; see the ARBC specification for the packet grammar.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ArbcVideoEncoder : IVideoCodecEncoder<ArbcVideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ARBC");
  private readonly MediaStreamInfo _stream;

  private ArbcVideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => ArbcVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static ArbcVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("ARBC only encodes video streams.");
    if (stream.Width is <= 0 or > 1024 || stream.Height is <= 0 or > 1024)
      throw new NotSupportedException($"ARBC pixel-resolution writer cannot address {stream.Width}x{stream.Height}; each axis must be 1..1024.");
    if (stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException("ARBC only writes 24 bits per pixel.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, width, height, CodecName);
    var pixels = picture.PixelData.AsSpan();
    var groups = new Dictionary<int, List<uint>>();
    Span<int> colours = stackalloc int[16];
    Span<ushort> masks = stackalloc ushort[16];

    for (var y = 0; y < height; y += 4)
    for (var x = 0; x < width; x += 4) {
      var used = 0;
      for (var dy = 0; dy < 4 && y + dy < height; ++dy)
      for (var dx = 0; dx < 4 && x + dx < width; ++dx) {
        var offset = ((height - 1 - y - dy) * width + x + dx) * 3;
        var colour = (pixels[offset] << 16) | (pixels[offset + 1] << 8) | pixels[offset + 2];
        var index = colours[..used].IndexOf(colour);
        if (index < 0) {
          index = used++;
          colours[index] = colour;
          masks[index] = 0;
        }
        masks[index] |= (ushort)(0x8000 >> (dy * 4 + dx));
      }

      for (var i = 0; i < used; ++i) {
        if (!groups.TryGetValue(colours[i], out var records)) {
          if (groups.Count == ushort.MaxValue)
            throw new NotSupportedException("ARBC writer cannot represent more than 65535 colour segments.");
          groups.Add(colours[i], records = []);
        }
        records.Add(((uint)masks[i] << 16) | ((uint)(x / 4) << 8) | (uint)(y / 4));
      }
    }

    var segments = 0;
    foreach (var records in groups.Values)
      segments += (records.Count + ushort.MaxValue - 1) / ushort.MaxValue;
    if (segments > ushort.MaxValue)
      throw new NotSupportedException("ARBC writer cannot represent more than 65535 colour segments.");

    using var buffer = new MemoryStream();
    using var writer = new BinaryWriter(buffer);
    writer.Write(0UL);
    writer.Write((ushort)segments);
    foreach (var (colour, records) in groups) {
      for (var start = 0; start < records.Count;) {
        var count = Math.Min(ushort.MaxValue, records.Count - start);
        writer.Write((byte)(colour >> 16));
        writer.Write((byte)0);
        writer.Write((byte)(colour >> 8));
        writer.Write((byte)0);
        writer.Write((byte)colour);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((ushort)count);
        for (var i = 0; i < count; ++i)
          writer.Write(records[start + i]);
        start += count;
      }
    }

    packet = new(this._stream.Index, buffer.ToArray(),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}

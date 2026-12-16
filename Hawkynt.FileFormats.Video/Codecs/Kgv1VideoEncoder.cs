using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Kega Game Video with literal RGB555 pixels and local or previous-picture copies.</summary>
/// <remarks>Lossless at RGB555 precision; other RGB inputs are reduced to five bits per channel.
/// Alpha is discarded. Every 120th picture is independent, and unchanged spans use reference slot zero.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Kgv1VideoEncoder : IVideoCodecEncoder<Kgv1VideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("KGV1");
  private readonly MediaStreamInfo _stream;
  private ushort[]? _previous;
  private int _untilKey;

  public static string CodecName => Kgv1VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static Kgv1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("KGV1 encodes only video.");
    if (stream.Width is < 8 or > 2048 || stream.Height is < 8 or > 2048
        || (stream.Width & 7) != 0 || (stream.Height & 7) != 0)
      throw new NotSupportedException("KGV1 dimensions must be multiples of eight from 8 through 2048.");
    if (stream.BitsPerPixel is not (0 or 15 or 16))
      throw new NotSupportedException("KGV1 stores only RGB555 in 16-bit words.");

    return new(stream);
  }

  private Kgv1VideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 16, Compression: unchecked((int)_Tag.Value),
      ImageSize: 0, XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 16, CodecPrivateData = format, Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>Writes one picture, using copies only when shorter than literal words.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var rgb = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, width, height, CodecName).PixelData;
    var words = new ushort[width * height];
    for (var i = 0; i < words.Length; ++i)
      words[i] = (ushort)(((rgb[3 * i] >> 3) << 10) | ((rgb[3 * i + 1] >> 3) << 5) | (rgb[3 * i + 2] >> 3));

    var previous = this._untilKey == 0 ? null : this._previous;
    using var output = new MemoryStream(2 + words.Length * 2);
    using var writer = new BinaryWriter(output);
    writer.Write((byte)(width / 8 - 1));
    writer.Write((byte)(height / 8 - 1));
    var usedReference = false;
    for (var at = 0; at < words.Length;) {
      var matched = 0;
      if (previous != null)
        while (matched < 1026 && at + matched < words.Length && words[at + matched] == previous[at + matched])
          ++matched;

      if (matched >= 3) {
        writer.Write((ushort)(0xe000 | (matched - 3)));
        if (!usedReference) {
          writer.Write((byte)0);
          writer.Write((ushort)0);
          usedReference = true;
        }

        at += matched;
        continue;
      }

      var run = 0;
      if (at > 0)
        while (run < 259 && at + run < words.Length && words[at + run] == words[at - 1])
          ++run;

      if (run >= 4) {
        writer.Write((ushort)0xc000);
        writer.Write((byte)(run - 4));
        at += run;
      } else if (run >= 2) {
        writer.Write((ushort)(run == 2 ? 0x8000 : 0xa000));
        at += run;
      } else
        writer.Write(words[at++]);
    }

    this._previous = words;
    this._untilKey = usedReference ? this._untilKey - 1 : 119;
    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: !usedReference);
    return true;
  }
}

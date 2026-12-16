using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes full VGA palettes and independent intra-coded Bethesda VID pictures.</summary>
/// <remarks>No external writer oracle has been run. Requires losslessly representable opaque indexed input.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class BethesdaVidVideoEncoder : IVideoCodecEncoder<BethesdaVidVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly long _duration;

  private BethesdaVidVideoEncoder(MediaStreamInfo stream) {
    var clock = stream.TimeBase.Numerator == 185 && stream.TimeBase.Denominator > 0
      ? stream.TimeBase : new Rational(185, 11111);
    var duration = stream.FrameRate.IsKnown ? Math.Round(1 / (clock.ToDouble() * stream.FrameRate.ToDouble())) : 1;
    if (double.IsNaN(duration) || double.IsInfinity(duration) || duration is < 1 or > ushort.MaxValue)
      throw new NotSupportedException("Bethesda VID frame rate is not representable in native delay ticks.");
    this._duration = (long)duration;
    this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "bethsoftvid",
    Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
    TimeBase = clock, FrameRate = new Rational(clock.Denominator, clock.Numerator * this._duration),
    DeclaredFrameCount = stream.DeclaredFrameCount,
    Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => BethesdaVidVideoDecoder.CodecName;
  public static CodecTag Codec => BethesdaVidVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => BethesdaVidVideoDecoder.Accepts(stream);

  public static BethesdaVidVideoEncoder Create(MediaStreamInfo stream) {
    BethesdaVidVideoDecoder.ValidateStream(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("Bethesda VID picture geometry changed.");
    if (frame.Format != PixelFormat.Indexed8 || frame.HasAlpha)
      throw new NotSupportedException("Bethesda VID writing requires opaque Indexed8 pictures.");
    var count = frame.PaletteCount;
    if (count is < 1 or > 256 || frame.Palette is not { } palette || palette.Length < count * 3)
      throw new InvalidDataException("Bethesda VID picture has an invalid palette.");
    var length = frame.Width * frame.Height;
    if (frame.PixelData.Length != length)
      throw new InvalidDataException("Bethesda VID picture has an invalid index buffer.");

    using var output = new MemoryStream();
    output.WriteByte(2);
    var components = new byte[BethesdaVidVideoDecoder.PaletteBytes];
    for (var i = 0; i < count * 3; ++i) {
      var value = (byte)(palette[i] >> 2);
      if (BethesdaVidVideoDecoder.Expand(value) != palette[i])
        throw new NotSupportedException("Bethesda VID cannot represent this palette exactly at six bits per component.");
      components[i] = value;
    }
    output.Write(components, 0, components.Length);
    output.WriteByte(3);

    var pixels = frame.PixelData.AsSpan();
    foreach (var index in pixels)
      if (index >= count)
        throw new InvalidDataException("Bethesda VID pixel references a missing palette entry.");

    var pos = 0;
    while (pos < pixels.Length) {
      var run = _Run(pixels[pos..]);
      if (run >= 3) {
        output.WriteByte((byte)(128 | run));
        output.WriteByte(pixels[pos]);
        pos += run;
        continue;
      }

      var start = pos++;
      while (pos < pixels.Length && pos - start < 127 && _Run(pixels[pos..]) < 3)
        ++pos;
      output.WriteByte((byte)(pos - start));
      // The byte-array overload also works on the older targets of the package.
      output.Write(frame.PixelData, start, pos - start);
    }
    output.WriteByte(0);

    packet = new(this._stream.Index, output.ToArray(), presentationTimestamp, presentationTimestamp, this._duration, IsKeyFrame: true);
    return true;
  }

  private static int _Run(ReadOnlySpan<byte> pixels) {
    var count = 1;
    while (count < pixels.Length && count < 127 && pixels[count] == pixels[0])
      ++count;
    return count;
  }
}

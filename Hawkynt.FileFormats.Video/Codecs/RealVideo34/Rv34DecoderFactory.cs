using System;
using FileFormat.Core;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>What the public RealVideo 3 and 4 decoders share: stream checks and picture output.</summary>
internal static class Rv34DecoderFactory {

  internal static Rv34Decoder Create(MediaStreamInfo stream, bool rv30) {
    var name = rv30 ? "RealVideo 3" : "RealVideo 4";
    if (stream.Width <= 0 || stream.Height <= 0
        || stream.Width > Rv34SliceHeader.MaxDimension || stream.Height > Rv34SliceHeader.MaxDimension)
      throw new NotSupportedException(
        $"This {name} stream states a picture size of {stream.Width}x{stream.Height}; up to "
        + $"{Rv34SliceHeader.MaxDimension}x{Rv34SliceHeader.MaxDimension} is accepted.");

    var privateData = stream.CodecPrivateData.Span;
    if (rv30 && privateData.Length < 2)
      throw new NotSupportedException(
        "This RealVideo 3 stream has no private data. Its second byte names how many picture sizes the stream "
        + "may switch between, without which no slice header can be read.");

    return new(rv30, stream.Width, stream.Height, privateData);
  }

  internal static RawImage ToImage(Rv34Picture picture) => new() {
    Width = picture.Width,
    Height = picture.Height,
    Format = PixelFormat.Yuv420P8,
    PixelData = picture.ToYuv420(),
  };
}

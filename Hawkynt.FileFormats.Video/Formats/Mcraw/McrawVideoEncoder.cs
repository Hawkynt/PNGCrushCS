using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Mcraw;

/// <summary>Encodes existing sensor mosaics; camera calibration must be supplied by the caller.</summary>
[VerifiedBy(ConformanceOracle.MotionCam)]
public sealed class McrawVideoEncoder : IVideoCodecEncoder<McrawVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly RawCfaPattern _pattern;

  public static string CodecName => McrawVideoDecoder.CodecName;
  public static CodecTag Codec => McrawContainer.VideoCodec;

  public static McrawVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!McrawVideoDecoder.Accepts(stream) || stream.Width <= 0 || stream.Height <= 0
        || stream.TimeBase != McrawContainer.Nanoseconds)
      throw new NotSupportedException("MotionCam Bayer encoding requires positive dimensions and a nanosecond time base.");
    return new(stream);
  }

  private McrawVideoEncoder(MediaStreamInfo stream) {
    if (stream.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("MotionCam Bayer encoding requires original camera calibration JSON.");
    using var json = McrawContainer._Json(stream.ContainerPrivateData);
    this._pattern = McrawVideoDecoder._Pattern(json.RootElement);
    this._stream = stream;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Format != PixelFormat.Cfa16 || frame.CfaInfo is not { } cfa || cfa.Pattern != this._pattern)
      throw new NotSupportedException("MotionCam encoding requires a Cfa16 sensor mosaic matching the camera's Bayer phase, not display RGB.");
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("MotionCam sensor dimensions do not match the stream.");
    if (presentationTimestamp is not { } timestamp)
      throw new InvalidDataException("MotionCam sensor frames need nanosecond timestamps.");
    RawPixelFormats.ValidateDeclaredRepresentation(frame, RawPixelFormats.Get(PixelFormat.Cfa16));
    // The vendor's type-7 decoder writes complete four-row tiles directly into
    // the output. Use the row-based legacy format for unaligned heights.
    var compression = frame.Height % 4 == 0 ? 7 : 6;
    var payload = compression == 7
      ? McrawBayerPacking.Encode(frame.PixelData, frame.Width, frame.Height)
      : McrawBayerPacking.EncodeLegacy(frame.PixelData, frame.Width, frame.Height);

    // Keep frame calibration/exposure fields when transcoding a decoded MotionCam frame.
    using var json = new MemoryStream();
    using (var writer = new Utf8JsonWriter(json)) {
      writer.WriteStartObject();
      if (frame.Metadata is { } metadata)
        foreach (var entry in metadata.TextEntries)
          if (entry.Keyword == "MotionCam frame JSON") {
            using var original = JsonDocument.Parse(entry.Text);
            foreach (var property in original.RootElement.EnumerateObject())
              if (property.Name is not ("width" or "height" or "compressionType" or "timestamp"))
                property.WriteTo(writer);
            break;
          }
      writer.WriteNumber("width", frame.Width);
      writer.WriteNumber("height", frame.Height);
      writer.WriteNumber("compressionType", compression);
      writer.WriteString("timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
      writer.WriteEndObject();
    }
    packet = new(this._stream.Index, payload, timestamp, timestamp,
      IsKeyFrame: true, ContainerPrivateData: json.ToArray());
    return true;
  }
}

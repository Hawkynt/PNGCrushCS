using System;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Mcraw;

/// <summary>Restores the original Bayer mosaic without demosaicing or scaling sensor samples.</summary>
public sealed class McrawVideoDecoder : IVideoCodecDecoder<McrawVideoDecoder> {

  private readonly RawCfaPattern _pattern;
  private readonly int _depth;
  private readonly string _cameraJson;

  public static string CodecName => "MotionCam RAW";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(McrawContainer.VideoCodec);

  public static McrawVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"MotionCam cannot decode {stream.Codec}.");
    return new(stream.ContainerPrivateData);
  }

  private McrawVideoDecoder(ReadOnlyMemory<byte> camera) {
    using var json = McrawContainer._Json(camera);
    var root = json.RootElement;
    this._pattern = _Pattern(root);
    this._depth = _Depth(root);
    this._cameraJson = Encoding.UTF8.GetString(camera.Span);
  }

  internal static RawCfaPattern _Pattern(JsonElement root) {
    if (!root.TryGetProperty("sensorArrangment", out var value))
      root.TryGetProperty("sensorArrangement", out value);
    return value.ValueKind == JsonValueKind.String ? value.GetString()?.ToLowerInvariant() switch {
      "rggb" => RawCfaPattern.Rggb,
      "grbg" => RawCfaPattern.Grbg,
      "gbrg" => RawCfaPattern.Gbrg,
      "bggr" => RawCfaPattern.Bggr,
      _ => throw new NotSupportedException("MotionCam camera JSON has an unsupported Bayer sensor arrangement."),
    } : throw new NotSupportedException("MotionCam camera JSON does not declare a Bayer sensor arrangement.");
  }

  internal static int _Depth(JsonElement root) {
    if (root.TryGetProperty("whiteLevel", out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var white) && white is >= 1 and <= 65535)
      return BitOperations.Log2((uint)Math.Ceiling(white)) + 1;
    return 16;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    using var json = McrawContainer._Json(packet.ContainerPrivateData);
    var root = json.RootElement;
    var width = McrawContainer._Number(root, "width");
    var height = McrawContainer._Number(root, "height");
    var compression = McrawContainer._Number(root, "compressionType");
    var pixels = McrawBayerPacking.Decode(packet.Data.Span, width, height, compression);
    var depth = this._depth;
    for (var i = 0; i < pixels.Length; i += 2)
      depth = Math.Max(depth, BitOperations.Log2((uint)(pixels[i] | pixels[i + 1] << 8) | 1) + 1);
    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Cfa16, PixelData = pixels,
      CfaInfo = new(this._pattern, depth),
      Metadata = new() { TextEntries = [
        new("MotionCam camera JSON", this._cameraJson),
        new("MotionCam frame JSON", Encoding.UTF8.GetString(packet.ContainerPrivateData.Span)),
      ] },
    };
    return true;
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Codecs.Av2;
using FileFormat.Core;
using FileFormat.Mj2;

namespace FileFormat.Codecs;

/// <summary>Decodes AV2 (AV2 Bitstream &amp; Decoding Process Specification 1.0.0) at 8 and 10 bits, monochrome to 4:4:4.</summary>
/// <remarks>
/// A packet is one temporal unit: open bitstream units with a length before each, with or without the temporal
/// delimiter. Pictures come out in output order, so a packet may yield none and the rest arrives with
/// <see cref="Flush"/>.
/// <para/>
/// The samples come out as decoded and cropped, film grain included: planar YUV at the depth of the stream, grey for
/// monochrome streams, and RGB for streams coded with the identity matrix. Of a stream with several extended layers the
/// first one is shown. A damaged packet is refused; the film goes on at the next key frame.
/// </remarks>
public sealed class Av2VideoDecoder : IVideoCodecDecoder<Av2VideoDecoder> {

  private const int _IDENTITY = 0;
  private const int _SEQUENCE_HEADER = 1;

  private static readonly CodecTag _TAG = CodecTag.FromCharacters("av02");

  private readonly Av2Decoder _decoder = new();
  private readonly Queue<RawImage> _ready = [];

  private Av2VideoDecoder(MediaStreamInfo stream) {
    // An MP4 file hands over its sample entry, Matroska the content of the av2C box alone.
    var entry = stream.CodecPrivateData.Span;
    var configuration = Mj2Container.SampleEntryBox(entry, "av2C", "av02") ?? (entry is [0x81, _, _, _, ..] ? entry.ToArray() : null);
    if (configuration is { Length: > 4 } && _HoldsSequenceHeader(configuration.AsMemory(4)))
      this._decoder.Decode(configuration.AsMemory(4));
  }

  public static string CodecName => "AV2";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_TAG) || stream.CodecId is "av2" or "V_AV2");
  }

  public static Av2VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected an AV2 video stream.");

    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    this._decoder.Decode(packet.Data);
    this._Collect();
    return this._ready.TryDequeue(out frame!);
  }

  public IEnumerable<RawImage> Flush() {
    this._decoder.Flush();
    this._Collect();
    while (this._ready.TryDequeue(out var picture))
      yield return picture;
  }

  private void _Collect() {
    while (this._decoder.TryTakePicture(out var picture))
      this._ready.Enqueue(_ToRawImage(picture));
  }

  private static bool _HoldsSequenceHeader(ReadOnlyMemory<byte> units) {
    var position = 0;
    return Av2UnitReader.TryReadLength(units.Span, ref position, out var length)
      && length > 0
      && length <= units.Length - position
      && Av2UnitReader.ReadHeader(units.Span, position, position + length).Type == _SEQUENCE_HEADER;
  }

  private static RawImage _ToRawImage(Av2Picture picture) {
    var color = picture.Color;
    var isRgb = picture is { Planes.Length: 3, SubsamplingX: 0, SubsamplingY: 0 } && color.Matrix == _IDENTITY;
    var isDeep = picture.BitDepth > 8;
    var format = (picture.Planes.Length, isRgb) switch {
      (1, _) => isDeep ? PixelFormat.Gray10 : PixelFormat.Gray8,
      (_, true) => isDeep ? PixelFormat.Rgb48 : PixelFormat.Rgb24,
      _ => (picture.SubsamplingX, picture.SubsamplingY) switch {
        (1, 1) => isDeep ? PixelFormat.Yuv420P10 : PixelFormat.Yuv420P8,
        (1, _) => isDeep ? PixelFormat.Yuv422P10 : PixelFormat.Yuv422P8,
        _ => isDeep ? PixelFormat.Yuv444P10 : PixelFormat.Yuv444P8,
      },
    };

    return new() {
      Width = picture.Width,
      Height = picture.Height,
      Format = format,
      PixelData = isRgb ? _Interleaved(picture, isDeep) : _Planar(picture, isDeep),
      ColorInfo = RawImageColorInfo.FromCodePoints(
        color.Primaries, color.Transfer, color.Matrix, color.IsFullRange,
        color.ChromaLocation switch {
          0 => RawChromaLocation.Left,
          1 => RawChromaLocation.Center,
          2 => RawChromaLocation.TopLeft,
          3 => RawChromaLocation.Top,
          4 => RawChromaLocation.BottomLeft,
          5 => RawChromaLocation.Bottom,
          _ => RawChromaLocation.Unspecified,
        }),
    };
  }

  private static byte[] _Planar(Av2Picture picture, bool isDeep) {
    var result = new byte[picture.Planes.Sum(static plane => plane.Sum(static row => row.Length)) * (isDeep ? 2 : 1)];
    var at = 0;
    foreach (var plane in picture.Planes)
      foreach (var row in plane)
        foreach (var sample in row)
          if (isDeep) {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at), sample);
            at += 2;
          } else
            result[at++] = (byte)sample;

    return result;
  }

  /// <summary>Planes of the identity matrix hold green, blue and red.</summary>
  private static byte[] _Interleaved(Av2Picture picture, bool isDeep) {
    var sampleSize = isDeep ? 2 : 1;
    var result = new byte[checked(picture.Width * picture.Height * 3 * sampleSize)];
    ReadOnlySpan<int> order = [2, 0, 1];
    for (var channel = 0; channel < 3; ++channel) {
      var at = channel * sampleSize;
      foreach (var row in picture.Planes[order[channel]])
        foreach (var sample in row) {
          if (isDeep)
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(at), (ushort)((sample << 6) | (sample >> 4)));
          else
            result[at] = (byte)sample;
          at += 3 * sampleSize;
        }
    }

    return result;
  }
}

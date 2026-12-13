using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes the vertically stacked baseline JPEG pictures in a SigmaTel Motion Video stream.</summary>
public sealed class SmvVideoDecoder : IVideoCodecDecoder<SmvVideoDecoder> {

  private readonly MediaStreamInfo _stream;
  private readonly int _group;
  private ReadOnlyMemory<byte> _cachedPacket;
  private RawImage? _stack;
  private long _cachedGroup = -1;
  private long _nextOrdinal;

  private SmvVideoDecoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    this._stream = stream;
    this._group = SmvJpegLayout.GroupSize(stream);
  }

  public static string CodecName => "Sigmatel Motion Video (SMV JPEG)";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(SmvJpegLayout.Tag)
      || string.Equals(stream.CodecId, "smvjpeg", StringComparison.OrdinalIgnoreCase));

  public static SmvVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var ordinal = packet.PresentationTimestamp ?? this._nextOrdinal;
    if (ordinal < 0 || ordinal == long.MaxValue || packet.Data.IsEmpty
        || this._stream.DeclaredFrameCount is { } count && ordinal >= count)
      throw new InvalidDataException("Invalid SMV logical picture ordinal or empty JPEG.");

    var slice = (int)(ordinal % this._group);
    if (this._stack == null || this._cachedGroup != ordinal - slice || !this._cachedPacket.Equals(packet.Data)) {
      var visible = this._stream.DeclaredFrameCount is { } total
        ? (int)Math.Min(this._group, total - (ordinal - slice)) : this._group;
      SmvJpegLayout.ValidateJpeg(packet.Data.Span, this._stream.Width, this._stream.Height, this._group, visible);
      JpegFile decoded;
      try {
        decoded = JpegReader.FromSpan(packet.Data.Span);
      } catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException or DivideByZeroException) {
        throw new InvalidDataException("Malformed SMV JPEG payload.", ex);
      }
      if (decoded.Width != this._stream.Width || decoded.Height < (long)this._stream.Height * visible
          || decoded.Height > (long)this._stream.Height * this._group
          || decoded.RgbPixelData is not { } pixels || pixels.LongLength != (long)decoded.Width * decoded.Height * 3)
        throw new InvalidDataException("Invalid decoded SMV JPEG geometry or pixels.");
      this._stack = new() {
        Width = decoded.Width, Height = decoded.Height, Format = PixelFormat.Rgb24, PixelData = pixels,
      };
      this._cachedGroup = ordinal - slice;
      this._cachedPacket = packet.Data;
    }

    var height = this._stream.Height;
    var width = this._stream.Width;
    if ((long)(slice + 1) * height > this._stack.Height)
      throw new InvalidDataException("SMV JPEG does not contain the requested sub-frame.");
    var length = checked(width * height * 3);
    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Rgb24,
      PixelData = this._stack.PixelData.AsSpan(slice * length, length).ToArray(),
    };
    this._nextOrdinal = ordinal + 1;
    return true;
  }
}

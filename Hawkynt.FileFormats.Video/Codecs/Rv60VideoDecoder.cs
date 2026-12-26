using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.RealVideo6;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes RealVideo 6 (<c>RV60</c>, "RealVideo HD"), as carried in RealMedia HD (<c>.rmhd</c>) files.</summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/rv60dec.c</c> and <c>rv60dsp.c</c> (LGPL-2.1-or-later), with
/// the tables of <c>rv60data.h</c> and <c>rv60vlcs.h</c> copied exactly. Pictures come out in display
/// order: an I or P picture is held back until the next one arrives, as FFmpeg's decoder holds it, and
/// B pictures are returned as soon as they are decoded. A picture that needs a reference this decoder
/// has not seen — a P picture before any I picture, as after a seek — is skipped, which is what FFmpeg
/// does with it as well. Damaged pictures are refused rather than concealed.
/// </remarks>
public sealed class Rv60VideoDecoder : IVideoCodecDecoder<Rv60VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RV60");

  /// <summary>The most luma samples a picture may have: 8192x4352, far beyond any RealVideo 6 profile.</summary>
  /// <remarks>
  /// The header can state up to 8192x8188. Three such pictures and their side information pass the
  /// memory a read is allowed, so the bound is set where three padded pictures stay well within it.
  /// </remarks>
  internal const long MAX_SAMPLES = 8192L * 4352;

  private Rv60Frame? _last;
  private Rv60Frame? _next;

  private Rv60VideoDecoder() { }

  public static string CodecName => "RealVideo 6 (RV60)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static Rv60VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"This stream is coded with {stream.Codec}, not RealVideo 6 (RV60).");

    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    var reader = new Rv60BitReader(data);
    var header = Rv60FrameHeader.Read(ref reader);
    if (reader.IsOverrun)
      throw new InvalidDataException($"This RealVideo 6 picture is {data.Length} bytes, too short for its own header.");

    _CheckGeometry(header, data.Length);

    var isBidirectional = header.Type == Rv60PictureType.Bidirectional;
    if (!isBidirectional)
      (this._last, this._next) = (this._next, this._last);

    if ((header.Type == Rv60PictureType.Predicted && this._last == null)
        || (isBidirectional && (this._last == null || this._next == null)))
      return false;

    // A change of size drops every reference, as FFmpeg's decoder does.
    if (this._last is { } last && (last.Width != header.Width || last.Height != header.Height))
      this._last = null;
    if (this._next is { } next && (next.Width != header.Width || next.Height != header.Height))
      this._next = null;

    var current = new Rv60Frame(header.Width, header.Height);
    var picture = new Rv60Picture(header, current, this._last, this._next);
    Rv60SliceDecoder.DecodePicture(picture, data, ref reader);

    Rv60Frame? shown;
    if (isBidirectional)
      shown = current;
    else {
      shown = this._last;
      this._next = current;
    }

    if (shown == null)
      return false;

    frame = _ToImage(shown);
    return true;
  }

  public IEnumerable<RawImage> Flush() {
    if (this._next == null)
      yield break;

    var held = this._next;
    this._next = null;
    yield return _ToImage(held);
  }

  internal static void _CheckGeometry(Rv60FrameHeader header, int packetLength) {
    var alignedWidth = (header.Width + 15L) & ~15L;
    var alignedHeight = (header.Height + 15L) & ~15L;
    if (alignedWidth * alignedHeight > MAX_SAMPLES)
      throw new NotSupportedException(
        $"This RealVideo 6 picture states {header.Width}x{header.Height}, more than the {MAX_SAMPLES} samples this decoder allows a picture.");

    // Every 64x64 unit costs at least one bit, so a picture's units are bounded by its packet.
    var units = ((header.Width + 63L) >> 6) * ((header.Height + 63L) >> 6);
    if (units > packetLength * 8L)
      throw new InvalidDataException(
        $"This RealVideo 6 picture states {header.Width}x{header.Height}, {units} units of 64x64, in a packet of only {packetLength} bytes.");
  }

  private static RawImage _ToImage(Rv60Frame frame) => new() {
    Width = frame.Width,
    Height = frame.Height,
    Format = PixelFormat.Yuv420P8,
    PixelData = frame.ToYuv420(),
  };
}

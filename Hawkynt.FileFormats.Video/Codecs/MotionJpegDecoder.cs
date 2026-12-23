using System;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Motion JPEG: each packet is a whole JPEG, <c>FF D8</c> through <c>FF D9</c>.
/// </summary>
/// <remarks>
/// The entire codec is "hand the packet to the JPEG reader". That is not an oversight — Motion JPEG
/// genuinely is a sequence of independent JPEGs, with no prediction between them and no state
/// carried across, which is why cameras can write one a frame at a time.
/// <para/>
/// It is worth having as a codec rather than as a special case inside a container precisely because
/// it appears in more than one: an <c>MJPG</c> AVI's packets are Motion JPEG and so is the whole of a
/// raw <c>.mjpg</c> stream, and both now reach this one decoder without either container knowing
/// about JPEG or about each other.
/// </remarks>
public sealed class MotionJpegDecoder : IVideoCodecDecoder<MotionJpegDecoder> {

  /// <summary><c>MJPG</c> as it sits in a little-endian four-character code field.</summary>
  private static readonly CodecTag _MJPG = CodecTag.FromCharacters("MJPG");

  /// <summary>What the same codec is called in an ISO base media file's sample entry.</summary>
  private static readonly CodecTag _JPEG = CodecTag.FromCharacters("jpeg");

  /// <summary>What Matroska calls it, which is a string because Matroska has no code field at all.</summary>
  private const string _MATROSKA_CODEC_ID = "V_MJPEG";

  private readonly bool _swfAlpha;

  private MotionJpegDecoder(bool swfAlpha) => this._swfAlpha = swfAlpha;

  public static string CodecName => "Motion JPEG";

  /// <summary>
  /// Takes a stream tagged <c>MJPG</c> or <c>jpeg</c> in either case, or named <c>V_MJPEG</c>.
  /// </summary>
  /// <remarks>
  /// ffprobe reads a container patched from <c>MJPG</c> to <c>mjpg</c> as the same codec with the
  /// same frame count, so a decoder that took only one spelling would refuse a file every other tool
  /// plays.
  /// <para/>
  /// The other two are the same codec under the names different containers give it: ffmpeg's MOV
  /// muxer writes <c>jpeg</c> into the sample entry where its AVI muxer writes <c>MJPG</c>, and its
  /// Matroska muxer writes no code at all but a <c>CodecID</c> of <c>V_MJPEG</c> — for streams that
  /// are byte for byte the same JPEGs. Three spellings and one codec is exactly the case the
  /// demux/decode split is for: the codec collects the spellings, and no container has to know what
  /// the others call it.
  /// <para/>
  /// <b>Two codes that look like a fourth spelling are not one, and are refused.</b> ffmpeg folds
  /// both into the one decoder it has, so a table copied from it would put them here; each was tried
  /// against this decoder instead, and each mis-decodes rather than fails.
  /// <list type="bullet">
  /// <item><c>LJPG</c> is lossless JPEG, which is a different coding process and not a different
  /// container's word for this one. Its pictures carry an <c>SOF3</c> frame header, no quantisation
  /// table at all, and a scan header naming a predictor rather than a coefficient range — predictive
  /// coding where this reads the DCT. ffmpeg has a second codec id for exactly that reason, and its
  /// own AVI muxer refuses to write <c>MJPG</c> over such a stream.</item>
  /// <item><c>MJPA</c> is QuickTime Motion JPEG-A, whose unit is a field and not a picture. Each
  /// field is a complete JPEG behind an <c>APP1</c> marker beginning <c>mjpg</c> that states the
  /// field's size and where its own headers and data start, and interlaced material — which is what
  /// the format exists for — puts two of them in one packet, each of half the frame's height. The
  /// reader below stops at the first <c>EOI</c>, so such a packet yields the first field: a picture
  /// of half the height, with no error anywhere, which is the one outcome worse than refusing the
  /// stream. Nothing in the code says which of the two a file holds, so taking the tag would mean
  /// halving every interlaced one. Motion JPEG-B is already a decoder of its own here, and A needs
  /// one too.</item>
  /// </list>
  /// </remarks>
  public static bool Accepts(MediaStreamInfo stream) {
    System.ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
           && (stream.Codec.EqualsIgnoringCase(_MJPG)
               || stream.Codec.EqualsIgnoringCase(_JPEG)
               || string.Equals(stream.CodecId, _MATROSKA_CODEC_ID, System.StringComparison.OrdinalIgnoreCase));
  }

  public static MotionJpegDecoder Create(MediaStreamInfo stream) {
    System.ArgumentNullException.ThrowIfNull(stream);

    return new(string.Equals(stream.CodecId, "SWF:JPEG", StringComparison.Ordinal));
  }

  /// <summary>
  /// Decodes one packet, which for this codec always produces exactly one picture.
  /// </summary>
  /// <remarks>
  /// The dimensions the container declared are deliberately not checked against the ones the JPEG
  /// states. Where the two disagree it is the JPEG that is right — it is the thing that was actually
  /// coded — and a reader that trusted the container's copy would hand back a picture cut to a size
  /// nothing in the file has.
  /// </remarks>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = JpegFile.ToRawImage(JpegReader.FromSpan(this._swfAlpha ? JoinSwfSegments(packet.Data.Span) : packet.Data.Span));
    if (!this._swfAlpha || packet.ContainerPrivateData.IsEmpty)
      return true;

    var count = (long)frame.Width * frame.Height;
    if (count <= 0 || count > int.MaxValue / 4)
      throw new InvalidDataException("SWF JPEG3 alpha dimensions exceed the supported bound.");
    var pixels = (int)count;
    var alpha = new byte[pixels];
    using var input = new MemoryStream(packet.ContainerPrivateData.ToArray(), writable: false);
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    try {
      zlib.ReadExactly(alpha);
      if (zlib.ReadByte() != -1)
        throw new InvalidDataException("SWF JPEG3 alpha plane exceeds the JPEG dimensions.");
    } catch (EndOfStreamException ex) {
      throw new InvalidDataException("SWF JPEG3 alpha plane is shorter than the JPEG dimensions.", ex);
    }

    var rgb = frame.ToRgb24();
    var rgba = new byte[pixels * 4];
    // SWF stores premultiplied JPEG colors; clamp JPEG rounding artifacts to opacity
    // and recover the straight-alpha representation used by RawImage.
    for (var i = 0; i < pixels; ++i) {
      var a = alpha[i];
      for (var channel = 0; channel < 3; ++channel)
        rgba[i * 4 + channel] = a == 0 ? (byte)0
          : (byte)((Math.Min(rgb[i * 3 + channel], a) * 255 + a / 2) / a);
      rgba[i * 4 + 3] = a;
    }
    frame = new() { Width = frame.Width, Height = frame.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
    return true;
  }

  /// <summary>
  /// Joins the SOI…EOI segments a SWF JPEG may be split into into one JPEG.
  /// </summary>
  /// <remarks>
  /// The SWF specification (DefineBitsJPEG2) lets the data start with an erroneous <c>FF D9 FF D8</c>
  /// and lets encoding tables and image travel as two complete segments, the first holding no frame;
  /// Flash Player reads them as one. <c>80bOOOPICdb.swf</c> in FFmpeg's SWF corpus carries a 574-byte
  /// table segment before its picture. Markers are walked, so bytes inside a marker segment or the
  /// entropy-coded data are never mistaken for a boundary; anything unexpected returns the data unchanged
  /// for the JPEG reader to judge.
  /// </remarks>
  internal static ReadOnlySpan<byte> JoinSwfSegments(ReadOnlySpan<byte> data) {
    var start = data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD9 && data[2] == 0xFF && data[3] == 0xD8 ? 4 : 0;
    if (data.Length - start < 4 || data[start] != 0xFF || data[start + 1] != 0xD8)
      return data;

    var output = new MemoryStream(data.Length);
    output.Write(data.Slice(start, 2));
    var at = start + 2;
    while (at + 1 < data.Length) {
      if (data[at] != 0xFF)
        return data;
      var marker = data[at + 1];
      if (marker == 0xFF) {
        ++at;
        continue;
      }
      if (marker == 0xD9) {
        if (at + 3 < data.Length && data[at + 2] == 0xFF && data[at + 3] == 0xD8) {
          at += 4;
          continue;
        }
        output.Write(data.Slice(at, 2));
        return output.ToArray();
      }
      if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) {
        output.Write(data.Slice(at, 2));
        at += 2;
        continue;
      }
      if (at + 3 >= data.Length)
        return data;
      var length = data[at + 2] << 8 | data[at + 3];
      if (length < 2 || at + 2 + length > data.Length)
        return data;
      output.Write(data.Slice(at, 2 + length));
      at += 2 + length;
      if (marker != 0xDA)
        continue;

      // Entropy-coded data runs to the next marker that is neither a stuffed zero nor a restart.
      var end = at;
      while (end + 1 < data.Length && !(data[end] == 0xFF && data[end + 1] is not 0x00 and not (>= 0xD0 and <= 0xD7)))
        ++end;
      output.Write(data[at..end]);
      at = end;
    }

    return data;
  }
}

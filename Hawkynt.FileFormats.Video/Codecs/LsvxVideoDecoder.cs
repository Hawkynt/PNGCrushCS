using System;
using System.IO;
using FileFormat.Codecs.H263;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Reads the documented Vianet Lightning Strike packet envelope and conventional H.263 I/P pictures.
/// </summary>
/// <remarks>
/// The proprietary wavelet intra mode, extended scanline fill and any H.263 tools the shared
/// parser does not implement are refused. Vendor-oracle conformance is not established.
/// </remarks>
public sealed class LsvxVideoDecoder : IVideoCodecDecoder<LsvxVideoDecoder> {

  private static readonly CodecTag _LSVX = CodecTag.FromCharacters("LSVX");
  private static readonly CodecTag _LSVM = CodecTag.FromCharacters("LSVM");

  private H263Frame? _reference;
  private H263PictureHeader? _geometry;

  private LsvxVideoDecoder() { }

  public static string CodecName => "Vianet LSVX / LSVM";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
           && (stream.Codec.EqualsIgnoringCase(_LSVX) || stream.Codec.EqualsIgnoringCase(_LSVM));
  }

  public static LsvxVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Lightning Strike does not support codec tag {stream.Codec}.");

    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    try {
      frame = this._Decode(data);
      return true;
    } catch (Exception error) when (error is InvalidDataException or NotSupportedException) {
      // A missed reference picture makes the subsequent prediction chain untrustworthy.
      this._reference = null;
      this._geometry = null;
      throw;
    }
  }

  private RawImage _Decode(ReadOnlySpan<byte> data) {
    if (data.Length < 5)
      throw new InvalidDataException("The Lightning Strike packet has an incomplete five-byte envelope.");

    var kind = data[1];
    if (kind == 0x05) {
      if (data.Length != 5)
        throw new InvalidDataException("A Lightning Strike skip packet must contain only its envelope.");

      if (this._reference is not { } previous || this._geometry is not { } geometry)
        throw new InvalidDataException("A Lightning Strike skip packet arrived before a reference picture.");

      return _ToImage(previous, geometry);
    }

    if (kind is not (0x01 or 0x08 or 0x09))
      throw new NotSupportedException($"Lightning Strike packet type 0x{kind:X2} is not documented.");

    var offset = 5;
    if (data[0] == 0x78 && kind == 0x01) {
      offset = 13;
      if (data.Length < offset)
        throw new InvalidDataException("The extended Lightning Strike envelope lacks its eight-byte version field.");

      if (data[2] != 0)
        throw new NotSupportedException("Lightning Strike's nonzero starting scanline and fill mode is not implemented.");
    }

    var payload = data[offset..];
    if (payload.Length < 3 || payload[0] != 0 || payload[1] != 0 || (payload[2] & 0xFC) != 0x80)
      throw new InvalidDataException("The Lightning Strike picture does not begin with an H.263 picture start code.");

    // H.263BitReader addresses bits with Int32.
    if (payload.Length > int.MaxValue / 8)
      throw new InvalidDataException("The Lightning Strike picture exceeds the H.263 bit reader's address range.");

    _RefuseWaveletPicture(payload);

    var reader = new H263BitReader(payload);
    reader.Skip(22);
    var header = H263PictureHeader.Parse(ref reader);

    if (header.IsBidirectional)
      throw new NotSupportedException("Lightning Strike bidirectional pictures are not verified.");

    if (!header.IsIntra && (this._reference == null || this._geometry == null))
      throw new InvalidDataException("A Lightning Strike predicted picture arrived before an intra picture.");

    if (!header.IsIntra && !this._geometry!.SameGeometryAs(header))
      throw new InvalidDataException("A Lightning Strike predicted picture changes the reference geometry.");

    var target = new H263Frame(header.MacroblockWidth, header.MacroblockHeight);
    var picture = H263PictureDecoder.BeginPicture(header, target, this._reference);
    picture.DecodePicture(ref reader);
    var result = _ToImage(target, header);

    this._reference = target;
    this._geometry = header;
    return result;
  }

  private static void _RefuseWaveletPicture(ReadOnlySpan<byte> payload) {
    var reader = new H263BitReader(payload);
    reader.Skip(35); // PSC, temporal reference, and the five bits before source format.
    if (reader.ReadBits(3) != 7)
      return;

    var ufep = reader.ReadBits(3);
    if (ufep == 1)
      _ = reader.ReadBits(18); // OPPTYPE, including marker and reserved bits.
    else if (ufep != 0)
      return; // The shared header parser reports unsupported UFEP values.

    if (reader.ReadBits(3) == 7)
      throw new NotSupportedException("Lightning Strike wavelet-coded intra pictures (MPPTYPE 7) are not implemented.");
  }

  private static RawImage _ToImage(H263Frame frame, H263PictureHeader header) => new() {
    Width = header.Width,
    Height = header.Height,
    Format = PixelFormat.Rgb24,
    PixelData = H263ColorConversion.ToRgb24(frame, header.Width, header.Height),
  };
}

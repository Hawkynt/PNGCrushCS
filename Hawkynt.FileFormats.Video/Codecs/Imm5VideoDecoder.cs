using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Infinity IMM5 packets through the managed AVC and HEVC decoders.</summary>
public sealed class Imm5VideoDecoder : IVideoCodecDecoder<Imm5VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("IMM5");
  private readonly H264VideoDecoder _avc;
  private readonly H265VideoDecoder _hevc;
  private IVideoFrameDecoder _active;

  private Imm5VideoDecoder(MediaStreamInfo stream) {
    // AVI's BITMAPINFOHEADER is not an AVC or HEVC configuration record.
    var elementary = new MediaStreamInfo { Index = stream.Index, Kind = MediaStreamKind.Video };
    this._avc = H264VideoDecoder.Create(elementary);
    this._hevc = H265VideoDecoder.Create(elementary);
    this._active = this._avc;
  }

  public static string CodecName => "Infinity IMM5";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "imm5", StringComparison.OrdinalIgnoreCase));
  }

  public static Imm5VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    var data = Imm5Packet.Unwrap(packet.Data, out var hevc);
    this._active = hevc ? this._hevc : this._avc;
    return this._active.TryDecode(packet with { Data = data }, out frame);
  }

  public IEnumerable<RawImage> Flush() => this._active.Flush();
}

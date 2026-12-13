using System;
using FileFormat.Codecs.H264;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent AVC IDRs in Infinity IMM5's fixed-table or in-band envelope.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Imm5VideoEncoder : IVideoCodecEncoder<Imm5VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("IMM5");
  private const byte _TYPE = 2;
  private readonly H264VideoEncoder _avc;
  private readonly MediaStreamInfo _stream;
  private readonly byte _index;
  private readonly H264SequenceParameterSet? _sequence;
  private readonly H264PictureParameterSet? _picture;
  private int _idrPicId;

  private Imm5VideoEncoder(MediaStreamInfo stream) {
    this._avc = H264VideoEncoder.Create(stream);
    this._index = Imm5Packet.FixedIndex(stream.Width, stream.Height);
    if (this._index != 0) {
      this._sequence = Imm5Packet.Sequence(this._index);
      this._picture = Imm5Packet.Picture(_TYPE);
    }

    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height, BitsPerPixel = 12,
      FrameRate = stream.FrameRate, TimeBase = stream.TimeBase, DeclaredFrameCount = stream.DeclaredFrameCount,
      Name = stream.Name, Language = stream.Language,
    };
  }

  public static string CodecName => "Infinity IMM5";
  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) => Imm5VideoDecoder.Accepts(stream);

  public static Imm5VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var data = this._avc.EncodeIndependentIdr(frame, this._sequence, this._picture, this._idrPicId);
    this._idrPicId ^= 1;
    packet = new(this._stream.Index, Imm5Packet.Wrap(data, _TYPE, this._index),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}

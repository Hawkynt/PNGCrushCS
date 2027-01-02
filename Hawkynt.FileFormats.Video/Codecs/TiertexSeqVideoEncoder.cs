using System;
using System.IO;
using FileFormat.Codecs.TiertexSeq;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Tiertex SEQ pictures.</summary>
/// <remarks>
/// Colours are what the format holds, 256 of six bits for each picture. Blocks are exact as long as the chunks of a film can
/// bring the data in time, and lose detail where it is seen least when they cannot.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class TiertexSeqVideoEncoder : IVideoCodecEncoder<TiertexSeqVideoEncoder> {

  private readonly MediaStreamInfo _requested;
  private readonly TiertexSeqClock _clock;
  private readonly VgaPaletteMapper _mapper = new(256, replicate: true);
  private readonly TiertexSeqBlockCoder _coder = new();
  private readonly TiertexSeqReserve _reserve = new();
  private readonly byte[] _shown = new byte[TiertexSeqBlocks.Pixels];
  private readonly byte[] _slots = new byte[256];
  private byte[] _colors = [];
  private byte[] _mapped = [];
  private long _count;

  private TiertexSeqVideoEncoder(MediaStreamInfo stream) {
    TiertexSeqBlocks.CheckSize(stream);
    this._requested = stream;
    this._clock = new(stream);
  }

  public static string CodecName => TiertexSeqVideoDecoder.CodecName;
  public static CodecTag Codec => TiertexSeqVideoDecoder.Tag;

  public static TiertexSeqVideoEncoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var (indices, colors) = this._mapper.Map(frame, TiertexSeqBlocks.Width, TiertexSeqBlocks.Height);
    if (frame.Format == PixelFormat.Indexed8)
      (this._colors, this._mapped) = (colors, []);
    else
      this._KeepSlots(indices, colors);

    var time = Math.Max(0, presentationTimestamp ?? this._count);
    var picture = this._coder.Encode(indices, this._shown, this._colors, this._reserve.RoomAt(this._clock.IsKnown ? this._clock.ChunkAt(time) : this._count));
    this._reserve.Spend(picture.Length);
    TiertexSeqBlocks.Decode(picture, this._shown);

    byte[] data = [TiertexSeqVideoDecoder.HasPalette | TiertexSeqVideoDecoder.HasPicture, .. this._colors, .. picture];
    packet = new(this._requested.Index, data,
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: this._count == 0 || TiertexSeqBlocks.StandsAlone(picture));
    ++this._count;
    return true;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = Codec,
    Handler = Codec,
    CodecId = TiertexSeqVideoDecoder.CodecId,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = TiertexSeqBlocks.Width,
    Height = TiertexSeqBlocks.Height,
    BitsPerPixel = 8,
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>Puts new colours where the old palette has the most similar ones, so that what stays in the picture keeps its indices.</summary>
  private void _KeepSlots(byte[] indices, byte[] colors) {
    if (!colors.AsSpan().SequenceEqual(this._mapped)) {
      var old = this._colors;
      for (var i = 0; i < 256; ++i)
        this._slots[i] = (byte)i;
      if (old.Length != 0)
        _Match(old, colors, this._slots);

      this._mapped = colors;
      this._colors = new byte[colors.Length];
      for (var i = 0; i < 256; ++i)
        colors.AsSpan(3 * i, 3).CopyTo(this._colors.AsSpan(3 * this._slots[i]));
    }

    for (var i = 0; i < indices.Length; ++i)
      indices[i] = this._slots[indices[i]];
  }

  /// <summary>Pairs each new colour with an old one, the closest pairs first.</summary>
  private static void _Match(byte[] old, byte[] colors, byte[] slots) {
    var pairs = new int[256 * 256]; // distance, below 2^14, then the new and the old index
    for (var i = 0; i < pairs.Length; ++i)
      pairs[i] = TiertexSeqBlockCoder.Distance(colors, i >> 8, old, i & 255) << 16 | i;
    Array.Sort(pairs);

    Span<bool> isPlaced = stackalloc bool[256], isTaken = stackalloc bool[256];
    foreach (var pair in pairs) {
      var (color, slot) = (pair >> 8 & 255, pair & 255);
      if (isPlaced[color] || isTaken[slot])
        continue;

      isPlaced[color] = isTaken[slot] = true;
      slots[color] = (byte)slot;
    }
  }
}

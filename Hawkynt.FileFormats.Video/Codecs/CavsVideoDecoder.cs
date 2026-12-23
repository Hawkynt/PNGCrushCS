using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using FileFormat.Codecs.Cavs;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Chinese AVS video: AVS1-P2 (GB/T 20090.2) JiZhun profile and AVS+ (AVS1-P16,
/// GY/T 257.1) Broadcasting profile, 8-bit 4:2:0.
/// </summary>
/// <remarks>
/// A conversion of FFmpeg's LGPL-2.1-or-later <c>cavs</c> decoder as it stands on FFmpeg master in
/// December 2026 (see <c>Cavs/THIRD-PARTY-NOTICE.FFmpeg-cavs.txt</c> and <c>Cavs/SPEC.md</c>): I, P
/// and B pictures, frame and field coding, B direct and symmetric prediction, 2D-VLC and the AVS+
/// arithmetic coder (AEC), the 8x8 integer transform, weighted quantisation, the in-loop deblocking
/// filter and the Annex A pseudo start code removal. Every sample in FFmpeg's FATE <c>cavs/</c>
/// directory that FFmpeg itself decodes, and the samples.ffmpeg.org <c>AVS/</c> streams, decode
/// identically to it, frame for frame.
/// <para/>
/// Refused by name: 4:2:2 chroma (<c>chroma_format</c> 2), weighted prediction
/// (<c>slice_weighting_flag</c>, which FFmpeg does not implement either), profiles other than JiZhun
/// and Broadcasting, a picture size that changes inside the stream, and pictures larger than
/// 8192x4320.
/// <para/>
/// Packets may be whole pictures or any slice of the elementary stream: the bytes are reassembled
/// and cut where the next picture or sequence header begins, as FFmpeg's parser cuts them. A picture
/// is therefore decoded once the start code after it has arrived, or on <see cref="Flush"/>. Pictures
/// come out in display order; with <c>low_delay</c> zero an I or P picture is held back until the
/// next one, as FFmpeg holds it. A picture whose data is damaged throws
/// <see cref="InvalidDataException"/> and is dropped with the references unchanged, which
/// is what FFmpeg does with it, so decoding can continue with the next packet.
/// </remarks>
public sealed class CavsVideoDecoder : IVideoCodecDecoder<CavsVideoDecoder> {

  /// <summary>The code containers name Chinese AVS by: <c>cavs</c>, and <c>CAVS</c> in AVI (compared ignoring case).</summary>
  private static readonly CodecTag[] _Tags = [
    CodecTag.FromCharacters("cavs"),
  ];

  private readonly CavsDecoderCore _core = new();
  private readonly CavsUnitAssembler _assembler = new();
  private readonly Queue<byte[]> _pendingUnits = new();
  private readonly Queue<RawImage> _ready = new();
  private readonly List<byte[]> _userData = [];

  private CavsVideoDecoder(ReadOnlyMemory<byte> privateData) {
    var header = privateData.Span;
    if (header.Length > 4 && header[0] == 0 && header[1] == 0 && header[2] == 1 && header[3] == CavsDecoderCore.SequenceStartCode)
      this._core.DecodeUnit(header.ToArray());
  }

  public static string CodecName => "Chinese AVS (AVS1-P2 JiZhun / AVS+ Broadcasting)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;

    foreach (var tag in _Tags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return string.Equals(stream.CodecId, "cavs", StringComparison.OrdinalIgnoreCase);
  }

  public static CavsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream.CodecPrivateData);
  }

  /// <summary>The user_data units (clause 7.2.2.3) met so far, payload only, in stream order; the last 64 are kept.</summary>
  public IReadOnlyList<byte[]> UserData => this._userData;

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    foreach (var unit in this._assembler.Push(packet.Data.Span))
      this._pendingUnits.Enqueue(unit);

    this._DecodePending();
    return this._ready.TryDequeue(out frame!);
  }

  /// <summary>
  /// Decodes what is left — the last picture, which no following start code completed — and hands
  /// back every picture still held. A damaged last picture is reported after the pictures before it
  /// have been handed back, so a cut-off stream loses that picture only.
  /// </summary>
  public IEnumerable<RawImage> Flush() {
    if (this._assembler.Finish() is { } last)
      this._pendingUnits.Enqueue(last);

    ExceptionDispatchInfo? failure = null;
    while (this._pendingUnits.Count > 0)
      try {
        this._DecodePending();
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
        failure ??= ExceptionDispatchInfo.Capture(exception);
      }

    if (this._core.Drain() is { } held)
      this._ready.Enqueue(this._ToImage(held));

    while (this._ready.TryDequeue(out var frame))
      yield return frame;

    failure?.Throw();
  }

  /// <summary>Decodes every complete unit; one that throws is consumed first, so the next call goes on after it.</summary>
  private void _DecodePending() {
    while (this._pendingUnits.TryDequeue(out var unit)) {
      var output = this._core.DecodeUnit(unit);
      foreach (var data in this._core.UserData) {
        if (this._userData.Count == 64)
          this._userData.RemoveAt(0);
        this._userData.Add(data);
      }

      this._core.UserData.Clear();
      if (output != null)
        this._ready.Enqueue(this._ToImage(output));
    }
  }

  private RawImage _ToImage(CavsFrame frame) => RawImageFactory.FromYuv420P8(
    this._core.Width,
    this._core.Height,
    frame.Luma,
    frame.LumaStride,
    frame.Cb,
    frame.Cr,
    frame.ChromaStride,
    colorInfo: RawImageColorInfo.Bt601Limited);
}

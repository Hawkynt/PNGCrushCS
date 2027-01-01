using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.H265;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes every view of a multiview H.265 stream (MV-HEVC, ITU-T H.265, Annex G), such as the two eyes of a spatial
/// video.
/// </summary>
/// <remarks>
/// The index of a view is the <c>ViewId</c> the stream gives it, or its place where the stream gives all the same one.
/// Which eye a view is for is known only where a three dimensional reference displays message says so. Depth and
/// transparency layers are no views and are left out; so are the lower qualities of a view coded in several.
/// </remarks>
public sealed class H265MultiViewDecoder {

  private readonly H265PacketReader _packets;
  private readonly H265StreamDecoder _stream = new(static set => set.EveryView());
  private readonly Queue<RawMultiViewImage> _ready = [];

  private H265MultiViewDecoder(MediaStreamInfo stream) {
    this._packets = new(stream);
    this._stream.Decode(this._packets.ParameterSets);
  }

  /// <summary>Whether the stream is H.265. Whether it has several views is only known once its parameter sets are read.</summary>
  public static bool Accepts(MediaStreamInfo stream) => H265VideoDecoder.Accepts(stream);

  /// <summary>Opens a decoder for the stream.</summary>
  public static H265MultiViewDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  /// <summary>Decodes one packet and hands out the next set of views in the order they are shown, if one is due.</summary>
  /// <exception cref="NotSupportedException">The stream has one view only, or views of different sizes or depths.</exception>
  public bool TryDecode(CodedPacket packet, out RawMultiViewImage frame) {
    this._stream.Decode(this._packets.Split(packet.Data));
    this._stream.EndOfAccessUnit();
    this._Collect();
    return this._ready.TryDequeue(out frame!);
  }

  /// <summary>Hands out the sets of views still held back for reordering.</summary>
  public IEnumerable<RawMultiViewImage> Flush() {
    this._stream.Flush();
    this._Collect();
    while (this._ready.TryDequeue(out var frame))
      yield return frame;
  }

  private void _Collect() {
    while (this._stream.TryTakeUnit(out var pictures)) {
      if (pictures.Length < 2)
        throw new NotSupportedException(
          "This H.265 stream shows a single view at this time. A multi-view picture needs at least two; H265VideoDecoder decodes one.");

      var ids = pictures.Select(this._stream.ViewOf).ToArray();
      var areDistinct = ids.Distinct().Count() == ids.Length;
      var views = new RawImageView[pictures.Length];
      for (var i = 0; i < views.Length; ++i) {
        var image = H265StreamDecoder.ToPlanarImage(pictures[i], pictures[i].Sequence);
        if (i > 0 && (image.Width != views[0].Image.Width || image.Height != views[0].Image.Height || image.Format != views[0].Image.Format))
          throw new NotSupportedException(
            $"The views of this H.265 stream are {views[0].Image.Width}x{views[0].Image.Height} {views[0].Image.Format} and "
            + $"{image.Width}x{image.Height} {image.Format}. Views that differ cannot be handed out as one picture.");

        views[i] = new(image, areDistinct ? ids[i] : i, areDistinct ? this._RoleOf(ids[i]) : RawImageViewRole.Unspecified);
      }

      this._ready.Enqueue(new(views));
    }
  }

  private RawImageViewRole _RoleOf(int view)
    => this._stream.Eyes is not { } eyes || eyes.Left == eyes.Right ? RawImageViewRole.Unspecified
      : view == eyes.Left ? RawImageViewRole.Left
      : view == eyes.Right ? RawImageViewRole.Right
      : RawImageViewRole.Unspecified;
}

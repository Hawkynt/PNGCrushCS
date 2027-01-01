using System;
using System.Collections.Generic;
using FileFormat.Codecs.DolbyVision;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Dolby Vision films: an H.265 or AV1 base layer composed by the metadata of each picture.</summary>
/// <remarks>
/// Pictures come out as <see cref="PixelFormat.Rgb48"/> in BT.2100 PQ with the primaries of BT.2020. Profiles 5, 7 with its
/// enhancement layer, 8, 10 and the base view of 20 are composed. Profile 4 is refused, for the transfer curve of its result
/// is not known; so are the profiles over H.264.
/// <para/>
/// Most of these streams have a base layer any player can show, and <see cref="Hawkynt.FileFormats.Video.VideoFormatRegistry"/> leaves those to the
/// decoder of that layer unless the stream is tagged as Dolby Vision. <see cref="Create"/> composes them all the same. The
/// display metadata is handed out in <see cref="Metadata"/> and not applied.
/// </remarks>
public sealed class DolbyVisionVideoDecoder : IVideoCodecDecoder<DolbyVisionVideoDecoder> {

  private static readonly CodecTag[] _HevcTags = [CodecTag.FromCharacters("dvh1"), CodecTag.FromCharacters("dvhe")];
  private static readonly CodecTag _Av1Tag = CodecTag.FromCharacters("dav1");

  private readonly IDolbyVisionLayers _layers;
  private readonly Queue<DolbyVisionPicture> _ready = [];

  private DolbyVisionVideoDecoder(IDolbyVisionLayers layers) => this._layers = layers;

  public static string CodecName => "Dolby Vision";

  /// <summary>The metadata of the picture handed out last, or null before the first.</summary>
  public DolbyVisionMetadata? Metadata { get; private set; }

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (_IsTagged(stream) || DolbyVisionConfiguration.Find(stream) is { NeedsComposition: true });
  }

  /// <summary>Opens a decoder for an H.265 or AV1 stream that carries Dolby Vision metadata.</summary>
  /// <exception cref="NotSupportedException">The stream is coded otherwise, or its profile is one that cannot be composed.</exception>
  public static DolbyVisionVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    _RefuseProfile(DolbyVisionConfiguration.Find(stream));
    return new(
      stream.Codec.EqualsIgnoringCase(_Av1Tag) || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("av01")) || stream.CodecId is "av1" or "V_AV1"
        ? new DolbyVisionAv1Layers(stream)
        : _IsHevc(stream)
          ? new DolbyVisionHevcLayers(stream, null)
          : throw new NotSupportedException($"Dolby Vision over '{stream.CodecId ?? stream.Codec.ToString()}' is not supported; H.265 and AV1 are."));
  }

  /// <summary>Opens a decoder for a film of profile 7 whose two layers are tracks of their own.</summary>
  /// <param name="baseLayer">The track of the base layer.</param>
  /// <param name="enhancementLayer">The track of the enhancement layer, which holds the metadata as well.</param>
  /// <exception cref="NotSupportedException">A track is not H.265.</exception>
  public static DolbyVisionVideoDecoder CreateDualTrack(MediaStreamInfo baseLayer, MediaStreamInfo enhancementLayer) {
    ArgumentNullException.ThrowIfNull(baseLayer);
    ArgumentNullException.ThrowIfNull(enhancementLayer);
    _RefuseProfile(DolbyVisionConfiguration.Find(enhancementLayer));
    return _IsHevc(baseLayer) && _IsHevc(enhancementLayer)
      ? new(new DolbyVisionHevcLayers(baseLayer, enhancementLayer))
      : throw new NotSupportedException("The two layers of a Dolby Vision film in tracks of their own are H.265.");
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) => this._TryDecode(packet.Data, null, out frame);

  /// <summary>Decodes the packets both tracks hold for the same time, for a decoder of <see cref="CreateDualTrack"/>.</summary>
  public bool TryDecode(CodedPacket baseLayer, CodedPacket enhancementLayer, out RawImage frame)
    => this._TryDecode(baseLayer.Data, enhancementLayer.Data, out frame);

  public IEnumerable<RawImage> Flush() {
    this._Enqueue(this._layers.Flush());
    while (this._ready.TryDequeue(out var picture))
      yield return this._Compose(picture);
  }

  private bool _TryDecode(ReadOnlyMemory<byte> packet, ReadOnlyMemory<byte>? enhancement, out RawImage frame) {
    this._Enqueue(this._layers.Decode(packet, enhancement));
    if (this._ready.TryDequeue(out var picture)) {
      frame = this._Compose(picture);
      return true;
    }

    frame = null!;
    return false;
  }

  private void _Enqueue(IEnumerable<DolbyVisionPicture> pictures) {
    foreach (var picture in pictures)
      this._ready.Enqueue(picture);
  }

  private RawImage _Compose(DolbyVisionPicture picture) {
    if (picture.Rpu.Metadata.Profile == 4)
      throw _Profile4();

    var image = DolbyVisionComposer.Compose(picture.Base, picture.BaseLocation, picture.Enhancement, picture.EnhancementLocation, picture.Rpu);
    this.Metadata = picture.Rpu.Metadata;
    return image;
  }

  private static bool _IsTagged(MediaStreamInfo stream)
    => stream.Codec.EqualsIgnoringCase(_Av1Tag) || Array.Exists(_HevcTags, tag => stream.Codec.EqualsIgnoringCase(tag));

  private static bool _IsHevc(MediaStreamInfo stream)
    => Array.Exists(_HevcTags, tag => stream.Codec.EqualsIgnoringCase(tag)) || H265VideoDecoder.IsHevc(stream);

  private static void _RefuseProfile(DolbyVisionConfiguration? configuration) {
    if (configuration is { Profile: 4 })
      throw _Profile4();
  }

  private static NotSupportedException _Profile4()
    => new("Dolby Vision of profile 4 cannot be composed: the transfer curve of its result is not described anywhere.");
}

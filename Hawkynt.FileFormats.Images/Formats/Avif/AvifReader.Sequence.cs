using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avif.Codec;
using FileFormat.Heif;

namespace FileFormat.Avif;

public static partial class AvifReader {

  /// <summary>
  /// The most decoded bytes a sequence may produce. Frames are decoded eagerly, so a short file whose
  /// track claims many large pictures is refused before it is decoded.
  /// </summary>
  private const long _MAX_SEQUENCE_BYTES = 384L * 1024 * 1024;

  /// <summary>A file's frames and what its track says about them.</summary>
  private sealed record _Sequence(IReadOnlyList<AvifFrame> Frames, int? PlayCount, byte[]? Exif, byte[]? Xmp, byte[]? IccProfile) {
    internal static readonly _Sequence None = new([], null, null, null, null);
  }

  private static IsoBmffTrack? _ColourTrack(IReadOnlyList<IsoBmffTrack> tracks)
    => tracks.FirstOrDefault(t => t.Handler is "pict" or "vide" && t.AuxiliaryFor.Count == 0 && t.SampleEntry == "av01");

  /// <summary>
  /// The alpha track of a colour track. Depth maps and other auxiliary tracks refer to it the same way
  /// and are told apart by their <c>auxi</c> box; a track without one is alpha, as libavif wrote it in its
  /// first versions.
  /// </summary>
  private static IsoBmffTrack? _AlphaTrack(IReadOnlyList<IsoBmffTrack> tracks, IsoBmffTrack colour)
    => tracks.FirstOrDefault(t => t.SampleEntry == "av01" && t.AuxiliaryFor.Contains(colour.TrackId)
                                  && (!t.SampleEntryChildren.TryGetValue("auxi", out var type) || AvifItemLayout.IsAlphaType(type)));

  /// <summary>
  /// Decodes an AVIF image sequence (<c>avis</c>): the first non-auxiliary <c>pict</c> track coded as
  /// <c>av01</c>, plus its alpha track, if any. No frames when the file has no such track.
  /// </summary>
  /// <remarks>
  /// Each track keeps its own decoder from the first sample to the last, because a sample may refer to
  /// the pictures before it.
  /// </remarks>
  private static _Sequence _DecodeSequence(byte[] bytes) {
    var tracks = IsoBmffTracks.Read(bytes);
    var colour = _ColourTrack(tracks);
    if (colour == null || colour.Samples.Count == 0)
      return _Sequence.None;

    var alpha = _AlphaTrack(tracks, colour);
    if (alpha != null && alpha.Samples.Count != colour.Samples.Count)
      throw new InvalidDataException(
        $"AVIF: the alpha track has {alpha.Samples.Count} samples for the colour track's {colour.Samples.Count}.");

    if (colour.Width <= 0 || colour.Height <= 0)
      throw new InvalidDataException("AVIF: the image sequence's sample entry states no picture size.");
    var perFrame = (long)colour.Width * colour.Height * (alpha != null ? 4 : 3);
    if (perFrame * colour.Samples.Count > _MAX_SEQUENCE_BYTES)
      throw new NotSupportedException(
        $"AVIF: the image sequence holds {colour.Samples.Count} pictures of {colour.Width}x{colour.Height}, more than "
        + $"the {_MAX_SEQUENCE_BYTES >> 20} MiB of decoded frames this reader keeps in memory.");

    var colourDecoder = _TrackDecoder(colour);
    var alphaDecoder = alpha != null ? _TrackDecoder(alpha) : null;
    var premultiplied = alpha != null && colour.PremultipliedBy.Contains(alpha.TrackId);
    var statedColour = _StatedColour(colour.ColourBoxes);
    var (clap, irot, imir) = (
      colour.SampleEntryChildren.GetValueOrDefault("clap"),
      colour.SampleEntryChildren.GetValueOrDefault("irot"),
      colour.SampleEntryChildren.GetValueOrDefault("imir"));
    var frames = new AvifFrame[colour.Samples.Count];
    for (var i = 0; i < frames.Length; ++i) {
      var sample = colour.Samples[i];
      var picture = _DecodeSample(colourDecoder, bytes, sample, i);
      var (width, height) = (picture.Picture.Width, picture.Picture.Height);
      if ((long)width * height * (alpha != null ? 4 : 3) > perFrame)
        throw new InvalidDataException(
          $"AVIF: frame {i + 1} is {width}x{height}, larger than the {colour.Width}x{colour.Height} its sample entry states.");

      var pixels = Av1FrameDecoder.ConvertToRgb(picture, statedColour);
      if (alphaDecoder != null)
        pixels = _Interleave(
          pixels, _AlphaPlane(_DecodeSample(alphaDecoder, bytes, alpha!.Samples[i], i), width, height), width, height, premultiplied);
      (pixels, width, height) = IsoBmffTransforms.Apply(pixels, width, height, alpha != null ? 4 : 3, clap, irot, imir);

      var duration = colour.Timescale == 0 ? 0 : (int)Math.Min(int.MaxValue, sample.Duration * 1000L / colour.Timescale);
      frames[i] = new() {
        Width = width,
        Height = height,
        PixelData = pixels,
        HasAlpha = alpha != null,
        DurationMilliseconds = duration,
        IsKeyFrame = sample.IsSync,
      };
    }

    var metadata = colour.Meta is { Length: > 4 } meta ? AvifItemLayout.ParseMeta(meta) : null;
    return new(
      frames,
      colour.PlayCount,
      _TiffOf(metadata?.FindMetadata(bytes, "Exif", null, null)),
      metadata?.FindMetadata(bytes, "mime", XmpContentType, null),
      _IccProfile(colour.ColourBoxes));
  }

  /// <summary>A decoder that has read the configuration OBUs of the track's <c>av1C</c>.</summary>
  private static Av1Decoder _TrackDecoder(IsoBmffTrack track) {
    if (!track.SampleEntryChildren.TryGetValue("av1C", out var av1C) || av1C.Length < 4)
      throw new InvalidDataException("AVIF: the av01 sample entry has no av1C box.");

    var decoder = new Av1Decoder();
    decoder.Decode(av1C, 4, av1C.Length - 4);
    return decoder;
  }

  private static Av1DecodeResult _DecodeSample(Av1Decoder decoder, byte[] file, IsoBmffSample sample, int index) {
    if (sample.Offset < 0 || sample.Size < 0 || sample.Offset > file.Length - sample.Size)
      throw new InvalidDataException($"AVIF: frame {index + 1} lies outside the file.");

    var pictures = decoder.Decode(file, sample.Offset, sample.Size);
    return pictures.Count > 0 ? pictures[^1] : throw new InvalidDataException($"AVIF: frame {index + 1} shows no picture.");
  }
}

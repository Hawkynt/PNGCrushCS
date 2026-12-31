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

  /// <summary>
  /// Decodes an AVIF image sequence (<c>avis</c>): the first non-auxiliary <c>pict</c> track coded as
  /// <c>av01</c>, plus the alpha track that references it through <c>auxl</c>, if any. Empty when the
  /// file has no such track.
  /// </summary>
  /// <remarks>
  /// Each track keeps its own decoder from the first sample to the last, because a sample may refer to
  /// the pictures before it.
  /// </remarks>
  private static IReadOnlyList<AvifFrame> _DecodeSequence(byte[] bytes) {
    var tracks = IsoBmffTracks.Read(bytes);
    var colour = tracks.FirstOrDefault(t => t.Handler is "pict" or "vide" && t.AuxiliaryFor.Count == 0 && t.SampleEntry == "av01");
    if (colour == null || colour.Samples.Count == 0)
      return [];

    var alpha = tracks.FirstOrDefault(t => t.SampleEntry == "av01" && t.AuxiliaryFor.Contains(colour.TrackId));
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
    var frames = new AvifFrame[colour.Samples.Count];
    for (var i = 0; i < frames.Length; ++i) {
      var sample = colour.Samples[i];
      var picture = _DecodeSample(colourDecoder, bytes, sample, i);
      var (width, height) = (picture.Picture.Width, picture.Picture.Height);
      if ((long)width * height * (alpha != null ? 4 : 3) > perFrame)
        throw new InvalidDataException(
          $"AVIF: frame {i + 1} is {width}x{height}, larger than the {colour.Width}x{colour.Height} its sample entry states.");

      var pixels = Av1FrameDecoder.ConvertToRgb(picture);
      if (alphaDecoder != null)
        pixels = _Interleave(
          pixels, _AlphaPlane(_DecodeSample(alphaDecoder, bytes, alpha!.Samples[i], i), width, height), width, height);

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

    return frames;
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

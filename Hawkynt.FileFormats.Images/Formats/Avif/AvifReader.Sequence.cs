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
  /// The AV1 decoder reconstructs intra-coded frames only, so a sequence decodes when every sample is a
  /// key frame or intra-only frame (as <c>avifenc --keyframe 1</c>, or libheif's intra-only GOP, write).
  /// A sample that uses inter prediction is refused by the decoder, by name.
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

    var colourHeaders = _ConfigurationObus(colour);
    var alphaHeaders = alpha != null ? _ConfigurationObus(alpha) : [];
    byte[]? colourSequence = null, alphaSequence = null;
    var frames = new AvifFrame[colour.Samples.Count];
    for (var i = 0; i < frames.Length; ++i) {
      var sample = colour.Samples[i];
      var coded = _WithHeaders(colourHeaders, ref colourSequence, bytes, sample);
      var (width, height, rgb) = Av1FrameDecoder.Decode(coded, 0, coded.Length);
      if ((long)width * height * (alpha != null ? 4 : 3) > perFrame)
        throw new InvalidDataException(
          $"AVIF: frame {i + 1} is {width}x{height}, larger than the {colour.Width}x{colour.Height} its sample entry states.");

      var pixels = rgb;
      if (alpha != null) {
        var alphaCoded = _WithHeaders(alphaHeaders, ref alphaSequence, bytes, alpha.Samples[i]);
        pixels = _Interleave(rgb, _DecodeAlphaPlane(alphaCoded, width, height), width, height);
      }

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

  /// <summary>The configuration OBUs of the track's <c>av1C</c>, which precede every sample when decoding.</summary>
  private static byte[] _ConfigurationObus(IsoBmffTrack track) {
    if (!track.SampleEntryChildren.TryGetValue("av1C", out var av1C) || av1C.Length < 4)
      throw new InvalidDataException("AVIF: the av01 sample entry has no av1C box.");
    return av1C[4..];
  }

  /// <summary>
  /// The bytes the decoder gets for one sample: the av1C configuration OBUs, then the most recent
  /// sequence header when the sample does not repeat it (encoders write it with key frames only),
  /// then the sample.
  /// </summary>
  private static byte[] _WithHeaders(byte[] headers, ref byte[]? lastSequenceHeader, byte[] file, IsoBmffSample sample) {
    var data = file.AsSpan(sample.Offset, sample.Size);
    var own = _FindSequenceHeader(data);
    byte[] carried = [];
    if (own != null)
      lastSequenceHeader = own;
    else if (headers.Length == 0 && lastSequenceHeader != null)
      carried = lastSequenceHeader;

    var result = new byte[headers.Length + carried.Length + data.Length];
    headers.CopyTo(result, 0);
    carried.CopyTo(result, headers.Length);
    data.CopyTo(result.AsSpan(headers.Length + carried.Length));
    return result;
  }

  /// <summary>The first OBU_SEQUENCE_HEADER (AV1 5.3.1, obu_type 1) in a run of sized OBUs, or <c>null</c>.</summary>
  private static byte[]? _FindSequenceHeader(ReadOnlySpan<byte> data) {
    var at = 0;
    while (at < data.Length) {
      var header = data[at];
      var type = (header >> 3) & 0xF;
      var hasExtension = (header & 0x04) != 0;
      if ((header & 0x02) == 0)
        return null; // an OBU without obu_size runs to the end; nothing after it can be found
      var cursor = at + 1 + (hasExtension ? 1 : 0);
      ulong size = 0;
      for (var i = 0; i < 8; ++i) {
        if (cursor >= data.Length)
          return null;
        var b = data[cursor++];
        size |= (ulong)(b & 0x7F) << (7 * i);
        if ((b & 0x80) == 0)
          break;
      }
      if (size > (ulong)(data.Length - cursor))
        return null;
      var end = cursor + (int)size;
      if (type == 1)
        return data[at..end].ToArray();
      at = end;
    }
    return null;
  }
}

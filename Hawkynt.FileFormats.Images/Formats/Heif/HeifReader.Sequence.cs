using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.H264;
using FileFormat.Codecs.H265;
using FileFormat.Core;

namespace FileFormat.Heif;

public static partial class HeifReader {

  /// <summary>
  /// The most decoded RGB bytes a sequence may produce. Frames are decoded eagerly into the file
  /// object, so a short file whose track claims thousands of large pictures must be refused before
  /// it is decoded rather than discovered once memory runs out.
  /// </summary>
  private const long _MAX_SEQUENCE_BYTES = 384L * 1024 * 1024;

  /// <summary>
  /// Decodes the image-sequence track of a HEIF file (ISO/IEC 23008-12 clause 7): the first
  /// non-auxiliary <c>pict</c> or <c>vide</c> track coded with HEVC, AVC or VVC. Empty when the file has
  /// no track. Alpha tracks (<c>auxl</c> references) are not applied; frames are RGB.
  /// </summary>
  private static IReadOnlyList<HeifFrame> _DecodeSequence(byte[] bytes, bool hasStillImages) {
    var track = _SequenceTrack(bytes);
    if (track == null || track.Samples.Count == 0)
      return [];

    var codec = _CodecOfTrack(track);
    if (codec == null) {
      if (hasStillImages)
        return [];
      throw new NotSupportedException(
        $"HEIF: the image sequence is coded as '{track.SampleEntry}'; only HEVC (hvc1/hev1), AVC (avc1/avc3) and VVC (vvc1/vvi1) sequences are decoded.");
    }

    if (track.Width <= 0 || track.Height <= 0)
      throw new InvalidDataException("HEIF: the image sequence's sample entry states no picture size.");
    if ((long)track.Width * track.Height * 3 * track.Samples.Count > _MAX_SEQUENCE_BYTES)
      throw new NotSupportedException(
        $"HEIF: the image sequence holds {track.Samples.Count} pictures of {track.Width}x{track.Height}, more than "
        + $"the {_MAX_SEQUENCE_BYTES >> 20} MiB of decoded frames this reader keeps in memory.");

    var configurationName = codec switch { "HEVC" => IsoBmffBox.HvcC, "AVC" => IsoBmffBox.AvcC, _ => IsoBmffBox.VvcC };
    if (!track.SampleEntryChildren.TryGetValue(configurationName, out var configuration))
      throw new InvalidDataException($"HEIF: the '{track.SampleEntry}' sample entry has no {configurationName} box.");

    // ISO/IEC 23008-12 clause 7 puts the colour description of a track in its sample entry; where
    // the entry has none the coded sequence's video usability information says it, as it does for
    // ffmpeg and libheif. A still item's colr property describes only that item.
    var entryColour = track.SampleEntryChildren.TryGetValue("colr", out var colr) ? _ReadNclxColour(colr) : null;
    var pictures = codec switch {
      "HEVC" => _DecodeHevcSamples(bytes, track, configuration, entryColour),
      "AVC" => _DecodeAvcSamples(bytes, track, configuration, entryColour),
      _ => _DecodeVvcSamples(bytes, track, configuration, entryColour),
    };
    if (pictures.Count != track.Samples.Count)
      throw new InvalidDataException(
        $"HEIF: the image sequence has {track.Samples.Count} samples but decoded to {pictures.Count} pictures.");

    CleanAperture? aperture = track.SampleEntryChildren.TryGetValue(IsoBmffBox.Clap, out var clap) && clap.Length >= 32
      ? CleanAperture.Read(clap)
      : null;

    var frames = new HeifFrame[pictures.Count];
    for (var i = 0; i < pictures.Count; ++i) {
      var rgb = pictures[i].Format == PixelFormat.Rgb24 ? pictures[i] : FastRawImageConverter.Convert(pictures[i], PixelFormat.Rgb24);
      var (pixels, width, height) = (rgb.PixelData, rgb.Width, rgb.Height);
      if (aperture != null && IsoBmffTransforms.TryResolveCleanAperture(aperture.Value, width, height, out var x, out var y, out var w, out var h)) {
        pixels = IsoBmffTransforms.Crop(pixels, width, x, y, w, h, 3);
        width = w;
        height = h;
      }

      // libheif codes the picture padded to whole coding blocks and states the real size only in
      // the sample entry; frames larger than it are cut to it from the top-left.
      if (width > track.Width || height > track.Height) {
        var w2 = Math.Min(width, track.Width);
        var h2 = Math.Min(height, track.Height);
        pixels = IsoBmffTransforms.Crop(pixels, width, 0, 0, w2, h2, 3);
        width = w2;
        height = h2;
      }

      var duration = track.Timescale == 0 ? 0 : (int)Math.Min(int.MaxValue, track.Samples[i].Duration * 1000L / track.Timescale);
      frames[i] = new() { Width = width, Height = height, PixelData = pixels, DurationMilliseconds = duration };
    }

    return frames;
  }

  /// <summary>The track that holds a file's image sequence; auxiliary ones carry alpha or depth.</summary>
  private static IsoBmffTrack? _SequenceTrack(byte[] bytes)
    => IsoBmffTracks.Read(bytes).FirstOrDefault(t => t.Handler is "pict" or "vide" && t.AuxiliaryFor.Count == 0);

  private static string? _CodecOfTrack(IsoBmffTrack track) => track.SampleEntry switch {
    "hvc1" or "hev1" => "HEVC",
    "avc1" or "avc3" => "AVC",
    "vvc1" or "vvi1" => "VVC",
    _ => null,
  };

  private static List<RawImage> _DecodeVvcSamples(byte[] bytes, IsoBmffTrack track, byte[] property, RawImageColorInfo? entryColour) {
    var decoder = new HeifVvcDecoder(property);
    var result = new List<RawImage>();
    var produced = 0L;
    foreach (var sample in track.Samples) {
      decoder.Decode(bytes.AsSpan(sample.Offset, sample.Size));
      Collect();
    }

    decoder.Flush();
    Collect();
    return result;

    void Collect() {
      while (decoder.TryTakePicture(out var picture))
        _Keep(result, HeifVvcDecoder.ToRgb24(picture, entryColour), ref produced);
    }
  }

  private static List<RawImage> _DecodeHevcSamples(byte[] bytes, IsoBmffTrack track, byte[] configurationRecord, RawImageColorInfo? entryColour) {
    var configuration = H265DecoderConfiguration.TryParse(configurationRecord)
                        ?? throw new InvalidDataException("HEIF: the image sequence's hvcC box is malformed.");
    var stream = new H265StreamDecoder();
    stream.Decode(configuration.ParameterSets.Select(set => H265NalReader.Parse(set)).ToList());

    var result = new List<RawImage>();
    var produced = 0L;
    void Collect() {
      while (stream.TryTakePicture(out var picture, out var sps)) {
        var colour = entryColour ?? sps.ColorInfo;

        // Identity-matrix pictures are green, blue and red planes rather than Y/Cb/Cr, which only
        // the H.265 converter knows; everything else goes through the planar image so that the
        // chroma is upsampled the way FFmpeg — the reference for sequences — does it.
        if (colour?.Matrix == RawMatrixCoefficients.Identity) {
          _Keep(result, new() {
            Width = sps.DisplayWidth,
            Height = sps.DisplayHeight,
            Format = PixelFormat.Rgb24,
            PixelData = H265ColorConversion.ToRgb24(
              picture, sps.CropOffsetX, sps.CropOffsetY, sps.DisplayWidth, sps.DisplayHeight,
              sps.BitDepthLuma, sps.BitDepthChroma, colour),
          }, ref produced);
          continue;
        }

        _Keep(result, _Relabel(H265StreamDecoder.ToPlanarImage(picture, sps), colour), ref produced);
      }
    }

    foreach (var sample in track.Samples) {
      var data = new ReadOnlyMemory<byte>(bytes, sample.Offset, sample.Size);
      // The general decoder does not take PCM coding units; the constrained PCM profile the
      // writer emits (and ffmpeg/libheif read) is decoded by the still-image PCM path.
      if (H265PcmStillCodec.TryDecode(data, configurationRecord, out var pcm)) {
        stream.Flush();
        Collect();
        _Keep(result, pcm, ref produced);
        continue;
      }

      stream.Decode(H265NalReader.SplitLengthPrefixed(data, configuration.LengthSize));
      stream.EndOfAccessUnit();
      Collect();
    }

    stream.Flush();
    Collect();
    return result;
  }

  private static List<RawImage> _DecodeAvcSamples(byte[] bytes, IsoBmffTrack track, byte[] configurationRecord, RawImageColorInfo? entryColour) {
    var configuration = H264DecoderConfiguration.TryParse(configurationRecord)
                        ?? throw new InvalidDataException("HEIF: the image sequence's avcC box is malformed.");
    var stream = new H264StreamDecoder();
    foreach (var set in configuration.SequenceParameterSets)
      stream.AcceptParameterSet(set);
    foreach (var set in configuration.PictureParameterSets)
      stream.AcceptParameterSet(set);

    var colour = entryColour ?? _AvcSequenceColour(configuration);
    RawImage Relabel(RawImage frame) => _Relabel(frame, colour);

    var result = new List<RawImage>();
    var produced = 0L;
    foreach (var sample in track.Samples) {
      stream.DecodeAccessUnit(H264NalReader.SplitLengthPrefixed(new ReadOnlyMemory<byte>(bytes, sample.Offset, sample.Size), configuration.LengthSize));
      while (stream.TryTakeFrame(out var frame))
        _Keep(result, Relabel(frame), ref produced);
    }

    stream.Flush();
    while (stream.TryTakeFrame(out var frame))
      _Keep(result, Relabel(frame), ref produced);
    return result;
  }

  /// <summary>
  /// The stream decoders label their pictures as studio-swing BT.601; the colour the file states
  /// replaces that label before the pictures are converted.
  /// </summary>
  private static RawImage _Relabel(RawImage frame, RawImageColorInfo? colour) => colour == null ? frame : new() {
    Width = frame.Width,
    Height = frame.Height,
    Format = frame.Format,
    PixelData = frame.PixelData,
    ColorInfo = colour,
  };

  private static RawImageColorInfo? _AvcSequenceColour(H264DecoderConfiguration configuration) {
    var prefixed = new byte[4 + (configuration.SequenceParameterSets.Count > 0 ? configuration.SequenceParameterSets[0].Length : 0)];
    if (prefixed.Length == 4)
      return null;
    var set = configuration.SequenceParameterSets[0];
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(prefixed, set.Length);
    set.CopyTo(prefixed, 4);
    foreach (var nal in H264NalReader.SplitLengthPrefixed(prefixed, 4))
      if (nal.Type == H264NalUnitType.SequenceParameterSet)
        return H264SequenceParameterSet.Parse(nal.Payload).ColorInfo;
    return null;
  }

  private static void _Keep(List<RawImage> result, RawImage picture, ref long produced) {
    produced += (long)picture.Width * picture.Height * 3;
    if (produced > _MAX_SEQUENCE_BYTES)
      throw new NotSupportedException(
        $"HEIF: the image sequence decodes to more than the {_MAX_SEQUENCE_BYTES >> 20} MiB of frames this reader keeps in memory.");
    result.Add(picture);
  }
}

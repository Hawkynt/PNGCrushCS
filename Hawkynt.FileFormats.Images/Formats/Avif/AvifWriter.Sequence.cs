using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Avif.Codec;
using FileFormat.Heif;

namespace FileFormat.Avif;

public static partial class AvifWriter {

  /// <summary>
  /// Writes an AVIF image sequence (brand <c>avis</c>): one <c>pict</c> track of <c>av01</c> samples,
  /// each a lossless 4:4:4 AV1 key frame — this library's AV1 encoder codes key frames only, so
  /// every sample is a sync sample and the file is larger than an inter-coded one would be. The
  /// first sample doubles as the primary still item, so still-image readers show the first frame.
  /// </summary>
  private static byte[] _ToSequenceBytes(IReadOnlyList<AvifFrame> frames) {
    var width = frames[0].Width;
    var height = frames[0].Height;
    if (width <= 0 || height <= 0)
      throw new ArgumentException("AVIF: the frames must have a positive size.", nameof(frames));

    var samples = new List<byte[]>(frames.Count);
    var durations = new List<uint>(frames.Count);
    foreach (var frame in frames) {
      if (frame.Width != width || frame.Height != height)
        throw new NotSupportedException(
          $"AVIF: every frame of an image sequence must be {width}x{height}; one is {frame.Width}x{frame.Height}.");
      if (frame.HasAlpha)
        throw new NotSupportedException(
          "AVIF: writing an alpha track is not supported; the writer emits the colour track only.");
      if (frame.PixelData == null || frame.PixelData.Length < checked(width * height * 3))
        throw new ArgumentException("AVIF: a frame's pixel buffer is not a complete RGB24 raster.", nameof(frames));

      samples.Add(Av1StillPictureEncoder.Encode(frame.PixelData, width, height));
      durations.Add((uint)Math.Max(0, frame.DurationMilliseconds));
    }

    var ftypPayload = new byte[8 + 6 * 4];
    var brands = new[] { "avis", "avif", "msf1", "iso8", "mif1", "miaf" };
    _WriteFourCc(ftypPayload, 0, "avis");
    for (var i = 0; i < brands.Length; ++i)
      _WriteFourCc(ftypPayload, 8 + 4 * i, brands[i]);
    var ftyp = IsoBmffBox.BuildBox(IsoBmffBox.Ftyp, ftypPayload);

    var meta = _BuildMetaBox(width, height, samples[0].Length, out var extentOffsetPosition);
    var sizes = samples.ConvertAll(sample => sample.Length);
    List<byte[]> entryChildren = [_BuildAv1CBox(), _BuildColrBox()];
    var moov = IsoBmffTrackWriter.BuildMoov("av01", width, height, entryChildren, sizes, durations, 0, repeat: false);

    var mdatLength = 8L;
    foreach (var size in sizes)
      mdatLength += size;
    if (mdatLength > uint.MaxValue)
      throw new NotSupportedException("AVIF: the image sequence is larger than a 32-bit mdat box holds.");

    var firstSample = (uint)(ftyp.Length + meta.Length + moov.Length + 8);
    moov = IsoBmffTrackWriter.BuildMoov("av01", width, height, entryChildren, sizes, durations, firstSample, repeat: false);

    var result = new byte[checked(ftyp.Length + meta.Length + moov.Length + (int)mdatLength)];
    ftyp.CopyTo(result, 0);
    meta.CopyTo(result, ftyp.Length);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(ftyp.Length + extentOffsetPosition), firstSample);
    moov.CopyTo(result, ftyp.Length + meta.Length);
    var at = ftyp.Length + meta.Length + moov.Length;
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at), (uint)mdatLength);
    "mdat"u8.CopyTo(result.AsSpan(at + 4));
    at += 8;
    foreach (var sample in samples) {
      sample.CopyTo(result, at);
      at += sample.Length;
    }

    return result;
  }
}

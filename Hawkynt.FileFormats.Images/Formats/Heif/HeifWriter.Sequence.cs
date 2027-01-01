using System;
using System.Collections.Generic;
using FileFormat.Codecs.H265;
using FileFormat.Core;

namespace FileFormat.Heif;

public static partial class HeifWriter {

  /// <summary>
  /// Writes an HEVC image sequence (ISO/IEC 23008-12 clause 7, brands <c>msf1</c> and <c>hevc</c>):
  /// one <c>pict</c> track whose samples are the frames, each coded as an IDR picture of 8-bit
  /// PCM coding units — the only HEVC coding this library produces. Every frame is a sync sample,
  /// so the files are large but lossless apart from the 4:2:0 conversion.
  /// </summary>
  private static byte[] _ToSequenceBytes(IReadOnlyList<HeifFrame> frames) {
    var width = frames[0].Width;
    var height = frames[0].Height;
    if (width <= 0 || height <= 0)
      throw new ArgumentOutOfRangeException(nameof(frames), "HEIF requires positive frame dimensions.");

    byte[]? configuration = null;
    var displayWidth = 0;
    var displayHeight = 0;
    var samples = new List<byte[]>(frames.Count);
    var durations = new List<uint>(frames.Count);
    foreach (var frame in frames) {
      if (frame.Width != width || frame.Height != height)
        throw new NotSupportedException(
          $"HEIF: every frame of an image sequence must be {width}x{height}; one is {frame.Width}x{frame.Height}.");
      if (frame.PixelData == null || frame.PixelData.Length < checked(width * height * 3))
        throw new ArgumentException("HEIF: a frame's PixelData is not a complete RGB24 raster.", nameof(frames));

      var encoded = H265PcmStillCodec.Encode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = frame.PixelData,
      });
      configuration ??= encoded.DecoderConfiguration;
      displayWidth = encoded.HevcDisplayWidth;
      displayHeight = encoded.HevcDisplayHeight;
      samples.Add(encoded.Sample);
      durations.Add((uint)Math.Max(0, frame.DurationMilliseconds));
    }

    var entryChildren = new List<byte[]> { IsoBmffBox.WriteBox("hvcC", configuration!) };
    if (displayWidth != width || displayHeight != height)
      entryChildren.Add(_BuildClapBox(width, height, displayWidth, displayHeight));

    var sizes = samples.ConvertAll(sample => sample.Length);
    var ftyp = BuildFtypBox("msf1", ["msf1", "iso8", "hevc"]);
    var track = new IsoBmffTrackLayout("hvc1", entryChildren, sizes, 0);
    var moov = IsoBmffTrackWriter.BuildMoov(displayWidth, displayHeight, durations, [track]);

    var mdatLength = 8L;
    foreach (var size in sizes)
      mdatLength += size;
    if (mdatLength > uint.MaxValue)
      throw new NotSupportedException("HEIF: the image sequence is larger than a 32-bit mdat box holds.");

    var firstSample = (uint)(ftyp.Length + moov.Length + 8);
    moov = IsoBmffTrackWriter.BuildMoov(displayWidth, displayHeight, durations, [track with { FirstSampleOffset = firstSample }]);

    var result = new byte[checked(ftyp.Length + moov.Length + (int)mdatLength)];
    ftyp.CopyTo(result, 0);
    moov.CopyTo(result, ftyp.Length);
    var at = ftyp.Length + moov.Length;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at), (uint)mdatLength);
    "mdat"u8.CopyTo(result.AsSpan(at + 4));
    at += 8;
    foreach (var sample in samples) {
      sample.CopyTo(result, at);
      at += sample.Length;
    }

    return result;
  }
}

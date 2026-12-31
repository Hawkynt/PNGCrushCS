using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FileFormat.ApvVideo;
using FileFormat.Core;
using FileFormat.Dash;
using FileFormat.Hls;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Apv.Tests;

/// <summary>What an APV stream says about its pictures: metadata and colour, written, carried and read by others.</summary>
[TestFixture]
public sealed class ApvMetadataTests {

  /// <summary>A BT.2020 mastering display of 0.005 to 1000 candelas per square metre.</summary>
  private static readonly ApvMasteringDisplay _Display = new((0.708, 0.292), (0.170, 0.797), (0.131, 0.046), (0.3127, 0.3290), 1000, 0.005);

  private static readonly Guid _Uuid = new("00112233-4455-6677-8899-aabbccddeeff");

  internal static ApvMetadataPayload[] Payloads() => [
    ApvMetadataPayload.ForMasteringDisplay(_Display),
    ApvMetadataPayload.ForContentLightLevel(1000, 400),
    ApvMetadataPayload.ForItuTT35(0xB5, [0x00, 0x3C, 0x00, 0x01, 0x04]),
    ApvMetadataPayload.ForUserDefined(_Uuid, Enumerable.Range(0, 600).Select(static i => (byte)i).ToArray()),
    new(300, [1, 2, 3]),
  ];

  private static RawImage _Planar(RawImageColorInfo? colour, int width = 32, int height = 16) => new() {
    Width = width, Height = height, Format = PixelFormat.Yuv422P10,
    PixelData = ApvFixtures.Picture(width, height, 2, 10).ToPlanarLittleEndian(), ColorInfo = colour,
  };

  private static byte[] _Encode(ApvVideoEncoder encoder, RawImage frame) {
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    return packet.Data.ToArray();
  }

  private static ApvFrameHeader _Header(byte[] unit) {
    ApvVideoDecoder.DecodePrimary(unit, out var header);
    return header;
  }

  [Test]
  public void PayloadsFollowThePrimaryFrameInOneUnitOfItsGroup() {
    var payloads = Payloads();
    var plain = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16)).EncodeAccessUnit(ApvFixtures.Picture(32, 16, 2, 10));
    var unit = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(Metadata: payloads)).EncodeAccessUnit(ApvFixtures.Picture(32, 16, 2, 10));

    Assert.That(unit.AsSpan(0, plain.Length).ToArray(), Is.EqualTo(plain), "the frame itself is coded as without metadata");
    Assert.That(ApvAccessUnit.Split(unit).Select(static u => (u.Type, u.GroupId)), Is.EqualTo(new[] { (ApvPbu.PRIMARY_FRAME, 1), (ApvPbu.METADATA, 1) }));
    Assert.That(ApvMetadata.Read(unit).Select(static p => (p.Type, Convert.ToHexString(p.Data))),
      Is.EqualTo(payloads.Select(static p => (p.Type, Convert.ToHexString(p.Data)))));
    Assert.That(ApvMetadata.Read(plain), Is.Empty);
  }

  [Test]
  public void MasteringDisplayIsStoredInTheFixedPointOfTheRfc() {
    // Chromaticities times 65536, 1000 times 256, 0.005 times 16384 rounded from 81.92 to 82.
    var data = ApvMetadataPayload.ForMasteringDisplay(new((0.5, 0.25), (0.125, 0.75), (0.0625, 0.03125), (0.3125, 0.328125), 1000, 0.005)).Data;
    Assert.That(Convert.ToHexString(data), Is.EqualTo("80004000" + "2000C000" + "10000800" + "50005400" + "0003E800" + "00000052"));
  }

  [Test]
  public void PayloadsThatTheirTypeDoesNotAllowAreRefused() {
    foreach (var payload in new ApvMetadataPayload[] {
      new(ApvMetadataPayload.MASTERING_DISPLAY, new byte[23]), new(ApvMetadataPayload.CONTENT_LIGHT_LEVEL, new byte[5]),
      new(ApvMetadataPayload.USER_DEFINED, new byte[15]), new(ApvMetadataPayload.ITU_T_T35, []), new(ApvMetadataPayload.ITU_T_T35, [0xFF]),
      new(ApvMetadataPayload.FILLER, [0xFF, 0]), new(-1, []),
    })
      Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(Metadata: [payload])), $"type {payload.Type}");

    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(
      ApvFixtures.Stream(32, 16), new(Metadata: Enumerable.Repeat(ApvMetadataPayload.ForContentLightLevel(1, 1), 129).ToArray())));
    Assert.Throws<ArgumentOutOfRangeException>(() => ApvMetadataPayload.ForMasteringDisplay(_Display with { Red = (1.0, 0) }));
    Assert.Throws<ArgumentOutOfRangeException>(() => ApvMetadataPayload.ForMasteringDisplay(_Display with { MinimumLuminance = double.NaN }));
  }

  [TestCase(9, 16, 9, false)]
  [TestCase(9, 18, 9, false)]
  [TestCase(12, 13, 1, true)]
  [TestCase(6, 1, 6, false)]
  public void APictureCodedAsItIsKeepsItsColourDescription(int primaries, int transfer, int matrix, bool fullRange) {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16));
    var header = _Header(_Encode(encoder, _Planar(RawImageColorInfo.FromCodePoints(primaries, transfer, matrix, fullRange))));
    Assert.That((header.ColorDescriptionPresent, header.ColorPrimaries, header.TransferCharacteristics, header.MatrixCoefficients, header.FullRange),
      Is.EqualTo((true, primaries, transfer, matrix, fullRange)));

    Assert.That(ApvConfigurationRecord.TryReadSampleEntry(encoder.DescribeStream().CodecPrivateData.Span, out var info), Is.True);
    Assert.That((info.ColorDescriptionPresent, info.ColorPrimaries, info.TransferCharacteristics, info.MatrixCoefficients, info.FullRange),
      Is.EqualTo((true, primaries, transfer, matrix, fullRange)));
  }

  [Test]
  public void APictureWithoutColourGetsNoDescription()
    => Assert.That(_Header(_Encode(ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16)), _Planar(null))).ColorDescriptionPresent, Is.False);

  [Test]
  public void EveryNamedCodePointComesBack() {
    foreach (var primaries in Enumerable.Range(0, 23))
      foreach (var transfer in Enumerable.Range(0, 19))
        foreach (var matrix in Enumerable.Range(0, 15)) {
          var colour = RawImageColorInfo.FromCodePoints(primaries, transfer, matrix, false);
          var (p, t, m) = ApvColour.CodePoints(colour);
          Assert.That(RawImageColorInfo.FromCodePoints(p, t, m, false), Is.EqualTo(colour), $"{primaries}/{transfer}/{matrix}");
        }
  }

  [Test]
  public void AConvertedPictureKeepsPrimariesAndTransferOfItsSource() {
    var source = new RawImage {
      Width = 32, Height = 16, Format = PixelFormat.Yuv420P10, PixelData = new byte[32 * 16 * 3],
      ColorInfo = RawImageColorInfo.FromCodePoints(9, 16, 9, false),
    };
    var header = _Header(_Encode(ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16)), source));
    Assert.That((header.ColorPrimaries, header.TransferCharacteristics, header.MatrixCoefficients, header.FullRange), Is.EqualTo((9, 16, 1, false)));
  }

  [Test]
  public void GreyMadeFromRgbIsDescribedInTheRangeItIsCodedIn() {
    var white = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Rgb24, PixelData = Enumerable.Repeat((byte)255, 32 * 16 * 3).ToArray() };
    var unit = _Encode(ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(ChromaFormatIdc: 0, Qp: 0)), white);
    var picture = ApvVideoDecoder.DecodePrimary(unit, out var header);
    Assert.That(picture.Planes[0][0], Is.GreaterThan(1020));
    Assert.That(header.FullRange, Is.True);
  }

  [Test]
  public void FragmentedMp4CarriesApvWithAndWithoutASampleEntry([Values] bool described, [Values("clip.mpd", "clip.m3u8")] string name) {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(Metadata: Payloads()));
    var packets = Enumerable.Range(0, 4)
      .Select(n => new CodedPacket(0, encoder.EncodeAccessUnit(ApvFixtures.Picture(32, 16, 2, 10, n)), n, n, 1, true)).ToArray();
    var files = _Fragmented(name, described ? encoder.DescribeStream() : ApvFixtures.Stream(32, 16), packets);

    var directory = Directory.CreateTempSubdirectory("apv-fragments-");
    try {
      VideoIO.WriteFiles(new(Path.Combine(directory.FullName, name)), files);
      var manifest = new FileInfo(Path.Combine(directory.FullName, name));
      var film = VideoFormatRegistry.ReadFile(manifest);
      var stream = VideoFormatRegistry.ReadStreams(film).Single(static s => s.Kind == MediaStreamKind.Video);
      Assert.That(ApvConfigurationRecord.TryReadSampleEntry(stream.CodecPrivateData.Span, out var info), Is.True);
      Assert.That((info.ProfileIdc, info.Width, info.Height), Is.EqualTo((33, 32, 16)));
      Assert.That(VideoFormatRegistry.ReadPackets(film, stream.Index).Select(static p => p.Data.ToArray()),
        Is.EqualTo(packets.Select(static p => p.Data.ToArray())));

      if (described && name.EndsWith(".mpd", StringComparison.Ordinal))
        Assert.That(XDocument.Load(manifest.FullName).Descendants().Attributes("codecs").Select(static a => a.Value),
          Is.EqualTo(new[] { $"apv1.apvf33.apvl{info.LevelIdc}.apvb3" }));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>FFmpeg reads the values written, frame by frame, from every container APV is written to.</summary>
  /// <remarks>
  /// The metadata is what FFmpeg's bitstream reader parses (<c>trace_headers</c>). Its n9.1 decoder hands a
  /// picture out at the primary frame and drops metadata behind it, OpenAPV's own files included.
  /// </remarks>
  [Test]
  [Category("ExternalTool")]
  public void FFmpegReportsMetadataAndColour([Values("clip.apv", "clip.mp4", "clip.mpd", "clip.m3u8")] string name) {
    FFmpegOracle.RequireComponent("decoder", "apv");
    if (name.EndsWith(".mpd", StringComparison.Ordinal))
      FFmpegOracle.RequireComponent("demuxer", "dash");

    const int width = 272, height = 136, count = 3;
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(Metadata: Payloads()));
    var units = Enumerable.Range(0, count).Select(_ => _Encode(encoder, _Planar(RawImageColorInfo.FromCodePoints(9, 16, 9, false), width, height))).ToArray();
    var packets = units.Select(static (u, n) => new CodedPacket(0, u, n, n, 1, true)).ToArray();
    var stream = encoder.DescribeStream();
    var files = Path.GetExtension(name) switch {
      ".apv" => [new ContainerFile(name, VideoIO.Mux<ApvVideoWriter>([stream], packets))],
      ".mp4" => [new ContainerFile(name, VideoIO.Mux<Mp4Writer>([stream], packets))],
      _ => _Fragmented(name, stream, packets),
    };

    var directory = Directory.CreateTempSubdirectory("apv-metadata-");
    try {
      var path = Path.Combine(directory.FullName, name);
      VideoIO.WriteFiles(new(path), files);
      var colour = _Report(path, "-vf", "showinfo");
      Assert.That(_Count(colour, "color_range:tv color_space:bt2020nc color_primaries:bt2020 color_trc:smpte2084"), Is.EqualTo(count), colour);

      var fields = _Report(path, "-c", "copy", "-bsf:v", "trace_headers");
      Assert.Multiple(() => {
        foreach (var (field, value) in new[] {
          ("primary_chromaticity_x[0]", 46399), ("primary_chromaticity_y[0]", 19137), ("primary_chromaticity_x[1]", 11141), ("primary_chromaticity_y[1]", 52232),
          ("primary_chromaticity_x[2]", 8585), ("primary_chromaticity_y[2]", 3015), ("white_point_chromaticity_x", 20493), ("white_point_chromaticity_y", 21561),
          ("max_mastering_luminance", 256000), ("min_mastering_luminance", 82), ("max_cll", 1000), ("max_fall", 400),
          ("itu_t_t35_country_code", 0xB5), ("itu_t_t35_payload[1]", 0x3C), ("uuid[15]", 0xFF), ("undefined_metadata_payload_byte[2]", 3),
        })
          Assert.That(Regex.Count(fields, $@"\s{Regex.Escape(field)}\s+[01]+ = {value}\s"), Is.EqualTo(count), field);
      });

      var expected = units.SelectMany(static u => ApvVideoDecoder.DecodePrimary(u, out _).ToPlanarLittleEndian()).ToArray();
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "yuv422p10le", expected.Length / count);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>DASH for <c>.mpd</c>, HLS with fragmented MP4 segments otherwise.</summary>
  private static IReadOnlyList<ContainerFile> _Fragmented(string name, MediaStreamInfo stream, CodedPacket[] packets) {
    if (name.EndsWith(".mpd", StringComparison.Ordinal))
      return VideoIO.MuxFiles<DashWriter>(name, [stream], packets);

    var writer = HlsWriter.Create([stream], VideoMetadata.Empty, new() { SegmentFormat = HlsSegmentFormat.FragmentedMp4 });
    foreach (var packet in packets)
      writer.WritePacket(packet);

    return writer.FinishFiles(name);
  }

  private static int _Count(string text, string part) => text.Split(part).Length - 1;

  /// <summary>What FFmpeg prints while it reads the file through the filter given.</summary>
  private static string _Report(string path, params string[] filter) {
    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
      FFmpegOracle.ExecutablePath!, ["-hide_banner", "-nostdin", "-i", path, .. filter, "-fps_mode", "passthrough", "-f", "null", "-"]) {
      RedirectStandardError = true,
    })!;
    var report = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, report);
    return report;
  }
}

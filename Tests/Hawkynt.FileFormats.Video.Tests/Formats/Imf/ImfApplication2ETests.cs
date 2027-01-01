using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Imf;
using FileFormat.Mj2;
using FileFormat.Mxf;
using Hawkynt.FileFormats.Video.Tests.Formats;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Imf;

/// <summary>Packages of JPEG 2000 pictures and PCM sound as ST 2067-2 and ST 2067-21 (Application 2E) want them (#1119).</summary>
[TestFixture]
public sealed class ImfApplication2ETests {

  private const int _WIDTH = 96;
  private const int _HEIGHT = 64;
  private static readonly XNamespace _Cpl = "http://www.smpte-ra.org/schemas/2067-3/2016";
  private static readonly XNamespace _Core = "http://www.smpte-ra.org/ns/2067-2/2020";
  private static readonly XNamespace _Pkl = "http://www.smpte-ra.org/schemas/2067-2/2016/PKL";
  private static readonly Rational _Film = new(24, 1);

  private static readonly RawImageColorInfo _LimitedPq = new() {
    Range = RawColorRange.Limited, Primaries = RawColorPrimaries.Bt2020, Transfer = RawTransferCharacteristic.Smpte2084, Matrix = RawMatrixCoefficients.Bt2020NonConstantLuminance,
  };

  private static readonly RawImageColorInfo _FullPq = _LimitedPq with { Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Identity };

  private static readonly TestCaseData[] _Pictures = [
    new(PixelFormat.Rgb24, null, 3),
    new(PixelFormat.Rgb48, null, 3),
    new(PixelFormat.Rgb48, _FullPq, 7),
    new(PixelFormat.Rgb48, _FullPq with { Primaries = RawColorPrimaries.DisplayP3 }, 6),
    new(PixelFormat.Yuv422P8, null, 1),
    new(PixelFormat.Yuv422P10, RawImageColorInfo.Bt709Limited, 3),
    new(PixelFormat.Yuv444P10, RawImageColorInfo.Bt709Limited, 3),
    new(PixelFormat.Yuv422P12, _LimitedPq, 7),
    new(PixelFormat.Yuv422P10, _LimitedPq with { Transfer = RawTransferCharacteristic.HybridLogGamma }, 8),
  ];

  /// <summary>A picture whose samples are noise over a gradient, different for every seed.</summary>
  private static RawImage _Picture(PixelFormat format, int seed, RawImageColorInfo? colour = null, int width = _WIDTH, int height = _HEIGHT) {
    var image = new RawImage { Width = width, Height = height, Format = format, PixelData = [], ColorInfo = colour };
    var depth = image.IsPlanarYuv ? RawImage.YuvBitDepth(format) : 8;
    var samples = image.IsPlanarYuv
      ? Enumerable.Range(0, 3).Sum(p => image.GetPlaneDimensions(p).Width * image.GetPlaneDimensions(p).Height)
      : width * height * RawImage.BytesPerPixel(format);
    var data = new byte[depth > 8 ? 2 * samples : samples];
    var random = new Random(seed);
    for (var i = 0; i < samples; ++i) {
      var value = (i % width * 5 + i / width * 3 + seed * 17 + random.Next(9)) * (depth > 8 ? 7 : 1) & (1 << depth) - 1;
      if (depth > 8)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2 * i), (ushort)value);
      else
        data[i] = (byte)value;
    }

    return new() { Width = width, Height = height, Format = format, PixelData = data, ColorInfo = colour };
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(IReadOnlyList<RawImage> pictures, Rational rate, bool fields = false) {
    var encoder = Jpeg2000VideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = pictures[0].Width, Height = pictures[0].Height, TimeBase = new(rate.Denominator, rate.Numerator), FrameRate = rate,
    }, new Jpeg2000EncoderSettings(FieldCoded: fields));
    var packets = pictures.Select((picture, i) => {
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      return packet;
    }).ToList();
    return (encoder.DescribeStream(), packets);
  }

  private static (MediaStreamInfo Stream, CodedPacket Packet) _Sound(int index, int channels, int samples, int bits = 24, int rate = 48000, string? language = null) {
    var data = new byte[samples * channels * bits / 8];
    new Random(index).NextBytes(data);
    return (new() {
      Index = index, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = rate, Channels = channels, BitsPerSample = bits, TimeBase = new(1, rate), Language = language,
    }, new(index, data, 0, 0, Duration: samples, IsKeyFrame: true));
  }

  private static IReadOnlyList<ContainerFile> _Files(string name, IEnumerable<(MediaStreamInfo Stream, IEnumerable<CodedPacket> Packets)> tracks) {
    var list = tracks.ToList();
    var writer = ImfWriter.Create([.. list.Select(static t => t.Stream)], new() { Title = "Film & sound" });
    foreach (var packet in list.SelectMany(static t => t.Packets))
      writer.WritePacket(packet);
    return writer.FinishFiles(name);
  }

  /// <summary>Stores a package in a folder of its own for as long as <paramref name="use"/> runs.</summary>
  private static void _Stored(IEnumerable<(MediaStreamInfo Stream, IEnumerable<CodedPacket> Packets)> tracks, Action<string, IReadOnlyList<ContainerFile>> use) {
    var folder = Directory.CreateTempSubdirectory("imf-2e-");
    try {
      var cpl = Path.Combine(folder.FullName, "CPL_test.xml");
      var files = _Files(cpl, tracks);
      foreach (var file in files)
        File.WriteAllBytes(file.Name, file.Data);
      use(cpl, files);
    } finally {
      folder.Delete(true);
    }
  }

  private static byte[] _Bytes(IEnumerable<CodedPacket> packets, int stream) => [.. packets.Where(p => p.StreamIndex == stream).SelectMany(static p => p.Data.ToArray())];

  private static byte[] _File(IReadOnlyList<ContainerFile> files, string end) => files.Single(f => f.Name.EndsWith(end, StringComparison.Ordinal)).Data;

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void PicturesColourAndSoundComeBackExactly(PixelFormat format, RawImageColorInfo? colour, int system) {
    var pictures = Enumerable.Range(0, 3).Select(i => _Picture(format, i, colour)).ToList();
    var (video, packets) = _Encode(pictures, new(25, 1));
    var stereo = _Sound(1, 2, 5760, language: "ger");
    var surround = _Sound(2, 6, 5760);
    _Stored([(video, packets), (stereo.Stream, [stereo.Packet]), (surround.Stream, [surround.Packet])], (cpl, files) => {
      var container = ImfContainer.FromFile(new(cpl));
      var streams = ImfContainer.Streams(container);
      var read = ImfContainer.ReadPackets(container).ToList();
      var decoder = Jpeg2000VideoDecoder.Create(streams[0]);
      var decoded = read.Where(static p => p.StreamIndex == 0).Select(p => decoder.TryDecode(p, out var picture) ? picture : null).ToList();
      var document = XDocument.Load(cpl);
      var primaries = document.Descendants().Single(static e => e.Name.LocalName == "ColorPrimaries").Value;
      Assert.Multiple(() => {
        Assert.That(decoded.Select(static p => p!.Format), Is.All.EqualTo(format));
        Assert.That(decoded.Select(static p => p!.PixelData), Is.EqualTo(pictures.Select(static p => p.PixelData)));
        if (system > 3 && colour != null) {
          Assert.That(decoded[0]!.ColorInfo?.Primaries, Is.EqualTo(colour.Primaries));
          Assert.That(decoded[0]!.ColorInfo?.Transfer, Is.EqualTo(colour.Transfer));
          Assert.That(decoded[0]!.ColorInfo?.Range, Is.EqualTo(colour.Range));
        }

        Assert.That(primaries, Does.EndWith(system switch {
          1 => "04010106.04010101.03020000", 3 => "04010106.04010101.03030000", 6 => "0401010d.04010101.03060000", _ => "0401010d.04010101.03040000",
        }));
        Assert.That(document.Descendants(_Core + "ApplicationIdentification").Select(static e => e.Value),
          Is.EqualTo(new[] { "http://www.smpte-ra.org/ns/2067-21/2021" }).Or.Empty);
        Assert.That(streams.Select(static s => s.Channels), Is.EqualTo(new[] { 0, 2, 6 }));
        Assert.That(streams.Skip(1).Select(static s => s.Language), Is.EqualTo(new[] { "de", null }));
        Assert.That(_Bytes(read, 1), Is.EqualTo(stereo.Packet.Data.ToArray()));
        Assert.That(_Bytes(read, 2), Is.EqualTo(surround.Packet.Data.ToArray()));
      });
    });
  }

  [Test]
  [Category("Unit")]
  public void TheApplicationIsNamedForItsOwnCombinationsOnly() {
    bool Names(PixelFormat format, Rational rate, RawImageColorInfo? colour = null) {
      var (video, packets) = _Encode([_Picture(format, 0, colour)], rate);
      return XDocument.Load(new MemoryStream(_File(_Files("c.xml", [(video, packets)]), "c.xml"))).Descendants(_Core + "ApplicationIdentification").Any();
    }

    Assert.Multiple(() => {
      Assert.That(Names(PixelFormat.Rgb24, _Film), Is.True);
      Assert.That(Names(PixelFormat.Rgb48, new(24000, 1001), _FullPq), Is.True);
      Assert.That(Names(PixelFormat.Yuv422P10, new(25, 1), RawImageColorInfo.Bt709Limited), Is.True);
      Assert.That(Names(PixelFormat.Yuv422P12, new(50, 1), _LimitedPq), Is.True);
      Assert.That(Names(PixelFormat.Rgb24, new(15, 1)), Is.False, "15 pictures a second are in no row of the table");
      Assert.That(Names(PixelFormat.Yuv422P9, new(25, 1), RawImageColorInfo.Bt709Limited), Is.False, "nor are nine bits");
      Assert.That(Names(PixelFormat.Yuv444P10, new(50, 1), RawImageColorInfo.Bt709Limited), Is.False, "nor 4:4:4 YCbCr above 30 pictures a second");
      Assert.That(Names(PixelFormat.Rgb24, _Film, _FullPq), Is.False, "nor PQ in eight bits");
    });
  }

  /// <summary>The markers of a codestream's main header, then the number of tile-parts.</summary>
  private static (Dictionary<byte, byte[]> Markers, int TileParts) _Markers(byte[] codestream) {
    var markers = new Dictionary<byte, byte[]>();
    var at = 2;
    while (codestream[at + 1] != 0x90) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(codestream.AsSpan(at + 2));
      markers[codestream[at + 1]] = codestream[(at + 4)..(at + 2 + length)];
      at += 2 + length;
    }

    var parts = 0;
    for (; codestream[at + 1] == 0x90; ++parts)
      at += (int)BinaryPrimitives.ReadUInt32BigEndian(codestream.AsSpan(at + 6));
    Assert.That(codestream[at..], Is.EqualTo(new byte[] { 0xFF, 0xD9 }), "the tile-parts end at EOC");
    return (markers, parts);
  }

  [Test]
  [Category("Unit")]
  public void CodestreamsKeepTheReversibleImfProfile() {
    // T.800 Table A.52: one tile, 32x32 code-blocks, precincts of 128 and 256, component by component, one tile-part each, TLM.
    var (video, packets) = _Encode([_Picture(PixelFormat.Yuv422P10, 1, RawImageColorInfo.Bt709Limited, 1280, 40)], new(25, 1));
    _Stored([(video, packets)], (cpl, _) => {
      var codestream = ImfContainer.ReadPackets(ImfContainer.FromFile(new(cpl))).Single().Data.ToArray();
      var (markers, parts) = _Markers(codestream);
      var cod = markers[0x52];
      var tlm = markers[0x55];
      Assert.Multiple(() => {
        Assert.That(markers[0x51][..2], Is.EqualTo(new byte[] { 0x07, 0x01 }), "2k reversible, mainlevel 1, sublevel 0");
        Assert.That(cod[0], Is.EqualTo(1), "precincts are stated");
        Assert.That(cod[1], Is.EqualTo(4), "CPRL");
        Assert.That(cod[4], Is.Zero, "no colour transform for YCbCr");
        Assert.That(cod[6..10], Is.EqualTo(new byte[] { 3, 3, 0, 1 }), "32x32 blocks and the 5-3 wavelet");
        Assert.That(cod[10..], Has.Length.EqualTo(cod[5] + 1).And.Property("Length").EqualTo(5));
        Assert.That(cod[10], Is.EqualTo(0x77));
        Assert.That(cod[11..], Is.All.EqualTo(0x88));
        Assert.That(parts, Is.EqualTo(3), "one tile-part a component");
        Assert.That(tlm[1], Is.EqualTo(0x50));
        Assert.That(tlm, Has.Length.EqualTo(2 + 5 * 3).Or.Length.EqualTo(2 + 6 * 3));
      });
    });
  }

  [Test]
  [Category("Unit")]
  public void CodestreamsAlreadyInAProfileAreStoredAsTheyAre() {
    var (video, packets) = _Encode([_Picture(PixelFormat.Rgb48, 1), _Picture(PixelFormat.Rgb48, 2)], _Film);
    _Stored([(video, packets)], (cpl, files) => {
      var container = ImfContainer.FromFile(new(cpl));
      var first = ImfContainer.ReadPackets(container).ToList();
      Assert.That(first[0].Data.Length, Is.Not.EqualTo(packets[0].Data.Length), "the encoder's own pictures name no profile");
      _Stored([(ImfContainer.Streams(container)[0], first)], (again, second) => Assert.Multiple(() => {
        Assert.That(ImfContainer.ReadPackets(ImfContainer.FromFile(new(again))).Select(static p => p.Data.ToArray()), Is.EqualTo(first.Select(static p => p.Data.ToArray())));
        Assert.That(second.Select(static f => f.Data), Is.EqualTo(files.Select(static f => f.Data)), "and the same input makes the same package");
      }));
    });
  }

  [Test]
  [Category("Unit")]
  public void PlaylistPackingListAndTrackFilesAgree() {
    var (video, packets) = _Encode([_Picture(PixelFormat.Yuv422P10, 1, RawImageColorInfo.Bt709Limited)], new(25, 1));
    var sound = _Sound(1, 2, 1920);
    _Stored([(video, packets), (sound.Stream, [sound.Packet])], (cpl, files) => {
      var document = XDocument.Load(cpl);
      var descriptors = document.Descendants(_Cpl + "EssenceDescriptor").ToDictionary(static e => e.Element(_Cpl + "Id")!.Value, static e => e.Elements().Last());
      var resources = document.Descendants(_Cpl + "Resource").ToList();
      var assets = XDocument.Parse(System.Text.Encoding.UTF8.GetString(files.Single(static f => Path.GetFileName(f.Name).StartsWith("PKL_", StringComparison.Ordinal)).Data))
        .Descendants(_Pkl + "Asset").ToDictionary(static a => a.Element(_Pkl + "Id")!.Value);
      Assert.Multiple(() => {
        Assert.That(resources.Select(r => descriptors[r.Element(_Cpl + "SourceEncoding")!.Value].Name.LocalName), Is.EqualTo(new[] { "CDCIDescriptor", "WAVEPCMDescriptor" }));
        Assert.That(resources.Select(static r => r.Element(_Cpl + "EditRate")!.Value), Is.EqualTo(new[] { "25 1", "48000 1" }));
        Assert.That(document.Descendants(_Core + "MainImageSequence").Count(), Is.EqualTo(1));
        Assert.That(document.Descendants(_Core + "MainAudioSequence").Count(), Is.EqualTo(1));
        Assert.That(assets, Has.Count.EqualTo(3));
        foreach (var (resource, end) in new[] { (resources[0], "-image.mxf"), (resources[1], "-audio.mxf") }) {
          var file = _File(files, end);
          var id = resource.Element(_Cpl + "TrackFileId")!.Value;
          var asset = assets[id];
          Assert.That(asset.Element(_Pkl + "Hash")!.Value, Is.EqualTo(Convert.ToBase64String(SHA1.HashData(file))));
          Assert.That((long)asset.Element(_Pkl + "Size")!, Is.EqualTo(file.LongLength));
          Assert.That(file.AsSpan().IndexOf(Convert.FromHexString(id[9..].Replace("-", string.Empty))), Is.GreaterThan(0), "the UUID is the end of the file package's UMID");
          Assert.That((int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(file.Length - 4)), Is.GreaterThan(20).And.LessThan(200), "a random index pack ends the file");
        }

        Assert.That(document.Descendants().Where(static e => e.Name.LocalName == "MCATagSymbol").Select(static e => e.Value), Is.EqualTo(new[] { "sgST", "chL", "chR" }));
      });
    });
  }

  [Test]
  [Category("Unit")]
  public void OpaqueOpacityIsLeftOut() {
    var picture = _Picture(PixelFormat.Rgba32, 1);
    for (var i = 3; i < picture.PixelData.Length; i += 4)
      picture.PixelData[i] = 0xFF;
    var (video, packets) = _Encode([picture], _Film);
    _Stored([(video, packets)], (cpl, _) => {
      var container = ImfContainer.FromFile(new(cpl));
      Assert.That(Jpeg2000VideoDecoder.Create(ImfContainer.Streams(container)[0]).TryDecode(ImfContainer.ReadPackets(container).Single(), out var back), Is.True);
      Assert.That(back.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData.Chunk(4).SelectMany(static p => p[..3])));
    });
  }

  [Test]
  [Category("Unit")]
  public void SoundIsWidenedFilledUpAndCutToThePicture() {
    var (video, packets) = _Encode([_Picture(PixelFormat.Rgb24, 1), _Picture(PixelFormat.Rgb24, 2)], _Film);
    var brief = _Sound(1, 1, 1000, bits: 16);
    var lengthy = _Sound(2, 2, 6000);
    _Stored([(video, packets), (brief.Stream, [brief.Packet]), (lengthy.Stream, [lengthy.Packet])], (cpl, _) => {
      var read = ImfContainer.ReadPackets(ImfContainer.FromFile(new(cpl))).ToList();
      var widened = brief.Packet.Data.ToArray().Chunk(2).SelectMany(static s => new byte[] { 0, s[0], s[1] }).ToArray();
      var durations = XDocument.Load(cpl).Descendants(_Cpl + "Resource").Select(static r => ((int)r.Element(_Cpl + "IntrinsicDuration")!, (int)r.Element(_Cpl + "SourceDuration")!)).ToList();
      Assert.Multiple(() => {
        Assert.That(_Bytes(read, 1), Is.EqualTo(widened.Concat(new byte[9000])), "silence up to the end of the picture");
        Assert.That(_Bytes(read, 2), Is.EqualTo(lengthy.Packet.Data[..(4000 * 6)].ToArray()));
        Assert.That(durations, Is.EqualTo(new[] { (2, 2), (4000, 4000), (6000, 4000) }));
      });
    });
  }

  [Test]
  [Category("Unit")]
  public void LongFilmsArePartitionedEveryMinute() {
    var picture = _Picture(PixelFormat.Rgb24, 1, width: 16, height: 16);
    var (video, packets) = _Encode([picture], new(5, 1));
    var film = Enumerable.Range(0, 650).Select(i => packets[0] with { PresentationTimestamp = i, DecodeTimestamp = i }).ToList();
    _Stored([(video, film)], (cpl, files) => {
      var file = _File(files, "-image.mxf");
      var read = ImfContainer.ReadPackets(ImfContainer.FromFile(new(cpl))).ToList();
      Assert.Multiple(() => {
        Assert.That(read, Has.Count.EqualTo(650));
        Assert.That(read.Select(static p => p.DecodeTimestamp), Is.EqualTo(Enumerable.Range(0, 650).Select(static i => (long)i)));
        // Header, three times essence and index, footer: twelve bytes for each in the random index pack.
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(file.Length - 4)), Is.EqualTo(20 + 8 * 12 + 4));
      });
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatTheApplicationCannotHoldIsRefusedByName() {
    void Refuses(string reason, Func<(MediaStreamInfo, List<CodedPacket>)> clip)
      => Assert.That(() => { var (stream, packets) = clip(); _Files("c.xml", [(stream, packets)]); }, Throws.InstanceOf<NotSupportedException>().With.Message.Contains(reason));

    var (video, packets) = _Encode([_Picture(PixelFormat.Rgb24, 1)], _Film);
    void RefusesSound(string reason, MediaStreamInfo sound)
      => Assert.That(() => ImfWriter.Create([video, sound], VideoMetadata.Empty), Throws.InstanceOf<NotSupportedException>().With.Message.Contains(reason));

    Assert.Multiple(() => {
      Refuses("4:4:4 or 4:2:2", () => _Encode([_Picture(PixelFormat.Yuv420P10, 1)], _Film));
      Refuses("three components", () => _Encode([_Picture(PixelFormat.Gray8, 1)], _Film));
      Refuses("transparent", () => _Encode([_Picture(PixelFormat.Rgba32, 1)], _Film));
      Refuses("field-coded", () => _Encode([_Picture(PixelFormat.Rgb24, 1)], _Film, fields: true));
      Refuses("limited range", () => _Encode([_Picture(PixelFormat.Yuv444P10, 1, RawImageColorInfo.Bt709Limited with { Range = RawColorRange.Full })], _Film));
      Refuses("another size", () => {
        var (_, other) = _Encode([_Picture(PixelFormat.Rgb24, 1, width: 80)], _Film);
        return (video, [packets[0], other[0]]);
      });
      RefusesSound("44100 Hz", _Sound(1, 2, 1, rate: 44100).Stream);
      RefusesSound("8-bit", _Sound(1, 2, 1, bits: 8).Stream);
      RefusesSound("17 channels", _Sound(1, 17, 1).Stream);
      RefusesSound("linear PCM", new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("mp4a"), SampleRate = 48000, Channels = 2, BitsPerSample = 16 });
      RefusesSound("Subtitle", new() { Index = 1, Kind = MediaStreamKind.Subtitle });
      Assert.That(() => ImfWriter.Create([video, _Encode([_Picture(PixelFormat.Rgb24, 1)], _Film).Stream], VideoMetadata.Empty), Throws.InstanceOf<NotSupportedException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedTrackFilesAreReadOrRefused() {
    var (video, packets) = _Encode([_Picture(PixelFormat.Yuv422P10, 1, _LimitedPq)], new(25, 1));
    var sound = _Sound(1, 2, 1920, language: "fr");
    var files = _Files("c.xml", [(video, packets), (sound.Stream, [sound.Packet])]);
    foreach (var end in new[] { "-image.mxf", "-audio.mxf" }) {
      var whole = _File(files, end);
      var random = new Random(1119);
      for (var i = 0; i < 1500; ++i) {
        var damaged = (byte[])whole.Clone();
        // The header metadata, where the descriptors are, is hit most.
        for (var hits = random.Next(1, 5); hits > 0; --hits)
          damaged[random.Next(random.Next(4) == 0 ? damaged.Length : 5000)] = (byte)random.Next(256);
        if (random.Next(10) == 0)
          damaged = damaged[..random.Next(damaged.Length)];
        try {
          var container = MxfContainer.FromBytes(damaged);
          var streams = MxfContainer.Streams(container);
          foreach (var packet in MxfContainer.ReadPackets(container))
            if (streams.FirstOrDefault(s => s.Index == packet.StreamIndex) is { Kind: MediaStreamKind.Video } stream && Mj2Writer.IsJpeg2000(stream))
              Jpeg2000VideoDecoder.Create(stream).TryDecode(packet, out _);
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException) {
          // Refused with a reason.
        } catch (Exception e) {
          Assert.Fail($"{end}, damage {i}: {e}");
        }
      }
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegPlaysTheSamePicturesAndSound() {
    StreamingOracle.Require("imf", "mxf");
    foreach (var (format, colour, name, frameBytes) in new (PixelFormat, RawImageColorInfo?, string, int)[] {
      (PixelFormat.Rgb24, null, "rgb24", _WIDTH * _HEIGHT * 3),
      (PixelFormat.Yuv422P10, RawImageColorInfo.Bt709Limited, "yuv422p10le", _WIDTH * _HEIGHT * 4),
      (PixelFormat.Yuv422P12, _LimitedPq, "yuv422p12le", _WIDTH * _HEIGHT * 4),
    }) {
      var pictures = Enumerable.Range(0, 5).Select(i => _Picture(format, i, colour)).ToList();
      var (video, packets) = _Encode(pictures, new(25, 1));
      var sound = _Sound(1, 6, 9600);
      _Stored([(video, packets), (sound.Stream, [sound.Packet])], (cpl, _) => {
        var ours = ImfContainer.ReadPackets(ImfContainer.FromFile(new(cpl))).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Data.Length)).ToArray();
        var theirs = StreamingOracle.Packets(cpl, "-f imf").Select(static p => (p.Stream, p.Pts, p.Dts, p.Size)).ToArray();
        Assert.That(ours, Is.EqualTo(theirs), name);
        var (decoded, output, bytes) = FFmpegOracle.TryDecodePicturesAs(cpl, _WIDTH, _HEIGHT, pictures.Count, name, frameBytes, "imf");
        Assert.That(decoded, Is.True, output);
        Assert.That(bytes, Is.EqualTo(pictures.SelectMany(static p => p.PixelData)), name);
        var folder = Path.GetDirectoryName(cpl)!;
        StreamingOracle.FFmpeg(folder, $"-f imf -i \"{cpl}\" -map 0:a -c copy -f s24le sound.raw");
        Assert.That(File.ReadAllBytes(Path.Combine(folder, "sound.raw")), Is.EqualTo(sound.Packet.Data.ToArray()));
      });
    }
  }

  /// <summary>Netflix Photon validates the package. <c>PHOTON_LIB</c> names the folder with its jar files; a Java runtime is on the path.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void PhotonFindsNoError() {
    var library = Environment.GetEnvironmentVariable("PHOTON_LIB");
    if (string.IsNullOrWhiteSpace(library) || !Directory.Exists(library))
      Assert.Inconclusive("Set PHOTON_LIB to the folder of Photon's jar files.");

    foreach (var (format, colour) in new (PixelFormat, RawImageColorInfo?)[] { (PixelFormat.Rgb48, _FullPq), (PixelFormat.Yuv422P10, RawImageColorInfo.Bt709Limited) }) {
      var (video, packets) = _Encode([_Picture(format, 1, colour), _Picture(format, 2, colour)], new(25, 1));
      var stereo = _Sound(1, 2, 3840, language: "eng");
      var surround = _Sound(2, 8, 3840);
      _Stored([(video, packets), (stereo.Stream, [stereo.Packet]), (surround.Stream, [surround.Packet])], (cpl, _) => {
        var folder = Path.GetDirectoryName(cpl)!;
        var (_, output, error) = StreamingOracle.Run("java", $"-cp \"{library}/*\" com.netflix.imflibrary.app.IMPAnalyzer \"{folder}\"", folder);
        Assert.That(output + error, Does.Contain("no errors or warnings").And.Not.Contain("ERROR").And.Not.Contain("FATAL"));
      });
    }
  }
}

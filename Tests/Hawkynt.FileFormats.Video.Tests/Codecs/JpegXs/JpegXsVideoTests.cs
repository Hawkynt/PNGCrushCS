using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.JpegXsVideo;
using FileFormat.MpegTs;
using FileFormat.Mp4;
using FileFormat.Mxf;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.JpegXs;

/// <summary>JPEG XS films (#1120): raw, in transport streams, MXF and MP4, with fields and temporal coding, damaged, and as other programs wrote and read them.</summary>
[TestFixture]
public sealed class JpegXsVideoTests {

  private const int _WIDTH = 96, _HEIGHT = 48;

  private static readonly CodecTag _Codec = CodecTag.FromCharacters("jxsm");

  private static readonly (string Name, PixelFormat Format)[] _Films = [
    ("svt-422-10", PixelFormat.Yuv422P10), ("svt-420-8", PixelFormat.Yuv420P8), ("svt-444-8", PixelFormat.Yuv444P8),
    ("tdc-444-8", PixelFormat.Rgb24), ("tdc-444-10", PixelFormat.Yuv444P10), ("tdc-lossless-8", PixelFormat.Rgb24),
  ];

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "JpegXs", name);
  private static byte[] _Raw(string name) => File.ReadAllBytes(_Path(name + ".jxs"));
  private static List<CodedPacket> _Packets(byte[] film) => VideoFormatRegistry.ReadPackets(film, 0).ToList();
  private static MediaStreamInfo _StreamOf(byte[] film) => VideoFormatRegistry.ReadStreams(film)[0];
  private static List<RawImage> _Decode(byte[] film) => VideoFormatRegistry.DecodeFrames(film).Select(static f => f.Image).ToList();
  private static List<byte[]> _Bytes(IEnumerable<CodedPacket> packets) => packets.Select(static p => p.Data.ToArray()).ToList();

  private static MediaStreamInfo _Stream(byte[]? description = null, Rational? rate = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = _Codec, Width = _WIDTH, Height = _HEIGHT, TimeBase = new(1, 25), FrameRate = rate ?? new(25, 1),
    CodecPrivateData = description ?? [],
  };

  /// <summary>The hashes in the .tsv files are of what the reference decoder of ISO/IEC 21122-5 (version 3.0.2) makes of the films.</summary>
  private static string[] _Expected(string name)
    => File.ReadLines(_Path("expected.tsv")).Concat(File.ReadLines(_Path("temporal.tsv"))).Select(static l => l.Split('\t')).Single(parts => parts[0] == name)[1..];

  /// <summary>One hash over all samples: 16 bits, little-endian, plane after plane.</summary>
  private static string _Hash(RawImage picture) {
    var data = picture.PixelData;
    var isWide = picture.IsPlanarYuv && RawImage.YuvBitDepth(picture.Format) > 8;
    var samples = isWide ? data
      : picture.IsPlanarYuv ? data.SelectMany(static b => new byte[] { b, 0 }).ToArray()
      : Enumerable.Range(0, 3).SelectMany(c => Enumerable.Range(0, data.Length / 3).SelectMany(i => new byte[] { data[3 * i + c], 0 })).ToArray();
    return Convert.ToHexString(SHA256.HashData(samples)).ToLowerInvariant();
  }

  [Test]
  [Category("Unit")]
  public void RawFilmsHaveTheSamplesOfTheReferenceDecoder([ValueSource(nameof(_Films))] (string Name, PixelFormat Format) film) {
    var raw = _Raw(film.Name);
    var stream = _StreamOf(raw);
    var packets = _Packets(raw);
    var pictures = _Decode(raw);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.JpegXsVideo));
      Assert.That((stream.Codec, stream.Width, stream.Height), Is.EqualTo((_Codec, _WIDTH, _HEIGHT)));
      Assert.That(pictures.Select(static p => (p.Width, p.Height, p.Format)), Is.All.EqualTo((_WIDTH, _HEIGHT, film.Format)));
      Assert.That(pictures.Select(_Hash), Is.EqualTo(_Expected(film.Name)));
      Assert.That(pictures.Select(static p => p.ColorInfo?.Range), Is.All.EqualTo(film.Format == PixelFormat.Rgb24 ? null : (RawColorRange?)RawColorRange.Limited));
      Assert.That(packets.Skip(1).Select(static p => p.IsKeyFrame), Is.All.EqualTo(film.Name.StartsWith("svt", StringComparison.Ordinal)));
      Assert.That(VideoIO.Mux<JpegXsVideoWriter>([stream], packets), Is.EqualTo(raw));
    });
  }

  [TestCase("gstreamer-422-10.ts", VideoFormat.TransportStream, RawColorPrimaries.Bt709, RawTransferCharacteristic.Bt709)]
  [TestCase("bmx-422-10.mxf", VideoFormat.Mxf, RawColorPrimaries.Bt2020, RawTransferCharacteristic.HybridLogGamma)]
  [Category("Unit")]
  public void FilesOfOtherProgramsHoldTheSamePictures(string name, VideoFormat format, RawColorPrimaries primaries, RawTransferCharacteristic transfer) {
    var film = File.ReadAllBytes(_Path(name));
    var stream = _StreamOf(film);
    var pictures = _Decode(film);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(film), Is.EqualTo(format));
      Assert.That((stream.Codec, stream.Width, stream.Height, stream.FrameRate), Is.EqualTo((_Codec, _WIDTH, _HEIGHT, new Rational(25, 1))));
      Assert.That(_Bytes(_Packets(film)), Is.EqualTo(_Bytes(_Packets(_Raw("svt-422-10")))));
      Assert.That(_Packets(film).Select(static p => p.IsKeyFrame), Is.All.True);
      Assert.That(pictures.Select(_Hash), Is.EqualTo(_Expected("svt-422-10")));
      var colour = pictures[0].ColorInfo!;
      Assert.That((colour.Range, colour.Primaries, colour.Transfer), Is.EqualTo((RawColorRange.Limited, primaries, transfer)));
    });
  }

  private static byte[] _Mux(string extension, MediaStreamInfo stream, List<CodedPacket> packets) => extension switch {
    ".ts" => VideoIO.Mux<TransportStreamWriter>([stream], packets),
    ".mxf" => VideoIO.Mux<MxfWriter>([stream], packets),
    ".mp4" => VideoIO.Mux<Mp4Writer>([stream], packets),
    _ => throw new ArgumentOutOfRangeException(nameof(extension)),
  };

  [Test]
  [Category("Unit")]
  public void FilmsWrittenHereComeBackWithTheirPictures([Values(".ts", ".mxf")] string extension, [ValueSource(nameof(_Films))] (string Name, PixelFormat Format) film) {
    var packets = _Packets(_Raw(film.Name));
    if (extension == ".mxf" && film.Name.StartsWith("tdc", StringComparison.Ordinal)) {
      Assert.That(() => _Mux(extension, _Stream(), packets), Throws.TypeOf<NotSupportedException>().With.Message.Contains("TDC"));
      return;
    }

    var written = _Mux(extension, _Stream(), packets);
    var stream = _StreamOf(written);
    var pictures = _Decode(written);
    Assert.Multiple(() => {
      Assert.That((stream.Codec, stream.Width, stream.Height, stream.FrameRate), Is.EqualTo((_Codec, _WIDTH, _HEIGHT, new Rational(25, 1))));
      Assert.That(_Bytes(_Packets(written)), Is.EqualTo(_Bytes(packets)));
      Assert.That(pictures.Select(_Hash), Is.EqualTo(_Expected(film.Name)));
      Assert.That(pictures.Select(static p => p.Format), Is.All.EqualTo(film.Format));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatATransportStreamSaysOfAFilmGoesIntoMxfAndBack() {
    foreach (var name in new[] { "gstreamer-422-10.ts", "bmx-422-10.mxf" }) {
      var film = File.ReadAllBytes(_Path(name));
      var expected = _Decode(film)[0].ColorInfo;
      var ts = _Mux(".ts", _StreamOf(film), _Packets(film));
      var mxf = _Mux(".mxf", _StreamOf(ts), _Packets(ts));
      Assert.Multiple(() => {
        Assert.That(_Decode(ts)[0].ColorInfo, Is.EqualTo(expected), name);
        Assert.That(_Decode(mxf)[0].ColorInfo, Is.EqualTo(expected), name);
      });
    }
  }

  // ----------------------------------------------------------------------------------------------
  // Descriptions
  // ----------------------------------------------------------------------------------------------

  /// <summary>A video descriptor of a transport stream (Rec. ITU-T H.222.0), sizes of a codestream.</summary>
  private static byte[] _Descriptor(int fields = 0, byte rateCode = 1, ushort rate = 25, int sampling = 0, int depth = 10, byte primaries = 1, byte transfer = 1, byte matrix = 1, bool isFullRange = false, int height = _HEIGHT) {
    var d = new byte[32];
    (d[0], d[1], d[2]) = (0x3F, 30, 0x14);
    BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(4), _WIDTH);
    BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(6), (ushort)height);
    BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(8), 7);
    BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(12), (uint)fields << 30 | (uint)rateCode << 24 | rate);
    BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(16), (ushort)(0x8000 | depth - 1 << 4 | sampling));
    (d[26], d[27], d[28], d[29], d[30]) = (2, primaries, transfer, matrix, (byte)(isFullRange ? 0x80 : 0));
    return d;
  }

  private static byte[] _Box(string type, params byte[][] parts) {
    var body = parts.SelectMany(static p => p).ToArray();
    byte[] result = [0, 0, 0, 0, .. type.Select(static c => (byte)c), .. body];
    BinaryPrimitives.WriteInt32BigEndian(result, result.Length);
    return result;
  }

  private static byte[] _SampleEntry(int height, byte[] rates, byte primaries, byte transfer, byte matrix, bool isFullRange, bool nested = false) {
    var head = new byte[78];
    head[7] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(24), _WIDTH);
    BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(26), (ushort)height);
    var info = _Box("jpvi", rates);
    return _Box("jxsm", head, nested ? _Box("jpvs", info) : info, _Box("colr", [.. "nclx"u8, 0, primaries, 0, transfer, 0, matrix, (byte)(isFullRange ? 0x80 : 0)]));
  }

  [Test]
  [Category("Unit")]
  public void ComponentsOfFullSizeAreRgbWhereTheDescriptionSaysSo() {
    var packets = _Packets(_Raw("svt-444-8"));
    var described = new[] { _Descriptor(sampling: 2, depth: 8, matrix: 2), _Descriptor(sampling: 1, depth: 8, matrix: 0) };
    foreach (var descriptor in described) {
      var film = _Mux(".ts", _Stream(descriptor), packets);
      var pictures = _Decode(film);
      Assert.That(pictures.Select(static p => p.Format), Is.All.EqualTo(PixelFormat.Rgb24));
      Assert.That(pictures.Select(_Hash), Is.EqualTo(_Expected("svt-444-8")));

      // MXF then has a descriptor for RGB, and the films keep their colours.
      var mxf = _Decode(_Mux(".mxf", _StreamOf(film), _Packets(film)));
      Assert.That(mxf.Select(static p => p.Format), Is.All.EqualTo(PixelFormat.Rgb24));
      Assert.That(mxf.Select(static p => p.PixelData), Is.EqualTo(pictures.Select(static p => p.PixelData)));
    }

    var plain = _Decode(_Mux(".ts", _Stream(_Descriptor(sampling: 1, depth: 8)), packets));
    Assert.That(plain.Select(static p => p.Format), Is.All.EqualTo(PixelFormat.Yuv444P8));
  }

  [Test]
  [Category("Unit")]
  public void AnMp4SampleEntryDescribesTheFilm([Values] bool nested, [Values] bool isFullRange) {
    var packets = _Packets(_Raw("svt-422-10"));
    byte[] rates = [0, 0, 0, 7, 1, 0, 0, 25, 0x80, 0x90, 0, 0, 0, 0];
    var film = _Mux(".mp4", _Stream(_SampleEntry(_HEIGHT, rates, 9, 16, 9, isFullRange, nested)), packets);
    var pictures = _Decode(film);
    Assert.Multiple(() => {
      Assert.That(_StreamOf(film).Codec, Is.EqualTo(_Codec));
      Assert.That(pictures.Select(_Hash), Is.EqualTo(_Expected("svt-422-10")));
      Assert.That(pictures[0].ColorInfo, Is.EqualTo(RawImageColorInfo.FromCodePoints(9, 16, 9, isFullRange)));
      Assert.That(_Decode(_Mux(".ts", _StreamOf(film), _Packets(film)))[0].ColorInfo, Is.EqualTo(pictures[0].ColorInfo));
      Assert.That(() => _Mux(".mp4", _Stream(), packets), Throws.TypeOf<NotSupportedException>(), "nothing here makes up a sample entry");
    });
  }

  // ----------------------------------------------------------------------------------------------
  // Fields
  // ----------------------------------------------------------------------------------------------

  /// <summary>Two pictures of a film as the fields of one.</summary>
  private static List<CodedPacket> _Fields(List<CodedPacket> packets)
    => Enumerable.Range(0, packets.Count / 2).Select(i => new CodedPacket(0, (byte[])[.. packets[2 * i].Data.Span, .. packets[2 * i + 1].Data.Span], i, i, IsKeyFrame: true)).ToList();

  private static byte[] _Woven(RawImage upper, RawImage lower) {
    using var result = new MemoryStream();
    for (var plane = 0; plane < 3; ++plane) {
      var (width, height) = upper.GetPlaneDimensions(plane);
      var row = upper.PixelData.Length > _WIDTH * _HEIGHT * 3 ? 2 * width : width;
      for (var y = 0; y < height; ++y) {
        result.Write(upper.PixelData, upper.GetPlaneOffset(plane) + y * row, row);
        result.Write(lower.PixelData, lower.GetPlaneOffset(plane) + y * row, row);
      }
    }

    return result.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void TheFieldsOfAPictureAreWovenInTheOrderTheContainerNames([Values(".ts", ".mxf", ".mp4")] string extension, [Values] bool isBottomFirst) {
    var fields = _Decode(_Raw("svt-422-10"));
    var packets = _Fields(_Packets(_Raw("svt-422-10")));
    byte[] rates = [0, 0, 0, 7, (byte)(isBottomFirst ? 0x81 : 0x41), 0, 0, 25, 0x80, 0x90, 0, 0, 0, 0];
    var description = extension == ".mp4" ? _SampleEntry(2 * _HEIGHT, rates, 1, 1, 1, false) : _Descriptor(fields: isBottomFirst ? 2 : 1);
    var film = _Mux(extension, _Stream(description), packets);
    var stream = _StreamOf(film);

    var pictures = _Decode(film);

    Assert.Multiple(() => {
      Assert.That((stream.Width, stream.Height), Is.EqualTo((_WIDTH, 2 * _HEIGHT)));
      Assert.That(_Bytes(_Packets(film)), Is.EqualTo(_Bytes(packets)));
      Assert.That(pictures.Select(static p => (p.Width, p.Height)), Is.EqualTo(new[] { (_WIDTH, 2 * _HEIGHT), (_WIDTH, 2 * _HEIGHT) }));
      for (var i = 0; i < pictures.Count; ++i)
        Assert.That(pictures[i].PixelData, Is.EqualTo(isBottomFirst ? _Woven(fields[2 * i + 1], fields[2 * i]) : _Woven(fields[2 * i], fields[2 * i + 1])), $"picture {i}");
    });
  }

  [Test]
  [Category("Unit")]
  public void FieldsThatAFileCannotNameOrThatDoNotFitAreRefused() {
    var packets = _Packets(_Raw("svt-422-10"));
    var fields = _Fields(packets);
    byte[] mixed = [.. packets[0].Data.Span, .. _Packets(_Raw("svt-444-8"))[0].Data.Span];
    byte[] three = [.. fields[0].Data.Span, .. packets[0].Data.Span];
    var temporal = _Fields(_Packets(_Raw("tdc-444-8")));
    bool Decode(byte[] data) => JpegXsVideoDecoder.Create(_Stream()).TryDecode(new(0, data, 0, 0, IsKeyFrame: true), out _);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => Decode(mixed));
      Assert.Throws<InvalidDataException>(() => Decode(three));
      Assert.Throws<NotSupportedException>(() => Decode(temporal[0].Data.ToArray()));
      Assert.Throws<NotSupportedException>(() => VideoIO.Mux<JpegXsVideoWriter>([_Stream()], fields));
      Assert.Throws<NotSupportedException>(() => _Mux(".ts", _Stream(), [packets[0], fields[0]]), "progressive and interlaced");
      Assert.Throws<NotSupportedException>(() => _Mux(".mxf", _Stream(), [packets[0], fields[0]]), "progressive and interlaced");
      Assert.Throws<NotSupportedException>(() => _Mux(".ts", _Stream(rate: new(24, 7)), fields), "a rate the descriptor cannot state");
    });
  }

  // ----------------------------------------------------------------------------------------------
  // Clip wrapping
  // ----------------------------------------------------------------------------------------------

  /// <summary>An MXF file written here with its picture elements made into one, as SMPTE ST 2124 wraps clips.</summary>
  private static byte[] _AsClip(byte[] film, List<CodedPacket> packets, bool isInterlaced) {
    byte[] element = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x02, 0x01, 0x01, 0x0D, 0x01, 0x03, 0x01, 0x15];
    byte[] label = [0x0D, 0x01, 0x03, 0x01, 0x02, 0x21, (byte)(isInterlaced ? 2 : 1), 0x00];
    var result = (byte[])film.Clone();
    for (int at = 0, next; (next = result.AsSpan(at).IndexOf(label)) >= 0; at += next + 1)
      result[at + next + 6] = 3;

    var first = film.AsSpan().IndexOf(element);
    var last = film.AsSpan().LastIndexOf(packets[^1].Data.Span) + packets[^1].Data.Length;
    var clip = packets.SelectMany(static p => p.Data.ToArray()).ToArray();
    byte[] merged = [.. film.AsSpan(first, 16), 0x83, (byte)(clip.Length >> 16), (byte)(clip.Length >> 8), (byte)clip.Length, .. clip];
    var fill = last - first - merged.Length - 20;
    Assert.That(fill, Is.GreaterThanOrEqualTo(0));
    merged.CopyTo(result, first);
    byte[] filler = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x03, 0x01, 0x02, 0x10, 0x01, 0x00, 0x00, 0x00, 0x83, 0, (byte)(fill >> 8), (byte)fill, .. new byte[fill]];
    filler.CopyTo(result, first + merged.Length);
    return result;
  }

  [Test]
  [Category("Unit")]
  public void AClipIsCutIntoItsPictures([Values] bool isInterlaced) {
    var packets = _Packets(_Raw("svt-422-10"));
    if (isInterlaced)
      packets = _Fields(packets);
    var film = _Mux(".mxf", _Stream(isInterlaced ? _Descriptor(fields: 1) : null), packets);

    var clip = _AsClip(film, packets, isInterlaced);

    Assert.Multiple(() => {
      Assert.That(_Bytes(_Packets(clip)), Is.EqualTo(_Bytes(packets)));
      Assert.That(_Decode(clip).Select(static p => p.PixelData), Is.EqualTo(_Decode(film).Select(static p => p.PixelData)));
    });
  }

  // ----------------------------------------------------------------------------------------------
  // Refusals and damage
  // ----------------------------------------------------------------------------------------------

  /// <summary>The coding of JPEG XS is covered by patents of a licensing pool, so nothing here may offer it.</summary>
  [Test]
  [Category("Unit")]
  public void ThereIsADecoderAndNoEncoder()
    => Assert.That((VideoFormatRegistry.CanDecode(_Stream()), VideoFormatRegistry.CanEncode(_Stream())), Is.EqualTo((true, false)));

  [Test]
  [Category("Unit")]
  public void ASingleCodestreamIsAPicture() {
    var raw = _Raw("svt-422-10");
    var packets = _Packets(raw);
    var one = packets[0].Data.ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(one), Is.EqualTo(VideoFormat.Unknown));
      Assert.Throws<InvalidDataException>(() => JpegXsVideoContainer.FromBytes(one));
      Assert.Throws<InvalidDataException>(() => VideoIO.Mux<JpegXsVideoWriter>([_Stream()], packets.Take(1).ToList()));
      Assert.Throws<InvalidDataException>(() => JpegXsVideoContainer.FromBytes([]));
      Assert.Throws<InvalidDataException>(() => _Packets(raw[..^10]), "cut off");
    });
  }

  /// <summary>Pictures of real films are far longer than the few kilobytes a file is recognised by; here comments make them so.</summary>
  [Test]
  [Category("Unit")]
  public void AFilmOfLongCodestreamsIsRecognised([Values] bool statesLength) {
    byte[] comment = [0xFF, 0x15, 0x40, 0x02, 0, 1, .. new byte[0x3FFE]];
    byte[] Long(byte[] codestream) {
      var header = codestream.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0x12]);
      byte[] result = [.. codestream.AsSpan(0, header + 28), .. comment, .. codestream.AsSpan(header + 28)];
      BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(header + 4), statesLength ? result.Length : 0);
      return result;
    }

    var packets = _Packets(_Raw("svt-422-10")).Select(static p => p.Data.ToArray()).Select(Long).ToList();
    var folder = Directory.CreateTempSubdirectory("jpegxs-long");
    try {
      var film = new FileInfo(Path.Combine(folder.FullName, "film.jxs"));
      var picture = new FileInfo(Path.Combine(folder.FullName, "picture.jxs"));
      File.WriteAllBytes(film.FullName, packets.SelectMany(static p => p).ToArray());
      File.WriteAllBytes(picture.FullName, packets[0]);
      Assert.Multiple(() => {
        Assert.That(VideoFormatRegistry.Detect(film), Is.EqualTo(VideoFormat.JpegXsVideo));
        Assert.That(VideoFormatRegistry.Detect(File.ReadAllBytes(film.FullName)), Is.EqualTo(VideoFormat.JpegXsVideo));
        Assert.That(VideoFormatRegistry.Detect(picture), Is.EqualTo(VideoFormat.Unknown));
        Assert.That(VideoFormatRegistry.Detect(packets[0]), Is.EqualTo(VideoFormat.Unknown));
        Assert.That(VideoFormatRegistry.DecodeFrames(film).Select(static f => _Hash(f.Image)), Is.EqualTo(_Expected("svt-422-10")));
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void APictureMuchLargerThanTheStreamStatesIsRefused() {
    var packet = _Packets(_Raw("svt-422-10"))[0].Data.ToArray();
    var header = packet.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0x12]);
    packet.AsSpan(header + 12, 4).Fill(0xFE);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => JpegXsVideoDecoder.Create(_Stream()).TryDecode(new(0, packet, 0, 0, IsKeyFrame: true), out _), Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void DamagedFilmsAreReadOrRefused() {
    var random = new Random(1120);
    var fields = _Fields(_Packets(_Raw("svt-422-10")));
    var clip = _AsClip(_Mux(".mxf", _Stream(), _Packets(_Raw("svt-422-10"))), _Packets(_Raw("svt-422-10")), false);
    byte[][] films = [
      _Raw("svt-422-10"), _Raw("tdc-444-8"), File.ReadAllBytes(_Path("gstreamer-422-10.ts")), File.ReadAllBytes(_Path("bmx-422-10.mxf")),
      _Mux(".ts", _Stream(_Descriptor(fields: 2)), fields), _Mux(".mxf", _Stream(_Descriptor(fields: 1)), fields), clip,
      _Mux(".mp4", _Stream(_SampleEntry(_HEIGHT, new byte[14], 9, 16, 9, true)), _Packets(_Raw("svt-422-10"))),
    ];
    var watch = Stopwatch.StartNew();
    for (var i = 0; i < 1200; ++i) {
      var data = (byte[])films[i % films.Length].Clone();
      for (var k = random.Next(1, 8); k > 0; --k)
        data[random.Next(random.Next(3) == 0 ? 600 : data.Length)] = (byte)random.Next(256);
      if (random.Next(4) == 0)
        data = data[..random.Next(data.Length)];
      try {
        foreach (var picture in _Decode(data))
          Assert.That(picture.HasEnoughPixelData, Is.True);
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
        // Refused by name.
      }
    }

    Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMinutes(1)));
  }

  // ----------------------------------------------------------------------------------------------
  // Other programs
  // ----------------------------------------------------------------------------------------------

  private static (int Exit, string Output) _Run(string program, params string[] arguments) {
    using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output + error.Result);
  }

  [Test]
  [Category("Integration")]
  public void FFmpegFindsTheCodestreamsInTransportStreamsWrittenHere([Values("svt-422-10", "svt-420-8", "tdc-444-8")] string name) {
    FFmpegOracle.RequireAvailable();
    if (!_Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-codecs").Output.Contains(" jpegxs ", StringComparison.Ordinal))
      Assert.Inconclusive("This FFmpeg does not know JPEG XS.");

    var folder = Directory.CreateTempSubdirectory("jpegxs-oracle");
    try {
      var (film, streams) = (Path.Combine(folder.FullName, "film.ts"), Path.Combine(folder.FullName, "film.bin"));
      File.WriteAllBytes(film, _Mux(".ts", _Stream(), _Packets(_Raw(name))));
      var (exit, output) = _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-i", film, "-map", "0:v", "-c", "copy", "-f", "data", streams);
      Assert.That(exit, Is.Zero, output);
      Assert.That(File.ReadAllBytes(streams), Is.EqualTo(_Raw(name)));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Integration")]
  public void BmxFindsTheCodestreamsInMxfFilesWrittenHere([Values("svt-422-10", "svt-420-8", "svt-444-8")] string name) {
    if (Environment.GetEnvironmentVariable("MXF2RAW") is not { Length: > 0 } program)
      Assert.Ignore("MXF2RAW does not name mxf2raw of BBC's bmx.");
    else {
      var folder = Directory.CreateTempSubdirectory("jpegxs-oracle");
      try {
        var film = Path.Combine(folder.FullName, "film.mxf");
        File.WriteAllBytes(film, _Mux(".mxf", _Stream(), _Packets(_Raw(name))));
        var (exit, output) = _Run(program, "--info", "--read-ess", "-p", Path.Combine(folder.FullName, "film"), film);
        Assert.That(exit, Is.Zero, output);
        Assert.That(output, Does.Contain("JPEGXS_CDCI"));
        Assert.That(File.ReadAllBytes(Path.Combine(folder.FullName, "film_v0.raw")), Is.EqualTo(_Raw(name)));
      } finally {
        folder.Delete(recursive: true);
      }
    }
  }
}

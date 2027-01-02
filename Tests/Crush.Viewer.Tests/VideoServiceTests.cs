using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.H264Video;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Gif;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

/// <summary>Opening a video as pages, stepping through it, and writing it back as video or as pictures.</summary>
[TestFixture]
public sealed class VideoServiceTests {

  private const int _WIDTH = 16;
  private const int _HEIGHT = 8;
  private const int _FRAMES = 6;

  /// <summary>A short lossless film: ZMBV in AVI, a key frame every so often, frames all different.</summary>
  private static (FileInfo File, List<RawImage> Pictures) _Film(DirectoryInfo folder, string name, VideoFormat container = VideoFormat.Avi) {
    var pictures = Enumerable.Range(0, _FRAMES)
      .Select(static i => ViewerTestPictures.Flat(_WIDTH, _HEIGHT, (byte)(i * 40), (byte)(255 - i * 30), (byte)(i * 7)))
      .ToList();

    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("ZMBV"),
      Handler = CodecTag.FromCharacters("ZMBV"),
      Width = _WIDTH,
      Height = _HEIGHT,
      TimeBase = new Rational(1, 10),
      FrameRate = new Rational(10, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());

    var file = new FileInfo(Path.Combine(folder.FullName, name));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(container, [encoder.DescribeStream()], packets));
    return (file, pictures);
  }

  private static List<byte[]> _Frames(FileInfo file)
    => VideoFormatRegistry.DecodeFrames(new FileInfo(file.FullName)).Select(static f => f.Image.ToRgb24()).ToList();

  [Test]
  public void BeamConvertsRgbPicturesAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("video-siff");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.vb"));
    var converted = VideoService.Convert(source, VideoFormat.Siff, CodecTag.FromCharacters("VBV1"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var document = VideoService.Open(target)!;
    Assert.Multiple(() => {
      Assert.That(document.Video.BitsPerPixel, Is.EqualTo(16));
      Assert.That(document.FrameCount, Is.EqualTo(pictures.Count));
      for (var i = 0; i < pictures.Count; ++i) {
        var rgb555 = pictures[i].ToRgb24().Select(static c => {
          var word = (c * 31 + 127) / 255;
          return (byte)(word << 3 | word >> 2);
        });
        Assert.That(document.Frame(i)!.ToRgb24(), Is.EqualTo(rgb555));
      }
    });

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.vb"));
    var remux = VideoService.Convert(target, VideoFormat.Siff, codec: null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(target.FullName)));
  }


  [Test]
  public void DxaConvertsOpensStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("video-dxa");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var dxa = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.dxa"));
    var result = VideoService.Convert(source, VideoFormat.Dxa, CodecTag.FromCharacters("DEXA"), dxa, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(dxa)!;
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(pictures[^1].ToRgb24()));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.dxa"));
    result = VideoService.Convert(dxa, VideoFormat.Dxa, codec: null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(copy), Is.EqualTo(_Frames(dxa)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(dxa, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(dxa)));
  }

  [Test]
  public void DwarfCmvOpensStepsAndConvertsInViewer() {
    using var scratch = new ScratchFolder("dwarf-cmv");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = FileFormat.DwarfCmv.DwarfCmvContainer.VideoCodec,
      Width = 16, Height = 24, TimeBase = new Rational(4, 100), FrameRate = new Rational(25, 1),
    };
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "movie.cmv"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.DwarfCmv, [stream], [
      new CodedPacket(0, new byte[] { 65, 66, 67, 68, 1, 2, 3, 4 }, 0, 0, 1, true),
      new CodedPacket(0, new byte[] { 69, 70, 71, 72, 4, 3, 2, 1 }, 1, 1, 1, true),
    ]));
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.Height, Is.EqualTo(24));
    var wrapped = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.ccmv"));
    Assert.That(VideoService.Convert(file, VideoFormat.DwarfCmv, null, wrapped, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(wrapped), Is.EqualTo(_Frames(file)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    Assert.That(VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
    var encoded = new FileInfo(Path.Combine(scratch.Directory.FullName, "encoded.cmv"));
    Assert.That(VideoService.Convert(avi, VideoFormat.DwarfCmv, stream.Codec, encoded, overwrite: false).Succeeded, Is.True);
    Assert.That(VideoService.Open(encoded)!.FrameCount, Is.EqualTo(2));
  }

  [Test]
  public void LmsOpensByExtensionStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("video-lms");
    var bytes = new byte[122880];
    bytes.AsSpan(0, 8192).Fill(0x11);
    bytes.AsSpan(11 * 8192, 8192).Fill(0xFF);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.lms"));
    File.WriteAllBytes(file.FullName, bytes);
    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(12));
    Assert.That(document.Frame(11)!.PixelData, Is.All.EqualTo(255));
    Assert.That(document.Frame(0)!.PixelData, Is.All.EqualTo(17));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.lms"));
    var result = VideoService.Convert(file, VideoFormat.Lms, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
  }

  [Test]
  public void Vid1IsRecognisedButNotMisroutedToAnMpegDecoder() {
    using var scratch = new ScratchFolder("video-vid1");
    byte[] file = [
      0x56, 0x49, 0x44, 0x31, 0, 0, 0, 8, // VID1
      0x48, 0x45, 0x41, 0x44, 0, 0, 0, 42, 0, 0, 0, 0, // HEAD
      0x56, 0x49, 0x44, 0x48, 0, 0, 0, 30, // VIDH
      0, 0, 0, 0, 1, 64, 0, 240, 0, 0, 0, 1,
      0, 0, 0, 0, 0, 0, 0, 30, 0, 1,
    ];
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.vid"));
    File.WriteAllBytes(source.FullName, file);
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    Assert.Multiple(() => {
      Assert.That(VideoService.Extensions, Does.Contain(".vid"));
      Assert.That(VideoService.HasVideoHeader(file), Is.True);
      Assert.That(VideoService.Open(source), Is.Null);
      Assert.That(VideoService.Convert(source, VideoFormat.Avi, null, target, overwrite: false).Succeeded, Is.False);
      Assert.That(File.Exists(target.FullName), Is.False);
    });
  }

  [TestCase("RLV2")]
  [TestCase("RLV3")]
  public void Rl2ContainerIsDiscoverableAndOfferedForWriting(string variant) {
    var header = new byte[12];
    "FORM"u8.CopyTo(header);
    System.Text.Encoding.ASCII.GetBytes(variant).CopyTo(header, 8);
    Assert.Multiple(() => {
      Assert.That(VideoService.HasVideoHeader(header), Is.True);
      Assert.That(VideoService.Extensions, Does.Contain(".rl2"));
      Assert.That(VideoService.WritableContainers.Select(static e => e.Format), Does.Contain(VideoFormat.Rl2));
    });
    header[8] ^= 1;
    Assert.That(VideoService.HasVideoHeader(header), Is.False);
  }

  [TestCase(false)]
  [TestCase(true)]
  public void Rl2OpensStepsRemuxesAndConverts(bool background) {
    using var scratch = new ScratchFolder("video-rl2");
    var runs = Enumerable.Range(0, 251)
      .SelectMany(i => new byte[] { 0x81, (byte)(i == 250 ? 250 : 255) }).ToArray();
    var configuration = new byte[774 + (background ? runs.Length : 0)];
    configuration[9] = 255;
    configuration[12 + 2] = 255;
    configuration[6 + 129 * 3 + 1] = 255;
    if (background)
      runs.CopyTo(configuration, 774);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RL2V"),
      CodecId = "rl2", Width = 320, Height = 200, BitsPerPixel = 8,
      TimeBase = new Rational(1103, 11025), CodecPrivateData = configuration,
    };
    var second = background ? new byte[] { 0x80, 0 } : runs.Select((value, i) => i % 2 == 0 ? (byte)0x82 : value).ToArray();
    var packets = new CodedPacket[] { new(0, runs, 0, 0, 1, true), new(0, second, 1, 1, 1, true) };
    var bytes = VideoFormatRegistry.Mux(VideoFormat.Rl2, [stream], packets);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.rl2"));
    File.WriteAllBytes(file.FullName, bytes);
    Assert.That(VideoService.HasVideoHeader(bytes), Is.True);
    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(2));
    var red = ViewerTestPictures.Flat(320, 200, blue: 0, green: 0, red: 255).ToRgb24();
    var green = ViewerTestPictures.Flat(320, 200, blue: 0, green: 255, red: 0).ToRgb24();
    var blue = ViewerTestPictures.Flat(320, 200, blue: 255, green: 0, red: 0).ToRgb24();
    byte[][] expected = background ? [green, red] : [red, blue];
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.rl2"));
    var remux = VideoService.Convert(file, VideoFormat.Rl2, codec: null, target, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var transcode = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(transcode.Succeeded, Is.True, transcode.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.rl2"));
    var encoded = VideoService.Convert(avi, VideoFormat.Rl2, CodecTag.FromCharacters("RL2V"), saved, overwrite: false);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);
    Assert.That(_Frames(saved), Is.EqualTo(expected));
    Assert.That(VideoService.Open(saved)!.EffectiveFrameRate.ToDouble(), Is.EqualTo(document.EffectiveFrameRate.ToDouble()).Within(0.001));
  }

  [Test]
  public void Eva3OpensStepsAndConvertsToLosslessVideo() {
    using var scratch = new ScratchFolder("video-eva3");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.eva"));
    byte[] header = [(byte)'E', (byte)'V', (byte)'A', (byte)'3', 0x1A, 2, 0, 10, 0];
    byte[] first = new byte[2208], second = new byte[2208];
    Array.Fill(second, (byte)0xFF);
    File.WriteAllBytes(file.FullName, [..header, ..first, ..second]);
    var video = VideoService.Open(file)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(Enumerable.Repeat((byte)255, 96 * 92 * 3)));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(new byte[96 * 92 * 3]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void AmfOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("amf-video");
    var palette = new byte[577];
    palette[0] = 64;
    palette[1] = 63;
    palette[5] = 63;
    byte[] bytes = [2, 0, 16, 0, 8, 0, 2, 0, 0x3e, 65, 2, .. palette,
      0x3f, 3, 0, 63, 96, 64, 0x3f, 5, 0, 32, 32, 63, 32, 65];
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.amf"));
    File.WriteAllBytes(file.FullName, bytes);
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.Frame(1)!.PixelData.Take(64), Is.All.EqualTo(64));
    Assert.That(video.Frame(1)!.PixelData.Skip(64), Is.All.EqualTo(65));
    Assert.That(video.Frame(0)!.PixelData, Is.All.EqualTo(64));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.amf"));
    var remux = VideoService.Convert(file, VideoFormat.Amf, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var transcode = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(transcode.Succeeded, Is.True, transcode.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void ApvConvertsOpensStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("apv-video");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "apv.mp4"));
    var result = VideoService.Convert(source, VideoFormat.Mp4, CodecTag.FromCharacters("apv1"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var expected = _Frames(target);
    var opened = VideoService.Open(target)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.CodecName, Is.EqualTo("Advanced Professional Video (APV)"));
    Assert.That(opened.FrameCount, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var original = _Frames(source);
    for (var i = 0; i < _FRAMES; ++i)
      Assert.That(expected[i].Zip(original[i], static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(6), $"frame {i} shows the source");

    foreach (var (container, name) in new[] { (VideoFormat.ApvVideo, "copy.apv"), (VideoFormat.Dash, "copy.mpd"), (VideoFormat.Hls, "copy.m3u8") }) {
      var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, name));
      result = VideoService.Convert(target, container, null, copy, overwrite: false);
      if (container == VideoFormat.Hls) {
        // The writer's default segments are transport streams, which no published binding carries APV in.
        Assert.That(result.Succeeded, Is.False);
        continue;
      }

      Assert.That(result.Succeeded, Is.True, result.Message);
      Assert.That(_Frames(copy), Is.EqualTo(expected), name);
    }

    var lossless = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), lossless, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(lossless), Is.EqualTo(expected));
  }

  [Test]
  public void Vcr1ConvertsOpensSeeksAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("vcr1-video");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "vcr1.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("VCR1"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var expected = _Frames(target);
    var opened = VideoService.Open(target)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.CodecName, Is.EqualTo("ATI VCR1"));
    Assert.That(opened.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(expected.Count, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var mkv = new FileInfo(Path.Combine(scratch.Directory.FullName, "vcr1.mkv"));
    result = VideoService.Convert(target, VideoFormat.Matroska, null, mkv, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(mkv), Is.EqualTo(expected));

    var lossless = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), lossless, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(lossless), Is.EqualTo(expected));
  }

  [Test]
  public void Aura2ConvertsOpensStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("aura2-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("YUY2"),
      Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[16 * 8 * 2];
      pixels.AsSpan(0, 16 * 8).Fill((byte)(64 + i * 32));
      pixels.AsSpan(16 * 8).Fill(128);
      expected.Add(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = 16, Height = 8, Format = PixelFormat.Yuv422P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.avi"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "aura2.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("AUR2"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("Auravision Aura 2"));
    Assert.That(video.FrameCount, Is.EqualTo(3));
    Assert.That(video.Frame(2)!.PixelData, Is.EqualTo(expected[2]));
    Assert.That(video.Frame(0)!.PixelData, Is.EqualTo(expected[0]));

    var mkv = new FileInfo(Path.Combine(scratch.Directory.FullName, "aura2.mkv"));
    result = VideoService.Convert(target, VideoFormat.Matroska, null, mkv, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(mkv).Select(f => f.Image.PixelData).ToList(), Is.EqualTo(expected));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("YUY2"), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(back).Select(f => f.Image.PixelData).ToList(), Is.EqualTo(expected));
  }

  [Test]
  public void AuraCanBeConvertedOpenedSteppedAndRemuxed() {
    using var scratch = new ScratchFolder("video-aura");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "aura.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("AURA"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var video = VideoService.Open(target)!;
    Assert.That(video.CodecName, Is.EqualTo("Auravision AURA"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    var expected = _Frames(target);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[_FRAMES - 1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "remux.avi"));
    var remux = VideoService.Convert(target, VideoFormat.Avi, codec: null, remuxed, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(expected));
    var decoded = new FileInfo(Path.Combine(scratch.Directory.FullName, "decoded.avi"));
    var transcode = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), decoded, overwrite: false);
    Assert.That(transcode.Succeeded, Is.True, transcode.Message);
    Assert.That(_Frames(decoded), Is.EqualTo(expected));
  }

  [TestCase("VQC1")]
  [TestCase("VQC2")]
  public void ViewQuestVideoOpensStepsAndConverts(string tag) {
    using var scratch = new ScratchFolder("video-vqc");
    const int width = 32, height = 8;
    var requested = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("I420"),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    foreach (var value in new byte[] { 100, 128, 160 }) {
      var pixels = new byte[width * height * 3 / 2];
      Array.Fill(pixels, value);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      }, packets.Count, out var packet), Is.True);
      packets.Add(packet);
    }
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.avi"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "vqc.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters(tag), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("ViewQuest VQC"));
    Assert.That(video.FrameCount, Is.EqualTo(3));
    var expected = _Frames(target);
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var back = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("I420"), converted, overwrite: false);
    Assert.That(back.Succeeded, Is.True, back.Message);
    Assert.That(_Frames(converted), Has.Count.EqualTo(3));
  }

  [Test]
  public void ImdOpensStepsConvertsAndWritesInViewer() {
    using var scratch = new ScratchFolder("video-imd");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.imd"));
    const int pixels = _WIDTH * _HEIGHT;
    var bytes = new byte[816 + 2 * (3 + pixels)];
    bytes[2] = 2;
    bytes[4] = 2;
    bytes[10] = _WIDTH;
    bytes[12] = _HEIGHT;
    bytes[16] = 0x30;
    bytes[17] = 0x03;
    bytes[21] = 63;
    bytes[25] = 63;
    for (var i = 0; i < 2; ++i) {
      var at = 816 + i * (3 + pixels);
      bytes[at] = pixels - 1;
      bytes[at + 2] = 2;
      bytes.AsSpan(at + 3, pixels).Fill((byte)(i + 1));
    }
    File.WriteAllBytes(file.FullName, bytes);

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.FramesPerSecond, Is.EqualTo(12).Within(0.001));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(ViewerTestPictures.Flat(_WIDTH, _HEIGHT, 0, 252, 0).ToRgb24()));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(ViewerTestPictures.Flat(_WIDTH, _HEIGHT, 0, 0, 252).ToRgb24()));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));

    // IMD is writable since the IMD writer and encoder: saving as IMD keeps every picture.
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.imd"));
    var written = VideoService.Convert(file, VideoFormat.Imd, null, copy, overwrite: false);
    Assert.That(written.Succeeded, Is.True, written.Message);
    Assert.That(_Frames(copy), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void UsmVp9OpensStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("usm-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[32 * 16 * 3 / 2];
      pixels.AsSpan(0, 32 * 16).Fill((byte)(64 + i * 32));
      pixels.AsSpan(32 * 16).Fill(128);
      var image = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = pixels };
      expected.Add(image.ToRgb24());
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.usm"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Usm, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(3));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.usm"));
    var result = VideoService.Convert(file, VideoFormat.Usm, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(copy), Is.EqualTo(expected));
  }

  [Test]
  public void EarlyHnmRawPicturesOpenStepSaveAndConvert() {
    using var scratch = new ScratchFolder("video-hnm0");
    var palette = new byte[424];
    palette[0] = 0x55;
    palette[1] = 0x56;
    palette[2] = 63;
    palette.AsSpan(260).Fill(255);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hnm0"),
      Width = 320, Height = 200, BitsPerPixel = 8, CodecPrivateData = palette,
    };
    var raw = new byte[64008];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw, 320);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(2), 0xFEC8);
    raw.AsSpan(8).Fill(85);
    byte[] overlay = [1, 0, 1, 0xFE, 1, 0, 0, 0, 86];
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "logo.hnm"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Hnm, [stream], [
      new CodedPacket(0, raw), new CodedPacket(0, overlay),
    ]));
    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.Frame(1)!.PixelData[1], Is.EqualTo(86));
    Assert.That(opened.Frame(0)!.PixelData[1], Is.EqualTo(85));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.hnm"));
    var remux = VideoService.Convert(source, VideoFormat.Hnm, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(source.FullName)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));
  }

  [TestCase(320, 200)]
  [TestCase(640, 480)]
  public void Hnm4OpensStepsBackwardWithPaletteStateAndRemuxes(int width, int height) {
    var header = new byte[64];
    "HNM4"u8.CopyTo(header);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)width);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)height);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)(width * height));
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("HNM4"),
      Width = width, Height = height, BitsPerPixel = 8, TimeBase = new Rational(1, 24),
      CodecPrivateData = new byte[] { width == 640 ? (byte)0x4a : (byte)0x40 },
      ContainerPrivateData = header,
    };
    if (!VideoFormatRegistry.CanDecode(stream))
      Assert.Inconclusive("The HNM4 video codec is tracked independently in #1225.");

    static byte[] Chunk(string tag, byte[] payload) {
      var chunk = new byte[8 + payload.Length];
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)chunk.Length);
      chunk[4] = (byte)tag[0];
      chunk[5] = (byte)tag[1];
      payload.CopyTo(chunk, 8);
      return chunk;
    }

    var raster = new byte[4 + width * height / 32 * 36];
    raster[3] = 0xfe;
    for (var at = 4; at < raster.Length; at += 36)
      raster.AsSpan(at, 4).Fill(255);
    var intra = Chunk("IZ", raster);
    var packets = new CodedPacket[] {
      new(0, Chunk("PL", [0, 1, 63, 0, 0, 255, 255]), 0, 0, ContainerPrivateData: new byte[] { 0, 0 }),
      new(0, intra, 0, 0, ContainerPrivateData: new byte[] { 0, 1 }),
      new(0, Chunk("PL", [0, 1, 0, 63, 0, 255, 255]), 1, 1, ContainerPrivateData: new byte[] { 0, 0 }),
      new(0, intra, 1, 1, ContainerPrivateData: new byte[] { 0, 1 }),
      new(0, intra, 2, 2, ContainerPrivateData: new byte[] { 0, 1 }),
    };
    using var scratch = new ScratchFolder("hnm4-video");
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.hnm"));
    var original = VideoFormatRegistry.Mux(VideoFormat.Hnm4, [stream], packets);
    File.WriteAllBytes(source.FullName, original);
    Assert.That(VideoService.HasVideoHeader(original), Is.True);
    var opened = VideoService.Open(source)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(3), "Palette chunks are not pictures.");
    var red = ViewerTestPictures.Flat(width, height, 0, 0, 252).ToRgb24();
    var green = ViewerTestPictures.Flat(width, height, 0, 252, 0).ToRgb24();
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(green), "A backward seek must replay palette state.");
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(red));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.hnm"));
    var result = VideoService.Convert(source, VideoFormat.Hnm4, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(original));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(new[] { red, green, green }));
  }

  [Test]
  public void Ubb2OpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-ubb2");
    const int width = 16, height = 8;
    var header = new byte[64];
    "UBB2"u8.CopyTo(header);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), width);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), height);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), width * height);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hnm5"),
      Width = width, Height = height, ContainerPrivateData = header,
    };
    var picture = Enumerable.Range(0, height / 2)
      .SelectMany(_ => new byte[] { 0xe0, 2, 0xe0, 0, width - 1, 1 })
      .Concat(new byte[] { 0xe0, 1 }).ToArray();
    var packets = new CodedPacket[] {
      new(0, new byte[] { 1, 1, 63, 0, 0, 255, 255 }, 0, 0, ContainerPrivateData: new byte[] { 0, 80, 76, 0, 0 }),
      new(0, picture, 0, 0, ContainerPrivateData: new byte[] { 0, 73, 86, 0, 0 }),
      new(0, new byte[] { 1, 1, 0, 63, 0, 255, 255 }, 1, 1, ContainerPrivateData: new byte[] { 0, 80, 76, 0, 0 }),
      new(0, picture, 1, 1, ContainerPrivateData: new byte[] { 0, 73, 86, 0, 0 }),
    };
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ubb"));
    var data = VideoFormatRegistry.Mux(VideoFormat.Ubb2, [stream], packets);
    File.WriteAllBytes(file.FullName, data);
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    var video = opened!;
    var red = Enumerable.Range(0, width * height).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray();
    var green = Enumerable.Range(0, width * height).SelectMany(_ => new byte[] { 0, 255, 0 }).ToArray();
    Assert.That(video.FramesPerSecond, Is.EqualTo(12.5));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(video.Frame(2), Is.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.ubb"));
    var remux = VideoService.Convert(file, VideoFormat.Ubb2, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(data));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(new[] { red, green }));
  }

  [Test]
  public void CfdfD5OpensStepsBackwardAndConvertsToLosslessVideo() {
    using var scratch = new ScratchFolder("video-cfdf");
    var head = new byte[0x7c + 2 * 46];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(head, 0x50000);
    "DEHM"u8.CopyTo(head.AsSpan(4));
    _CfdfWord(head, 0x1c, 4);
    _CfdfWord(head, 0x78, 2);
    _CfdfWord(head, 0x7c + 0x10, 1);
    _CfdfWord(head, 0x7c + 46 + 0x10, 2);
    var first = _CfdfStep([4, 1, 2, 1, 2, 4, 2, 1, 2, 1]);
    var second = _CfdfStep([40, 4, 1, 1, 2, 2]);
    byte[][] resources = [head, first, second];
    var start = 0x400 + resources.Length * 4;
    var file = new byte[start + resources.Sum(p => p.Length + 8)];
    _CfdfWord(file, 0, 0x10000);
    _CfdfWord(file, 4, file.Length);
    _CfdfWord(file, 0x14, resources.Length);
    "EVOMEM5D"u8.CopyTo(file.AsSpan(0x20));
    for (var i = 0; i < resources.Length; ++i) {
      _CfdfWord(file, 0x400 + i * 4, start);
      _CfdfWord(file, start, i);
      _CfdfWord(file, start + 4, resources[i].Length);
      resources[i].CopyTo(file, start + 8);
      start += 8 + resources[i].Length;
    }
    var path = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.move"));
    File.WriteAllBytes(path.FullName, file);
    var video = VideoService.Open(path)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));
    Assert.That(video.Frame(1)!.PixelData, Is.EqualTo(new byte[] { 1, 2, 1, 2, 1, 1, 2, 2 }));
    Assert.That(video.Frame(0)!.PixelData, Is.EqualTo(new byte[] { 1, 2, 1, 2, 2, 1, 2, 1 }));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var result = VideoService.Convert(path, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(path)));
  }

  private static byte[] _CfdfStep(byte[] raster) {
    var data = new byte[0x428 + raster.Length];
    _CfdfWord(data, 0, 0x50000);
    "PETS"u8.CopyTo(data.AsSpan(4));
    _CfdfWord(data, 0x18, data.Length);
    data[0x20] = 2;
    data[0x22] = 4;
    data[0x2e] = 255;
    data[0x31] = 255;
    raster.CopyTo(data, 0x428);
    return data;
  }

  private static void _CfdfWord(byte[] data, int offset, int value)
    => System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

  [Test]
  public void DarkMoonUmOpensStepsAndRemuxes() {
    using var scratch = new ScratchFolder("dark-moon-um");
    const int pixels = 256 * 128;
    const int record = pixels + 768;
    var data = new byte[record * 2];
    data[pixels] = 63;
    data[record + pixels + 1] = 63;
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.um"));
    File.WriteAllBytes(source.FullName, data);
    var opened = VideoService.Open(source)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(opened.Frame(0)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.um"));
    Assert.That(VideoService.Convert(source, VideoFormat.DarkMoonUm, null, target, overwrite: false).Succeeded, Is.True);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(data));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(source, VideoFormat.Avi, CodecTag.None, avi, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));
  }

  [Test]
  public void SegaCdRawFramesOpenStepAndRemuxInViewer() {
    using var scratch = new ScratchFolder("sega-cd-video");
    var record = new byte[0x5000];
    record[0] = 0x11;
    record[0x800] = 0x82;
    record[0x1003] = 0x0e;
    record[0x1040] = record[0x1041] = record[0x1042] = record[0x1043] = 1;
    record.AsSpan(0x1048, 32).Fill(0x11);
    var second = record.ToArray();
    second[0x1003] = 0;
    second[0x1002] = 0x0e;
    var bytes = record.Concat(second).ToArray();
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.bin"));
    File.WriteAllBytes(file.FullName, bytes);
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.Frame(1)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 0, 238 }));
    Assert.That(video.Frame(0)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 238, 0, 0 }));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.bin"));
    var result = VideoService.Convert(file, VideoFormat.DataEastSegaCd, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(bytes));
  }

  [Test]
  public void Defcon5OpensByExtensionStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("defcon5-video");
    // NihAV's layout: a full 768-byte initial palette, then the square sizes, then a table of
    // picture lengths; each record is the header's palette range (entry 1 here) and the picture.
    byte[] picture = [1, 0, 0, 255, 0, .. Enumerable.Repeat((byte)1, 60)];
    var initialPalette = new byte[768];
    initialPalette[3] = 63;
    byte[] first = [63, 0, 0, .. picture];
    byte[] second = [0, 63, 0, .. picture];
    byte[] bytes = [
      2, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0,
      .. initialPalette, 1, 2, (byte)picture.Length, 0, (byte)picture.Length, 0, .. first, .. second,
    ];
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.vid"));
    File.WriteAllBytes(file.FullName, bytes);
    var red = Enumerable.Range(0, 192).Select(i => i % 3 == 0 ? (byte)255 : (byte)0).ToArray();
    var green = Enumerable.Range(0, 192).Select(i => i % 3 == 1 ? (byte)255 : (byte)0).ToArray();

    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(red));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.vid"));
    var remux = VideoService.Convert(file, VideoFormat.Defcon5, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
    Assert.That(VideoService.Open(copy)!.Frame(1)!.ToRgb24(), Is.EqualTo(green));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(new[] { red, green }));

    // Defcon 5 has no FourCC: the Viewer offers its encoder entry, which names it by codec ID.
    var defcon5 = VideoService.Encoders.Single(static e => e.CodecName == "Defcon 5 Video");
    Assert.That(defcon5.Codec, Is.EqualTo(CodecTag.None));
    Assert.That(defcon5.CodecId, Is.EqualTo("defcon5"));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.vid"));
    var encoded = VideoService.Convert(avi, VideoFormat.Defcon5, defcon5.Codec, saved, overwrite: false, codecId: defcon5.CodecId);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);
    Assert.That(encoded.Message, Does.Contain("re-encoded"));
    var reopened = VideoService.Open(saved);
    Assert.That(reopened!.Container.Format, Is.EqualTo(VideoFormat.Defcon5));
    Assert.That(reopened.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(reopened.Frame(1)!.ToRgb24(), Is.EqualTo(green));
  }

  [Test]
  public void HafOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("haf-video");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("haf "),
      Width = 320, Height = 120, BitsPerPixel = 8, TimeBase = new Rational(1, 70),
    };
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i) {
      var palette = new byte[768];
      palette[32 * 3 + i] = 63;
      var indices = new byte[320 * 120];
      Array.Fill(indices, (byte)32);
      var gif = GifWriter.ToBytes(GifFile.FromRawImage(new RawImage {
        Width = 320, Height = 120, Format = PixelFormat.Indexed8,
        PixelData = indices, Palette = palette, PaletteCount = 256,
      }));
      // A single GIF image with a 256-entry global table and no extensions.
      Assert.That(gif[13 + 768], Is.EqualTo(0x2C));
      byte[] body = [..palette, ..gif.AsSpan(13 + 768 + 10)];
      packets.Add(new(0, body, i * 5, i * 5, 5, true));
    }

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.haf"));
    var original = VideoFormatRegistry.Mux(VideoFormat.Haf, [stream], packets);
    File.WriteAllBytes(source.FullName, original);

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    var green = opened.Frame(1)!.ToRgb24();
    var red = opened.Frame(0)!.ToRgb24();
    Assert.That(red.Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(green.Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));

    var copied = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.haf"));
    var remux = VideoService.Convert(source, VideoFormat.Haf, null, copied, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copied.FullName), Is.EqualTo(original));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(_Frames(target), Is.EqualTo(new[] { red, green }));
  }

  [Test]
  public void SgaOpensStepsRemuxesAndConvertsInViewer() {
    var sga = VideoFormatRegistry.WritableFormats.FirstOrDefault(f => f.AllExtensions.Contains(".sga"));
    if (sga == null)
      Assert.Inconclusive("SGA container writer (#1240) is not registered.");

    using var scratch = new ScratchFolder("sga-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("SGA "),
      Width = _WIDTH, Height = _HEIGHT, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var palette = new byte[48];
      palette[3] = (byte)(36 * (i + 1));
      var pixels = new byte[_WIDTH * _HEIGHT];
      Array.Fill(pixels, (byte)1);
      var image = new RawImage {
        Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8,
        PixelData = pixels, Palette = palette, PaletteCount = 16,
      };
      expected.Add(image.ToRgb24());
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.sga"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(sga!.Format, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(source)!;
    Assert.That(opened.FrameCount, Is.EqualTo(3));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.sga"));
    var result = VideoService.Convert(source, sga.Format, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(copy), Is.EqualTo(expected));

    var flic = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.flc"));
    result = VideoService.Convert(source, VideoFormat.Fli, CodecTag.FromCharacters("FLIC"), flic, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(flic), Is.EqualTo(expected));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.sga"));
    result = VideoService.Convert(flic, sga.Format, CodecTag.FromCharacters("SGA "), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  [Test]
  public void BmvOpensStepsAndRemuxesWhenItsCompanionCodecIsRegistered() {
    using var scratch = new ScratchFolder("bmv-video");
    var streams = FileFormat.Bmv.BmvContainer.Streams(FileFormat.Bmv.BmvContainer.FromBytes([1]));
    if (!VideoFormatRegistry.CanDecode(streams[0]) || !VideoFormatRegistry.CanEncode(streams[0]))
      Assert.Inconclusive("The Discworld II BMV video codec is tracked separately in #1243.");
    var encoder = VideoFormatRegistry.CreateEncoder(streams[0]);
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 2; ++i) {
      var image = new RawImage {
        Width = 640, Height = 429, Format = PixelFormat.Indexed8,
        PixelData = new byte[640 * 429], Palette = [(byte)(255 - i * 255), (byte)(i * 255), 0],
        PaletteCount = 1,
      };
      expected.Add(image.ToRgb24());
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.bmv"));
    var bytes = VideoFormatRegistry.Mux(VideoFormat.Bmv, streams, packets);
    File.WriteAllBytes(file.FullName, bytes);
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.bmv"));
    var result = VideoService.Convert(file, VideoFormat.Bmv, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(bytes));
  }

  [Test]
  public void SignaturelessVideoUsesTheExtensionForOpeningAndRemuxing() {
    using var scratch = new ScratchFolder("video-extension");
    Assert.That(VideoService.Extensions, Does.Contain(".bmv"));
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(16, 16, 40, 80, 120), 0, out var packet), Is.True);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mjpg"));
    var bytes = VideoFormatRegistry.Mux(VideoFormat.Mjpeg, [encoder.DescribeStream()], [packet]);
    File.WriteAllBytes(file.FullName, bytes);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Unknown));
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.Container.Format, Is.EqualTo(VideoFormat.Mjpeg));
    Assert.That(opened.Frame(0), Is.Not.Null);
    var output = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mjpg"));
    var result = VideoService.Convert(file, VideoFormat.Mjpeg, codec: null, output, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(output.FullName), Is.EqualTo(bytes));
  }

  [TestCase("GUCF")]
  [TestCase("STDY")]
  [TestCase("LOCK")]
  public void CfastIsRecognisedButNotOfferedAsAWriteTarget(string signature) {
    var header = System.Text.Encoding.ASCII.GetBytes(signature);
    Assert.Multiple(() => {
      Assert.That(VideoService.Extensions.Contains(".cft"), Is.True);
      Assert.That(VideoService.HasVideoHeader(header), Is.True);
      Assert.That(VideoService.WritableContainers.Any(entry => entry.Format == VideoFormat.Cfast), Is.False);
    });
  }

  [Test]
  public void DpegFixtureOpensStepsRemuxesAndExportsInViewer() {
    using var scratch = new ScratchFolder("video-dpeg");
    var bytes = new byte[256 + 5 + 768 + 64 + 5 + 2 + 5];
    "DPEG test"u8.CopyTo(bytes);
    "Escal fixture"u8.CopyTo(bytes.AsSpan(0x28));
    bytes[0x50] = 7;
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x5A), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x5C), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(256), 1 + 768 + 64);
    bytes[260] = 2;
    bytes[261 + 3] = 63;
    bytes[261 + 7] = 63;
    bytes.AsSpan(261 + 768, 64).Fill(1);
    var inter = 261 + 768 + 64;
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(inter), 3);
    bytes[inter + 4] = 8;
    bytes[inter + 5] = 0xC0;
    bytes[inter + 6] = 2;

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.dpg"));
    File.WriteAllBytes(source.FullName, bytes);
    var video = VideoService.Open(source)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));
    var red = ViewerTestPictures.Flat(8, 8, blue: 0, green: 0, red: 255).ToRgb24();
    var green = ViewerTestPictures.Flat(8, 8, blue: 0, green: 255, red: 0).ToRgb24();
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(red));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.dpg"));
    var remux = VideoService.Convert(source, VideoFormat.Dpeg, codec: null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));

    var png = new FileInfo(Path.Combine(scratch.Directory.FullName, "first.png"));
    var exported = ConversionService.Convert(source, FormatRegistry.GetEntry(ImageFormat.Png)!, png, overwrite: false);
    Assert.That(exported.Succeeded, Is.True, exported.Message);
    Assert.That(FormatRegistry.Read(new FileInfo(png.FullName))!.ToRgb24(), Is.EqualTo(red));
  }

  [Test]
  public void NoctropolisVidOpensStepsAndConvertsInViewer() {
    using var scratch = new ScratchFolder("noctropolis-vid");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.vid"));
    var palette = new byte[768];
    palette[3] = 63;
    palette[7] = 63;
    File.WriteAllBytes(file.FullName, [
      (byte)'V', (byte)'I', (byte)'D', 0, 2, 2, 0, 2, 0, 2, 0, 4, 0, 0, 0,
      2, .. palette, 0, 0, 0, 1, 1, 1, 1,
      1, 0, 0, 0x82, 2, 2, 2, 0, 0x14
    ]);
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.PixelData, Is.EqualTo(new byte[] { 1, 1, 2, 2 }));
    Assert.That(opened.Frame(0)!.PixelData, Is.EqualTo(new byte[] { 1, 1, 1, 1 }));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void MgifOpensStepsRemuxesAndConverts() {
    using var scratch = new ScratchFolder("video-mgif");
    var header = new byte[595];
    "MGIF97"u8.CopyTo(header);
    header[6] = 26;
    header[8] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(9), 2);
    var block = new byte[4 + 4 + 512 + 4 + 57600];
    block[0] = 2;
    var size = block.Length - 4;
    block[1] = (byte)size;
    block[2] = (byte)(size >> 8);
    block[3] = (byte)(size >> 16);
    block[4] = 3;
    block[6] = 2;
    block[10] = 0;
    block[11] = 0x7C;
    block[520] = 6;
    block[521] = 0;
    block[522] = 225;
    block.AsSpan(524).Fill(1);
    var second = (byte[])block.Clone();
    second[10] = 0xE0;
    second[11] = 3;
    var bytes = header.Concat(block).Concat(second).ToArray();
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mgf"));
    File.WriteAllBytes(file.FullName, bytes);
    var document = VideoService.Open(file)!;
    Assert.That(document, Is.Not.Null);
    Assert.That(document.FrameCount, Is.EqualTo(2));
    Assert.That(document.Frame(1)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(document.Frame(0)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mgf"));
    var remux = VideoService.Convert(file, VideoFormat.Mgif, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void FstOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-fst");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FSTV"),
      Width = 4, Height = 8, BitsPerPixel = 8, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    };
    var first = new byte[3 + 768 + 16];
    first[0] = 3;
    first[2] = 0xc0;
    first[6] = 63;
    first.AsSpan(771).Fill(1);
    var second = new byte[3 + 768];
    second[0] = 2;
    second[2] = 0x80;
    second[7] = 63;
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.fst"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Fst, [stream], [
      new CodedPacket(0, first, 0, 0, 1, IsKeyFrame: true),
      new CodedPacket(0, second, 1, 1, 1),
    ]));
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    var red = opened.Frame(0)!.ToRgb24();
    var green = opened.Frame(1)!.ToRgb24();
    Assert.That(red.Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(green.Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(red));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.fst"));
    var remux = VideoService.Convert(file, VideoFormat.Fst, codec: null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(file.FullName)));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(new[] { red, green }));
  }

  [Test]
  public void GunmetalSbvWithoutDecoderRefusesPlaybackAndConversionCleanly() {
    using var scratch = new ScratchFolder("sbv-video");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.sbv"));
    // A constructed container with one opaque packet, not an encoded picture.
    File.WriteAllBytes(file.FullName, [
      0x53, 0x42, 0x56, 0x30, 0x40, 1, 0, 0, 0xA0, 0, 0, 0, 1, 0, 0, 0,
      0, 0, 0, 0, 24, 0, 0, 0, 1, 2, 3,
    ]);
    var bytes = File.ReadAllBytes(file.FullName);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Sbv));
    Assert.That(VideoFormatRegistry.CanDecode(VideoFormatRegistry.ReadStreams(bytes).Single()), Is.False);
    Assert.That(VideoService.Open(file), Is.Null);
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var result = VideoService.Convert(file, VideoFormat.Avi, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.False);
    Assert.That(File.Exists(target.FullName), Is.False);
  }

  [Test]
  public void GavOpensStepsRemuxesAndConvertsOutInViewer() {
    using var scratch = new ScratchFolder("gav-video");
    var configuration = new byte[769];
    configuration[0] = 1;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("gav "),
      Width = _WIDTH, Height = _HEIGHT, BitsPerPixel = 8, FrameRate = new(10, 1),
      TimeBase = new(1, 10), CodecPrivateData = configuration,
    };
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 2; ++i) {
      var payload = new byte[768 + 5];
      payload[3 + i] = 63;
      new byte[] { 0xff, 1, 0x81, 1, 0 }.CopyTo(payload, 768);
      packets.Add(new(0, payload, i, i, 1, true));
      var rgb = new byte[_WIDTH * _HEIGHT * 3];
      for (var p = 0; p < _WIDTH * _HEIGHT; ++p)
        rgb[p * 3 + i] = 255;
      expected.Add(rgb);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.gav"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Gav, [stream], packets));

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.gav"));
    var remux = VideoService.Convert(file, VideoFormat.Gav, codec: null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(file.FullName)));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var convert = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void HighlanderFmvOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("highlander-fmv");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("HLFM"),
      Width = 320, Height = 240, TimeBase = new(2, 25), FrameRate = new(25, 2),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new CodecTag(1),
      SampleRate = 22050, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 22050),
    };
    var samples = new byte[] { 0, 128, 255 };
    var data = VideoFormatRegistry.Mux(VideoFormat.HighlanderFmv, [stream, audio], [
      new CodedPacket(0, SolidFrame(1), 0, 0, 1, true),
      new CodedPacket(1, samples, 0, 0, 3, true),
      new CodedPacket(0, SolidFrame(2), 1, 1, 1, true),
    ]);
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.fmv"));
    File.WriteAllBytes(source.FullName, data);
    var video = VideoService.Open(source)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));
    Assert.That(video.FramesPerSecond, Is.EqualTo(12.5));
    Assert.That(video.Frame(1)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 130, 0 }));
    Assert.That(video.Frame(0)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 0, 130 }));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.fmv"));
    var remux = VideoService.Convert(source, VideoFormat.HighlanderFmv, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(data));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));
    var converted = File.ReadAllBytes(avi.FullName);
    Assert.That(VideoFormatRegistry.ReadStreams(converted).Any(s => s.Kind == MediaStreamKind.Audio), Is.True);
    Assert.That(VideoFormatRegistry.ReadPackets(converted, 1).SelectMany(p => p.Data.ToArray()), Is.EqualTo(samples));

    static byte[] SolidFrame(byte color) {
      // Mode 0 fills each 4x4 block. Two literal-only history layers are legal intra coding.
      var commands = new byte[9600];
      for (var i = 1; i < commands.Length; i += 2)
        commands[i] = color;
      var packed = Literals(Literals(commands));
      var payload = new byte[packed.Length + 4];
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)packed.Length);
      packed.CopyTo(payload, 4);
      return payload;
    }

    static byte[] Literals(byte[] input) {
      var output = new List<byte>();
      for (var at = 0; at < input.Length; at += 8) {
        output.Add(0);
        output.AddRange(input.Skip(at).Take(8));
      }
      return output.ToArray();
    }
  }

  [Test]
  public void CupOpensStepsPreservesEmptyDisplayIntervalsAndConverts() {
    using var scratch = new ScratchFolder("cup-video");
    var palette = new byte[768];
    palette[3] = 255;
    palette[7] = 255;
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.cup"));
    var bytes = Chunk("BEAN", Chunk("HEAD", [100, 0, 16, 0, 8, 0]), Chunk("RGBS", palette),
      Chunk("DATA", Chunk("BLOK", Frame(1)), Chunk("BLOK"), Chunk("BLOK", Frame(2))));
    File.WriteAllBytes(file.FullName, bytes);

    // The CUP palette is RGB, but Flat accepts blue, green, red.
    var expected = new[] {
      ViewerTestPictures.Flat(16, 8, blue: 0, green: 0, red: 255).ToRgb24(),
      ViewerTestPictures.Flat(16, 8, blue: 0, green: 0, red: 255).ToRgb24(),
      ViewerTestPictures.Flat(16, 8, blue: 0, green: 255, red: 0).ToRgb24(),
    };
    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(3));
    Assert.That(document.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.cup"));
    var remux = VideoService.Convert(file, VideoFormat.Cup, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));

    static byte[] Frame(byte color) {
      var body = new List<byte> { 0x82, 0, 0, 0, 0, 15, 0, 7, 0 };
      for (var y = 0; y < 8; ++y)
        body.AddRange([2, 0, 62, color]);
      return Chunk("FRAM", body.ToArray());
    }

    static byte[] Chunk(string tag, params byte[][] parts) {
      var body = parts.SelectMany(static part => part).ToArray();
      var bytes = new byte[8 + body.Length];
      System.Text.Encoding.ASCII.GetBytes(tag).CopyTo(bytes, 0);
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)bytes.Length);
      body.CopyTo(bytes, 8);
      return bytes;
    }
  }

  [Test]
  public void IldaOpensStepsAcrossPaletteUpdatesRemuxesAndConverts() {
    using var scratch = new ScratchFolder("ilda-video");
    static byte[] Section(byte format, byte number, byte[] records, byte count) {
      var section = new byte[32 + records.Length];
      "ILDA"u8.CopyTo(section);
      section[7] = format;
      section[25] = count;
      section[27] = number;
      section[29] = format == 2 ? (byte)0 : (byte)4;
      records.CopyTo(section, 32);
      return section;
    }

    var palette = Section(2, 0, [0, 0, 0, 5, 23, 101], 2);
    var indexed = Section(1, 0, [0x80, 0, 0x7f, 0xff, 0x40, 0, 0x7f, 0xff, 0x7f, 0xff, 0x80, 1], 2);
    var trueColor = Section(5, 1, [0x80, 0, 0x7f, 0xff, 0x40, 0, 0, 0, 0x7f, 0xff, 0x7f, 0xff, 0x80, 3, 2, 1], 2);
    var last = (byte[])indexed.Clone();
    last[27] = 2;
    var fourth = (byte[])last.Clone();
    fourth[27] = 3;
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "show.ild"));
    File.WriteAllBytes(file.FullName, [..palette, ..indexed, ..trueColor, ..last, ..fourth, ..Section(0, 0, [], 0)]);
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(4));
    Assert.That(opened.Frame(3)!.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 5, 23, 101 }));
    Assert.That(opened.Frame(2)!.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 5, 23, 101 }));
    Assert.That(opened.Frame(1)!.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(opened.Frame(2)!.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 5, 23, 101 }));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.ild"));
    var remux = VideoService.Convert(file, VideoFormat.Ilda, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(copy.FullName)).Select(p => p.Data.ToArray()),
      Is.EqualTo(new[] { palette, indexed, trueColor, last, fourth }));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "preview.avi"));
    var convert = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void PmvOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-pmv");
    var header = new byte[826];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0), 100);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 10);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(16), 1);
    // Palette entries 1 and 2, distinct RGB colors.
    header[61] = 200;
    header[65] = 150;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("PMV "),
      Width = 16, Height = 8, BitsPerPixel = 8, TimeBase = new(1, 10), FrameRate = new(10, 1),
      CodecPrivateData = header.AsMemory(58, 768), ContainerPrivateData = header,
    };
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i) {
      // 22 offset words, 26-byte image header, two padded command rows,
      // eight one-color blocks, no masks.
      var chunk = new byte[96 + 26 + 4 + 8];
      "MFRM"u8.CopyTo(chunk);
      BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), (uint)(chunk.Length - 8));
      BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(20), 96);
      BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(96), 34);
      BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(104), 16);
      BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(106), 8);
      BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(108), 26);
      BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(112), 30);
      BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(116), 38);
      BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(120), 2);
      chunk.AsSpan(126).Fill((byte)(i + 1));
      packets.Add(new(0, chunk, i, i));
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.pmv"));
    var original = VideoFormatRegistry.Mux(VideoFormat.Pmv, [stream], packets);
    File.WriteAllBytes(file.FullName, original);
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.PixelData, Is.EqualTo(Enumerable.Repeat((byte)2, 128)));
    Assert.That(opened.Frame(0)!.PixelData, Is.EqualTo(Enumerable.Repeat((byte)1, 128)));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.pmv"));
    var remux = VideoService.Convert(file, VideoFormat.Pmv, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(original));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [TestCase("Ipma")]
  [TestCase("Ip20")]
  public void MatteAnimationOpensStepsRemuxesAndConverts(string tag) {
    using var scratch = new ScratchFolder("matte-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = 2, Height = 1, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    byte[][] expected = [
      [0, 0, 255, 255, 0, 255, 0, 255],
      [0, 255, 0, 255, 0, 0, 255, 255],
      [0, 0, 255, 255, 0, 255, 0, 255],
    ];
    var packets = new List<CodedPacket>();
    for (var i = 0; i < expected.Length; ++i) {
      var image = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Bgra32, PixelData = expected[i] };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "matte.avi"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(expected.Length));
    for (var i = expected.Length - 1; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToBgra32(), Is.EqualTo(expected[i]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "matte-copy.avi"));
    var result = VideoService.Convert(file, VideoFormat.Avi, codec: null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(copy), Is.EqualTo(_Frames(file)));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(file)));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters(tag), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(back), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void AzMovOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-azmov");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"),
      CodecId = "azmov", Width = _WIDTH, Height = _HEIGHT, BitsPerPixel = 8,
      FrameRate = new(12, 1), TimeBase = new(1, 12),
    };
    var red = new byte[768];
    red[3] = 63;
    var green = new byte[768];
    green[4] = 63;
    var pixels = Enumerable.Repeat((byte)1, _WIDTH * _HEIGHT).ToArray();
    var first = Chunk(4, red).Concat(Chunk(1, pixels)).ToArray();
    var second = Chunk(4, green).Concat(Chunk(2, [])).ToArray();
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mov"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.AzMov, [stream], [
      new CodedPacket(0, first, 0, 0, 1, true, ContainerPrivateData: new byte[] { 3, 0, 0, 0 }),
      new CodedPacket(0, second, 1, 1, 1, false, ContainerPrivateData: new byte[] { 2, 0, 0, 0 }),
    ]));
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    var expected = new[] {
      ViewerTestPictures.Flat(_WIDTH, _HEIGHT, blue: 0, green: 0, red: 255).ToRgb24(),
      ViewerTestPictures.Flat(_WIDTH, _HEIGHT, blue: 0, green: 255, red: 0).ToRgb24(),
    };
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mov"));
    var remux = VideoService.Convert(file, VideoFormat.AzMov, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(file.FullName)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));

    static byte[] Chunk(ushort type, byte[] payload) {
      var bytes = new byte[16 + payload.Length];
      BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x0123FEDC);
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), type);
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6), (uint)payload.Length);
      payload.CopyTo(bytes, 16);
      return bytes;
    }
  }

  [Test]
  public void InteractivePicturesVidOpensStepsAndRemuxesDocumentedSolidTiles() {
    using var scratch = new ScratchFolder("interactive-pictures-vid");
    var data = new byte[256 + 6 + 2 * 6];
    "VID\u0001"u8.CopyTo(data);
    data[4] = 2;
    data[12] = data[13] = data[15] = 8;
    data[18] = 10;
    data[19] = 2;
    data[256] = data[260] = 63;
    for (var i = 0; i < 2; ++i) {
      var at = 262 + i * 6;
      data[at + 2] = 2;
      data[at + 4] = 0xff;
      data[at + 5] = (byte)i;
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.gvd"));
    File.WriteAllBytes(file.FullName, data);
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    var expected = _Frames(file);
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.gvd"));
    Assert.That(VideoService.Convert(file, VideoFormat.InteractivePicturesVid, null, target, overwrite: false).Succeeded, Is.True);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(data));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    Assert.That(VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }


  [Test]
  public void M95OpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("m95-video");
    var bytes = new byte[4096 + 2048];
    bytes[0] = 2;
    bytes[2] = 1;
    bytes[3] = 2;
    var block = bytes.AsSpan(4096);
    const int first = 92, second = first + 546, palette = second + 482;
    BinaryPrimitives.WriteUInt32LittleEndian(block, first);
    BinaryPrimitives.WriteUInt32LittleEndian(block[4..], second);
    BinaryPrimitives.WriteUInt32LittleEndian(block[80..], palette);
    block[first + 2] = 0xef;
    block.Slice(first + 3, 64).Fill(1);
    block.Slice(first + 67, 479).Fill(0xee);
    block[second + 2] = 0xe3;
    block.Slice(second + 3, 479).Fill(0xee);
    block[palette + 4] = 17;
    block[palette + 5] = 23;
    block[palette + 6] = 99;

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.m95"));
    File.WriteAllBytes(source.FullName, bytes);
    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    var last = opened.Frame(1)!.ToRgb24();
    Assert.That(last.Take(3), Is.EqualTo(new byte[] { 17, 23, 99 }));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(last));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.m95"));
    var remux = VideoService.Convert(source, VideoFormat.M95, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var transcode = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false);
    Assert.That(transcode.Succeeded, Is.True, transcode.Message);
    Assert.That(_Frames(target), Is.EqualTo(new[] { last, last }));
  }

  /// <summary>A film with sound saved as C93, opened, stepped through, copied unchanged and converted back.</summary>
  /// <remarks>C93 has one picture rate: sound made for another does not last as long as the pictures and is left out.</remarks>
  [TestCase(25, 2, true)]
  [TestCase(25, 1, false)]
  public void CyberiaFilmsSaveOpenStepAndConvertBack(int rate, int per, bool isSoundCarried) {
    using var scratch = new ScratchFolder("video-c93");
    const int pictures = 40, soundRate = 8000;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ZMBV"), Handler = CodecTag.FromCharacters("ZMBV"),
      Width = 320, Height = 192, TimeBase = new(per, rate), FrameRate = new(rate, per),
    });
    var shown = Enumerable.Range(0, pictures).Select(static i => ViewerTestPictures.Flat(320, 192, (byte)(i * 6), (byte)(255 - i * 5), (byte)i)).ToList();
    var samples = new byte[pictures * soundRate * per / rate];
    new Random(93).NextBytes(samples);
    var packets = new List<CodedPacket> { new(1, samples, 0, 0) };
    for (var i = 0; i < pictures; ++i) {
      Assert.That(encoder.TryEncode(shown[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var wave = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(wave, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(2), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), soundRate);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(8), soundRate);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(14), 8);
    FileInfo File(string name) => new(Path.Combine(scratch.Directory.FullName, name));
    var (source, film, copy, back) = (File("source.avi"), File("film.c93"), File("copy.c93"), File("back.avi"));
    System.IO.File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream(), new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = soundRate, Channels = 1, BitsPerSample = 8,
      TimeBase = new(1, soundRate), CodecPrivateData = wave,
    }], packets));

    var saved = VideoService.Convert(source, VideoFormat.C93, CodecTag.FromCharacters("C93 "), film, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var remuxed = VideoService.Convert(film, VideoFormat.C93, null, copy, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    Assert.That(System.IO.File.ReadAllBytes(copy.FullName), Is.EqualTo(System.IO.File.ReadAllBytes(film.FullName)));
    var converted = VideoService.Convert(film, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);

    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(pictures));
    Assert.That(video.EffectiveFrameRate.ToDouble(), Is.EqualTo(12.5).Within(1e-9));
    Assert.That(video.Frame(pictures - 1)!.ToRgb24().AsSpan().SequenceEqual(shown[^1].ToRgb24()), Is.True);
    Assert.That(video.Frame(0)!.ToRgb24().AsSpan().SequenceEqual(shown[0].ToRgb24()), Is.True);
    Assert.That(_Frames(film).Where((pixels, i) => pixels.AsSpan().SequenceEqual(shown[i].ToRgb24())).Count(), Is.EqualTo(pictures));
    Assert.That(_Frames(back).Where((pixels, i) => pixels.AsSpan().SequenceEqual(shown[i].ToRgb24())).Count(), Is.EqualTo(pictures));

    var sound = VideoFormatRegistry.ReadPackets(System.IO.File.ReadAllBytes(film.FullName)).Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray());
    Assert.That(sound, Is.EqualTo(isSoundCarried ? samples : []), saved.Message);
  }

  [Test]
  public void JamOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("jam-video");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.jam"));
    var palette = new byte[768];
    palette[3] = 255;
    palette[7] = 255;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("JAM "),
      Width = 16, Height = 8, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    };
    var red = Enumerable.Repeat((byte)1, 128).ToArray();
    var green = Enumerable.Repeat((byte)2, 128).ToArray();
    byte[] Chunk(uint type, byte[] payload) {
      var result = new byte[16 + payload.Length];
      BinaryPrimitives.WriteUInt32LittleEndian(result, type);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 2);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)result.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)payload.Length);
      payload.CopyTo(result, 16);
      return result;
    }

    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Jam, [stream], [
      new CodedPacket(0, Chunk(2, palette)),
      new CodedPacket(0, Chunk(0, red), 0, 0),
      new CodedPacket(0, Chunk(0, green), 1, 1),
    ]));
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    var expected = new[] {
      ViewerTestPictures.Flat(16, 8, blue: 0, green: 0, red: 255).ToRgb24(),
      ViewerTestPictures.Flat(16, 8, blue: 0, green: 255, red: 0).ToRgb24(),
    };
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.jam"));
    Assert.That(VideoService.Convert(file, VideoFormat.Jam, null, copy, overwrite: false).Succeeded, Is.True);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(file.FullName)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    Assert.That(VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void J2vOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-j2v");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("J2V "), CodecId = "jazz2",
      Width = 16, Height = 8, BitsPerPixel = 8, TimeBase = new Rational(40, 1000), FrameRate = new Rational(1000, 40),
    };
    byte[] ops = [1, ..Enumerable.Range(0, 8).SelectMany(_ => new byte[] { 16, 128 })];
    var palette = new byte[1024];
    palette[4] = 45; palette[5] = 90; palette[6] = 135;
    byte[] first = [..ops, ..palette, ..Enumerable.Repeat((byte)1, 128)];
    byte[] second = [0, ..Enumerable.Repeat((byte)128, 8)];
    CodedPacket[] packets = [
      new(0, first, 0, 0, 1, true, [0, ops.Length, ops.Length, ops.Length]),
      new(0, second, 1, 1, 1, false, [0, second.Length, second.Length, second.Length]),
    ];
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.j2v"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.J2v, [stream], packets));
    var opened = VideoService.Open(source)!;
    var expected = Enumerable.Range(0, 128).SelectMany(_ => new byte[] { 45, 90, 135 }).ToArray();
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.j2v"));
    var remux = VideoService.Convert(source, VideoFormat.J2v, codec: null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(copy), Is.EqualTo(_Frames(source)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var convert = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));
  }

  [Test]
  public void KmvcOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-kmvc");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "kmvc.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("KMVC"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var expected = pictures.Select(static picture => picture.ToRgb24()).ToList();
    var video = VideoService.Open(target)!;
    Assert.That(video.CodecName, Is.EqualTo("Karl Morton's Video Codec"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "kmvc.mkv"));
    result = VideoService.Convert(target, VideoFormat.Matroska, codec: null, remuxed, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(expected));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(remuxed, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(converted), Is.EqualTo(expected));
  }

  [Test]
  public void Kgv1ConvertsOpensStepsAndSavesThroughViewer() {
    using var scratch = new ScratchFolder("video-kgv1");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "kgv1.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("KGV1"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(target)!;
    Assert.That(video.CodecName, Is.EqualTo("Kega Game Video (KGV1)"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    var expected = pictures.Select(p => p.ToRgb24().Select(v => (byte)((v & 0xf8) | (v >> 5))).ToArray()).ToList();
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, codec: null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(copy), Is.EqualTo(expected));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(converted), Is.EqualTo(expected));
  }

  [Test]
  public void FlaOpensStepsCopiesAndConvertsIndexedPictures() {
    using var scratch = new ScratchFolder("video-fla");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("fla "),
      Width = 320, Height = 200, BitsPerPixel = 8,
      TimeBase = new Rational(1, 12), FrameRate = new Rational(12, 1),
    };

    // Palette entry zero changes from red to green without changing the index canvas.
    var packets = new CodedPacket[] {
      new(0, new byte[] { 1, 0, 7, 0, 1, 0, 0, 0, 255, 0, 0, 7, 0, 0, 0 },
        0, 0, ContainerPrivateData: new byte[] { 2, 0 }),
      new(0, new byte[] { 1, 0, 7, 0, 1, 0, 0, 0, 0, 255, 0 },
        1, 1, ContainerPrivateData: new byte[] { 1, 0 }),
      new(0, ReadOnlyMemory<byte>.Empty, 2, 2, ContainerPrivateData: new byte[] { 0, 0 }),
    };
    var bytes = VideoFormatRegistry.Mux(VideoFormat.Fla, [stream], packets);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.fla"));
    File.WriteAllBytes(file.FullName, bytes);
    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(3));
    var red = ViewerTestPictures.Flat(320, 200, blue: 0, green: 0, red: 255).ToRgb24();
    var green = ViewerTestPictures.Flat(320, 200, blue: 0, green: 255, red: 0).ToRgb24();
    Assert.That(document.Frame(2)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(green));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.fla"));
    var remux = VideoService.Convert(file, VideoFormat.Fla, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(new[] { red, green, green }));
  }

  [Test]
  public void LegendQOpensStepsRemuxesAndConvertsFullPictures() {
    using var scratch = new ScratchFolder("legend-q");
    var header = new byte[22];
    header[0] = 0x39;
    header[1] = 0x68;
    header[2] = 3;
    header[4] = header[6] = 8;
    header[8] = header[9] = 4;
    header[10] = 2;
    header[12] = 34; // first frame follows the six-byte palette chunk and six palette bytes
    header[16] = 10;
    byte[] palette = [1, 0, 6, 0, 0, 0, 0, 0, 0, 63, 0, 0];
    byte[] picture = [2, 0, 4, 0, 0, 0, 1, 1, 0xf9, 3];
    byte[] update = [1, 0, 6, 0, 0, 0, 0, 0, 0, 0, 63, 0];
    byte[] skip = [2, 0, 3, 0, 0, 0, 0xff, 0xf9, 3];
    byte[] end = [0xff, 0xff, 0, 0, 0, 0];
    var clip = header.Concat(palette).Concat(picture).Concat(update).Concat(skip).Concat(end).ToArray();

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.q"));
    File.WriteAllBytes(source.FullName, clip);
    var video = VideoService.Open(source)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));
    var expected = new[] {
      Enumerable.Range(0, 64).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray(),
      Enumerable.Range(0, 64).SelectMany(_ => new byte[] { 0, 255, 0 }).ToArray(),
    };
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.q"));
    var remux = VideoService.Convert(source, VideoFormat.LegendQ, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(clip));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var convert = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void LotrAvOpensStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("lotr-av");
    var bytes = new byte[768 + 14 * 732 + 1008 + 504 * 64 + 732 + 1008];
    bytes[3] = 63;
    var at = 768 + 14 * 732;
    bytes.AsSpan(at, 1008).Fill(255);
    bytes.AsSpan(at + 1008, 504 * 64).Fill(1);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.av"));
    File.WriteAllBytes(file.FullName, bytes);
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.PixelData, Is.All.EqualTo(1));
    Assert.That(opened.Frame(0)!.PixelData, Is.All.EqualTo(1));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.av"));
    var result = VideoService.Convert(file, VideoFormat.LotrAv, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void LotrAvSeekingRetainsBothReferenceBuffers() {
    using var scratch = new ScratchFolder("lotr-av-seek");
    const int rawSize = 1008 + 504 * 64;
    const int start = 768 + 14 * 732;
    var bytes = new byte[start + 2 * (rawSize + 732) + 1008 + 732 + 1008];
    bytes.AsSpan(start, 1008).Fill(255);
    bytes.AsSpan(start + 1008, rawSize - 1008).Fill(17);
    var second = start + rawSize + 732;
    bytes.AsSpan(second, 1008).Fill(255);
    bytes.AsSpan(second + 1008, rawSize - 1008).Fill(23);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "seek.av"));
    File.WriteAllBytes(file.FullName, bytes);
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.Frame(3)!.PixelData, Is.All.EqualTo(17));
    Assert.That(opened.Frame(2)!.PixelData, Is.All.EqualTo(17));
  }

  [Test]
  public void VasOpensSignaturelessFileWithCompanionPalette() {
    using var scratch = new ScratchFolder("video-vas");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.vas"));
    var data = new byte[20 + 36];
    data[2] = 1;
    data[8] = 4;
    data[10] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 20);
    for (var p = 0; p < 4; ++p) {
      var at = 20 + p * 9;
      data[at] = 9;
      data[at + 2] = 1;
      data[at + 4] = (byte)(p + 1);
      data[at + 8] = 0x40;
    }
    File.WriteAllBytes(file.FullName, data);
    var palette = new byte[768];
    palette[3] = 63;
    File.WriteAllBytes(Path.ChangeExtension(file.FullName, ".256"), palette);

    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.Container.Format, Is.EqualTo(VideoFormat.Vas));
    Assert.That(document.Frame(0)!.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.That(document.Frame(0)!.Palette![3], Is.EqualTo(255));
    Assert.That(document.AllPackets().Count(), Is.EqualTo(1));
    Assert.That(VideoService.WritableContainers.Any(c => c.Format == VideoFormat.Vas), Is.True);
    var expected = document.Frame(0)!.ToRgb24();
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(_Frames(target).Single(), Is.EqualTo(expected));
    Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(target.FullName)).Single().TimeBase, Is.EqualTo(new Rational(1, 25)));
  }

  [Test]
  public void LzaOpensStepsConvertsAndIsAnOutputFormat() {
    using var scratch = new ScratchFolder("video-lza");
    var header = new byte[17];
    "LZANIM"u8.CopyTo(header);
    header[6] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(7), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(9), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(11), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(13), 40);
    var palette = new byte[771];
    palette[0] = 2;
    palette[1] = 1;
    palette[6] = 63;
    byte[] image = [1, 1, 0, 0, 0, 1, 12, 0, 0, 0, 8, 1, 1, 1, 1, 1, 1, 1, 1, 33, 0, 0];
    byte[] delta = [1, 1, 0, 1, 0, 2, 6, 0, 0, 0, 0, 4, 0, 0, 0, 0];
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.lza"));
    File.WriteAllBytes(source.FullName, [.. header, .. palette, .. image, .. delta]);

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.FramesPerSecond, Is.EqualTo(25).Within(0.001));
    byte[] red = [255, 0, 0];
    var full = Enumerable.Range(0, 8).SelectMany(_ => red).ToArray();
    var half = full.ToArray();
    Array.Clear(half, 12, 12);
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(half));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(full));
    Assert.That(VideoService.WritableContainers.Select(c => c.Format), Does.Contain(VideoFormat.Lza));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Is.EqualTo(new[] { full, half }));
  }

  [Test]
  public void JvIsRegisteredAndCanBeSteppedAndRemuxedWhenCodecIsAvailable() {
    using var scratch = new ScratchFolder("jv-video");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = new CodecTag(0x766A), CodecId = "jv",
      Width = 8, Height = 8, TimeBase = new Rational(1, 25),
    };
    var payload = new byte[774];
    payload[0] = 1;
    payload[4] = 2;
    payload[5] = 1;
    payload[9] = 63;
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "solid.jv"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Jv, [stream], [
      new CodedPacket(0, payload, 0, 0, 1, true),
      new CodedPacket(0, payload, 1, 1, 1, true),
    ]));
    Assert.That(VideoService.Extensions, Does.Contain(".jv"));
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Contain(VideoFormat.Jv));
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Jv));

    if (!VideoFormatRegistry.AllCodecs.Any(c => c.Accepts(stream)))
      Assert.Inconclusive("JV pixel decoding requires the separate codec implementation (#1203).");

    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    var expected = ViewerTestPictures.Flat(8, 8, 0, 0, 255).ToRgb24();
    Assert.That(document!.FrameCount, Is.EqualTo(2));
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(expected));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(expected));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.jv"));
    var remux = VideoService.Convert(file, VideoFormat.Jv, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(copy), Is.EqualTo(_Frames(file)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void SiffOpensStepsAndConvertsInViewer() {
    using var scratch = new ScratchFolder("siff-video");
    byte[] body = [
      21, 0, 0, 0, 24, 0, 6, 0, 0, 0, 0x80, 1, 9, 0, 0, 0, 1, 1, 255, 0, 0,
      20, 0, 0, 0, 24, 0, 5, 0, 0, 0, 0, 9, 0, 0, 0, 1, 1, 0, 255, 0,
    ];
    var bytes = new byte[60 + body.Length];
    "SIFF"u8.CopyTo(bytes);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
    "VBV1VBHD"u8.CopyTo(bytes.AsSpan(8));
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), 32);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(24), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(30), 2);
    "BODY"u8.CopyTo(bytes.AsSpan(52));
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(56), (uint)body.Length);
    body.CopyTo(bytes, 60);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "beam.vb"));
    File.WriteAllBytes(file.FullName, bytes);
    byte[][] expected = [
      Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray(),
      Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 0, 255, 0 }).ToArray(),
    ];
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "beam.avi"));
    var result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }

  [Test]
  public void BethesdaVidOpensSeeksWithInheritedPaletteAndConvertsInViewer() {
    // The container is implemented separately by #1200.
    if (!Enum.TryParse<VideoFormat>("BethsoftVid", out var container))
      Assert.Inconclusive("Bethesda VID container #1200 is not registered yet.");
    using var scratch = new ScratchFolder("bethesda-vid");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VID\0"),
      Width = 17, Height = 3, BitsPerPixel = 8, TimeBase = new Rational(185, 11111),
      FrameRate = new Rational(20, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    int[] delays = [2, 3, 4, 3, 3];
    long timestamp = 0;
    for (var i = 0; i < 5; ++i) {
      var picture = new RawImage {
        Width = 17, Height = 3, Format = PixelFormat.Indexed8,
        PixelData = Enumerable.Range(0, 51).Select(p => (byte)((p + i) % 2)).ToArray(),
        Palette = [0, 0, 0, (byte)(i >= 3 ? 130 : 255), 65, 4], PaletteCount = 2,
      };
      expected.Add(picture.ToRgb24());
      Assert.That(encoder.TryEncode(picture, timestamp, out var packet), Is.True);
      packet = packet with { Duration = delays[i] };
      timestamp += delays[i];
      // The second and third intra frames inherit the first palette, as in native files.
      if (i is 1 or 2 or 4)
        packet = packet with { Data = packet.Data[769..] };
      packets.Add(packet);
    }
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.vid"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(container, [encoder.DescribeStream()], packets));
    Assert.That(VideoFormatRegistry.Detect(File.ReadAllBytes(source.FullName)), Is.EqualTo(container));
    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(5));
    Assert.That(opened.UsesVariableFrameDelays, Is.True);
    Assert.That(opened.FrameDelayMilliseconds(0), Is.EqualTo(33));
    Assert.That(opened.FrameDelayMilliseconds(1), Is.EqualTo(50));
    Assert.That(opened.FrameDelayMilliseconds(2), Is.EqualTo(67));
    Assert.That(opened.Frame(4)!.ToRgb24(), Is.EqualTo(expected[4]));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(opened.Frame(3)!.ToRgb24(), Is.EqualTo(expected[3]));

    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.vid"));
    var result = VideoService.Convert(source, container, null, saved, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(saved), Is.EqualTo(expected));
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(saved.FullName)).Select(p => p.Duration),
      Is.EqualTo(delays.Select(d => (long)d)));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));

    var restored = new FileInfo(Path.Combine(scratch.Directory.FullName, "restored.vid"));
    result = VideoService.Convert(avi, container, CodecTag.FromCharacters("VID\0"), restored, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(restored), Is.EqualTo(expected));
    var native = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(restored.FullName)).ToArray();
    Assert.That(native.Select(p => p.Duration), Is.EqualTo(Enumerable.Repeat(3L, 5)));
    Assert.That(native.Select(p => p.PresentationTimestamp), Is.EqualTo(Enumerable.Range(0, 5).Select(i => 3L * i)));
  }

  [Test]
  public void BethesdaVidProbeDoesNotClaimVidcom64Image() {
    if (!Enum.TryParse<VideoFormat>("BethsoftVid", out var container))
      Assert.Inconclusive("Bethesda VID container #1200 is not registered yet.");
    var image = new FileFormat.Vidcom64.Vidcom64File {
      LoadAddress = 0x5800, HeaderData = new byte[24], BitmapData = new byte[8000],
      ScreenRam = new byte[1000], ColorRam = new byte[1000], BackgroundColor = 0,
    };
    var bytes = FileFormat.Vidcom64.Vidcom64Writer.ToBytes(image);
    Assert.That(FileFormat.Vidcom64.Vidcom64Reader.FromBytes(bytes).Width, Is.EqualTo(160));
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.Not.EqualTo(container));
    using var scratch = new ScratchFolder("vidcom64-probe");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "image.vid"));
    File.WriteAllBytes(file.FullName, bytes);
    Assert.That(VideoService.Open(file), Is.Null);
  }

  [Test]
  public void SksOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-sks");
    var jpeg = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
      Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      Assert.That(jpeg.TryEncode(ViewerTestPictures.Flat(16, 8, (byte)(100 + 40 * i), 100, 60), i, out var packet), Is.True);
      packets.Add(packet);
    }
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("sks "),
      Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.sks"));
    var original = VideoFormatRegistry.Mux(VideoFormat.Sks, [stream], packets);
    File.WriteAllBytes(source.FullName, original);
    var expected = _Frames(source);
    Assert.That(expected, Has.Count.EqualTo(3));
    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(3));
    Assert.That(opened.FramesPerSecond, Is.EqualTo(25).Within(0.001));
    for (var i = 2; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.sks"));
    var remux = VideoService.Convert(source, VideoFormat.Sks, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(original));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "decoded.avi"));
    var convert = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void CastlesMOpensStepsSeeksSavesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-castles-m");
    const int width = 16, height = 8, tiles = width * height / 4;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BYON"), CodecId = "byon-m",
      Width = width, Height = height, BitsPerPixel = 6,
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var white = new byte[width * height];
    Array.Fill(white, byte.MaxValue);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = white,
    }, null, out var first), Is.True);

    var delta = new byte[tiles];
    delta[0] = 0x81; // Keep the first 2x2 tile from the previous picture.
    Array.Fill(delta, (byte)0x7f, 1, tiles - 1);
    var expectedDelta = new byte[width * height];
    for (var y = 0; y < 2; ++y)
      expectedDelta.AsSpan(y * width, 2).Fill(byte.MaxValue);

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.m"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.CastlesM,
      [encoder.DescribeStream()], [first, new(0, delta)]));

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.PixelData, Is.EqualTo(expectedDelta));
    Assert.That(opened.Frame(0)!.PixelData, Is.EqualTo(white));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.m"));
    var result = VideoService.Convert(source, VideoFormat.CastlesM, codec: null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(source.FullName)));
    Assert.That(_Frames(copy), Is.EqualTo(_Frames(source)));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.None, avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted-back.m"));
    result = VideoService.Convert(avi, VideoFormat.CastlesM, CodecTag.FromCharacters("BYON"), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(back), Is.EqualTo(_Frames(source)));
  }

  [Test]
  public void CdgViewerHoldsThePictureDuringIdlePacketSlots() {
    using var scratch = new ScratchFolder("cdg-idle");
    var bytes = new byte[24 * 5];
    bytes[24] = 9;
    bytes[25] = 30;
    bytes[28] = 60; // Index zero red.
    bytes[72] = 9;
    bytes[73] = 30;
    bytes[77] = 15; // Index zero blue.
    var path = new FileInfo(Path.Combine(scratch.Directory.FullName, "idle.cdg"));
    File.WriteAllBytes(path.FullName, bytes);
    var opened = VideoService.Open(path)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(5));
    Assert.That(opened.FramesPerSecond, Is.EqualTo(300));
    Assert.That(opened.Frame(0)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 0, 0 }));
    Assert.That(opened.Frame(2)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(opened.Frame(4)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 0, 0, 255 }));
    Assert.That(opened.Frame(2)!.ToRgb24().Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
  }

  [Test]
  public void CdgOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("cdg-video");
    var encoder = FileFormat.Codecs.CdgVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CDG "),
      Width = 300, Height = 216, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = encoder.EncodePackets(ViewerTestPictures.Flat(300, 216, 255, 0, 0), 0).ToList();
    packets.AddRange(encoder.EncodePackets(ViewerTestPictures.Flat(300, 216, 0, 255, 0), 1));
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.cdg"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Cdg, [encoder.DescribeStream()], packets));
    var expected = _Frames(source);
    var opened = VideoService.Open(source)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.Frame(expected.Count - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    var remux = new FileInfo(Path.Combine(scratch.Directory.FullName, "remux.cdg"));
    Assert.That(VideoService.Convert(source, VideoFormat.Cdg, null, remux, overwrite: false).Succeeded, Is.True);
    Assert.That(File.ReadAllBytes(remux.FullName), Is.EqualTo(File.ReadAllBytes(source.FullName)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    Assert.That(VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
    var roundtrip = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.cdg"));
    Assert.That(VideoService.Convert(avi, VideoFormat.Cdg, CodecTag.FromCharacters("CDG "), roundtrip, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(roundtrip)[^1], Is.EqualTo(expected[^1]));
  }

  [Test]
  public void CDToonsOpensStepsAndSavesInViewer() {
    using var scratch = new ScratchFolder("cdtoons-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("QkBk"),
      Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var picture = ViewerTestPictures.Flat(16, 8, (byte)(i * 50), 75, 120);
      expected.Add(picture.ToRgb24());
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "cdtoons.mov"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Mp4, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(3));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.mov"));
    Assert.That(VideoService.Convert(file, VideoFormat.Mp4, null, target, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(target), Is.EqualTo(expected));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    Assert.That(VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void CfoOpensStepsAndRemuxesToFlicButIsReadOnly() {
    using var scratch = new ScratchFolder("video-cfo");
    var header = new byte[22];
    "CFO\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), 40);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18), 22);

    // One red picture, followed by a palette-only update to green.
    byte[] first = [31, 0, 0, 0, 0xFA, 0xF1, 2, 0,
      13, 0, 0, 0, 4, 0, 1, 0, 0, 1, 255, 0, 0,
      10, 0, 0, 0, 16, 0, 0, 0, 0, 0];
    byte[] second = [21, 0, 0, 0, 0xFA, 0xF1, 1, 0,
      13, 0, 0, 0, 4, 0, 1, 0, 0, 1, 0, 255, 0];
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.cfo"));
    File.WriteAllBytes(source.FullName, [.. header, .. first, .. second]);

    var document = VideoService.Open(source);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(2));
    byte[] red = [255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0];
    byte[] green = [0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0];
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(green));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(red));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.flc"));
    var result = VideoService.Convert(source, VideoFormat.Fli, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(new[] { red, green }));
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Cfo));
  }

  [Test]
  public void AmvAviOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-amv");
    const int width = 32, height = 32, count = 3;
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.avi"));
    var encoded = new FileInfo(Path.Combine(scratch.Directory.FullName, "amvf.avi"));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.avi"));
    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.mjpg"));
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ZMBV"),
      Width = width, Height = height, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[width * height * 3];
      pixels.AsSpan(0, pixels.Length / 2).Fill((byte)(40 + i * 20));
      pixels.AsSpan(pixels.Length / 2).Fill((byte)(200 - i * 20));
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("AMVF"), encoded, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(encoded);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("AMV video"));
    Assert.That(video.FrameCount, Is.EqualTo(count));
    for (var i = count - 1; i >= 0; --i) {
      var picture = video.Frame(i)!;
      Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(picture.PixelData[0], Is.InRange(35 + i * 20, 45 + i * 20));
      Assert.That(picture.PixelData[width * height - 1], Is.InRange(195 - i * 20, 205 - i * 20));
    }
    var expected = _Frames(encoded);
    result = VideoService.Convert(encoded, VideoFormat.Avi, null, saved, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(saved), Is.EqualTo(expected));
    result = VideoService.Convert(encoded, VideoFormat.Mjpeg, CodecTag.FromCharacters("MJPG"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var actual = _Frames(converted);
    Assert.That(actual, Has.Count.EqualTo(count));
    for (var i = 0; i < count; ++i)
      Assert.That(actual[i].Zip(expected[i], (a, e) => Math.Abs(a - e)).Max(), Is.LessThanOrEqualTo(5));
  }

  [Test]
  public void SignaturelessCa2OpensStepsPacketCopiesAndConvertsOut() {
    using var scratch = new ScratchFolder("ca2-video");
    var bytes = new List<byte> { 3, 0, 0, 0, 3, 200, 5, 120, 0, 40 };
    for (var frame = 0; frame < 3; ++frame) {
      var payload = new List<byte>();
      for (var group = 0; group < 4; ++group) {
        if (frame == 2) {
          payload.AddRange([2, 0x81]); // Retain frame zero, not frame one.
          continue;
        }
        payload.Add(0);
        for (var left = 16000; left > 0;) {
          var count = Math.Min(255, left);
          payload.AddRange([0, (byte)count, (byte)(frame + 1)]);
          left -= count;
        }
        payload.AddRange([0, 0]);
      }
      var size = payload.Count + 4; // the record size counts its prefix
      bytes.AddRange([0, 0, (byte)size, (byte)(size >> 8)]);
      bytes.AddRange(payload);
    }
    bytes.AddRange([0, 0, 0, 0, 0, 0, 0, 0]);
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ca2"));
    File.WriteAllBytes(source.FullName, bytes.ToArray());

    var video = VideoService.Open(source);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.FramesPerSecond, Is.EqualTo(25), "Viewer fallback, not CA2 wire metadata.");
    var expected = new[] {
      ViewerTestPictures.Flat(320, 200, 3, 5, 200).ToRgb24(),
      ViewerTestPictures.Flat(320, 200, 120, 40, 0).ToRgb24(),
      ViewerTestPictures.Flat(320, 200, 3, 5, 200).ToRgb24(),
    };
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.ca2"));
    var result = VideoService.Convert(source, VideoFormat.Ca2, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes.ToArray()));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
    Assert.That(VideoFormatRegistry.ReadStreams(avi).Single().FrameRate, Is.EqualTo(new Rational(25, 1)));
  }

  [Test]
  public void Msa1OpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("msa1-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MSA1"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[32 * 16 * 3 / 2];
      pixels.AsSpan(0, 32 * 16).Fill((byte)(64 + i * 32));
      pixels.AsSpan(32 * 16).Fill(128);
      var image = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = pixels };
      expected.Add(image.ToRgb24());
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "msa1.avi"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(3));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var mkv = new FileInfo(Path.Combine(scratch.Directory.FullName, "msa1.mkv"));
    Assert.That(VideoService.Convert(file, VideoFormat.Matroska, null, mkv, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(mkv), Is.EqualTo(expected));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    Assert.That(VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }

  [Test]
  public void CpiaOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("cpia-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CPIA"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[32 * 16 * 3 / 2];
      pixels.AsSpan(0, 32 * 16).Fill((byte)(64 + i * 32));
      pixels.AsSpan(32 * 16).Fill(128);
      var image = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = pixels };
      expected.Add(image.ToRgb24());
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "cpia.avi"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(file)!;
    Assert.That(opened.FrameCount, Is.EqualTo(3));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var mkv = new FileInfo(Path.Combine(scratch.Directory.FullName, "cpia.mkv"));
    Assert.That(VideoService.Convert(file, VideoFormat.Matroska, null, mkv, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(mkv), Is.EqualTo(expected));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    Assert.That(VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("I420"), target, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(target), Is.EqualTo(expected));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    Assert.That(VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("CPIA"), back, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  [Test]
  public void ArbcCanBeConvertedOpenedSteppedAndSaved() {
    using var scratch = new ScratchFolder("video-arbc");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var expected = pictures.Select(static picture => picture.ToRgb24()).ToList();
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "arbc.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ARBC"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("Gryphon Software ARBC"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "arbc-copy.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, codec: null, remuxed, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(expected));
    var matroska = new FileInfo(Path.Combine(scratch.Directory.FullName, "arbc.mkv"));
    result = VideoService.Convert(target, VideoFormat.Matroska, codec: null, matroska, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.ReadStreams(File.ReadAllBytes(matroska.FullName)).Single().Codec,
      Is.EqualTo(CodecTag.FromCharacters("ARBC")));
    Assert.That(_Frames(matroska), Is.EqualTo(expected));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "arbc-huffyuv.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(converted), Is.EqualTo(expected));
  }

  [Test]
  public void Rtv1CanBeConvertedOpenedSteppedAndRemuxed() {
    using var scratch = new ScratchFolder("video-rtv1");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "rtv1.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("RTV1"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("RivaTuner Video (RTV1)"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i) {
      var expected = pictures[i].ToRgb24();
      var actual = video.Frame(i)!.ToRgb24();
      Assert.That(actual.Select((v, j) => Math.Abs(v - expected[j])).Max(), Is.LessThanOrEqualTo(16));
    }

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "rtv1.mkv"));
    result = VideoService.Convert(target, VideoFormat.Matroska, codec: null, remuxed, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(_Frames(target)));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "huffyuv.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(converted), Is.EqualTo(_Frames(target)));
  }

  [Test]
  public void PublishedCaimansProCartridgeOpensStepsAndRemuxesInViewer() {
    var path = Environment.GetEnvironmentVariable("CAIMANS_PRO_SAMPLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set CAIMANS_PRO_SAMPLE to the recovered Pooh HQ cartridge.");
    using var scratch = new ScratchFolder("video-caimans-pro");
    var file = new FileInfo(path!);
    var opened = VideoService.Open(file)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(1068));
    Assert.That(opened.CodecName, Is.EqualTo("Caimans Pro GBA Video"));
    var first = opened.Frame(0)!.PixelData.ToArray();
    Assert.That(opened.Frame(1067), Is.Not.Null);
    Assert.That(opened.Frame(0)!.PixelData, Is.EqualTo(first));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.gba"));
    var result = VideoService.Convert(file, VideoFormat.CaimansPro, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(file.FullName)));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "decoded.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.None, avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    // Compare each RGB picture as it is read back, without retaining an entire movie.
    using var expected = VideoFormatRegistry.DecodeFrames(file).GetEnumerator();
    var count = 0;
    foreach (var frame in VideoFormatRegistry.DecodeFrames(avi)) {
      Assert.That(expected.MoveNext(), Is.True);
      Assert.That(frame.Image.ToRgb24(), Is.EqualTo(expected.Current.Image.ToRgb24()), $"picture {count}");
      ++count;
    }
    Assert.That(expected.MoveNext(), Is.False);
    Assert.That(count, Is.EqualTo(1068));
  }

  [Test]
  public void CaimansCartridgeOpensStepsCopiesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-caimans22");
    const int count = 120; // enough records for the fixed region with 16-bit chunk lengths
    var player = new byte[0x2710];
    player[0xb2] = 0x96;
    BinaryPrimitives.WriteUInt32LittleEndian(player.AsSpan(0x213c), 0x08707720);
    BinaryPrimitives.WriteUInt32LittleEndian(player.AsSpan(0x2154), 0x08002710);
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "caimans22",
      Width = 240, Height = 160, FrameRate = new(16, 1), TimeBase = new(1, 16),
      DeclaredFrameCount = count, ContainerPrivateData = player,
    });
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, CodecId = "caimans22_audio",
      SampleRate = 10512, Channels = 1, BitsPerSample = 4, TimeBase = new(1, 10512),
    };
    var writer = FileFormat.Caimans22.Caimans22Writer.Create([encoder.DescribeStream(), audio], VideoMetadata.Empty);
    var white = new byte[240 * 160 * 3];
    white.AsSpan().Fill(255);
    var black = new byte[white.Length];
    for (var i = 0; i < count; ++i) {
      var frame = new RawImage { Width = 240, Height = 160, Format = PixelFormat.Bgr24, PixelData = i % 2 == 0 ? white : black };
      Assert.That(encoder.TryEncode(frame, i, out var packet), Is.True);
      writer.WritePacket(packet);
    }
    writer.WritePacket(new(1, new byte[count * 657 / 2]));
    var path = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.gba"));
    var original = writer.Finish();
    File.WriteAllBytes(path.FullName, original);
    var opened = VideoService.Open(path)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(count));
    Assert.That(opened.FramesPerSecond, Is.EqualTo(16));
    Assert.That(opened.Frame(119)!.PixelData, Is.EqualTo(black));
    Assert.That(opened.Frame(0)!.PixelData[(28 * 240) * 3], Is.EqualTo(255));
    Assert.That(opened.Frame(0)!.PixelData[0], Is.Zero);
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.gba"));
    var copied = VideoService.Convert(path, VideoFormat.Caimans22, null, copy, overwrite: false);
    Assert.That(copied.Succeeded, Is.True, copied.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(original));
    var recompressed = new FileInfo(Path.Combine(scratch.Directory.FullName, "reencoded.gba"));
    var encoded = VideoService.Convert(path, VideoFormat.Caimans22, null, recompressed, overwrite: false, reencodeCaimans22: true);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);
    Assert.That(encoded.Message, Does.Contain("re-encoded"));
    var replacement = File.ReadAllBytes(recompressed.FullName);
    Assert.That(replacement.AsSpan(0, 0x2710).SequenceEqual(original.AsSpan(0, 0x2710)), Is.True);
    Assert.That(replacement.AsSpan(0x707720).SequenceEqual(original.AsSpan(0x707720)), Is.True);
    Assert.That(_Frames(recompressed), Is.EqualTo(_Frames(path)));
    var wrong = new FileInfo(Path.Combine(scratch.Directory.FullName, "wrong.avi"));
    Assert.That(VideoService.Convert(path, VideoFormat.Avi, null, wrong, overwrite: false, reencodeCaimans22: true).Succeeded, Is.False);
    Assert.That(File.Exists(wrong.FullName), Is.False);
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(path, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(path)));
  }

  [Test]
  public void PhantomCineOpensStepsAndSavesMonoPictures() {
    using var scratch = new ScratchFolder("video-cine");
    var stream = FileFormat.Cine.CineContainer.CreateRawStream(_WIDTH, _HEIGHT, 8, 25);
    var frames = Enumerable.Range(0, _FRAMES).Select(f => Enumerable.Range(0, _WIDTH * _HEIGHT)
      .Select(p => (byte)(p + f * 13)).ToArray()).ToArray();
    var path = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.cine"));
    File.WriteAllBytes(path.FullName, VideoFormatRegistry.Mux(VideoFormat.Cine, [stream],
      frames.Select((pixels, i) => new CodedPacket(0, pixels, i, i, IsKeyFrame: true))));
    var video = VideoService.Open(path)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.PixelData, Is.EqualTo(frames[^1]));
    Assert.That(video.Frame(0)!.PixelData, Is.EqualTo(frames[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.cine"));
    var result = VideoService.Convert(path, VideoFormat.Cine, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(path)));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var toAvi = VideoService.Convert(path, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(toAvi.Succeeded, Is.True, toAvi.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(path)));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.cine"));
    var toCine = VideoService.Convert(avi, VideoFormat.Cine, CodecTag.FromCharacters("CINE"), back, overwrite: false);
    Assert.That(toCine.Succeeded, Is.True, toCine.Message);
    Assert.That(_Frames(back), Is.EqualTo(_Frames(path)));
  }

  [Test]
  public void LuoDatOpensStepsAndRemuxesButIsNotAnOutputFormat() {
    using var scratch = new ScratchFolder("video-luodat");
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("avc1"),
      Width = 16,
      Height = 16,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    });
    var encoded = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(16, 16, (byte)(80 + i * 40), 90, 100), i, out var packet))
        encoded.Add(packet);
    encoded.AddRange(encoder.Flush());
    var annexB = VideoFormatRegistry.Mux(VideoFormat.H264Video, [encoder.DescribeStream()], encoded);
    var rawPackets = VideoFormatRegistry.ReadPackets(annexB).ToArray();

    using var recording = new MemoryStream();
    var prefix = new byte[0x2000];
    "luo "u8.CopyTo(prefix);
    " oul"u8.CopyTo(prefix.AsSpan(0x1ffc));
    recording.Write(prefix);
    for (var i = 0; i < rawPackets.Length; ++i) {
      var header = new byte[128];
      "liu "u8.CopyTo(header);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 17);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 16);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 16);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 25);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), rawPackets[i].IsKeyFrame ? 1 : 0);
      BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(52), i);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(60), rawPackets[i].Data.Length);
      " uil"u8.CopyTo(header.AsSpan(124));
      recording.Write(header);
      recording.Write(rawPackets[i].Data.Span);
    }

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.dat"));
    File.WriteAllBytes(source.FullName, recording.ToArray());
    var foreignName = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.foreign"));
    File.Copy(source.FullName, foreignName.FullName);
    var generic = new FileInfo(Path.Combine(scratch.Directory.FullName, "notes.dat"));
    File.WriteAllText(generic.FullName, "This is not a CCTV recording.");
    Assert.That(FolderModel.IsReadable(new FileInfo(foreignName.FullName)), Is.True);
    Assert.That(FolderModel.IsReadable(new FileInfo(generic.FullName)), Is.False);

    var document = VideoService.Open(source);
    Assert.That(document, Is.Not.Null);
    var expected = VideoFormatRegistry.DecodeFrames(annexB).Select(f => f.Image.ToRgb24()).ToArray();
    Assert.That(expected, Has.Length.EqualTo(2));
    Assert.That(document!.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.264"));
    var result = VideoService.Convert(source, VideoFormat.H264Video, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(annexB));
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.LuoDat));
  }

  [Test]
  public void NuvCanBeConvertedAndSteppedInTheViewer() {
    using var scratch = new ScratchFolder("video-nuv");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var nuv = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.nuv"));
    var result = VideoService.Convert(source, VideoFormat.Nuv, CodecTag.FromCharacters("NUV "), nuv, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var expected = _Frames(nuv);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    var opened = VideoService.Open(nuv)!;
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));
    // RTJPEG exposes native YUV420 samples. I420 preserves that layout without a colour
    // conversion; the RGB-only lossless ZMBV encoder correctly refuses it.
    var native = VideoFormatRegistry.DecodeFrames(nuv).Select(static f => f.Image.PixelData).ToList();
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "decoded.avi"));
    result = VideoService.Convert(nuv, VideoFormat.Avi, CodecTag.FromCharacters("I420"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var decoded = VideoFormatRegistry.DecodeFrames(target).Select(static f => f.Image).ToList();
    Assert.That(decoded, Has.Count.EqualTo(_FRAMES));
    Assert.That(decoded.Select(static f => f.Format), Is.All.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(decoded.Select(static f => f.PixelData).ToList(), Is.EqualTo(native));
  }

  [Test]
  public void VideoXlOpensStepsAndConvertsThroughTheViewer() {
    using var scratch = new ScratchFolder("video-xl");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var encoded = new FileInfo(Path.Combine(scratch.Directory.FullName, "vixl.avi"));
    Assert.That(VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("VIXL"), encoded, overwrite: false).Succeeded, Is.True);
    var video = VideoService.Open(encoded);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.CodecName, Does.Contain("VideoXL"));
    var expected = _Frames(encoded);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.avi"));
    Assert.That(VideoService.Convert(encoded, VideoFormat.Avi, null, saved, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(saved), Is.EqualTo(expected));
    // CLJR accepts native 4:1:1 input; converting it to RGB implicitly would violate the
    // lossless RGB encoders' input contract.
    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var conversion = VideoService.Convert(encoded, VideoFormat.Avi, CodecTag.FromCharacters("CLJR"), converted, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    var convertedVideo = VideoService.Open(converted);
    Assert.That(convertedVideo, Is.Not.Null);
    Assert.That(convertedVideo!.CodecName, Does.Contain("CLJR"));
    Assert.That(convertedVideo.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(convertedVideo.Frame(_FRAMES - 1), Is.Not.Null);

    var refused = new FileInfo(Path.Combine(scratch.Directory.FullName, "refused.avi"));
    var refusal = VideoService.Convert(encoded, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), refused, overwrite: false);
    Assert.That(refusal.Succeeded, Is.False);
    Assert.That(refusal.Message, Does.Contain(nameof(PixelFormat.Yuv411P8)));
    Assert.That(System.IO.File.Exists(refused.FullName), Is.False);
  }

  [Test]
  public void MimicFilmOpensStepsAndRemuxes() {
    using var scratch = new ScratchFolder("video-mimic");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LM20"),
      Width = 160, Height = 120, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      var picture = ViewerTestPictures.Flat(160, 120, (byte)(i / 2 * 50 + 40), 100, 160);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "mimic.avi"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var expected = _Frames(file);
    Assert.That(expected, Has.Count.EqualTo(3));
    var video = VideoService.Open(file)!;
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "mimic.mkv"));
    var result = VideoService.Convert(file, VideoFormat.Matroska, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }

  [Test]
  public void IndexedIfvOpensAndConvertsButCannotBeSavedAsIfv() {
    using var scratch = new ScratchFolder("video-ifv");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(16, 16, 32, 64, 128), 0, out var packet), Is.True);
    var raw = VideoIO.Mux<H264VideoWriter>([encoder.DescribeStream()], [packet]);
    const int payloadAt = 0xf8 + 28;
    var bytes = new byte[payloadAt + raw.Length];
    new byte[] { 0x11, 0xd2, 0xd3, 0xab, 0xba, 0xa9, 0xcf, 0x11, 0x8e, 0xe6, 0, 0xc0, 0x0c, 0x20, 0x53, 0x65, 0x44 }.CopyTo(bytes, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x5c), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x5e), 16);
    "H264"u8.CopyTo(bytes.AsSpan(0x68));
    "PCMU"u8.CopyTo(bytes.AsSpan(0x9c));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0xe4), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0xf8), payloadAt);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0xfc), (uint)raw.Length);
    raw.CopyTo(bytes, payloadAt);

    var input = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ifv"));
    File.WriteAllBytes(input.FullName, bytes);
    var video = VideoService.Open(input);
    Assert.That(video, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(video!.FrameCount, Is.EqualTo(1));
      Assert.That(video.Frame(0), Is.Not.Null);
      Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Ifv));
    });

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.264"));
    var result = VideoService.Convert(input, VideoFormat.H264Video, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(raw));
  }

  [Test]
  public void CreatureShockAvsOpensSeeksAndConvertsWithoutLosingRepresentableColours() {
    using var scratch = new ScratchFolder("video-creature-shock-avs");
    var pictures = new[] {
      ViewerTestPictures.Flat(318, 198, 255, 0, 0),
      ViewerTestPictures.Flat(318, 198, 0, 255, 0),
      ViewerTestPictures.Flat(318, 198, 0, 0, 255),
    };
    var requested = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avs "),
      Width = 318, Height = 198, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avs"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.CreatureShockAvs, [encoder.DescribeStream()], packets));
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(pictures.Length));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(pictures[2].ToRgb24()));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(pictures.Select(static p => p.ToRgb24()).ToList()));

    var avs = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avs"));
    var back = VideoService.Convert(avi, VideoFormat.CreatureShockAvs, CodecTag.FromCharacters("avs "), avs, overwrite: false);
    Assert.That(back.Succeeded, Is.True, back.Message);
    Assert.That(_Frames(avs), Is.EqualTo(pictures.Select(static p => p.ToRgb24()).ToList()));
  }

  [Test]
  public void SgiRleMovieOpensStepsAndConverts() {
    using var scratch = new ScratchFolder("sgirle");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var movie = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mov"));
    var result = VideoService.Convert(source, VideoFormat.Mp4, CodecTag.FromCharacters("rle1"), movie, overwrite: false);
    Assert.That(result.Succeeded, Is.True);
    var video = VideoService.Open(movie);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.CodecName, Does.Contain("SGI RLE"));
    for (var i = _FRAMES - 1; i >= 0; --i) {
      var rgb = pictures[i].ToRgb24();
      var expected = new byte[rgb.Length];
      for (var j = 0; j < rgb.Length; j += 3) {
        expected[j] = (byte)(((rgb[j] >> 5) * 255 + 3) / 7);
        expected[j + 1] = (byte)(((rgb[j + 1] >> 5) * 255 + 3) / 7);
        expected[j + 2] = (byte)((rgb[j + 2] >> 6) * 85);
      }
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected), $"frame {i}");
    }
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    Assert.That(VideoService.Convert(movie, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), back, overwrite: false).Succeeded, Is.True);
    var actual = _Frames(back);
    Assert.That(actual.Count, Is.EqualTo(_FRAMES));
    for (var i = 0; i < _FRAMES; ++i)
      Assert.That(actual[i], Is.EqualTo(video.Frame(i)!.ToRgb24()));
  }

  [Test]
  public void IvrRecordingOpensStepsAndRemuxesInViewer() {
    using var scratch = new ScratchFolder("video-ivr");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV10"),
      Width = 32, Height = 16, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(32, 16, (byte)(i * 40), 100, 160), i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.rm"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.RealMedia, [encoder.DescribeStream()], packets));
    var expected = _Frames(source);
    var recording = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ivr"));
    var saved = VideoService.Convert(source, VideoFormat.Ivr, codec: null, recording, overwrite: false);
    Assert.That(saved.Succeeded, Is.True);
    var video = VideoService.Open(recording);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.rm"));
    Assert.That(VideoService.Convert(recording, VideoFormat.RealMedia, codec: null, target, overwrite: false).Succeeded, Is.True);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }

  [Test]
  public void ClearVideoAviOpensAndStepsThroughPredictivePictures() {
    using var scratch = new ScratchFolder("clearvideo-open");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("UCOD"),
      Width = 16, Height = 16, BitsPerPixel = 24,
      TimeBase = new Rational(1, 10), FrameRate = new Rational(10, 1),
    };
    byte[] intra = [2, 0, 0, 0, 8, 1, 3, 0xf0];
    byte[] predicted = [0, 74, 140, 7, 255, 128, 0, 80];
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clearvideo.avi"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [stream], [
      new(0, intra, 0, IsKeyFrame: true), new(0, predicted, 1),
    ]));
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.CodecName, Does.Contain("ClearVideo"));
    var first = video.Frame(0)!.ToRgb24();
    var second = video.Frame(1)!.ToRgb24();
    Assert.That(second, Is.Not.EqualTo(first));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(first));
  }

  [Test]
  public void IntelH263CanBeConvertedOpenedSteppedAndRemuxed() {
    using var scratch = new ScratchFolder("video-i263");
    var (source, _) = _Film(scratch.Directory, "src.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "i263.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("I263"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var expected = _Frames(target);
    var opened = VideoService.Open(target);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.CodecName, Is.EqualTo("Intel H.263 (I263)"));
    Assert.That(opened.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "i263.mkv"));
    var remux = VideoService.Convert(target, VideoFormat.Matroska, codec: null, remuxed, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(expected));

    // I420 preserves native 4:2:0 samples; a lossless RGB-only encoder correctly refuses
    // YUV input rather than pretending that a colour-matrix conversion is lossless.
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "i263-i420.avi"));
    var converted = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("I420"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var native = VideoFormatRegistry.DecodeFrames(target).Select(static f => f.Image.PixelData).ToList();
    var unpacked = VideoFormatRegistry.DecodeFrames(back).Select(static f => f.Image.PixelData).ToList();
    Assert.That(unpacked, Is.EqualTo(native));
  }

  [Test]
  public void UltiMotionCanBeConvertedAndSteppedInTheViewer() {
    using var scratch = new ScratchFolder("video-ulti");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "ulti.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ULTI"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var expected = _Frames(target);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Does.Contain("IBM UltiMotion"));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    // ZMBV only accepts losslessly convertible RGB input. Dxtory preserves native YUV 4:1:0
    // without converting or quantizing its planes, so this checks the actual coded samples.
    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("xtor"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var native = VideoFormatRegistry.DecodeFrames(new FileInfo(target.FullName)).Select(static f => f.Image).ToList();
    var roundTrip = VideoFormatRegistry.DecodeFrames(new FileInfo(converted.FullName)).Select(static f => f.Image).ToList();
    Assert.That(roundTrip, Has.Count.EqualTo(native.Count));
    for (var i = 0; i < native.Count; ++i) {
      Assert.That(roundTrip[i].Format, Is.EqualTo(PixelFormat.Yuv410P8), $"frame {i}");
      Assert.That(roundTrip[i].PixelData, Is.EqualTo(native[i].PixelData), $"frame {i}");
    }
    Assert.That(_Frames(converted), Is.EqualTo(expected));
  }

  [Test]
  public void HxvsRecordingOpensAndConvertsButIsNotAWriteTarget() {
    using var scratch = new ScratchFolder("video-hxvs");
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("avc1"),
      Width = 32,
      Height = 32,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    });
    var packets = new List<CodedPacket>();
    if (encoder.TryEncode(ViewerTestPictures.Flat(32, 32, 40, 100, 160), 0, out var packet))
      packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var annexB = VideoFormatRegistry.Mux(VideoFormat.H264Video, [encoder.DescribeStream()], packets);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.264"));
    using (var writer = new BinaryWriter(File.Create(file.FullName))) {
      writer.Write("HXVS"u8);
      writer.Write(32u);
      writer.Write(32u);
      writer.Write(0u);
      writer.Write("HXVF"u8);
      writer.Write((uint)annexB.Length);
      writer.Write(0u);
      writer.Write(1u);
      writer.Write(annexB);
    }

    var expected = VideoFormatRegistry.DecodeFrames(annexB).Single().Image.ToRgb24();
    var video = VideoService.Open(new FileInfo(file.FullName));
    Assert.That(video, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(file.FullName)), Is.EqualTo(VideoFormat.Hxvs));
      Assert.That(video!.FrameCount, Is.EqualTo(1));
      Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected));
      Assert.That(VideoService.WritableContainers.Select(static e => e.Format), Does.Not.Contain(VideoFormat.Hxvs));
    });

    // Keep the coded AVC bytes: the decoded YUV 4:2:0 samples cannot be sent to a lossless
    // RGB encoder without changing their values. That conversion must still be refused.
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.h264"));
    var result = VideoService.Convert(new FileInfo(file.FullName), VideoFormat.H264Video, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(annexB));
    Assert.That(_Frames(target).Single(), Is.EqualTo(expected));

    var rgbTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.avi"));
    var refused = VideoService.Convert(new FileInfo(file.FullName), VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), rgbTarget, overwrite: false);
    Assert.Multiple(() => {
      Assert.That(refused.Succeeded, Is.False);
      Assert.That(refused.Message, Does.Contain("without changing sample values"));
      Assert.That(File.Exists(rgbTarget.FullName), Is.False);
    });
  }

  [Test]
  public void MotionCamVendorRecordingOpensStepsAndSavesWithoutChangingSensorBytes() {
    var sample = Environment.GetEnvironmentVariable("MCRAW_SAMPLE");
    if (string.IsNullOrWhiteSpace(sample))
      Assert.Inconclusive("Set MCRAW_SAMPLE to a real MotionCam recording or the CI vendor cut.");
    using var scratch = new ScratchFolder("video-mcraw-vendor");
    var file = new FileInfo(sample!);
    var video = VideoService.Open(file)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.GreaterThanOrEqualTo(2));
    var second = video.Frame(1)!;
    var first = video.Frame(0)!;
    Assert.That(second.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(first.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(FileFormat.Mcraw.McrawRendering.ForDisplay(first).ToBgra32(),
      Has.Length.EqualTo(first.Width * first.Height * 4));
    Assert.That(video.Frame(1)!.PixelData, Is.EqualTo(second.PixelData));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mcraw"));
    var result = VideoService.Convert(file, VideoFormat.Mcraw, null, copy, false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var original = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(file.FullName)).ToArray();
    var copied = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(copy.FullName)).ToArray();
    Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(original.Select(p => p.Data.ToArray())));
    Assert.That(copied.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(original.Select(p => p.ContainerPrivateData.ToArray())));
    Assert.That(copied.Select(p => p.PresentationTimestamp), Is.EqualTo(original.Select(p => p.PresentationTimestamp)));
  }

  [Test]
  public void MotionCamOpensStepsDisplaysRemuxesAndConverts() {
    using var scratch = new ScratchFolder("video-mcraw");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MCRW"),
      Width = 64, Height = 4, TimeBase = new Rational(1, 1_000_000_000),
      ContainerPrivateData = """{"sensorArrangment":"rggb","blackLevel":[64,64,64,64],"whiteLevel":4095}"""u8.ToArray(),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i) {
      var pixels = new byte[64 * 4 * 2];
      for (var j = 0; j < pixels.Length; j += 2)
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(j), (ushort)(512 + i * 512));
      var raw = new RawImage { Width = 64, Height = 4, Format = PixelFormat.Cfa16,
        CfaInfo = new(RawCfaPattern.Rggb, 12), PixelData = pixels };
      Assert.That(encoder.TryEncode(raw, 1_000_000_000 + i * 40_000_000L, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mcraw"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Mcraw, [encoder.DescribeStream()], packets));
    var video = VideoService.Open(file)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(2));
    Assert.That(video.FramesPerSecond, Is.EqualTo(25));
    var second = video.Frame(1)!;
    Assert.That(second.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(FileFormat.Mcraw.McrawRendering.ForDisplay(second).ToBgra32(), Has.Length.EqualTo(256 * 4));
    Assert.That(FileFormat.Mcraw.McrawRendering.ForDisplay(video.Frame(0)!).ToBgra32(),
      Is.Not.EqualTo(FileFormat.Mcraw.McrawRendering.ForDisplay(second).ToBgra32()));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mcraw"));
    var remux = VideoService.Convert(file, VideoFormat.Mcraw, null, copy, false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(copy.FullName)).Select(p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("MJPG"), avi, false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoService.Open(avi)!.FrameCount, Is.EqualTo(2));
  }

  [Test]
  public void InterspectiveOpensStepsRemuxesAndConvertsInViewer() {
    using var scratch = new ScratchFolder("video-interspective");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "guilty", Width = 320, Height = 200, BitsPerPixel = 8,
    };

    static byte[] Intra(byte red) {
      using var picture = new MemoryStream();
      picture.Write([0x40, 0x01, 0xc8, 0x00]);
      // A valid first picture larger than the normal 4096-byte registry probe.
      var literals = new byte[5000];
      literals.AsSpan().Fill(3);
      picture.Write(literals);
      for (var left = 64000 - literals.Length; left > 0;) {
        var count = Math.Min(63, left);
        picture.WriteByte((byte)(0xc0 | count));
        picture.WriteByte(3);
        left -= count;
      }
      picture.WriteByte(0x0c);
      var palette = new byte[768];
      palette[9] = red;
      picture.Write(palette);
      return picture.ToArray();
    }

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "GBG_F04.DAT"));
    var clip = VideoFormatRegistry.Mux(VideoFormat.Interspective, [stream], [
      new CodedPacket(0, Intra(17), IsKeyFrame: true),
      new CodedPacket(0, new byte[] { 1, 2, 4 }),
      new CodedPacket(0, Intra(41), IsKeyFrame: true),
    ]);
    File.WriteAllBytes(source.FullName, clip);
    source.Refresh();
    var foreign = new FileInfo(Path.Combine(scratch.Directory.FullName, "unrelated.dat"));
    File.WriteAllText(foreign.FullName, "Not an Interspective cutscene.");
    foreign.Refresh();

    Assert.That(VideoFormatRegistry.Detect(source), Is.EqualTo(VideoFormat.Interspective));
    Assert.That(FolderModel.IsReadable(source), Is.True);
    Assert.That(FolderModel.IsReadable(foreign), Is.False);
    var video = VideoService.Open(source);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.Frame(2)!.ToRgb24()[0], Is.EqualTo(41));
    Assert.That(video.Frame(0)!.ToRgb24()[0], Is.EqualTo(17));
    Assert.That(video.Frame(1)!.ToRgb24()[0], Is.EqualTo(0));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.dat"));
    var remux = VideoService.Convert(source, VideoFormat.Interspective, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(clip));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));
  }

  [Test]
  public void LfdFilmOpensStepsAndTranscodesThroughItsCodec() {
    using var scratch = new ScratchFolder("video-lfd-preview");
    // A two-tick scene with one palette and a moving one-pixel sprite.
    byte[] film = [
      4, 0, 2, 0, 2, 0,
      68, 69, 76, 84, 97, 99, 116, 111, 114, 0, 0, 0, 56, 0, 0, 0, 3, 0, 5, 0, 34, 0,
      6, 0, 3, 0, 0, 0, 6, 0, 13, 0, 1, 0, 6, 0, 3, 0, 1, 0,
      12, 0, 4, 0, 1, 0, 0, 0, 0, 0, 0, 0, 4, 0, 2, 0,
      80, 76, 84, 84, 99, 111, 108, 111, 114, 115, 0, 0, 38, 0, 0, 0, 4, 0, 3, 0, 16, 0,
      6, 0, 3, 0, 0, 0, 6, 0, 15, 0, 0, 0, 4, 0, 2, 0,
    ];
    byte[] delt = [0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 1, 0, 0];
    byte[] palette = [1, 1, 255, 0, 0, 0];
    static byte[] Header(string type, string name, int length) {
      var header = new byte[16];
      System.Text.Encoding.ASCII.GetBytes(type).CopyTo(header, 0);
      System.Text.Encoding.ASCII.GetBytes(name).CopyTo(header, 4);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), length);
      return header;
    }
    var entries = new[] { (Header("FILM", "scene", film.Length), film),
      (Header("DELT", "actor", delt.Length), delt), (Header("PLTT", "colors", palette.Length), palette) };
    using var archive = new MemoryStream();
    archive.Write(Header("RMAP", "resource", 48));
    foreach (var (header, _) in entries)
      archive.Write(header);
    foreach (var (header, data) in entries) {
      archive.Write(header);
      archive.Write(data);
    }
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "scene.lfd"));
    File.WriteAllBytes(source.FullName, archive.ToArray());
    var document = VideoService.Open(source);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(2));
    Assert.That(document.FramesPerSecond, Is.EqualTo(10));
    Assert.That(document.Frame(1)!.PixelData[1], Is.EqualTo(1));
    Assert.That(document.Frame(0)!.PixelData[0], Is.EqualTo(1));
    Assert.That(document.CodecName, Does.Contain("Landru FILM"));
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "scene.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(avi), Is.EqualTo(document.AllFrames().Select(f => f.ToRgb24()).ToList()));
    Assert.That(VideoService.WritableContainers.Select(c => c.Format), Does.Not.Contain(VideoFormat.Lfd));
  }

  [Test]
  public void AVideoOpensWithOneFramePerPictureAndItsOwnFrameRate() {
    using var scratch = new ScratchFolder("video-open");
    var (file, pictures) = _Film(scratch.Directory, "clip.avi");

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
      Assert.That(video.FramesPerSecond, Is.EqualTo(10).Within(0.001));
      Assert.That(video.CodecName, Does.Contain("Zip Motion Blocks"));
      Assert.That(PageService.PageCount(file, null), Is.EqualTo(_FRAMES));
      for (var i = 0; i < _FRAMES; ++i)
        Assert.That(PageService.LoadPage(file, null, i)!.ToRgb24(), Is.EqualTo(pictures[i].ToRgb24()), $"frame {i}");
    });
  }

  [Test]
  public void SgiMovieRawVideoOpensStepsAndConvertsLosslessly() {
    using var scratch = new ScratchFolder("video-mv");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var movie = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mv"));
    var converted = VideoService.Convert(source, VideoFormat.Mv, CodecTag.FromCharacters("ABGR"), movie, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(movie.FullName)), Is.EqualTo(VideoFormat.Mv));
    var opened = VideoService.Open(movie);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(opened.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(pictures[^1].ToRgb24()));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var roundTrip = VideoService.Convert(movie, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false);
    Assert.That(roundTrip.Succeeded, Is.True, roundTrip.Message);
    Assert.That(_Frames(target), Is.EqualTo(pictures.Select(p => p.ToRgb24()).ToList()));
  }

  [Test]
  public void SteppingBackRestartsAtAKeyFrameAndGivesTheSamePictures() {
    using var scratch = new ScratchFolder("video-seek");
    var (file, pictures) = _Film(scratch.Directory, "clip.avi");
    var video = VideoService.Open(file)!;

    // Forward to the end, then back to the start and into the middle.
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(pictures[^1].ToRgb24()));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));
    Assert.That(video.Frame(3)!.ToRgb24(), Is.EqualTo(pictures[3].ToRgb24()));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(pictures[2].ToRgb24()));
    Assert.That(video.Frame(_FRAMES), Is.Null);
  }

  [TestCase(VideoFormat.MpegProgramStream, ".mpg")]
  [TestCase(VideoFormat.Wtv, ".wtv")]
  public void SteppingBackwardThroughAnMpeg2GroupWithBPicturesGivesEveryPicture(VideoFormat container, string extension) {
    using var scratch = new ScratchFolder("video-mpeg2-backward");
    const int frames = 16;

    // MPEG-2 is lossy, so the pictures to compare against are the ones a decoder reads back from
    // the written file, not the ones that went in. Sixteen frames span two key pictures with the
    // bidirectional pictures between them, so a backward step restarts mid-stream, not only at 0.
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("MPG2"),
      Handler = CodecTag.FromCharacters("MPG2"),
      Width = 32,
      Height = 16,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 16, (byte)(i * 4), (byte)(200 - i * 3), (byte)(i * 2)), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());

    Assert.Multiple(() => {
      Assert.That(packets, Has.Count.EqualTo(frames));
      Assert.That(packets.Count(static p => p.IsKeyFrame), Is.GreaterThan(1),
        "a clip with one key frame would only ever restart at the beginning, testing nothing of the middle");
    });

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip" + extension));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(container, [encoder.DescribeStream()], packets));

    var expected = _Frames(file);
    Assert.That(expected, Has.Count.EqualTo(frames));

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(frames));

    for (var i = 0; i < frames; ++i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]), $"forward, frame {i}");

    // Back one picture at a time from the end: every step back restarts at the nearest key frame
    // and re-decodes the references a bidirectional picture predicts from, and the picture that
    // comes back must be the picture that went out.
    for (var i = frames - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]), $"backward, frame {i}");
  }

  [Test]
  public void TiVoTyOpensStepsAndConvertsButIsNotOfferedAsAnOutput() {
    using var scratch = new ScratchFolder("video-ty");
    const int chunkSize = 128 * 1024;
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32,
      Height = 16,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < _FRAMES; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 16, (byte)(i * 20), 128, 64), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    Assert.That(packets, Has.Count.EqualTo(_FRAMES));

    var master = new byte[chunkSize];
    BinaryPrimitives.WriteUInt32BigEndian(master, 0xF5467ABD);
    BinaryPrimitives.WriteUInt32BigEndian(master.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt32BigEndian(master.AsSpan(8), chunkSize);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ty"));
    using (var output = File.Create(file.FullName)) {
      output.Write(master);
      foreach (var packet in packets) {
        var chunk = new byte[chunkSize];
        chunk[0] = 1;
        var length = packet.Data.Length;
        Assert.That(length, Is.LessThanOrEqualTo(chunkSize - 20));
        chunk[4] = (byte)(length >> 12);
        chunk[5] = (byte)(length >> 4);
        chunk[6] = (byte)((length << 4) | (packet.IsKeyFrame ? 8 : 10));
        chunk[7] = 0xE0;
        packet.Data.Span.CopyTo(chunk.AsSpan(20));
        output.Write(chunk);
      }
    }

    var expected = _Frames(file);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(opened.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(VideoService.WritableContainers.Select(static c => c.Format), Does.Not.Contain(VideoFormat.Ty));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }

  [Test]
  public void XingIntraVideoOpensSeeksRemuxesAndConvertsInBothDirections() {
    using var scratch = new ScratchFolder("video-xmpg");
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.avi"));
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("ZMBV"),
      Width = 32,
      Height = 16,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      var grey = (byte)(48 + i * 80);
      Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(32, 16, grey, grey, grey), i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));

    var xmpg = new FileInfo(Path.Combine(scratch.Directory.FullName, "xing.avi"));
    var encoded = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("XMPG"), xmpg, overwrite: false);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);
    var expected = _Frames(xmpg);
    Assert.That(expected, Has.Count.EqualTo(3));

    var video = VideoService.Open(xmpg);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("Xing MPEG I-frame video (XMPG)"));
    Assert.That(video.FrameCount, Is.EqualTo(3));
    for (var i = 2; i >= 0; --i) {
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));
      Assert.That(expected[i].All(value => Math.Abs(value - (48 + i * 80)) <= 4), Is.True);
    }

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "xing.mkv"));
    var remux = VideoService.Convert(xmpg, VideoFormat.Matroska, codec: null, remuxed, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(expected));

    var lossless = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    var converted = VideoService.Convert(xmpg, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), lossless, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(lossless), Is.EqualTo(expected));
  }

  [Test]
  public void MythTvNuvOpensStepsSavesAndConvertsMpeg4Pictures() {
    using var scratch = new ScratchFolder("video-nuv");
    var codec = CodecTag.FromCharacters("mp4v");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = codec, Width = 32, Height = 16,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 16, (byte)(100 + i * 40), 30, 90), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.nuv"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Nuv, [encoder.DescribeStream()], packets));
    var expected = _Frames(source);
    Assert.That(expected, Has.Count.EqualTo(2));
    var document = VideoService.Open(source);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.nuv"));
    var save = VideoService.Convert(source, VideoFormat.Nuv, null, saved, overwrite: false);
    Assert.That(save.Succeeded, Is.True, save.Message);
    Assert.That(_Frames(saved), Is.EqualTo(expected));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var convert = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }

  [Test]
  public void DvrMsNativeVideo_OpensStepsAndRemuxes() {
    using var scratch = new ScratchFolder("video-dvr-ms");
    const int frames = 6;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 16, (byte)(i * 12), 100, 50), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.dvr-ms"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.DvrMs, [stream], packets,
      new VideoMetadata { Title = "Recording", TextEntries = [new("WM/MediaStationName", "Station")] }));

    var expected = _Frames(file);
    Assert.That(expected, Has.Count.EqualTo(frames));
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.Frame(frames - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var output = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.dvr-ms"));
    var result = VideoService.Convert(file, VideoFormat.DvrMs, null, output, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.Multiple(() => {
      Assert.That(_Frames(output), Is.EqualTo(expected));
      Assert.That(VideoFormatRegistry.ReadMetadata(output).Title, Is.EqualTo("Recording"));
    });

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, null, avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void TheFolderListsAVideoByItsBytesEvenUnderAForeignName() {
    using var scratch = new ScratchFolder("video-list");
    _Film(scratch.Directory, "clip.avi");
    var (renamed, _) = _Film(scratch.Directory, "clip-renamed.qqqvid");
    File.WriteAllText(Path.Combine(scratch.Directory.FullName, "notes.qqqvid"), "not a video at all");

    var model = new FolderModel();
    model.Open(scratch.Directory);
    var names = model.Files.Select(static f => f.Name).ToList();
    Assert.Multiple(() => {
      Assert.That(names, Does.Contain("clip.avi"));
      Assert.That(names, Does.Contain(renamed.Name));
      Assert.That(names, Does.Not.Contain("notes.qqqvid"));
    });
  }

  [Test]
  public void MultipartJpegOpensStepsAndRemuxes() {
    using var scratch = new ScratchFolder("mpjpeg");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
      Width = _WIDTH, Height = _HEIGHT, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(_WIDTH, _HEIGHT, (byte)(i * 40), 100, 50), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    Assert.That(packets, Has.Count.EqualTo(3));
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.mjpg"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.MpJpeg, [encoder.DescribeStream()], packets));
    var video = VideoService.Open(new FileInfo(source.FullName));
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(_Frames(source)[2]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(_Frames(source)[0]));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var toAvi = VideoService.Convert(source, VideoFormat.Avi, codec: null, avi, overwrite: false);
    Assert.That(toAvi.Succeeded, Is.True, toAvi.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(source)));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mpjpeg"));
    var result = VideoService.Convert(avi, VideoFormat.MpJpeg, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(target.FullName)).Select(p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(p => p.Data.ToArray())));
  }

  [Test]
  public void LvfRecordingOpensStepsAndConvertsOutButCannotBeWritten() {
    using var scratch = new ScratchFolder("video-lvf");
    var (avi, pictures) = _Film(scratch.Directory, "source.avi");
    var packets = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(avi.FullName)).ToArray();

    // Construct the documented LVFF layout around packets from the existing lossless encoder.
    // This is a reader fixture, not a recorder-compatible muxer.
    using var recording = new MemoryStream();
    using var writer = new BinaryWriter(recording);
    writer.Write("LVFF"u8);
    recording.Position = 16;
    writer.Write(1u);
    recording.Position = 1032;
    writer.Write("00fm"u8);
    writer.Write(20u);
    writer.Write(0u);
    writer.Write((uint)_WIDTH);
    writer.Write((uint)_HEIGHT);
    writer.Write(0u);
    writer.Write("ZMBV"u8);
    recording.SetLength(2056);
    recording.Position = 2056;
    for (var i = 0; i < packets.Length; ++i) {
      var packet = packets[i];
      writer.Write("00dc"u8);
      writer.Write((uint)packet.Data.Length + 8);
      writer.Write((uint)i * 100);
      writer.Write(packet.IsKeyFrame ? 0x1000u : 0u);
      writer.Write(packet.Data.Span);
    }

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "recording.lvf"));
    File.WriteAllBytes(source.FullName, recording.ToArray());
    Assert.That(VideoFormatRegistry.Detect(source), Is.EqualTo(VideoFormat.Lvf));
    var video = VideoService.Open(source);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(pictures[^1].ToRgb24()));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(pictures.Select(p => p.ToRgb24()).ToList()));
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(target.FullName)).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));

    var refused = new FileInfo(Path.Combine(scratch.Directory.FullName, "refused.lvf"));
    var refusal = VideoService.Convert(source, VideoFormat.Lvf, null, refused, overwrite: false);
    Assert.That(refusal.Succeeded, Is.False);
    Assert.That(refusal.Message, Does.Contain("Lvf"));
    Assert.That(File.Exists(refused.FullName), Is.False);
    Assert.That(VideoService.WritableContainers.Any(e => e.Format == VideoFormat.Lvf), Is.False);
  }

  [Test]
  public void XmvIsWrittenAsWmv2OpensStepsAndConvertsBackOut() {
    using var scratch = new ScratchFolder("video-xmv");
    var (avi, _) = _Film(scratch.Directory, "source.avi");

    // Any film becomes an XMV by encoding WMV2, the one video codec the format carries.
    var xmv = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.xmv"));
    var written = VideoService.Convert(avi, VideoFormat.Xmv, CodecTag.FromCharacters("WMV2"), xmv, overwrite: false);
    Assert.That(written.Succeeded, Is.True, written.Message);
    xmv.Refresh();
    Assert.That(VideoFormatRegistry.Detect(xmv), Is.EqualTo(VideoFormat.Xmv));
    Assert.That(VideoService.WritableContainers.Any(e => e.Format == VideoFormat.Xmv), Is.True);

    var video = VideoService.Open(xmv);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    var last = video.Frame(_FRAMES - 1)!.ToRgb24();
    Assert.That(video.Frame(0), Is.Not.Null);

    // Out again into a container that keeps WMV2 as it is: the same pictures.
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.mkv"));
    var converted = VideoService.Convert(xmv, VideoFormat.Matroska, null, back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(back)[^1], Is.EqualTo(last));
  }

  [Test]
  public void ChangingOnlyTheContainerCopiesThePacketsUnchanged() {
    using var scratch = new ScratchFolder("video-remux");
    var (file, _) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "out", "clip.mkv"));

    var result = VideoService.Convert(file, VideoFormat.Matroska, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var before = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(file.FullName)).Select(static p => p.Data.ToArray()).ToList();
    var after = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(target.FullName)).Select(static p => p.Data.ToArray()).ToList();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(target.FullName)), Is.EqualTo(VideoFormat.Matroska));
      Assert.That(after, Is.EqualTo(before));
      Assert.That(_Frames(target), Is.EqualTo(_Frames(file)));
    });
  }

  [Test]
  public void KuxOpensStepsAndRemuxesButCannotBeWritten() {
    using var scratch = new ScratchFolder("video-kux");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var flv = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.flv"));
    var made = VideoService.Convert(source, VideoFormat.Flv, CodecTag.FromCharacters("FSV1"), flv, overwrite: false);
    Assert.That(made.Succeeded, Is.True, made.Message);

    const int flvOffset = 0xE40000;
    var embedded = File.ReadAllBytes(flv.FullName);
    var bytes = new byte[flvOffset + embedded.Length];
    "KDK\0\0"u8.CopyTo(bytes);
    embedded.CopyTo(bytes, flvOffset);
    var offset = BinaryPrimitives.ReadUInt32BigEndian(embedded.AsSpan(5, 4));
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(flvOffset + 5, 4), offset + flvOffset);
    var kux = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.kux"));
    File.WriteAllBytes(kux.FullName, bytes);

    var expected = _Frames(flv);
    var video = VideoService.Open(kux);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(expected.Count));
    Assert.That(video.Frame(expected.Count - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Kux));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "remux.flv"));
    var converted = VideoService.Convert(kux, VideoFormat.Flv, codec: null, target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(target.FullName)).Select(p => p.Data.ToArray()).ToArray(),
      Is.EqualTo(VideoFormatRegistry.ReadPackets(bytes).Select(p => p.Data.ToArray()).ToArray()));
  }

  [Test]
  public void Ipj2TranscodeAndMatroskaRemuxPreserveEveryFrame() {
    using var scratch = new ScratchFolder("video-ipj2");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "ipj2.avi"));
    var mkv = new FileInfo(Path.Combine(scratch.Directory.FullName, "ipj2.mkv"));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var encoded = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("IPJ2"), avi, overwrite: false);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);
    var remuxed = VideoService.Convert(avi, VideoFormat.Matroska, null, mkv, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    var transcoded = VideoService.Convert(mkv, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), back, overwrite: false);
    Assert.That(transcoded.Succeeded, Is.True, transcoded.Message);
    var expected = pictures.Select(static p => p.ToRgb24()).ToList();
    Assert.That(_Frames(avi), Is.EqualTo(expected));
    Assert.That(_Frames(mkv), Is.EqualTo(expected));
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  [Test]
  public void RealVideo2SavesOpensStepsAndConvertsBack() {
    using var scratch = new ScratchFolder("video-rv20");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var film = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.rm"));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var saved = VideoService.Convert(source, VideoFormat.RealMedia, CodecTag.FromCharacters("RV20"), film, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var converted = VideoService.Convert(film, VideoFormat.Avi, CodecTag.FromCharacters("I420"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);

    // RealVideo 2 is lossy: what the film decodes to is what has to come back.
    var expected = _Frames(film);
    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  /// <summary>A JPEG XS film opens, steps, is copied into another container and converts to another codec; there is no way back, for nothing here codes JPEG XS.</summary>
  [Test]
  public void JpegXsOpensStepsAndIsCopiedAndConverted() {
    using var scratch = new ScratchFolder("video-jpegxs");
    var film = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "svt-444-8.jxs"));
    var picture = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "iso-main422-10.jxsc"));
    var temporal = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tdc-lossless-8.jxs"));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.ts"));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.avi"));

    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(5));
    var expected = _Frames(film);
    Assert.That(video.Frame(4)!.ToRgb24(), Is.EqualTo(expected[4]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(VideoService.Open(picture), Is.Null, "one codestream is a picture");

    // The window asks the image formats first, and they leave a film to the video formats.
    var shown = PictureLoader.Decode(film);
    Assert.That((shown.PageCount, shown.Video != null, shown.Entry == null), Is.EqualTo((5, true, true)));
    Assert.That(PictureLoader.Decode(picture).PageCount, Is.EqualTo(1));

    // Its codestreams go into a transport stream as they are, and one with RGB pictures and temporal coding becomes ZMBV.
    var saved = VideoService.Convert(film, VideoFormat.TransportStream, null, copy, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    Assert.That(_Frames(copy), Is.EqualTo(expected));
    var converted = VideoService.Convert(temporal, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(temporal)));
  }

  [Test]
  public void MotionJpeg2000SavesOpensStepsAndConvertsBack() {
    using var scratch = new ScratchFolder("video-mj2");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var mj2 = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.mj2"));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var saved = VideoService.Convert(source, VideoFormat.Mj2, CodecTag.FromCharacters("mjp2"), mj2, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var converted = VideoService.Convert(mj2, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);

    var expected = pictures.Select(static p => p.ToRgb24()).ToList();
    var video = VideoService.Open(mj2);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(_Frames(mj2), Is.EqualTo(expected));
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  /// <summary>A film of Nintendo's saved, opened, stepped through, and converted from one container to the other and back to an AVI.</summary>
  [TestCase(VideoFormat.Thp, ".thp", VideoFormat.Mth, ".mth")]
  [TestCase(VideoFormat.Mth, ".mth", VideoFormat.Thp, ".thp")]
  public void NintendoFilmsSaveOpenStepAndConvertBack(VideoFormat format, string extension, VideoFormat other, string otherExtension) {
    using var scratch = new ScratchFolder("video-thp");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var film = new FileInfo(Path.Combine(scratch.Directory.FullName, "film" + extension));
    var moved = new FileInfo(Path.Combine(scratch.Directory.FullName, "moved" + otherExtension));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var saved = VideoService.Convert(source, format, CodecTag.FromCharacters("THP "), film, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var remuxed = VideoService.Convert(film, other, null, moved, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    var converted = VideoService.Convert(moved, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);

    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    var shown = _Frames(film);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(shown[^1]));
    Assert.That(_Frames(moved), Is.EqualTo(shown));
    Assert.That(_Frames(back), Is.EqualTo(shown));
    for (var i = 0; i < _FRAMES; ++i) {
      var expected = pictures[i].ToRgb24();
      Assert.That(shown[i].Zip(expected, static (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(6), $"picture {i}");
    }
  }

  /// <summary>A film saved as YOP, opened, stepped through, copied unchanged, and converted back.</summary>
  [Test]
  public void PsygnosisFilmsSaveOpenStepAndConvertBack() {
    using var scratch = new ScratchFolder("video-yop");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var film = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.yop"));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.yop"));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var saved = VideoService.Convert(source, VideoFormat.Yop, CodecTag.FromCharacters("YOPV"), film, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var remuxed = VideoService.Convert(film, VideoFormat.Yop, null, copy, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(film.FullName)));
    var converted = VideoService.Convert(film, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);

    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.EffectiveFrameRate.ToDouble(), Is.EqualTo(VideoService.Open(source)!.EffectiveFrameRate.ToDouble()).Within(1e-9));
    var shown = _Frames(film);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(shown[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(shown[0]));
    Assert.That(_Frames(back), Is.EqualTo(shown));
    for (var i = 0; i < _FRAMES; ++i) {
      var expected = pictures[i].ToRgb24();
      Assert.That(shown[i].Zip(expected, static (a, b) => Math.Abs(a - b)).Average(), Is.LessThanOrEqualTo(4), $"picture {i}");
    }
  }

  /// <summary>A PlayStation film saved, opened, stepped through and converted back, on disc sectors and in EA's chunks.</summary>
  [TestCase(VideoFormat.Str, ".str", 10)]
  [TestCase(VideoFormat.Ea, ".dct", 15)]
  public void PlayStationFilmsSaveOpenStepAndConvertBack(VideoFormat format, string extension, int framesPerSecond) {
    using var scratch = new ScratchFolder("video-mdec");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var film = new FileInfo(Path.Combine(scratch.Directory.FullName, "film" + extension));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var saved = VideoService.Convert(source, format, CodecTag.FromCharacters("MDEC"), film, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var converted = VideoService.Convert(film, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);

    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.EffectiveFrameRate, Is.EqualTo(new Rational(framesPerSecond, 1)));
    var shown = _Frames(film);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(shown[^1]));
    Assert.That(_Frames(back), Is.EqualTo(shown));
    for (var i = 0; i < _FRAMES; ++i) {
      var expected = pictures[i].ToRgb24();
      Assert.That(shown[i].Zip(expected, static (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(4), $"picture {i}");
    }
  }

  /// <summary>A VC-2 version 3 film, whose pictures come in fragments, has as many frames as pictures.</summary>
  [Test]
  public void FragmentedVc2OpensStepsAndConverts() {
    using var scratch = new ScratchFolder("video-vc2");
    var encoder = DiracVideoEncoder.Create(
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("drac"), TimeBase = new Rational(1, 10), FrameRate = new Rational(10, 1) },
      new() { SlicesPerFragment = 1, HorizontalDepth = 1 });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < _FRAMES; ++i) {
      Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(64, 48, (byte)(48 + i * 24), 100, 160), i, out var packet), Is.True);
      packets.Add(packet);
    }

    var film = new FileInfo(Path.Combine(scratch.Directory.FullName, "film.vc2"));
    File.WriteAllBytes(film.FullName, VideoFormatRegistry.Mux(VideoFormat.DiracVideo, [encoder.DescribeStream()], packets));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.avi"));
    var again = new FileInfo(Path.Combine(scratch.Directory.FullName, "again.drc"));
    var converted = VideoService.Convert(film, VideoFormat.Avi, CodecTag.FromCharacters("I420"), saved, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var back = VideoService.Convert(saved, VideoFormat.DiracVideo, CodecTag.FromCharacters("drac"), again, overwrite: false);
    Assert.That(back.Succeeded, Is.True, back.Message);

    var video = VideoService.Open(film);
    Assert.That(video, Is.Not.Null);
    var frames = _Frames(film);
    Assert.That(frames, Has.Count.EqualTo(_FRAMES));
    Assert.That(frames.Select(static f => f[2]).Distinct().Count(), Is.EqualTo(_FRAMES), "every picture has another blue");
    Assert.That(video!.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(frames[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(frames[0]));

    // I420 in an AVI states no colour matrix, so the samples are compared and not the RGB made of them.
    static List<byte[]> Samples(FileInfo file) => VideoFormatRegistry.DecodeFrames(file).Select(static f => f.Image.PixelData).ToList();
    var samples = Samples(film);
    Assert.That(Samples(saved), Is.EqualTo(samples));
    Assert.That(Samples(again), Is.EqualTo(samples));
  }

  [Test]
  public void Vp5TranscodesOpensStepsAndConvertsBack() {
    using var scratch = new ScratchFolder("video-vp5");
    var requested = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ZMBV"),
      Handler = CodecTag.FromCharacters("ZMBV"), Width = 32, Height = 32,
      TimeBase = new Rational(1, 10), FrameRate = new Rational(10, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < _FRAMES; ++i) {
      Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(32, 32, (byte)(48 + i * 24), 100, 160), i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.avi"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "vp5.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("VP50"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.CodecName, Does.Contain("On2 VP5"));
    var decoded = video.Frame(_FRAMES - 1)!.ToRgb24();
    Assert.That(video.Frame(0), Is.Not.Null);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(decoded));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var saved = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), back, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    Assert.That(_Frames(back), Is.EqualTo(_Frames(target)));
  }

  [TestCase("vp5-three-key-frames.avi", 25)]
  [TestCase("vp5-interlaced.avi", 10)]
  public void RealVp5ClipsOpenAndStep(string name, int count) {
    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Vp5", name));
    Assert.That(file.Exists, Is.True);
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(count));
    var last = video.Frame(count - 1)!.ToRgb24();
    Assert.That(video.Frame(0), Is.Not.Null);
    Assert.That(video.Frame(count - 1)!.ToRgb24(), Is.EqualTo(last));
  }

  [Test]
  public void LeadMcmpCanBeWrittenOpenedSteppedAndConverted() {
    using var scratch = new ScratchFolder("video-lead");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var lead = new FileInfo(Path.Combine(scratch.Directory.FullName, "lead.avi"));
    var tag = CodecTag.FromCharacters("LEAD");
    var encoded = VideoService.Convert(source, VideoFormat.Avi, tag, lead, overwrite: false);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);

    var stream = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(lead.FullName)).Single();
    Assert.That(stream.Codec, Is.EqualTo(tag));
    var expected = _Frames(lead);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));

    var video = VideoService.Open(lead);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("LEAD MCMP"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    // The source is flat per plane, so 4:2:0 subsampling loses no chroma information here.
    // ZMBV deliberately refuses YUV input rather than silently converting to RGB.
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "decoded.avi"));
    var decoded = VideoService.Convert(lead, VideoFormat.Avi, CodecTag.FromCharacters("I420"), target, overwrite: false);
    Assert.That(decoded.Succeeded, Is.True, decoded.Message);
    Assert.That(VideoFormatRegistry.ReadStreams(File.ReadAllBytes(target.FullName)).Single().Codec,
      Is.EqualTo(CodecTag.FromCharacters("I420")));
    var before = VideoFormatRegistry.DecodeFrames(lead).Select(static f => f.Image).ToList();
    var after = VideoFormatRegistry.DecodeFrames(target).Select(static f => f.Image).ToList();
    Assert.That(after, Has.Count.EqualTo(before.Count));
    for (var i = 0; i < before.Count; ++i) {
      Assert.That(after[i].Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(after[i].GetPlaneData(0).ToArray(), Is.EqualTo(before[i].GetPlaneData(0).ToArray()));
      for (var plane = 1; plane < 3; ++plane)
        Assert.That(after[i].GetPlaneData(plane).ToArray(), Is.All.EqualTo(before[i].GetPlaneData(plane)[0]));
    }
  }

  [Test]
  public void HdsManifestConvertsOpensAndStepsThroughFrames() {
    using var scratch = new ScratchFolder("video-hds");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var manifest = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.f4m"));
    var converted = VideoService.Convert(source, VideoFormat.Hds, CodecTag.FromCharacters("MJPG"), manifest, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(manifest.FullName)), Is.EqualTo(VideoFormat.Hds));

    var video = VideoService.Open(new FileInfo(manifest.FullName));
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    var first = video.Frame(0)!.ToRgb24();
    Assert.That(video.Frame(_FRAMES - 1), Is.Not.Null);
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(first));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var remuxed = VideoService.Convert(new FileInfo(manifest.FullName), VideoFormat.Avi, codec: null, target, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    Assert.That(_Frames(target), Is.EqualTo(_Frames(manifest)));
  }

  [Test]
  public void MagicLanternOpensSeeksAndRemuxesPackedBayer() {
    using var scratch = new ScratchFolder("video-mlv");
    var (file, _) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mlv"));
    var result = VideoService.Convert(file, VideoFormat.Mlv, CodecTag.FromCharacters("MLVR"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(new FileInfo(target.FullName));
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    var last = video.Frame(_FRAMES - 1)!;
    Assert.That(last.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(video.Frame(0)!.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(video.Frame(_FRAMES - 1)!.PixelData, Is.EqualTo(last.PixelData));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mlv"));
    result = VideoService.Convert(new FileInfo(target.FullName), VideoFormat.Mlv, codec: null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(copy.FullName)).Select(p => p.Data.ToArray()),
      Is.EqualTo(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(target.FullName)).Select(p => p.Data.ToArray())));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    // Explicit viewer transcoding develops the sensor mosaic before invoking a display codec.
    result = VideoService.Convert(new FileInfo(target.FullName), VideoFormat.Avi, CodecTag.None, back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(result.Message, Does.Contain("CFA developed"));
    var expected = VideoFormatRegistry.DecodeFrames(new FileInfo(target.FullName))
      .Select(f => ImageBridge.DevelopForDisplay(f.Image).ToRgb24()).ToList();
    Assert.That(_Frames(back), Is.EqualTo(expected));

    var first = video.Frame(0)!;
    var developed = ImageBridge.DevelopForDisplay(first);
    Assert.That(ImageBridge.ToArgb(first), Is.EqualTo(ImageBridge.ToArgb(developed)));
    Assert.That(ImageBridge.ToThumbnailArgb(first, 8), Is.EqualTo(ImageBridge.ToThumbnailArgb(developed, 8)));
    var png = new FileInfo(Path.Combine(scratch.Directory.FullName, "first.png"));
    var exported = ConversionService.Convert(new FileInfo(target.FullName), FormatRegistry.GetEntry(ImageFormat.Png)!, png, overwrite: false);
    Assert.That(exported.Succeeded, Is.True, exported.Message);
    Assert.That(FormatRegistry.Read(new FileInfo(png.FullName))!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(first.Format, Is.EqualTo(PixelFormat.Cfa16));
  }

  [Test]
  public void ChangingTheCodecReEncodesEveryFrame() {
    using var scratch = new ScratchFolder("video-transcode");
    var (file, pictures) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip-huffyuv.avi"));

    var result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var streams = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(target.FullName));
    Assert.Multiple(() => {
      Assert.That(streams.Single().Codec, Is.EqualTo(CodecTag.FromCharacters("HFYU")));
      Assert.That(_Frames(target), Is.EqualTo(pictures.Select(static p => p.ToRgb24()).ToList()));
    });
  }

  [TestCase("MVI1")]
  [TestCase("MVI2")]
  public void MotionPixelsAviCanBeOpenedSteppedAndConverted(string tag) {
    using var scratch = new ScratchFolder("video-motion-pixels");
    var (file, pictures) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "motion-pixels.avi"));
    var code = CodecTag.FromCharacters(tag);
    var result = VideoService.Convert(file, VideoFormat.Avi, code, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Does.Contain("Motion Pixels"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));

    var expected = pictures.Select(static picture => picture.ToRgb24()
      .Select(static sample => (byte)(((sample >> 3) << 3) | (sample >> 5))).ToArray()).ToList();
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]), $"frame {i}");

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "decoded.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  [Test]
  public void MidiVidVqCanBeConvertedOpenedSteppedAndSaved() {
    using var scratch = new ScratchFolder("video-mvdv");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "mvdv.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("MVDV"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var expected = _Frames(target);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));

    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("MidiVid VQ (MVDV)"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.avi"));
    var savedResult = VideoService.Convert(target, VideoFormat.Avi, codec: null, saved, overwrite: false);
    Assert.That(savedResult.Succeeded, Is.True, savedResult.Message);
    Assert.That(_Frames(saved), Is.EqualTo(expected));

    // BI_RGB accepts planar input and converts to packed RGB; ZMBV intentionally refuses YUV.
    var rgb = new FileInfo(Path.Combine(scratch.Directory.FullName, "rgb.avi"));
    var result = VideoService.Convert(saved, VideoFormat.Avi, CodecTag.None, rgb, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(rgb), Is.EqualTo(expected));
  }

  [Test]
  public void Mvc2OpensStepsAndConvertsInBothDirections() {
    using var scratch = new ScratchFolder("video-mvc2");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "mvc2.avi"));
    var tag = CodecTag.FromCharacters("mvc2");
    var converted = VideoService.Convert(source, VideoFormat.Avi, tag, target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("Silicon Graphics Motion Video Compressor 2"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));

    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(pictures[i].ToRgb24()), $"frame {i}");

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "mvc2.mkv"));
    var remux = VideoService.Convert(target, VideoFormat.Matroska, codec: null, remuxed, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(_Frames(target)));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var decoded = VideoService.Convert(remuxed, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), back, overwrite: false);
    Assert.That(decoded.Succeeded, Is.True, decoded.Message);
    Assert.That(_Frames(back), Is.EqualTo(pictures.Select(static p => p.ToRgb24()).ToList()));
  }

  [Test]
  public void PgvvCanBeSavedOpenedSteppedAndConvertedBackToLosslessVideo() {
    using var scratch = new ScratchFolder("video-pgvv");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "pgvv.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("PGVV"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var expected = _Frames(target);
    var video = VideoService.Open(target)!;
    Assert.That(video.CodecName, Does.Contain("Radius Studio"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    var restored = new FileInfo(Path.Combine(scratch.Directory.FullName, "restored.avi"));
    var converted = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), restored, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(restored), Is.EqualTo(expected));
  }

  [Test]
  public void MidiVid3CanBeSavedOpenedSteppedAndConverted() {
    using var scratch = new ScratchFolder("video-mv30");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "mv30.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("MV30"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var expected = _Frames(target);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Does.Contain("MidiVid 3.0"));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    // ZMBV deliberately refuses YUV-to-RGB conversion because it cannot preserve native samples.
    // Uncompressed BI_RGB explicitly permits the conversion; the displayed RGB frames must match.
    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.None, converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(converted), Is.EqualTo(expected));
  }

  [Test]
  public void Imm5CanBeSavedOpenedSteppedRemuxedAndConverted() {
    using var scratch = new ScratchFolder("video-imm5");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "imm5.avi"));
    var tag = CodecTag.FromCharacters("IMM5");

    var saved = VideoService.Convert(source, VideoFormat.Avi, tag, target, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("Infinity IMM5"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));

    var expected = _Frames(target);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(video.Frame(3)!.ToRgb24(), Is.EqualTo(expected[3]));

    var remux = new FileInfo(Path.Combine(scratch.Directory.FullName, "imm5.mkv"));
    var remuxed = VideoService.Convert(target, VideoFormat.Matroska, codec: null, remux, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    Assert.That(_Frames(remux), Is.EqualTo(expected));

    // IMM5 decodes to YUV 4:2:0; lossless RGB-only ZMBV must refuse that sample layout.
    var refused = new FileInfo(Path.Combine(scratch.Directory.FullName, "refused.avi"));
    var refusal = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), refused, overwrite: false);
    Assert.That(refusal.Succeeded, Is.False);
    Assert.That(refusal.Message, Does.Contain("without changing sample values"));
    Assert.That(File.Exists(refused.FullName), Is.False);

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.mp4"));
    var avc = CodecTag.FromCharacters("avc1");
    var conversion = VideoService.Convert(target, VideoFormat.Mp4, avc, converted, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(VideoFormatRegistry.ReadStreams(File.ReadAllBytes(converted.FullName)).Single().Codec, Is.EqualTo(avc));
    Assert.That(_Frames(converted), Has.Count.EqualTo(_FRAMES));
  }

  [Test]
  public void TrueMotion2RtCanBeSavedOpenedSteppedAndRemuxed() {
    using var scratch = new ScratchFolder("video-tr20");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var encoded = new FileInfo(Path.Combine(scratch.Directory.FullName, "tr20.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("TR20"), encoded, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var stream = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(encoded.FullName)).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("TR20")));
    var expected = _Frames(encoded);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    var video = VideoService.Open(encoded);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
    for (var i = _FRAMES - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var remuxed = new FileInfo(Path.Combine(scratch.Directory.FullName, "tr20.mkv"));
    var remux = VideoService.Convert(encoded, VideoFormat.Matroska, codec: null, remuxed, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(_Frames(remuxed), Is.EqualTo(expected));
  }

  [Test]
  public void ACodecWithoutAnEncoderIsRefusedByNameAndWritesNothing() {
    using var scratch = new ScratchFolder("video-refuse");
    var (file, _) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip-none.avi"));

    var result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZZZZ"), target, overwrite: false);
    target.Refresh();
    Assert.Multiple(() => {
      Assert.That(result.Succeeded, Is.False);
      Assert.That(result.Message, Is.Not.Empty);
      Assert.That(target.Exists, Is.False);
      Assert.That(File.Exists(target.FullName + ".partial"), Is.False);
    });
  }

  [Test]
  public void AnExistingFileIsKeptUnlessReplacingWasAskedFor() {
    using var scratch = new ScratchFolder("video-overwrite");
    var (file, _) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "taken.mkv"));
    File.WriteAllText(target.FullName, "keep me");

    Assert.That(VideoService.Convert(file, VideoFormat.Matroska, null, target, overwrite: false).Succeeded, Is.False);
    Assert.That(File.ReadAllText(target.FullName), Is.EqualTo("keep me"));
    Assert.That(VideoService.Convert(file, VideoFormat.Matroska, null, target, overwrite: true).Succeeded, Is.True);
  }

  [Test]
  public void ExtractingPagesWritesEveryFrameAsAPicture() {
    using var scratch = new ScratchFolder("video-extract");
    var (file, pictures) = _Film(scratch.Directory, "clip.avi");
    var png = FormatRegistry.GetEntry(ImageFormat.Png)!;
    var destination = scratch.Sub("frames");

    var results = PageService.ExtractPages(file, null, png, destination, overwrite: false);
    var written = destination.GetFiles("*.png").OrderBy(static f => f.Name).ToList();
    Assert.Multiple(() => {
      Assert.That(results.All(static r => r.Succeeded), Is.True);
      Assert.That(written, Has.Count.EqualTo(_FRAMES));
      for (var i = 0; i < _FRAMES; ++i)
        Assert.That(FormatRegistry.Read(written[i])!.ToRgb24(), Is.EqualTo(pictures[i].ToRgb24()), written[i].Name);
    });
  }

  [Test]
  public void ConvertingAVideoToAPictureWritesItsFirstFrame() {
    using var scratch = new ScratchFolder("video-to-picture");
    var (file, pictures) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "first.png"));

    var result = ConversionService.Convert(file, FormatRegistry.GetEntry(ImageFormat.Png)!, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(FormatRegistry.Read(new FileInfo(target.FullName))!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));
  }

  [Test]
  public void SunplusJpeg_ConvertOpenSeekAndConvertBack() {
    using var scratch = new ScratchFolder("video-sp5x");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "sp54.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("SP54"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.CodecName, Is.EqualTo("Sunplus JPEG (SP5X)"));
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    var expected = _Frames(target);
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    // Native YUV 4:2:0 cannot be sent to a lossless RGB-only encoder without changing samples.
    var refused = new FileInfo(Path.Combine(scratch.Directory.FullName, "refused.avi"));
    var lossless = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), refused, overwrite: false);
    Assert.That(lossless.Succeeded, Is.False);
    Assert.That(lossless.Message, Does.Contain("Yuv420P8"));
    Assert.That(File.Exists(refused.FullName), Is.False);

    // A lossy target permits the colour conversion. Compare the decoded flat-colour pictures,
    // allowing for a second JPEG quantisation and the colour conversion.
    var restored = new FileInfo(Path.Combine(scratch.Directory.FullName, "restored.avi"));
    var back = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("MJPG"), restored, overwrite: false);
    Assert.That(back.Succeeded, Is.True, back.Message);
    var actual = _Frames(restored);
    Assert.That(actual, Has.Count.EqualTo(expected.Count));
    for (var i = 0; i < expected.Count; ++i) {
      Assert.That(actual[i], Has.Length.EqualTo(expected[i].Length));
      Assert.That(actual[i].Zip(expected[i], static (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(12), $"frame {i}");
    }
  }

  [Test]
  public void EveryContainerTheConvertDialogOffersCanBeWritten() {
    Assert.That(VideoService.WritableContainers, Is.Not.Empty);
    Assert.That(VideoService.WritableContainers.All(static e => e.SupportsWrite), Is.True);
    var containerFormats = VideoService.WritableContainers.Select(static e => e.Format).ToList();
    var encoderNames = VideoService.Encoders.Select(static e => e.CodecName).ToList();
    Assert.Multiple(() => {
      Assert.That(encoderNames, Does.Contain("Duck TrueMotion 1"));
      Assert.That(encoderNames, Does.Contain("Eidos Escape 130"));
      Assert.That(encoderNames, Does.Contain("Sierra VMD Video"));
      Assert.That(encoderNames, Does.Contain("MS Screen 1"));
      Assert.That(encoderNames, Does.Contain("Bitpacked (RFC 4175 YUV 4:2:2)"));
      Assert.That(encoderNames, Does.Contain("Pinnacle TARGA CineWave YUV16"));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Smjpeg));
      Assert.That(containerFormats, Does.Contain(VideoFormat.SegaFilm));
      Assert.That(containerFormats, Does.Contain(VideoFormat.MtvVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.NcVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Pva));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Mxf));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Filmstrip));
      Assert.That(containerFormats, Does.Contain(VideoFormat.SerVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.CavsVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Avs2Video));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Avs3Video));
      Assert.That(containerFormats, Does.Contain(VideoFormat.EvcVideo));
      Assert.That(encoderNames, Does.Contain("Brute Force & Ignorance Video"));
      Assert.That(encoderNames, Does.Contain("Commodore CDXL Video"));
      Assert.That(encoderNames, Does.Contain("id Cinematic Video"));
      Assert.That(encoderNames, Does.Contain("TDSC"));
      Assert.That(containerFormats, Does.Contain(VideoFormat.H261Video));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Mpeg4Video));
      Assert.That(containerFormats, Does.Contain(VideoFormat.DvVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Vc1Rcv));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Vc1Video));
      Assert.That(containerFormats, Does.Contain(VideoFormat.DnxHdVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.DiracVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.Av1AnnexB));
      Assert.That(containerFormats, Does.Contain(VideoFormat.VvcVideo));
      Assert.That(containerFormats, Does.Contain(VideoFormat.ApvVideo));
    });
  }

  [Test]
  public void ConvertAndOpenSupportsNewlyAddedContainersAndEncoders() {
    using var scratch = new ScratchFolder("video-batch4");
    var (file, _) = _Film(scratch.Directory, "clip.avi");

    var mss1Target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip-mss1.avi"));
    var mss1Result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("MSS1"), mss1Target, overwrite: false);
    Assert.That(mss1Result.Succeeded, Is.True, mss1Result.Message);
    var openedMss1 = VideoService.Open(mss1Target);
    Assert.That(openedMss1, Is.Not.Null);
    Assert.That(openedMss1!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(openedMss1.CodecName, Is.EqualTo("MS Screen 1"));

    var mtvTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mtv"));
    var mtvResult = VideoService.Convert(file, VideoFormat.MtvVideo, CodecTag.None, mtvTarget, overwrite: false);
    Assert.That(mtvResult.Succeeded, Is.True, mtvResult.Message);
    var openedMtv = VideoService.Open(mtvTarget);
    Assert.That(openedMtv, Is.Not.Null);
    Assert.That(openedMtv!.FrameCount, Is.EqualTo(_FRAMES));

    var smjTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.smj"));
    var smjResult = VideoService.Convert(file, VideoFormat.Smjpeg, CodecTag.FromCharacters("MJPG"), smjTarget, overwrite: false);
    Assert.That(smjResult.Succeeded, Is.True, smjResult.Message);
    var openedSmj = VideoService.Open(smjTarget);
    Assert.That(openedSmj, Is.Not.Null);
    Assert.That(openedSmj!.FrameCount, Is.EqualTo(_FRAMES));

    var mxfTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mxf"));
    var mxfResult = VideoService.Convert(file, VideoFormat.Mxf, CodecTag.FromCharacters("UYVY"), mxfTarget, overwrite: false);
    Assert.That(mxfResult.Succeeded, Is.True, mxfResult.Message);
    var openedMxf = VideoService.Open(mxfTarget);
    Assert.That(openedMxf, Is.Not.Null);
    Assert.That(openedMxf!.FrameCount, Is.EqualTo(_FRAMES));
  }

  [Test]
  public void OpensAnAv1FilmAndConvertsIt() {
    using var scratch = new ScratchFolder("video-av1");
    var source = new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "inter.mp4"));

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(10));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mkv"));
    var converted = VideoService.Convert(source, VideoFormat.Matroska, CodecTag.FromCharacters("mp4v"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Has.Count.EqualTo(10));
  }

  [Test]
  public void OpensAnAv2FilmAndConvertsIt() {
    using var scratch = new ScratchFolder("video-av2");
    var source = new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "av2.webm"));

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(4));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mkv"));
    var converted = VideoService.Convert(source, VideoFormat.Matroska, CodecTag.FromCharacters("mp4v"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Has.Count.EqualTo(4));
  }

  [TestCase("h265-views.mp4", 5)]
  [TestCase("h265-scalable.hevc", 4)]
  public void PlaysAnH265FilmOfSeveralLayers(string name, int frames) {
    var opened = VideoService.Open(new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", name)));

    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(frames));
    for (var i = 0; i < frames; ++i)
      Assert.That(opened.Frame(i)!.Width, Is.EqualTo(128), $"frame {i}");
  }

  [Test]
  public void ConvertsAnH265FilmOfTwoViews() {
    using var scratch = new ScratchFolder("video-h265-views");
    var source = new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "h265-views.mp4"));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mkv"));

    var converted = VideoService.Convert(source, VideoFormat.Matroska, CodecTag.FromCharacters("mp4v"), target, overwrite: false);

    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Has.Count.EqualTo(5));
  }

  [Test]
  public void PlaysADolbyVisionFilm() {
    var source = new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "dolby-vision.mp4"));

    var opened = VideoService.Open(source);

    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(10));
    Assert.That(opened.Frame(0)!.Width, Is.EqualTo(1920));
  }

  [Test]
  public void OpensAnH266FilmAndConvertsIt() {
    using var scratch = new ScratchFolder("video-vvc");
    var source = new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "vvc.mp4"));

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(4));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mkv"));
    var converted = VideoService.Convert(source, VideoFormat.Matroska, CodecTag.FromCharacters("mp4v"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Has.Count.EqualTo(4));
  }

  [Test]
  public void SavesAnImfPackageAndOpensItsPlaylist() {
    using var scratch = new ScratchFolder("video-imf");
    var (source, pictures) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "CPL_clip.xml"));

    var converted = VideoService.Convert(source, VideoFormat.Imf, CodecTag.FromCharacters("mjp2"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(File.Exists(Path.Combine(scratch.Directory.FullName, "CPL_clip-image.mxf")), Is.True);

    var opened = VideoService.Open(target);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(_Frames(target), Is.EqualTo(pictures.Select(static p => p.ToRgb24())));
  }

  [Test]
  public void FilmstripSerAndNewEncoders_ConvertAndOpenEndToEndInViewer() {
    using var scratch = new ScratchFolder("video-batch3-viewer");
    var (source, pictures) = _Film(scratch.Directory, "src.avi");

    // Transcode AVI -> TDSC AVI and verify bit-exact round-trip through VideoService.Open.
    var tdscTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "out-tdsc.avi"));
    var tdscRes = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("TDSC"), tdscTarget, overwrite: false);
    Assert.That(tdscRes.Succeeded, Is.True, tdscRes.Message);
    var tdscVideo = VideoService.Open(tdscTarget);
    Assert.That(tdscVideo, Is.Not.Null);
    Assert.That(tdscVideo!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(tdscVideo.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));

    // Transcode AVI -> uncompressed Filmstrip (.flm) and SER (.ser) and re-open in VideoService.
    var flmTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "out.flm"));
    var flmRes = VideoService.Convert(source, VideoFormat.Filmstrip, CodecTag.None, flmTarget, overwrite: false);
    Assert.That(flmRes.Succeeded, Is.True, flmRes.Message);
    var flmVideo = VideoService.Open(flmTarget);
    Assert.That(flmVideo, Is.Not.Null);
    Assert.That(flmVideo!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(flmVideo.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));

    var serTarget = new FileInfo(Path.Combine(scratch.Directory.FullName, "out.ser"));
    var serRes = VideoService.Convert(source, VideoFormat.SerVideo, CodecTag.None, serTarget, overwrite: false);
    Assert.That(serRes.Succeeded, Is.True, serRes.Message);
    var serVideo = VideoService.Open(serTarget);
    Assert.That(serVideo, Is.Not.Null);
    Assert.That(serVideo!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(serVideo.Frame(0)!.ToRgb24(), Is.EqualTo(pictures[0].ToRgb24()));

    // Transcode AVI -> BFI, CDXL, and id Cinematic containers using their new encoders and re-open.
    foreach (var (fmt, tag, ext) in new[] {
      (VideoFormat.Bfi, "BFIV", ".bfi"),
      (VideoFormat.Cdxl, "CDXL", ".cdxl"),
      (VideoFormat.Idcin, "IDCV", ".cin"),
    }) {
      var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "out" + ext));
      var res = VideoService.Convert(source, fmt, CodecTag.FromCharacters(tag), target, overwrite: false);
      Assert.That(res.Succeeded, Is.True, $"{fmt}: {res.Message}");
      var opened = VideoService.Open(target);
      Assert.That(opened, Is.Not.Null, $"{fmt}: VideoService.Open returned null");
      Assert.That(opened!.FrameCount, Is.EqualTo(_FRAMES), $"{fmt}: frame count");
    }
  }

  [Test]
  public void PmpVideoCanBeConvertedOpenedSteppedAndSaved() {
    using var scratch = new ScratchFolder("video-pmp");
    var (source, _) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.pmp"));
    var converted = VideoService.Convert(source, VideoFormat.Pmp, CodecTag.FromCharacters("mp4v"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(target.FullName)), Is.EqualTo(VideoFormat.Pmp));
    var opened = VideoService.Open(target);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(opened.Frame(_FRAMES - 1), Is.Not.Null);
    Assert.That(opened.Frame(0), Is.Not.Null);

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.pmp"));
    var saved = VideoService.Convert(target, VideoFormat.Pmp, codec: null, copy, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(File.ReadAllBytes(target.FullName)));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var result = VideoService.Convert(target, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoService.Open(back)!.FrameCount, Is.EqualTo(_FRAMES));
  }

  [Test]
  public void ElementaryStreamContainersOpenStepAndConvertEndToEnd() {
    using var scratch = new ScratchFolder("video-elementary");
    var (sourceAvi, _) = _Film(scratch.Directory, "clip.avi");

    // Transcode AVI -> MPEG-4 Part 2 elementary stream (.m4v), open in VideoService, step frames, convert to VC-1 RCV (.rcv).
    var m4v = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.m4v"));
    var toM4v = VideoService.Convert(sourceAvi, VideoFormat.Mpeg4Video, CodecTag.FromCharacters("mp4v"), m4v, overwrite: false);
    Assert.That(toM4v.Succeeded, Is.True, toM4v.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(m4v.FullName)), Is.EqualTo(VideoFormat.Mpeg4Video));

    var openedM4v = VideoService.Open(m4v);
    Assert.That(openedM4v, Is.Not.Null);
    Assert.That(openedM4v!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(openedM4v.Frame(0), Is.Not.Null);
    Assert.That(openedM4v.Frame(_FRAMES - 1), Is.Not.Null);

    var rcv = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.rcv"));
    var toRcv = VideoService.Convert(m4v, VideoFormat.Vc1Rcv, CodecTag.FromCharacters("WMV3"), rcv, overwrite: false);
    Assert.That(toRcv.Succeeded, Is.True, toRcv.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(rcv.FullName)), Is.EqualTo(VideoFormat.Vc1Rcv));

    var openedRcv = VideoService.Open(rcv);
    Assert.That(openedRcv, Is.Not.Null);
    Assert.That(openedRcv!.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(openedRcv.Frame(0), Is.Not.Null);
  }

  /// <summary>
  /// H.261 and DV fix their picture sizes, so each gets a film of a size it can hold: QCIF for H.261,
  /// 625/50 for DV. Each is written from AVI, opened, stepped to its last picture, and remuxed back
  /// into AVI.
  /// </summary>
  [Test]
  [TestCase(VideoFormat.H261Video, "H261", "clip.h261", 176, 144)]
  [TestCase(VideoFormat.DvVideo, "dvsd", "clip.dv", 720, 576)]
  [TestCase(VideoFormat.Dpg, "MPG1", "clip.dpg", 256, 192)]
  public void FixedSizeElementaryStreamContainersOpenStepAndConvertEndToEnd(VideoFormat format, string fourcc, string name, int width, int height) {
    using var scratch = new ScratchFolder($"video-elementary-{format}");
    const int frames = 3;
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("ZMBV"),
      Handler = CodecTag.FromCharacters("ZMBV"),
      Width = width,
      Height = height,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(width, height, (byte)(i * 60), 128, (byte)(200 - i * 50)), i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var sourceAvi = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.avi"));
    File.WriteAllBytes(sourceAvi.FullName, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));

    var elementary = new FileInfo(Path.Combine(scratch.Directory.FullName, name));
    var written = VideoService.Convert(sourceAvi, format, CodecTag.FromCharacters(fourcc), elementary, overwrite: false);
    Assert.That(written.Succeeded, Is.True, written.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(elementary.FullName)), Is.EqualTo(format));

    var opened = VideoService.Open(elementary);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(frames));
    var last = opened.Frame(frames - 1);
    Assert.That(last, Is.Not.Null);
    Assert.That((last!.Width, last.Height), Is.EqualTo((width, height)));

    var backToAvi = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var remuxed = VideoService.Convert(elementary, VideoFormat.Avi, null, backToAvi, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    Assert.That(VideoService.Open(backToAvi)!.FrameCount, Is.EqualTo(frames));
  }

  [Test]
  [TestCase("M101", false)]
  [TestCase("VBLE", false)]
  [TestCase("MVHA", false)]
  [TestCase("SPV1", true)]
  [TestCase("CSCD", true)]
  [TestCase("MWSC", true)]
  [TestCase("WCMV", true)]
  [TestCase("RSCC", true)]
  [TestCase("tscc", true)]
  [TestCase("MSCC", true)]
  [TestCase("IPJ2", true)]
  public void ViewerTranscodesOpensAndStepsThroughNewlyAddedLosslessEncoders(string fourcc, bool rgbLossless) {
    using var scratch = new ScratchFolder($"video-transcode-{fourcc}");
    var (file, pictures) = _Film(scratch.Directory, "clip.avi");
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, $"clip-{fourcc}.avi"));
    var tag = CodecTag.FromCharacters(fourcc);

    var result = VideoService.Convert(file, VideoFormat.Avi, tag, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);

    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(video!.FrameCount, Is.EqualTo(_FRAMES));
      Assert.That(video.Frame(_FRAMES - 1), Is.Not.Null);
      Assert.That(video.Frame(0), Is.Not.Null);
      if (rgbLossless)
        for (var i = 0; i < _FRAMES; ++i)
          Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(pictures[i].ToRgb24()), $"{fourcc} frame {i}");
    });
  }

  [Test]
  [TestCase(VideoFormat.Hls, ".m3u8", "MPG2", VideoFormat.MpegProgramStream, ".mpg")]
  [TestCase(VideoFormat.Dash, ".mpd", "avc1", VideoFormat.Mp4, ".mp4")]
  public void StreamingManifestsOpenStepSaveAndConvert(VideoFormat manifest, string extension, string codec, VideoFormat sourceContainer, string sourceExtension) {
    using var scratch = new ScratchFolder($"video-{manifest}");

    // A codec the manifest's segments carry: MPEG-2 video in HLS's MPEG-TS, H.264 in DASH's fragmented MP4.
    var requested = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 60; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 16, (byte)(i * 4), (byte)(200 - i * 3), (byte)(i * 2)), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip" + sourceExtension));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(sourceContainer, [encoder.DescribeStream()], packets));

    // Save as the manifest: a playlist plus its segment files beside it.
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "out", "clip" + extension));
    var saved = VideoService.Convert(source, manifest, codec: null, target, overwrite: false);
    Assert.That(saved.Succeeded, Is.True, saved.Message);
    Assert.That(Directory.GetFiles(target.DirectoryName!).Length, Is.GreaterThan(1), "the segments are written beside the manifest");
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(target.FullName)), Is.EqualTo(manifest));

    // Load: it opens and steps through every picture forward, then back again. Every step back
    // restarts the decoder at the nearest key packet and re-decodes the references the picture it
    // lands on predicts from — the bidirectional pictures in particular, which a restart that
    // misplaces the key packet's own picture by a slot hands back the wrong ones.
    var video = VideoService.Open(target);
    Assert.That(video, Is.Not.Null);
    var expected = _Frames(source);
    Assert.That(video!.FrameCount, Is.EqualTo(expected.Count));
    for (var i = 0; i < expected.Count; ++i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]), $"forward, frame {i}");
    for (var i = expected.Count - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]), $"backward, frame {i}");

    // Convert back out: the packets survive the trip through the manifest unchanged.
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.mkv"));
    var converted = VideoService.Convert(target, VideoFormat.Matroska, codec: null, back, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(back.FullName)).Select(static p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
    Assert.That(_Frames(back), Is.EqualTo(expected));
  }

  [Test]
  public void AgmCanBeOpenedSteppedRemuxedAndConverted() {
    using var scratch = new ScratchFolder("video-agm");
    var (source, pictures) = _Film(scratch.Directory, "source.avi");
    var agm = new FileInfo(Path.Combine(scratch.Directory.FullName, "agm.avi"));
    var result = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("AGM4"), agm, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    var video = VideoService.Open(agm)!;
    Assert.That(video.FrameCount, Is.EqualTo(pictures.Count));
    for (var i = pictures.Count - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(pictures[i].ToRgb24()));
    var mkv = new FileInfo(Path.Combine(scratch.Directory.FullName, "agm.mkv"));
    result = VideoService.Convert(agm, VideoFormat.Matroska, null, mkv, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(mkv), Is.EqualTo(pictures.Select(p => p.ToRgb24()).ToList()));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "huffyuv.avi"));
    result = VideoService.Convert(agm, VideoFormat.Avi, CodecTag.FromCharacters("HFYU"), target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(_Frames(target), Is.EqualTo(pictures.Select(p => p.ToRgb24()).ToList()));
  }

  [Test]
  public void Rt4RecoveryOpensStepsAndRemuxesTheRecoveredVideoButCannotSaveRt4() {
    using var scratch = new ScratchFolder("video-rt4-recovery");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var elementary = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.m4v"));
    Assert.That(VideoService.Convert(source, VideoFormat.Mpeg4Video, CodecTag.FromCharacters("mp4v"), elementary, overwrite: false).Succeeded, Is.True);
    var raw = File.ReadAllBytes(elementary.FullName);
    var wrapped = new FileInfo(Path.Combine(scratch.Directory.FullName, "recovery.rt4"));
    // Synthetic wrapper, not a native DVR fixture.
    File.WriteAllBytes(wrapped.FullName, [.. "synthetic opaque wrapper"u8, .. raw]);

    var expected = _Frames(elementary);
    var opened = VideoService.Open(wrapped);
    Assert.That(opened, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(opened!.Container.Format, Is.EqualTo(VideoFormat.Rt4));
      Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
      Assert.That(opened.Frame(expected.Count - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
      Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    });

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "recovered.m4v"));
    Assert.That(VideoService.Convert(wrapped, VideoFormat.Mpeg4Video, null, target, overwrite: false).Succeeded, Is.True);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(raw));
    var rejected = new FileInfo(Path.Combine(scratch.Directory.FullName, "unsupported.rt4"));
    Assert.That(VideoService.Convert(wrapped, VideoFormat.Rt4, null, rejected, overwrite: false).Succeeded, Is.False);
    Assert.That(File.Exists(rejected.FullName), Is.False);
  }


  [Test]
  public void EmblazeVideoOpensStepsAndTranscodesButIsNotWritable() {
    using var scratch = new ScratchFolder("video-emblaze");
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("H263"),
      Width = 176,
      Height = 144,
      FrameRate = new Rational(10, 1),
      TimeBase = new Rational(1, 10),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i) {
      if (encoder.TryEncode(ViewerTestPictures.Flat(176, 144, (byte)(i * 40), 128, 128), i, out var packet))
        packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    Assert.That(packets, Has.Count.EqualTo(2));

    var header = new byte[44];
    "GEO INTERACTIVE MEDIA GROUP\u001a"u8.CopyTo(header);
    header[28] = 2;
    header[33] = 10;
    header[35] = 2;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), (uint)packets.Max(p => p.Data.Length));
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ev2"));
    using (var output = file.Create()) {
      output.Write(header);
      using var writer = new BinaryWriter(output);
      foreach (var packet in packets) {
        writer.Write((uint)packet.Data.Length | (packet.IsKeyFrame ? 0x80000000u : 0));
        writer.Write(packet.Data.ToArray());
      }
    }

    var video = VideoService.Open(new FileInfo(file.FullName));
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.FramesPerSecond, Is.EqualTo(10).Within(0.001));
    Assert.That(video.Frame(1), Is.Not.Null);
    Assert.That(video.Frame(0), Is.Not.Null);
    Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Format == VideoFormat.Emblaze), Is.False);

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.avi"));
    var converted = VideoService.Convert(new FileInfo(file.FullName), VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoService.Open(new FileInfo(target.FullName))!.FrameCount, Is.EqualTo(2));
  }
  [Test]
  public void Mts2XescOpensSeeksAndRemuxes() {
    using var scratch = new ScratchFolder("mts2");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MTS2"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 4; ++i) {
      var pixels = new byte[32 * 16 * 3];
      Array.Fill(pixels, (byte)128);
      pixels[0] = (byte)(100 + 10 * i);
      var image = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Yuv444P8, PixelData = pixels, ColorInfo = RawImageColorInfo.Bt601Limited };
      expected.Add(image.ToRgb24());
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
    }

    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "screen.xesc"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Asf, [encoder.DescribeStream()], packets));
    var video = VideoService.Open(source);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(expected.Count));
    for (var i = expected.Count - 1; i >= 0; --i)
      Assert.That(video.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "screen.avi"));
    var converted = VideoService.Convert(source, VideoFormat.Avi, codec: null, target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(target), Is.EqualTo(expected));
  }
  [Test]
  public void Sdr2OpensAsH264ConvertsToAPictureAndRemuxesUnchanged() {
    using var scratch = new ScratchFolder("sdr2-viewer");
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("avc1"),
      Width = 16,
      Height = 16,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    if (encoder.TryEncode(ViewerTestPictures.Flat(16, 16, 30, 80, 120), 0, out var packet))
      packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var annexB = VideoFormatRegistry.Mux(VideoFormat.H264Video, [encoder.DescribeStream()], packets);
    var expected = VideoFormatRegistry.DecodeFrames(annexB).Single().Image.ToRgb24();

    // One SDR2 video record, built by hand rather than by the writer under test.
    var bytes = new byte[168 + 52 + annexB.Length];
    "SRA\u0001"u8.CopyTo(bytes);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 25);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(168), 0x1000);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(176), (uint)(52 + annexB.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(186), 1);
    annexB.CopyTo(bytes, 220);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.sdr2"));
    File.WriteAllBytes(file.FullName, bytes);

    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.Frame(0)!.ToRgb24(), Is.EqualTo(expected));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "first.png"));
    var converted = ConversionService.Convert(file, FormatRegistry.GetEntry(ImageFormat.Png)!, target, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    // Convert's overwrite check cached the destination's nonexistence before writing it.
    target.Refresh();
    Assert.That(target.Exists, Is.True);
    var picture = FormatRegistry.Read(target);
    Assert.That(picture, Is.Not.Null);
    Assert.That(picture!.ToRgb24(), Is.EqualTo(expected));
    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.sdr2"));
    var result = VideoService.Convert(file, VideoFormat.Sdr2, null, copy, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    copy.Refresh();
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(bytes));
  }

  [Test]
  public void SmvOpensSeeksRemuxesAndConvertsBackToAvi() {
    using var scratch = new ScratchFolder("video-smv");
    var (source, _) = _Film(scratch.Directory, "source.avi");
    var smv = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.smv"));
    var encoded = VideoService.Convert(source, VideoFormat.Smv, CodecTag.FromCharacters("SMVJ"), smv, overwrite: false);
    Assert.That(encoded.Succeeded, Is.True, encoded.Message);
    Assert.That(VideoFormatRegistry.Detect(new FileInfo(smv.FullName)), Is.EqualTo(VideoFormat.Smv));
    var expected = _Frames(smv);
    Assert.That(expected, Has.Count.EqualTo(_FRAMES));
    var video = VideoService.Open(smv)!;
    Assert.That(video, Is.Not.Null);
    Assert.That(video.FrameCount, Is.EqualTo(_FRAMES));
    Assert.That(video.Frame(_FRAMES - 1)!.ToRgb24(), Is.EqualTo(expected[^1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.smv"));
    var remuxed = VideoService.Convert(smv, VideoFormat.Smv, null, copy, overwrite: false);
    Assert.That(remuxed.Succeeded, Is.True, remuxed.Message);
    Assert.That(_Frames(copy), Is.EqualTo(expected));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.avi"));
    var converted = VideoService.Convert(smv, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(_Frames(avi), Is.EqualTo(expected));
  }

  [Test]
  public void PlaydateVideoIsRecognisedAndCanBeSavedAndConvertedWhenItsCodecIsRegistered() {
    using var scratch = new ScratchFolder("video-pdv");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("PDV "),
      Width = 16, Height = 8, BitsPerPixel = 1, FrameRate = new Rational(10, 1), TimeBase = new Rational(1, 10),
    };
    static byte[] Compress(byte packed) {
      using var output = new MemoryStream();
      using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        zlib.Write(Enumerable.Repeat(packed, 16).ToArray());
      return output.ToArray();
    }
    var packets = new CodedPacket[] {
      new(0, Compress(0x00), 0, 0, 1, true),
      new(0, Compress(0xFF), 1, 1, 1),
      new(0, Compress(0xFF), 2, 2, 1, true),
    };
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.pdv"));
    var data = VideoFormatRegistry.Mux(VideoFormat.Pdv, [stream], packets);
    File.WriteAllBytes(file.FullName, data);
    Assert.Multiple(() => {
      Assert.That(VideoService.Extensions, Does.Contain(".pdv"));
      Assert.That(VideoService.HasVideoHeader(data), Is.True);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Pdv));
    });

    if (!VideoFormatRegistry.CanDecode(stream))
      Assert.Inconclusive("PDV codec playback is tracked separately in #1346.");

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.All.EqualTo(255));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.All.EqualTo(0));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.All.EqualTo(255));
    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.pdv"));
    var save = VideoService.Convert(file, VideoFormat.Pdv, codec: null, saved, overwrite: false);
    Assert.That(save.Succeeded, Is.True, save.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(saved.FullName)).Select(p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(p => p.Data.ToArray())));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var convert = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    Assert.That(_Frames(avi), Is.EqualTo(_Frames(file)));
  }

  [Test]
  public void Iv8OpensAndStepsButIsNotAConversionTarget() {
    using var scratch = new ScratchFolder("iv8-open");
    const int size = 128;
    var pixels = new byte[size * size * 3];
    new Random(1443).NextBytes(pixels);
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mp4v"),
      Width = size, Height = size, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    });
    Assert.That(encoder.TryEncode(new RawImage {
      Width = size, Height = size, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 0, out var packet), Is.True);
    var payload = packet.Data.ToArray();
    Assert.That(payload.Length, Is.GreaterThan(940));
    using var bytes = new MemoryStream();
    for (var offset = 0; offset < payload.Length;) {
      var count = Math.Min(940, payload.Length - offset);
      var header = new byte[16];
      BinaryPrimitives.WriteUInt16BigEndian(header, 257);
      BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), (ushort)(count + 12));
      BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), offset + count == payload.Length ? (ushort)0x80E0 : (ushort)0x8060);
      bytes.Write(header);
      bytes.Write(payload, offset, count);
      offset += count;
    }

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.iv8"));
    File.WriteAllBytes(file.FullName, bytes.ToArray());
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Iv8));
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(1));
    Assert.That(video.Frame(0), Is.Not.Null);
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Iv8));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.m4v"));
    var result = VideoService.Convert(file, VideoFormat.Mpeg4Video, codec: null, converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    // The elementary-stream writer adds the required VOS/VO prefix to a bare VOL packet.
    Assert.That(File.ReadAllBytes(converted.FullName).AsSpan().EndsWith(payload), Is.True);
    Assert.That(VideoService.Open(converted)!.FrameCount, Is.EqualTo(1));
    var refused = VideoService.Convert(converted, VideoFormat.Iv8, codec: null,
      new FileInfo(Path.Combine(scratch.Directory.FullName, "unsupported.iv8")), overwrite: false);
    Assert.That(refused.Succeeded, Is.False);
    Assert.That(refused.Message, Does.Contain("Iv8"));
  }
}

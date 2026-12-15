using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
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

  [Test]
  public void SteppingBackwardThroughAnMpeg2GroupWithBPicturesGivesEveryPicture() {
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

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mpg"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.MpegProgramStream, [encoder.DescribeStream()], packets));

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
}

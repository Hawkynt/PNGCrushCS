using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs.H263.Tests;
using FileFormat.Emblaze;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Emblaze;

[TestFixture]
public sealed class EmblazeContainerTests {

  private static byte[] _File(bool audio) {
    var header = new byte[44];
    "GEO INTERACTIVE MEDIA GROUP\u001a"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), 2);
    header[32] = audio ? (byte)1 : (byte)0;
    header[33] = 12;
    header[34] = 50;
    header[35] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), 4096);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), 1024);
    return audio
      ? [..header, 3, 0, 0, 128, 1, 2, 3, 2, 0, 0, 0, 4, 5, 1, 0, 0, 0, 6, 1, 0, 0, 0, 7]
      : [..header, 3, 0, 0, 128, 1, 2, 3, 1, 0, 0, 0, 6];
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void HeaderAndPacketsAreExposedWithoutDecoding(bool audio) {
    var file = _File(audio);
    var container = EmblazeContainer.FromBytes(file);
    var streams = EmblazeContainer.Streams(container);
    var packets = EmblazeContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Emblaze));
      Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Format == VideoFormat.Emblaze), Is.False);
      Assert.That(streams.Count, Is.EqualTo(audio ? 2 : 1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("H263")));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(1250, 100)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(100, 1250)));
      Assert.That(VideoFormatRegistry.CreateDecoder(streams[0]), Is.Not.Null);
      Assert.That(container.VideoBufferSize, Is.EqualTo(4096));
      Assert.That(container.AudioBufferSize, Is.EqualTo(1024));
      Assert.That(container.Reserved, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(audio ? new[] { 0, 1, 0, 1 } : new[] { 0, 0 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      var video = EmblazeContainer.ReadPackets(container, 0).ToArray();
      Assert.That(video.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(video.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(video[1].Data.ToArray(), Is.EqualTo(new byte[] { 6 }));
      Assert.That(video[1].IsKeyFrame, Is.False);
      Assert.That(EmblazeContainer.ReadPackets(container, 2), Is.Empty);
      Assert.That(EmblazeContainer.Metadata(container).Streams.Count, Is.EqualTo(streams.Count));
      if (audio) {
        Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
        Assert.That(streams[1].CodecId, Is.EqualTo("GSM"));
        Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
        Assert.That(packets[1].PresentationTimestamp, Is.Null);
        Assert.That(EmblazeContainer.ReadPackets(container, 1).Count(), Is.EqualTo(2));
      }
    });
    Array.Clear(file, 0, 16);
    Assert.That(EmblazeContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Emblaze));
  }

  [Test]
  [Category("Unit")]
  public void InvalidHeaderIsRefused() {
    var file = _File(false);
    Assert.Throws<InvalidDataException>(() => EmblazeContainer.FromBytes(file[..43]));
    file[28] = 1;
    Assert.Throws<NotSupportedException>(() => EmblazeContainer.FromBytes(file));
    file[28] = 2;
    file[34] = 100;
    Assert.Throws<InvalidDataException>(() => EmblazeContainer.FromBytes(file));
    file[33] = file[34] = 0;
    Assert.Throws<InvalidDataException>(() => EmblazeContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPacketsAreRejectedLazily() {
    var file = _File(false);
    var shortPrefix = EmblazeContainer.FromBytes(file[..46]);
    Assert.Throws<InvalidDataException>(() => EmblazeContainer.ReadPackets(shortPrefix).ToArray());
    var shortPayload = EmblazeContainer.FromBytes(file[..^1]);
    Assert.Throws<InvalidDataException>(() => EmblazeContainer.ReadPackets(shortPayload).ToArray());
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(44), uint.MaxValue);
    var oversized = EmblazeContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => EmblazeContainer.ReadPackets(oversized).ToArray());
  }

  private static byte[] _PictureFile() {
    var picture = new H263TestStream().PictureHeader(sourceFormat: 1)
      .FlatIntraMacroblocks(48, 255).ToArray();
    var file = new byte[48 + picture.Length];
    _File(false).AsSpan(0, 44).CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(44), (uint)picture.Length | 0x80000000u);
    picture.CopyTo(file, 48);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void GeometryAndDecodedPictureComeFromTheH263Payload() {
    var file = _PictureFile();
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That((stream.Width, stream.Height), Is.EqualTo((128, 96)));
    var frame = VideoFormatRegistry.DecodeFrames(file).Single().Image;
    Assert.That((frame.Width, frame.Height), Is.EqualTo((128, 96)));
    Assert.That(frame.ToRgb24().Distinct().ToArray(), Is.EqualTo(new byte[] { 130 }));
  }

  [Test]
  [Category("ExternalTool")]
  public void ExtractedH263IsDecodedByFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var file = _PictureFile();
    var extracted = VideoFormatRegistry.ReadPackets(file, 0).SelectMany(p => p.Data.ToArray()).ToArray();
    Assert.That(extracted, Is.EqualTo(file[48..]));
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".h263");
    try {
      File.WriteAllBytes(path, extracted);
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(path, 128, 96, 1, "h263");
      Assert.That(decoded, Is.True, output);
      var managed = VideoFormatRegistry.DecodeFrames(file).Single().Image.ToRgb24();
      // The decoded YUV is constant; different RGB conversion rounding can differ by one.
      Assert.That(pixels.Length, Is.EqualTo(managed.Length));
      Assert.That(pixels.Zip(managed, (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(1));
    } finally {
      File.Delete(path);
    }
  }
}

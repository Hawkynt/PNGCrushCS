using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.MpJpeg.Tests;

[TestFixture]
public sealed class MpJpegTests {

  private static byte[] _Capture(bool length, string newline, params byte[][] frames) {
    using var output = new MemoryStream();
    foreach (var frame in frames) {
      output.Write(Encoding.ASCII.GetBytes("--camera" + newline + "cOnTeNt-TyPe: image/jpeg" + newline
        + (length ? FormattableString.Invariant($"Content-Length: {frame.Length}") + newline : "") + newline));
      output.Write(frame);
      output.Write(Encoding.ASCII.GetBytes(newline));
    }
    output.Write(Encoding.ASCII.GetBytes("--camera--" + newline));
    return output.ToArray();
  }

  [TestCase(true, "\r\n")]
  [TestCase(false, "\r\n")]
  [TestCase(false, "\n")]
  public void CameraPartsYieldWholeJpegs(bool length, string newline) {
    var frames = new[] { AviReaderTests._Jpeg(0), AviReaderTests._Jpeg(1) };
    var data = _Capture(length, newline, frames);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MpJpeg));
    var container = MpJpegContainer.FromBytes(data);
    var stream = MpJpegContainer.Streams(container).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("MJPG")));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 25)));
    Assert.That(stream.Width, Is.EqualTo(8));
    Assert.That(stream.Height, Is.EqualTo(4));
    var packets = MpJpegContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(frames));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.All.True);
    Assert.That(MpJpegContainer.ReadPackets(container, 1), Is.Empty);
    foreach (var packet in packets) {
      Assert.That(MemoryMarshal.TryGetArray(packet.Data, out var segment), Is.True);
      Assert.That(segment.Array, Is.SameAs(data));
    }
    var remux = VideoFormatRegistry.Mux(VideoFormat.MpJpeg, [stream], packets);
    Assert.That(VideoFormatRegistry.ReadPackets(remux).Select(p => p.Data.ToArray()), Is.EqualTo(frames));
  }

  [Test]
  public void DamagedPartRecoversAtNextBoundary() {
    var good = AviReaderTests._Jpeg(1);
    var data = _Capture(true, "\r\n", new byte[4096], good);
    Assert.That(MpJpegContainer.ReadPackets(MpJpegContainer.FromBytes(data)).Single().Data.ToArray(), Is.EqualTo(good));
  }

  [Test]
  public void TruncatedLastPartIsDropped() {
    var first = AviReaderTests._Jpeg(0);
    var second = AviReaderTests._Jpeg(1);
    var data = _Capture(false, "\r\n", first, second[..(second.Length / 2)]);
    Assert.That(MpJpegContainer.ReadPackets(MpJpegContainer.FromBytes(data)).Single().Data.ToArray(), Is.EqualTo(first));
  }

  [Test]
  public void LeadingEmptyLinesAndUnterminatedCaptureAreAccepted() {
    var frame = AviReaderTests._Jpeg(0);
    var data = "\r\n\r\n--camera\r\nContent-Type: image/jpeg\r\n\r\n"u8.ToArray().Concat(frame).ToArray();
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MpJpeg));
    Assert.That(VideoFormatRegistry.ReadPackets(data).Single().Data.ToArray(), Is.EqualTo(frame));
  }

  [Test]
  public void InvalidContentLengthDoesNotAllocateOrLoseNextPart() {
    var frame = AviReaderTests._Jpeg(0);
    var broken = "--camera\r\nContent-Type: image/jpeg\r\nContent-Length: 2147483647\r\n\r\n"u8.ToArray();
    var data = broken.Concat(frame).Concat("\r\n"u8.ToArray()).Concat(_Capture(true, "\r\n", frame)).ToArray();
    Assert.That(VideoFormatRegistry.ReadPackets(data).Single().Data.ToArray(), Is.EqualTo(frame));
  }

  [Test]
  public void SignatureRequiresJpegPartHeaders() {
    Assert.That(MpJpegContainer.MatchesSignature(AviReaderTests._Jpeg(0)), Is.Not.True);
    Assert.That(MpJpegContainer.MatchesSignature("--camera\r\nContent-Type: text/plain\r\n\r\n"u8), Is.Not.True);
    Assert.That(MpJpegContainer.MatchesSignature("generic file"u8), Is.Not.True);
  }

  [Test]
  public void WriterRefusesOtherStreamsAndInvalidPackets() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG") };
    Assert.Throws<NotSupportedException>(() => MpJpegWriter.Create([stream, stream], VideoMetadata.Empty));
    var writer = MpJpegWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[4])));
  }
}

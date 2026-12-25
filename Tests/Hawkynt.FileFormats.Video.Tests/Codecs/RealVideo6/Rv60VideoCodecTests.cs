using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.RealMedia;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.RealVideo6.Tests;

[TestFixture]
public sealed class Rv60VideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height, string code = "RV60") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(code),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  /// <summary>A gradient with a bright square drifting across it, so intra, skip and vector coding all occur.</summary>
  internal static RawImage Picture(int width, int height, int index) {
    var chromaWidth = width / 2;
    var chromaHeight = height / 2;
    var data = new byte[width * height + 2 * chromaWidth * chromaHeight];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var inSquare = x >= 8 + index * 3 && x < 30 + index * 3 && y >= 10 + index && y < 34 + index;
        data[y * width + x] = (byte)(inSquare ? 220 : 40 + ((x * 3 + y * 2) & 0x7F));
      }

    for (var y = 0; y < chromaHeight; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        data[width * height + y * chromaWidth + x] = (byte)(100 + x % 40);
        data[width * height + chromaWidth * chromaHeight + y * chromaWidth + x] = (byte)(150 - y % 30);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data };
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(int width, int height, int count) {
    var encoder = Rv60VideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      Assert.That(encoder.TryEncode(Picture(width, height, i), i, out var packet), Is.True);
      packets.Add(packet);
    }

    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets);
  }

  private static List<RawImage> _Decode(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = Rv60VideoDecoder.Create(stream);
    var pictures = new List<RawImage>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);
    pictures.AddRange(decoder.Flush());
    return pictures;
  }

  private static double _Psnr(byte[] a, byte[] b) {
    double sum = 0;
    for (var i = 0; i < a.Length; ++i)
      sum += (a[i] - b[i]) * (a[i] - b[i]);
    return sum == 0 ? double.PositiveInfinity : 10 * Math.Log10(255d * 255 * a.Length / sum);
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryHandsRv60ToThisCodec() {
    Assert.That(Rv60VideoDecoder.Accepts(_Stream(64, 64)), Is.True);
    Assert.That(Rv60VideoDecoder.Accepts(_Stream(64, 64, "RV40")), Is.False);
    Assert.That(VideoFormatRegistry.CanDecode(_Stream(64, 64)), Is.True);
    Assert.That(Rv60VideoDecoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("RV60") }), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void AForeignStream_IsRefusedByName()
    => Assert.That(() => Rv60VideoDecoder.Create(_Stream(64, 64, "RV40")), Throws.TypeOf<NotSupportedException>().With.Message.Contains("RV40"));

  [Test]
  [Category("Unit")]
  public void TheHeader_StatesTypeQuantiserAndSize() {
    var (_, packets) = _Encode(72, 40, 2);
    var reader = new Rv60BitReader(packets[0].Data.Span);
    var header = Rv60FrameHeader.Read(ref reader);
    Assert.Multiple(() => {
      Assert.That(header.Type, Is.EqualTo(Rv60PictureType.Intra));
      Assert.That(header.Width, Is.EqualTo(72));
      Assert.That(header.Height, Is.EqualTo(40));
      Assert.That(header.Deblock, Is.True);
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });

    reader = new Rv60BitReader(packets[1].Data.Span);
    Assert.That(Rv60FrameHeader.Read(ref reader).Type, Is.EqualTo(Rv60PictureType.Predicted));
  }

  [TestCase(64, 64)]
  [TestCase(72, 40)]
  [TestCase(4, 4)]
  [TestCase(132, 100)]
  [Category("Unit")]
  public void RoundTrip_ReproducesTheInputWithinTheQuantisersLoss(int width, int height) {
    const int count = 14;
    var (stream, packets) = _Encode(width, height, count);
    var pictures = _Decode(stream, packets);
    Assert.That(pictures, Has.Count.EqualTo(count));
    for (var i = 0; i < count; ++i) {
      Assert.That(pictures[i].Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(_Psnr(pictures[i].PixelData, Picture(width, height, i).PixelData), Is.GreaterThan(30), $"picture {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void ALargePicture_RoundTrips() {
    var (stream, packets) = _Encode(1920, 1080, 2);
    var pictures = _Decode(stream, packets);
    Assert.That(pictures, Has.Count.EqualTo(2));
    Assert.That(_Psnr(pictures[1].PixelData, Picture(1920, 1080, 1).PixelData), Is.GreaterThan(30));
  }

  [Test]
  [Category("Unit")]
  public void DecodingFromAKeyFrame_SkipsNothingAndMatchesTheWholeDecode() {
    var (stream, packets) = _Encode(64, 48, 15);
    var whole = _Decode(stream, packets);
    var fromKey = _Decode(stream, packets.Skip(12));
    Assert.That(fromKey.Select(static p => p.PixelData), Is.EqualTo(whole.Skip(12).Select(static p => p.PixelData)));
  }

  [Test]
  [Category("Unit")]
  public void APredictedPictureWithoutReference_IsSkippedAsFFmpegSkipsIt() {
    var (stream, packets) = _Encode(64, 48, 3);
    var decoder = Rv60VideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(packets[1], out _), Is.False);
    Assert.That(decoder.TryDecode(packets[2], out _), Is.False);
    Assert.That(decoder.Flush(), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedPicture_IsRefused() {
    var (stream, packets) = _Encode(128, 128, 1);
    var data = packets[0].Data.ToArray();
    var decoder = Rv60VideoDecoder.Create(stream);
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, data.AsMemory(0, 3)), out _), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, data.AsMemory(0, 12)), out _), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdSize_IsRefusedBeforeAnythingIsAllocated() {
    // An intra header for 8192x8188 in a packet of a few bytes.
    var writer = new Rv60BitWriter();
    new Rv60FrameHeader { Type = Rv60PictureType.Intra, Quantiser = 10, Width = 8192, Height = 8188 }.Write(writer);
    var bytes = writer.ToArray();
    var decoder = Rv60VideoDecoder.Create(_Stream(64, 64));
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, bytes), out _), Throws.InstanceOf<NotSupportedException>());

    writer = new Rv60BitWriter();
    new Rv60FrameHeader { Type = Rv60PictureType.Intra, Quantiser = 10, Width = 4096, Height = 2048 }.Write(writer);
    bytes = writer.ToArray();
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, bytes), out _), Throws.InstanceOf<InvalidDataException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void TheEncoder_RefusesSizesItsHeaderCannotState() {
    Assert.That(() => Rv60VideoEncoder.Create(_Stream(66, 64)), Throws.TypeOf<NotSupportedException>());
    Assert.That(() => Rv60VideoEncoder.Create(_Stream(64, 0)), Throws.TypeOf<NotSupportedException>());
  }

  [Test]
  [Category("Unit")]
  public void TheVectorCodes_RoundTrip() {
    var writer = new Rv60BitWriter();
    int[] values = [0, 1, -1, 2, -2, 7, -8, 100, -1000, 32767];
    foreach (var value in values)
      writer.WriteInterleavedSignedGolomb(value);
    var bytes = writer.ToArray();
    var reader = new Rv60BitReader(bytes);
    foreach (var value in values)
      Assert.That(reader.ReadInterleavedSignedGolomb(), Is.EqualTo(value));
  }

  [Test]
  [Category("Unit")]
  public void ARealMediaHdFile_IsDetectedAndItsPacketsRead() {
    var (stream, packets) = _Encode(64, 48, 3);
    var hd = FileFormat.RealMedia.Tests.RealMediaTestContainer.ToRealMediaHd(VideoIO.Mux<RealMediaWriter>([stream], packets));

    Assert.That(RealMediaContainer.MatchesSignature(hd), Is.True);
    var flipped = (byte[])hd.Clone();
    flipped[0] ^= 1;
    Assert.That(RealMediaContainer.MatchesSignature(flipped), Is.Null);

    var container = RealMediaReader.FromBytes(hd);
    var read = RealMediaContainer.ReadPackets(container, 0).ToList();
    Assert.That(read.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
    Assert.That(_Decode(container.StreamInfos[0], read), Has.Count.EqualTo(3));
  }

  [TestCase(64, 48)]
  [TestCase(72, 72)]
  [TestCase(200, 120)]
  [Category("Integration")]
  public void FFmpeg_DecodesOurStreamExactlyAsWeDo(int width, int height) {
    FFmpegOracle.RequireComponent("decoder", "rv60");
    const int count = 14;
    var (stream, packets) = _Encode(width, height, count);
    var ours = _Decode(stream, packets).SelectMany(static p => p.PixelData).ToArray();

    var directory = Directory.CreateTempSubdirectory("rv60-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.rm");
      File.WriteAllBytes(path, VideoIO.Mux<RealMediaWriter>([stream], packets));
      var theirs = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "yuv420p", width * height * 3 / 2);
      Assert.That(theirs.Decoded, Is.True, theirs.Output);
      Assert.That(theirs.Pictures, Is.EqualTo(ours));
    } finally {
      directory.Delete(recursive: true);
    }
  }
}

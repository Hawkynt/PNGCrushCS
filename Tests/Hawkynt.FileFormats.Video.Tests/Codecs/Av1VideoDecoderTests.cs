using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Av1AnnexB;
using FileFormat.Av1Video;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Ivf;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>AV1 films (#1110) out of every container that carries them, against the MD5 aomdec and dav1d agree on.</summary>
/// <remarks>The streams and their list come from <c>Fixtures/av1/make.sh</c> of the image tests, which also cover the tools of the codec.</remarks>
[TestFixture]
public sealed class Av1VideoDecoderTests {

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Av1", name);

  private static byte[] _File(string name) => File.ReadAllBytes(_Path(name));

  private static (int Count, string Md5) _Expected(string name) {
    var line = File.ReadLines(_Path("expected.txt")).Select(static l => l.Split(' ')).Single(l => l[0] == name);
    return (int.Parse(line[1]), line[2]);
  }

  private static List<RawImage> _Decode(byte[] film) => VideoFormatRegistry.DecodeFrames(film).Select(static f => f.Image).ToList();

  private static string _Md5(IEnumerable<RawImage> pictures) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    foreach (var picture in pictures)
      hash.AppendData(picture.PixelData);
    return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
  }

  [TestCase("inter", PixelFormat.Yuv420P8)]
  [TestCase("svt", PixelFormat.Yuv420P10)]
  [TestCase("high422", PixelFormat.Yuv422P12)]
  [TestCase("mono", PixelFormat.Gray8)]
  [TestCase("superres", PixelFormat.Yuv420P8)]
  [Category("Conformance")]
  public void AnObuStream_DecodesLikeTheReferenceDecoders(string name, PixelFormat format) {
    var (count, md5) = _Expected(name);
    var pictures = _Decode(_File(name + ".obu"));
    Assert.Multiple(() => {
      Assert.That(pictures, Has.Count.EqualTo(count));
      Assert.That(pictures.Select(static p => p.Format), Is.All.EqualTo(format));
      Assert.That(_Md5(pictures), Is.EqualTo(md5));
    });
  }

  [TestCase("inter.mp4", TestName = "MP4 with the av1C box")]
  [TestCase("inter.mkv", TestName = "Matroska with V_AV1")]
  [Category("Conformance")]
  public void AFilmFFmpegMuxed_DecodesTheSame(string name) {
    var (count, md5) = _Expected("inter");
    var pictures = _Decode(_File(name));
    Assert.That((pictures.Count, _Md5(pictures)), Is.EqualTo((count, md5)));
  }

  [Test]
  [Category("Unit")]
  public void IvfAndAnnexB_DecodeTheSame() {
    var container = Av1VideoContainer.FromBytes(_File("inter.obu"));
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("av01"),
      Width = 96, Height = 80, TimeBase = new(1, 25), FrameRate = new(25, 1),
    };
    var packets = Av1VideoContainer.ReadPackets(container).Select(static (p, i) => p with { PresentationTimestamp = i }).ToList();
    var (count, md5) = _Expected("inter");
    foreach (var film in new[] { VideoIO.Mux<IvfWriter>([stream], packets), VideoIO.Mux<Av1AnnexBWriter>([stream], packets) }) {
      var pictures = _Decode(film);
      Assert.That((pictures.Count, _Md5(pictures)), Is.EqualTo((count, md5)));
    }
  }

  [Test]
  [Category("Unit")]
  public void AStreamCodedWithTheIdentityMatrix_ComesOutAsRgb() {
    var picture = _Decode(_File("rgb.obu"))[0];
    var source = _File("rgb.raw");
    Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((32, 24, PixelFormat.Rgb24)));
    Assert.That(picture.PixelData, Is.EqualTo(source), "losslessly coded RGB comes back exactly");
  }

  [TestCase("av01", null, ExpectedResult = true)]
  [TestCase("AV01", null, ExpectedResult = true)]
  [TestCase("\0\0\0\0", "V_AV1", ExpectedResult = true)]
  [TestCase("av02", null, ExpectedResult = false)]
  [Category("Unit")]
  public bool TheRegistryKnowsTheTags(string tag, string? codecId) => VideoFormatRegistry.CanDecode(
    new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), CodecId = codecId });

  [Test]
  [Category("Unit")]
  public void APacketOutOfTheMiddle_IsRefusedAndTheNextKeyFrameDecodes() {
    var container = Av1VideoContainer.FromBytes(_File("inter.obu"));
    var packets = Av1VideoContainer.ReadPackets(container).ToList();
    var decoder = Av1VideoDecoder.Create(Av1VideoContainer.Streams(container)[0]);

    Assert.That(() => decoder.TryDecode(packets[1], out _), Throws.InstanceOf<InvalidDataException>());
    Assert.That(decoder.TryDecode(packets[0], out var picture), Is.True);
    Assert.That((picture.Width, picture.Height), Is.EqualTo((96, 80)));
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacket_ShowsNothing() {
    var decoder = Av1VideoDecoder.Create(new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("av01") });
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty, 0, 0), out _), Is.False);
  }
}

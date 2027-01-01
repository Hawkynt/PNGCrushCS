using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Av1Video;
using FileFormat.Av2Video;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>AV2 films (#1109) out of the containers that carry them, against the samples of the reference decoder.</summary>
/// <remarks>The streams and their list come from <c>Fixtures/Av2/make.sh</c>.</remarks>
[TestFixture]
public sealed class Av2VideoDecoderTests {

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Av2", name);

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

  private static (Av2VideoDecoder Decoder, List<CodedPacket> Packets) _Open(string name) {
    var container = Av2VideoContainer.FromBytes(_File(name));
    return (Av2VideoDecoder.Create(Av2VideoContainer.Streams(container)[0]), Av2VideoContainer.ReadPackets(container).ToList());
  }

  [TestCase("random", PixelFormat.Yuv420P8, TestName = "Pictures out of order")]
  [TestCase("lowdelay", PixelFormat.Yuv420P8, TestName = "Pictures in order, quantiser matrices")]
  [TestCase("chroma422", PixelFormat.Yuv422P10, TestName = "4:2:2 with ten bits and film grain")]
  [TestCase("screen", PixelFormat.Yuv444P8, TestName = "4:4:4 with palettes and block copy")]
  [TestCase("mono", PixelFormat.Gray8, TestName = "Monochrome")]
  [TestCase("tiles", PixelFormat.Yuv420P8, TestName = "Four tiles in two groups")]
  [TestCase("resized", PixelFormat.Yuv420P8, TestName = "References of another size")]
  [TestCase("still", PixelFormat.Yuv420P8, TestName = "One still picture")]
  [TestCase("global", PixelFormat.Yuv420P8, TestName = "Global motion")]
  [TestCase("interintra", PixelFormat.Yuv420P8, TestName = "Blocks predicted from both sides, inter and intra")]
  [TestCase("quantiser", PixelFormat.Yuv420P8, TestName = "Matrices of the stream and quantiser offsets")]
  [TestCase("layers", PixelFormat.Yuv420P8, TestName = "Two layers, of which the higher one is shown")]
  [Category("Conformance")]
  public void ABareStream_DecodesLikeTheReferenceDecoder(string name, PixelFormat format) {
    var (count, md5) = _Expected(name);
    var pictures = _Decode(_File(name + ".obu"));
    Assert.Multiple(() => {
      Assert.That(pictures, Has.Count.EqualTo(count));
      Assert.That(pictures.Select(static p => p.Format), Is.All.EqualTo(format));
      Assert.That(_Md5(pictures), Is.EqualTo(md5));
    });
  }

  [TestCase("lowdelay.ivf", TestName = "IVF")]
  [TestCase("lowdelay.webm", TestName = "WebM with V_AV2")]
  [Category("Conformance")]
  public void AFilmTheReferenceEncoderPacked_DecodesTheSame(string name) {
    var (count, md5) = _Expected("lowdelay");
    var pictures = _Decode(_File(name));
    Assert.That((pictures.Count, _Md5(pictures)), Is.EqualTo((count, md5)));
  }

  [Test]
  [Category("Unit")]
  public void AStreamCodedWithTheIdentityMatrix_ComesOutAsRgb() {
    var picture = _Decode(_File("rgb.obu"))[0];
    Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((32, 24, PixelFormat.Rgb24)));
    Assert.That(picture.PixelData, Is.EqualTo(_File("rgb.raw")), "losslessly coded RGB comes back exactly");
  }

  [TestCase("av02", null, ExpectedResult = true)]
  [TestCase("AV02", null, ExpectedResult = true)]
  [TestCase("\0\0\0\0", "V_AV2", ExpectedResult = true)]
  [TestCase("av03", null, ExpectedResult = false)]
  [Category("Unit")]
  public bool TheRegistryKnowsTheTags(string tag, string? codecId) => VideoFormatRegistry.CanDecode(
    new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), CodecId = codecId });

  [Test]
  [Category("Unit")]
  public void TheSignature_TellsTheTwoCodecsApart() {
    var av1 = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Av1", "inter.obu"));
    var av2 = _File("lowdelay.obu");
    Assert.That((Av2VideoContainer.MatchesSignature(av2), Av2VideoContainer.MatchesSignature(av1)), Is.EqualTo(((bool?)true, (bool?)null)));
    Assert.That((Av1VideoContainer.MatchesSignature(av1), Av1VideoContainer.MatchesSignature(av2)), Is.EqualTo(((bool?)true, (bool?)null)));
  }

  [Test]
  [Category("Unit")]
  public void AWrittenStream_EqualsTheOneItWasReadFrom() {
    var film = _File("random.obu");
    var container = Av2VideoContainer.FromBytes(film);
    var packets = Av2VideoContainer.ReadPackets(container).ToList();
    Assert.That(VideoIO.Mux<Av2VideoWriter>(Av2VideoContainer.Streams(container), packets), Is.EqualTo(film));

    var bare = packets.Select(static p => p with { Data = p.Data[2..] });
    Assert.That(VideoIO.Mux<Av2VideoWriter>(Av2VideoContainer.Streams(container), bare), Is.EqualTo(film), "a missing delimiter is put in");
  }

  [Test]
  [Category("Unit")]
  public void APacketOutOfTheMiddle_IsRefusedAndTheKeyFrameDecodes() {
    var (decoder, packets) = _Open("lowdelay.obu");
    Assert.That(() => decoder.TryDecode(packets[1], out _), Throws.InstanceOf<InvalidDataException>());

    var pictures = new List<RawImage>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);
    pictures.AddRange(decoder.Flush());
    Assert.That(_Md5(pictures), Is.EqualTo(_Expected("lowdelay").Md5));
  }

  [Test]
  [Category("Unit")]
  public void AfterADamagedPacket_TheFilmGoesOnAtTheNextKeyFrame() {
    var (decoder, packets) = _Open("lowdelay.obu");
    Assert.That(decoder.TryDecode(packets[0], out _), Is.True);
    Assert.That(() => decoder.TryDecode(packets[1] with { Data = packets[1].Data[..12] }, out _), Throws.InstanceOf<InvalidDataException>());
    Assert.That(decoder.TryDecode(packets[2], out _), Is.False, "it would refer to what was lost");

    var pictures = new List<RawImage>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);
    Assert.That(_Md5(pictures), Is.EqualTo(_Expected("lowdelay").Md5));
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacket_ShowsNothing() {
    var (decoder, _) = _Open("still.obu");
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty, 0, 0), out _), Is.False);
  }

  [TestCase("random")]
  [TestCase("tiles")]
  [TestCase("screen")]
  [TestCase("resized")]
  [TestCase("global")]
  [TestCase("quantiser")]
  [Category("Unit")]
  public void ADamagedStream_DecodesOrIsRefused(string name) {
    var whole = _File(name + ".obu");
    var random = new Random(1109);
    for (var i = 0; i < 20; ++i) {
      var damaged = (byte[])whole.Clone();
      for (var j = random.Next(1, 5); j > 0; --j)
        damaged[random.Next(4, damaged.Length)] = (byte)random.Next(256);
      if (i % 5 == 0)
        damaged = damaged[..random.Next(8, damaged.Length)];

      try {
        _Decode(damaged);
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        // A refusal is the other right answer.
      }
    }
  }
}

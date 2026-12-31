using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.VvcVideo;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>H.266 films (#1111) out of every container that carries them, against the MD5 VTM and VVdeC agree on.</summary>
/// <remarks>The streams and their list come from <c>Fixtures/Vvc/make.sh</c>.</remarks>
[TestFixture]
public sealed class VvcVideoDecoderTests {

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Vvc", name);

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

  [TestCase("random", PixelFormat.Yuv420P10, TestName = "Random access, all inter tools")]
  [TestCase("vvenc", PixelFormat.Yuv420P10, TestName = "A stream of VVenC")]
  [TestCase("lowdelay", PixelFormat.Yuv420P8, TestName = "Low delay, weighted prediction and scaling lists")]
  [TestCase("tiles", PixelFormat.Yuv420P10, TestName = "Tiles, raster slices and wavefronts")]
  [TestCase("chroma422", PixelFormat.Yuv422P12, TestName = "4:2:2 with twelve bits")]
  [TestCase("screen", PixelFormat.Yuv444P10, TestName = "4:4:4 with block copy and block DPCM")]
  [TestCase("mono", PixelFormat.Gray10, TestName = "Monochrome")]
  [TestCase("resized", PixelFormat.Yuv420P10, TestName = "References of another size")]
  [TestCase("layers", PixelFormat.Yuv420P10, TestName = "Two layers, of which the higher one is shown")]
  [Category("Conformance")]
  public void AByteStream_DecodesLikeTheReferenceDecoders(string name, PixelFormat format) {
    var (count, md5) = _Expected(name);
    var pictures = _Decode(_File(name + ".vvc"));
    Assert.Multiple(() => {
      Assert.That(pictures, Has.Count.EqualTo(count));
      Assert.That(pictures.Select(static p => p.Format), Is.All.EqualTo(format));
      Assert.That(_Md5(pictures), Is.EqualTo(md5));
    });
  }

  [TestCase("lowdelay.mp4", TestName = "MP4 with the vvcC box")]
  [TestCase("lowdelay.mkv", TestName = "Matroska with V_MPEGI/ISO/VVC")]
  [TestCase("lowdelay.ts", TestName = "MPEG transport stream with stream type 0x33")]
  [Category("Conformance")]
  public void AFilmFFmpegMuxed_DecodesTheSame(string name) {
    var (count, md5) = _Expected("lowdelay");
    var pictures = _Decode(_File(name));
    Assert.That((pictures.Count, _Md5(pictures)), Is.EqualTo((count, md5)));
  }

  [Test]
  [Category("Unit")]
  public void AStreamCodedWithTheIdentityMatrix_ComesOutAsRgb() {
    var picture = _Decode(_File("rgb.vvc"))[0];
    Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((32, 24, PixelFormat.Rgb24)));
    Assert.That(picture.PixelData, Is.EqualTo(_File("rgb.raw")), "losslessly coded RGB comes back exactly");
  }

  [TestCase("vvc1", null, ExpectedResult = true)]
  [TestCase("VVC1", null, ExpectedResult = true)]
  [TestCase("vvi1", null, ExpectedResult = true)]
  [TestCase("\0\0\0\0", "V_MPEGI/ISO/VVC", ExpectedResult = true)]
  [TestCase("evc1", null, ExpectedResult = false)]
  [Category("Unit")]
  public bool TheRegistryKnowsTheTags(string tag, string? codecId) => VideoFormatRegistry.CanDecode(
    new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), CodecId = codecId });

  [Test]
  [Category("Unit")]
  public void PacketsBeforeTheFirstKeyFrame_ShowNothingAndTheKeyFrameDecodes() {
    var container = VvcVideoContainer.FromBytes(_File("lowdelay.vvc"));
    var packets = VvcVideoContainer.ReadPackets(container).ToList();
    var decoder = VvcVideoDecoder.Create(VvcVideoContainer.Streams(container)[0]);

    Assert.That(() => decoder.TryDecode(packets[1], out _), Throws.InstanceOf<InvalidDataException>(), "its parameter sets never came");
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
    var container = VvcVideoContainer.FromBytes(_File("lowdelay.vvc"));
    var packets = VvcVideoContainer.ReadPackets(container).ToList();
    var decoder = VvcVideoDecoder.Create(VvcVideoContainer.Streams(container)[0]);
    var pictures = new List<RawImage>();

    void Decode(CodedPacket packet) {
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);
    }

    Decode(packets[0]);
    Assert.That(() => Decode(packets[1] with { Data = packets[1].Data[..12] }), Throws.InstanceOf<InvalidDataException>());
    Decode(packets[2]);
    Decode(packets[3]);
    foreach (var packet in packets)
      Decode(packet);
    pictures.AddRange(decoder.Flush());

    Assert.That(pictures, Has.Count.EqualTo(5), "the first picture, and the whole film once it starts again");
    Assert.That(_Md5(pictures.Skip(1)), Is.EqualTo(_Expected("lowdelay").Md5));
  }

  [Test]
  [Category("Unit")]
  public void ALengthPrefixedPacketWithoutItsRecord_IsRefused() {
    var decoder = VvcVideoDecoder.Create(new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("vvc1") });
    Assert.That(() => decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 2, 0, 0xA1 }, 0, 0), out _), Throws.InstanceOf<InvalidDataException>());
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty, 0, 0), out _), Is.False);
  }

  [TestCase(new byte[] { 0xFF })]
  [TestCase(new byte[] { 0xFC, 0 })]
  [TestCase(new byte[] { 0xFE, 1, 0x8F, 0, 1, 0, 9, 1 })]
  [TestCase(new byte[] { 0xFF, 0, 0x65, 0x5F, 0x3F, 2 })]
  [Category("Unit")]
  public void ADamagedConfigurationRecord_IsRefused(byte[] record) => Assert.That(
    () => VvcVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.None, CodecId = "V_MPEGI/ISO/VVC", CodecPrivateData = record,
    }),
    Throws.InstanceOf<InvalidDataException>());

  [TestCase("random")]
  [TestCase("tiles")]
  [TestCase("screen")]
  [TestCase("resized")]
  [TestCase("layers")]
  [TestCase("chroma422")]
  [Category("Unit")]
  public void ADamagedStream_DecodesOrIsRefused(string name) {
    var whole = _File(name + ".vvc");
    var random = new Random(1111);
    for (var i = 0; i < 25; ++i) {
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

  /// <summary>All conformance streams of the JVET, unpacked into one folder each below VVC_CONFORMANCE.</summary>
  /// <remarks>https://www.itu.int/wftp3/av-arch/jvet-site/bitstream_exchange/VVC/</remarks>
  [Test]
  [Category("Conformance")]
  public void TheConformanceStreams_DecodeToTheirPublishedMd5() {
    var root = Environment.GetEnvironmentVariable("VVC_CONFORMANCE");
    if (string.IsNullOrEmpty(root))
      Assert.Ignore("VVC_CONFORMANCE names no folder.");

    var failures = new List<string>();
    var folders = Directory.GetDirectories(root!);
    Parallel.ForEach(folders, folder => {
      var files = Directory.GetFiles(folder);
      var stream = files.First(static f => Path.GetExtension(f) is ".bit" or ".bin" or ".vvc");
      var known = files
        .Where(static f => f.EndsWith("md5", StringComparison.OrdinalIgnoreCase) || f.EndsWith("md5.txt", StringComparison.OrdinalIgnoreCase))
        .SelectMany(static f => Regex.Matches(File.ReadAllText(f), "[0-9a-fA-F]{32}").Select(static m => m.Value.ToLowerInvariant()))
        .ToHashSet();
      var name = Path.GetFileName(folder);
      string? failure = null;
      try {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        RawImage? field = null;
        foreach (var picture in VideoFormatRegistry.DecodeFrames(new FileInfo(stream)).Select(static f => f.Image)) {
          // Grey beyond ten bits was widened to sixteen, big-endian.
          if (picture.Format == PixelFormat.Gray16)
            foreach (ref var sample in MemoryMarshal.Cast<byte, ushort>(picture.PixelData.AsSpan()))
              sample = (ushort)(BinaryPrimitives.ReverseEndianness(sample) >> (name.StartsWith("12", StringComparison.Ordinal) ? 4 : 0));

          if (!name.StartsWith("FIELD", StringComparison.Ordinal))
            hash.AppendData(picture.PixelData);
          else if (field == null)
            field = picture;
          else {
            // The MD5 of a stream of fields is that of its frames.
            hash.AppendData(_Weave(field, picture));
            field = null;
          }

          // Decoders of the still picture profiles decode the first picture alone.
          if (name.StartsWith("STILL", StringComparison.Ordinal))
            break;
        }

        if (!known.Contains(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()))
          failure = "other samples";
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        failure = e.Message;
      }

      if (failure != null)
        lock (failures)
          failures.Add($"{name}: {failure}");
    });

    TestContext.Out.WriteLine($"{folders.Length - failures.Count} of {folders.Length} streams agree.");
    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  /// <summary>Puts two fields in 4:2:0 with ten bits into one frame.</summary>
  private static byte[] _Weave(RawImage top, RawImage bottom) {
    var result = new byte[2 * top.PixelData.Length];
    var from = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var stride = 2 * (plane == 0 ? top.Width : top.Width / 2);
      for (var rows = plane == 0 ? top.Height : top.Height / 2; rows > 0; --rows, from += stride) {
        top.PixelData.AsSpan(from, stride).CopyTo(result.AsSpan(2 * from));
        bottom.PixelData.AsSpan(from, stride).CopyTo(result.AsSpan(2 * from + stride));
      }
    }

    return result;
  }
}

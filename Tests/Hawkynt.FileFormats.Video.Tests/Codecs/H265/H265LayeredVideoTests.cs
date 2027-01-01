using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FileFormat.Codecs;
using FileFormat.Codecs.H265;
using FileFormat.Core;
using FileFormat.H265Video;
using FileFormat.Mp4;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.H265;

/// <summary>Scalable and multiview H.265 (#1128) against what SHM and FFmpeg decode.</summary>
/// <remarks>The streams and the list of their sums come from <c>Fixtures/Shvc/make.sh</c>.</remarks>
[TestFixture]
public sealed class H265LayeredVideoTests {

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Shvc", name);

  private static byte[] _File(string name) => File.ReadAllBytes(_Path(name));

  private static (int Count, string Md5) _Expected(string name, int layer) {
    var line = File.ReadLines(_Path("expected.txt")).Select(static l => l.Split(' ')).Single(l => l[0] == name && l[1] == $"{layer}");
    return (int.Parse(line[2]), line[3]);
  }

  private static (int, string) _Sum(IReadOnlyCollection<RawImage> pictures) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    foreach (var picture in pictures)
      hash.AppendData(picture.PixelData);

    return (pictures.Count, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
  }

  private static List<RawImage> _Decode(byte[] film) => VideoFormatRegistry.DecodeFrames(film).Select(static f => f.Image).ToList();

  private static List<RawImage> _DecodeWith(Func<H265VideoParameterSet, H265OutputLayerSet>? select, byte[] film) {
    var decoder = new H265StreamDecoder(select);
    decoder.Decode(H265NalReader.SplitAnnexB(film));
    decoder.Flush();
    var result = new List<RawImage>();
    while (decoder.TryTakePicture(out var picture, out var sps))
      result.Add(H265StreamDecoder.ToPlanarImage(picture, sps));

    return result;
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Open(byte[] film) {
    var container = H265VideoReader.FromBytes(film);
    return (H265VideoContainer.Streams(container)[0], H265VideoContainer.ReadPackets(container).ToList());
  }

  private static List<RawMultiViewImage> _DecodeViews(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = H265MultiViewDecoder.Create(stream);
    var result = new List<RawMultiViewImage>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        result.Add(picture);

    result.AddRange(decoder.Flush());
    return result;
  }

  /// <summary>The NAL units of a byte stream without their start codes.</summary>
  private static List<byte[]> _Units(byte[] film) {
    var starts = new List<int>();
    for (var i = 0; i + 2 < film.Length; ++i)
      if (film[i] == 0 && film[i + 1] == 0 && film[i + 2] == 1)
        starts.Add(i + 3);

    var result = new List<byte[]>();
    for (var i = 0; i < starts.Count; ++i) {
      var end = i + 1 < starts.Count ? starts[i + 1] - 3 : film.Length;
      while (end > starts[i] && film[end - 1] == 0)
        --end;
      result.Add(film[starts[i]..end]);
    }

    return result;
  }

  private static int _LayerOf(byte[] unit) => ((unit[0] & 1) << 5) | (unit[1] >> 3);

  private static int _TypeOf(byte[] unit) => (unit[0] >> 1) & 0x3F;

  private static byte[] _ByteStream(IEnumerable<byte[]> units) => [.. units.SelectMany(static unit => (byte[])[0, 0, 0, 1, .. unit])];

  [TestCase("double", 128, 96, PixelFormat.Yuv420P8, TestName = "Given a layer of twice the size, when played, then that layer is shown")]
  [TestCase("ratio", 106, 76, PixelFormat.Yuv420P10, TestName = "Given ten bits at an odd ratio over eight, when played, then that layer is shown")]
  [Category("Conformance")]
  public void AScalableStream_ShowsItsHighestLayer(string name, int width, int height, PixelFormat format) {
    var pictures = _Decode(_File(name + ".hevc"));
    Assert.Multiple(() => {
      Assert.That(pictures.Select(static p => (p.Width, p.Height, p.Format)), Is.All.EqualTo((width, height, format)));
      Assert.That(_Sum(pictures), Is.EqualTo(_Expected(name, 1)));
    });
  }

  [TestCase("double")]
  [TestCase("ratio")]
  [TestCase("views")]
  [Category("Conformance")]
  public void TheBaseLayer_IsTheSameWithAndWithoutTheLayersAboveIt(string name) {
    var film = _File(name + ".hevc");
    var stripped = _ByteStream(_Units(film).Where(static unit => _LayerOf(unit) == 0));
    Assert.Multiple(() => {
      Assert.That(_Sum(_DecodeWith(null, film)), Is.EqualTo(_Expected(name, 0)), "a decoder that ignores layers");
      Assert.That(_Sum(_DecodeWith(static set => set.OutputLayerSets[0], film)), Is.EqualTo(_Expected(name, 0)), "the first output layer set");
      Assert.That(_Sum(_Decode(stripped)), Is.EqualTo(_Expected(name, 0)), "a container that delivers the base layer alone");
    });
  }

  [Test]
  [Category("Conformance")]
  public void AStereoStream_ShowsItsBaseViewAsAFilm()
    => Assert.That(_Sum(_Decode(_File("views.hevc"))), Is.EqualTo(_Expected("views", 0)));

  [Test]
  [Category("Conformance")]
  public void AStereoStream_GivesBothViewsToTheMultiViewDecoder() {
    var (stream, packets) = _Open(_File("views.hevc"));
    var pictures = _DecodeViews(stream, packets);
    Assert.Multiple(() => {
      Assert.That(packets, Has.Count.EqualTo(5), "both views of an instant share a packet");
      Assert.That(pictures.Select(static p => (p.Views[0].Index, p.Views[1].Index)), Is.All.EqualTo((0, 1)));
      Assert.That(_Sum([.. pictures.Select(static p => p.GetView(1).Image)]), Is.EqualTo(_Expected("views", 0)), "the base layer is view 1");
      Assert.That(_Sum([.. pictures.Select(static p => p.GetView(0).Image)]), Is.EqualTo(_Expected("views", 1)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void AStereoFilmInMp4_DecodesLikeTheByteStream() {
    var container = Mp4Reader.FromBytes(_File("views.mp4"));
    var stream = Mp4Container.Streams(container)[0];
    var pictures = _DecodeViews(stream, Mp4Container.ReadPackets(container));
    Assert.Multiple(() => {
      Assert.That(_Sum(_Decode(_File("views.mp4"))), Is.EqualTo(_Expected("views", 0)));
      Assert.That(_Sum([.. pictures.Select(static p => p.GetView(0).Image)]), Is.EqualTo(_Expected("views", 1)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void ParameterSetsKeptInTheLhvCBox_ServeTheSecondView() {
    var (_, packets) = _Open(_File("views.hevc"));
    var units = _Units(_File("views.hevc"));
    byte[][] sets = [.. units.Where(static unit => _TypeOf(unit) is >= 32 and <= 34).DistinctBy(Convert.ToHexString)];
    byte[][] forBase = [.. sets.DistinctBy(_TypeOf)];
    Assert.That(sets, Has.Length.GreaterThan(forBase.Length), "the second view has parameter sets of its own");

    byte[] hvcC = [1, .. new byte[20], 3, .. _Arrays(forBase)];
    byte[] lhvC = [1, 0xF0, 0, 0xFC, 0xCB, .. _Arrays(sets.Except(forBase))];
    byte[] entry = [.. _Box("hvc1", [.. new byte[78], .. _Box("hvcC", hvcC), .. _Box("lhvC", lhvC)])];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hvc1"), CodecPrivateData = entry,
    };
    var bare = packets.Select(static packet => packet with {
      Data = (byte[])[.. _Units(packet.Data.ToArray()).Where(static unit => _TypeOf(unit) is < 32 or > 34).SelectMany(static unit => (byte[])[.. _Length(unit.Length), .. unit])],
    });

    var pictures = _DecodeViews(stream, bare);
    Assert.That(_Sum([.. pictures.Select(static p => p.GetView(0).Image)]), Is.EqualTo(_Expected("views", 1)));
  }

  private static byte[] _Length(int value) {
    var result = new byte[4];
    BinaryPrimitives.WriteInt32BigEndian(result, value);
    return result;
  }

  private static byte[] _Box(string type, byte[] body) => [.. _Length(body.Length + 8), .. System.Text.Encoding.ASCII.GetBytes(type), .. body];

  private static byte[] _Arrays(IEnumerable<byte[]> sets) {
    var all = sets.ToList();
    return [(byte)all.Count, .. all.SelectMany(static set => (byte[])[(byte)(0x80 | _TypeOf(set)), 0, 1, (byte)(set.Length >> 8), (byte)set.Length, .. set])];
  }

  [Test]
  [Category("Unit")]
  public void AnLhvCBoxThatEndsEarly_IsRefused() {
    byte[] entry = [.. _Box("hvc1", [.. new byte[78], .. _Box("hvcC", [1, .. new byte[20], 3, 0]), .. _Box("lhvC", [1, 0xF0, 0, 0xFC, 0xCB, 1, 0xA1, 0, 1, 0, 9])])];
    Assert.That(
      () => H265MultiViewDecoder.Create(new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hvc1"), CodecPrivateData = entry,
      }),
      Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AStreamOfOneView_IsRefusedByTheMultiViewDecoder() {
    var (stream, packets) = _Open(_File("double.hevc"));
    Assert.That(() => _DecodeViews(stream, packets), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("single view"));
  }

  [TestCase(new byte[] { 176, 2, 0b10101010, 0x80 }, ExpectedResult = "1 0", TestName = "right eye first")]
  [TestCase(new byte[] { 1, 2, 9, 9, 176, 2, 0b10111000, 0x80 }, ExpectedResult = "0 0", TestName = "after another message")]
  [TestCase(new byte[] { 176, 200, 1, 2 }, ExpectedResult = "", TestName = "a message longer than its unit")]
  [Category("Unit")]
  public string TheEyes_AreNamedByTheReferenceDisplaysMessage(byte[] payload)
    => H265EyeAssignment.Find(payload) is { } eyes ? $"{eyes.Left} {eyes.Right}" : "";

  [Test]
  [Category("Unit")]
  public void WhenPlaybackStartsAtAKeyFrame_TheRestDecodesTheSame() {
    var film = _File("double.hevc");
    var (stream, packets) = _Open([.. film, .. film]);
    var decoder = H265VideoDecoder.Create(stream);
    var key = packets.FindLastIndex(static packet => packet.IsKeyFrame);
    Assert.That(key, Is.EqualTo(4));

    var pictures = new List<RawImage>();
    foreach (var packet in packets.Skip(key))
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);

    pictures.AddRange(decoder.Flush());
    Assert.That(_Sum(pictures), Is.EqualTo(_Expected("double", 1)));
  }

  [Test]
  [Category("Unit")]
  public void AHigherLayerWithoutThePictureItPredictsFrom_IsRefused() {
    var units = _Units(_File("double.hevc"));
    var second = units.FindLastIndex(static unit => _TypeOf(unit) < 32 && _LayerOf(unit) == 0);
    units.RemoveAt(second);
    Assert.That(() => _Decode(_ByteStream(units)), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AUnitOfTheReservedLayer_ChangesNothing() {
    var units = _Units(_File("double.hevc"));
    units.Insert(units.Count / 2, [0x43, 0xF9, 1, 2, 3]);
    Assert.That(_Sum(_Decode(_ByteStream(units))), Is.EqualTo(_Expected("double", 1)));
  }

  [TestCase("double")]
  [TestCase("ratio")]
  [TestCase("views")]
  [Category("Unit")]
  public void ADamagedStream_DecodesOrIsRefused(string name) {
    var whole = _File(name + ".hevc");
    var random = new Random(1128);
    for (var i = 0; i < 60; ++i) {
      var damaged = (byte[])whole.Clone();
      for (var j = random.Next(1, 5); j > 0; --j)
        damaged[random.Next(4, i % 2 == 0 ? 400 : damaged.Length)] = (byte)random.Next(256);
      if (i % 5 == 0)
        damaged = damaged[..random.Next(8, damaged.Length)];

      try {
        _DecodeWith(static set => set.EveryView(), damaged);
        _Decode(damaged);
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        // A refusal is the other right answer.
      }
    }
  }

  /// <summary>
  /// The conformance streams of SHVC and MV-HEVC, unpacked into one folder each below SHVC_CONFORMANCE: every layer the
  /// last output layer set shows against the MD5 published for it.
  /// </summary>
  /// <remarks>
  /// https://www.itu.int/wftp3/av-arch/jctvc-site/bitstream_exchange/draft_conformance/, folders SHVC and MV_HEVC.
  /// HYBRID_A needs a base layer from outside the stream and is refused.
  /// </remarks>
  [Test]
  [Category("Conformance")]
  public void TheConformanceStreams_DecodeToTheirPublishedMd5() {
    var root = Environment.GetEnvironmentVariable("SHVC_CONFORMANCE");
    if (string.IsNullOrEmpty(root))
      Assert.Ignore("SHVC_CONFORMANCE names no folder.");

    var failures = new List<string>();
    var folders = Directory.GetDirectories(root!);
    var compared = 0;
    Parallel.ForEach(folders, folder => {
      var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
      var stream = Array.Find(files, static file => Path.GetExtension(file) is ".bit" or ".bin");
      var known = files.Where(static file => Path.GetFileName(file).Contains("md5", StringComparison.OrdinalIgnoreCase))
        .SelectMany(static file => Regex.Matches(File.ReadAllText(file), "[0-9a-fA-F]{32}").Select(static match => match.Value.ToLowerInvariant()))
        .ToHashSet();
      if (stream == null || known.Count == 0)
        return;

      Interlocked.Increment(ref compared);
      // The file sums of two monochrome streams are of no file SHM writes either; their lists of single pictures fit.
      var pictures = files.Where(static file => file.EndsWith(".opl", StringComparison.OrdinalIgnoreCase))
        .SelectMany(static file => Regex.Matches(File.ReadAllText(file), "[0-9a-fA-F]{32}").Select(static match => match.Value.ToLowerInvariant()))
        .ToHashSet();
      var failure = "";
      try {
        foreach (var (layer, (sum, lumas)) in _SumsByLayer(File.ReadAllBytes(stream)))
          if (!known.Contains(sum) && !lumas.TrueForAll(pictures.Contains))
            failure += $" layer {layer} has other samples";
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        failure = " " + e.Message;
      }

      if (failure.Length > 0 && !Path.GetFileName(folder).StartsWith("HYBRID", StringComparison.Ordinal))
        lock (failures)
          failures.Add(Path.GetFileName(folder) + ":" + failure);
    });

    TestContext.Out.WriteLine($"{compared - failures.Count} of {compared} streams agree.");
    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  private static SortedDictionary<int, (string Sum, List<string> Lumas)> _SumsByLayer(byte[] film) {
    var decoder = new H265StreamDecoder(static set => set.OutputLayerSets.Count > 0 ? set.OutputLayerSets[^1] : set.EveryView());
    decoder.Decode(H265NalReader.SplitAnnexB(film));
    decoder.Flush();
    var hashes = new SortedDictionary<int, (IncrementalHash All, List<string> Lumas)>();
    while (decoder.TryTakePicture(out var picture, out var sps)) {
      if (!hashes.TryGetValue(picture.LayerId, out var hash))
        hashes.Add(picture.LayerId, hash = (IncrementalHash.CreateHash(HashAlgorithmName.MD5), []));

      var isWide = sps.BitDepthLuma > 8 || (!picture.IsMonochrome && sps.BitDepthChroma > 8);
      using var luma = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
      _Append(luma, picture.Luma, picture.Width, sps.CropOffsetX, sps.CropOffsetY, sps.DisplayWidth, sps.DisplayHeight, sps.BitDepthLuma > 8);
      hash.Lumas.Add(Convert.ToHexString(luma.GetHashAndReset()).ToLowerInvariant());
      _Append(hash.All, picture.Luma, picture.Width, sps.CropOffsetX, sps.CropOffsetY, sps.DisplayWidth, sps.DisplayHeight, isWide);
      for (var component = 0; component < 2 && !picture.IsMonochrome; ++component)
        _Append(
          hash.All, picture.Chroma(component), picture.ChromaWidth, sps.CropOffsetX >> picture.ChromaShiftX, sps.CropOffsetY >> picture.ChromaShiftY,
          sps.DisplayWidth >> picture.ChromaShiftX, sps.DisplayHeight >> picture.ChromaShiftY, isWide);
    }

    var result = new SortedDictionary<int, (string, List<string>)>();
    foreach (var (layer, (all, lumas)) in hashes)
      result.Add(layer, (Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant(), lumas));

    return result;
  }

  private static void _Append(IncrementalHash hash, ushort[] plane, int stride, int left, int top, int width, int height, bool isWide) {
    var row = new byte[width * (isWide ? 2 : 1)];
    for (var y = top; y < top + height; ++y) {
      for (var x = 0; x < width; ++x)
        if (isWide)
          BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(2 * x), plane[y * stride + left + x]);
        else
          row[x] = (byte)plane[y * stride + left + x];

      hash.AppendData(row);
    }
  }
}

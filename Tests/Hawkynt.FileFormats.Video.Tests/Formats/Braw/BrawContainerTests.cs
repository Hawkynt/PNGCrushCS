using System;
using System.IO;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Mp4.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Braw.Tests;

[TestFixture]
public sealed class BrawContainerTests {

  [TestCase("braw")]
  [TestCase("brxq")]
  [TestCase("brhq")]
  [TestCase("brst")]
  [TestCase("brlt")]
  [TestCase("brvl")]
  [TestCase("brvm")]
  [TestCase("brvn")]
  [TestCase("brs2")]
  [TestCase("brxh")]
  [Category("Unit")]
  public void KnownSampleEntryIdentifiesClipAndPreservesTag(string tag) {
    var fourCC = tag;
    var file = Mp4TestContainer.Build(fourCC, 1920, 1080, [[1, 2, 3]]);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Braw));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo(fourCC));
      Assert.That(stream.Width, Is.EqualTo(1920));
      Assert.That(stream.Height, Is.EqualTo(1080));
      Assert.That(stream.CodecPrivateData.IsEmpty, Is.False);
      // The managed sensor decoder covers the entries it was verified on; the rest stay copy-only.
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.EqualTo(tag is "braw" or "brxq" or "brst" or "brvn" or "brs2" or "brxh"));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void IndexedTracksAndPacketsArePreserved(bool movieFirst) {
    byte[] frame = new byte[8192];
    "bmdf"u8.CopyTo(frame.AsSpan(4));
    var data = Mp4TestContainer.Build([
      new Mp4TestTrack { Codec = "brxq", Samples = [frame, [7, 8]], Timescale = 24 },
      new Mp4TestTrack { Handler = "soun", Codec = "sowt", Samples = [[9, 0, 10, 0]], Timescale = 48000 },
      new Mp4TestTrack { Handler = "meta", Codec = "mett", Samples = [[11, 12]] },
    ], movieFirst: movieFirst, brand: "qt  ");
    var clip = BrawContainer.FromBytes(data);
    var streams = BrawContainer.Streams(clip);
    Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Data }));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(24, 1)));
    var packets = BrawContainer.ReadPackets(clip, 0).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { frame, new byte[] { 7, 8 } }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long[] { 0, 1 }));
    Assert.That(BrawContainer.ReadPackets(clip, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 9, 0, 10, 0 }));
    Assert.That(BrawContainer.ReadPackets(clip, 2).Single().Data.ToArray(), Is.EqualTo(new byte[] { 11, 12 }));
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Braw));

    var path = Path.GetTempFileName();
    try {
      File.WriteAllBytes(path, data);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.Braw));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void PayloadMarkerAndNonVideoTagAreNotSignatures() {
    var data = Mp4TestContainer.Build([
      new Mp4TestTrack { Samples = [Encoding.ASCII.GetBytes("brxq")] },
      new Mp4TestTrack { Handler = "meta", Codec = "brxq", Samples = [[1]] },
    ]);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Mp4));
    Assert.Throws<InvalidDataException>(() => BrawContainer.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedMovieCannotIdentifyBraw() {
    var data = Mp4TestContainer.Build("brxq", 8, 4, [[1]]);
    Assert.That(BrawContainer.MatchesSignature(data.AsSpan(0, 20)), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => BrawContainer.FromSpan(data.AsSpan(0, 20)));
  }

  [Test]
  [Category("Unit")]
  public void MovieMetadataRetainsKeysAndOpaqueValues() {
    var file = Mp4TestContainer.Build("brxq", 8, 4, [[1]]);
    // The movie is the last top-level atom; extending it leaves all sample offsets unchanged.
    var moovOffset = 0;
    while (!file.AsSpan(moovOffset + 4, 4).SequenceEqual("moov"u8))
      moovOffset += (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(moovOffset, 4));

    var keys = _Box("keys"u8, new byte[4], _UInt32(2),
      _Box("mdta"u8, Encoding.UTF8.GetBytes("camera.gamma")),
      _Box("mdta"u8, Encoding.UTF8.GetBytes("camera.private")));
    var items = _Box("ilst"u8,
      _Box(_UInt32(1), _Box("data"u8, _UInt32(1), _UInt32(0), Encoding.UTF8.GetBytes("Film"))),
      _Box(_UInt32(2), _Box("data"u8, _UInt32(99), _UInt32(7), [0xCA, 0xFE])),
      _Box(_UInt32(0), _Box("data"u8, _UInt32(1), _UInt32(0), [88])));
    var meta = _Box("meta"u8, _Box("hdlr"u8, new byte[8], "mdta"u8.ToArray(), new byte[12]), keys, items);
    var size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(moovOffset, 4));
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(moovOffset, 4), size + (uint)meta.Length);
    var clip = BrawContainer.FromBytes([..file, ..meta]);
    var entries = BrawContainer.ReadClipMetadata(clip).ToArray();
    Assert.That(entries.Length, Is.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(entries[0].Key, Is.EqualTo("camera.gamma"));
      Assert.That(entries[0].Namespace, Is.EqualTo("mdta"));
      Assert.That(entries[0].Value.ToArray(), Is.EqualTo("Film"u8.ToArray()));
      Assert.That(entries[1].Type, Is.EqualTo(99u));
      Assert.That(entries[1].Locale, Is.EqualTo(7u));
      Assert.That(entries[1].Value.ToArray(), Is.EqualTo(new byte[] { 0xCA, 0xFE }));
      Assert.That(BrawContainer.Metadata(clip).TextEntries, Does.Contain(new TextMetadataEntry("camera.gamma", "Film")));
    });
  }

  private static byte[] _UInt32(uint value) {
    var bytes = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    return bytes;
  }

  private static byte[] _Box(ReadOnlySpan<byte> type, params byte[][] parts) {
    using var stream = new MemoryStream();
    stream.Write(_UInt32((uint)(8 + parts.Sum(p => p.Length))));
    stream.Write(type);
    foreach (var part in parts)
      stream.Write(part);

    return stream.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void SidecarIsSeparateJsonAndWritingIsNotAdvertised() {
    using var sidecar = new MemoryStream(Encoding.UTF8.GetBytes("""{"iso":800,"unknown":[1,2]}"""));
    using var parsed = BrawContainer.ReadSidecar(sidecar);
    Assert.That(parsed.RootElement.GetProperty("iso").GetInt32(), Is.EqualTo(800));
    Assert.That(parsed.RootElement.GetProperty("unknown").GetArrayLength(), Is.EqualTo(2));
    Assert.That(VideoFormatRegistry.ByExtension(".braw"), Does.Contain(VideoFormat.Braw));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Braw)!.SupportsWrite, Is.False);
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Braw, [], []));
  }
}

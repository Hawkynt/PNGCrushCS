using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Vas.Tests;

[TestFixture]
public sealed class VasContainerTests {

  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void IndexedFramesAndPaletteArePreserved(int mode) {
    var file = _Fixture(mode);
    var container = VasContainer.FromBytes(file);
    var stream = VasContainer.Streams(container).Single();
    var start = 24 + mode * 768;
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("vas"));
      Assert.That(stream.Width, Is.EqualTo(4));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(file.AsSpan(24, mode * 768).ToArray()));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(file[..16]));
      Assert.That(VasContainer.ReadPackets(container, 1), Is.Empty);
    });

    var packets = VasContainer.ReadPackets(container).ToArray();
    var size = mode == 1 ? 4 : 36;
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file[start..(start + size)]));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(file[(start + size)..]));
    Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
    Assert.That(packets.All(p => p.StreamIndex == 0 && p.PresentationTimestamp == null), Is.True);
    Assert.That(VasContainer.ReadPackets(container).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void LaterTruncatedFrameDoesNotHideEarlierPacket() {
    var file = _Fixture(0);
    var container = VasContainer.FromBytes(file[..^10]);
    using var packets = VasContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.Length, Is.EqualTo(36));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void RejectsMalformedHeaderAndIndex() {
    var file = _Fixture(1);
    Assert.Throws<InvalidDataException>(() => VasContainer.FromBytes(file[..15]));
    Assert.Throws<InvalidDataException>(() => VasContainer.FromBytes(file[..23]));
    Assert.Throws<InvalidDataException>(() => VasContainer.FromBytes(file[..100]));
    var rawTruncated = VasContainer.FromBytes(file[..^1]);
    Assert.Throws<InvalidDataException>(() => VasContainer.ReadPackets(rawTruncated).ToArray());
    var wrongMode = (byte[])file.Clone();
    wrongMode[0] = 2;
    Assert.Throws<NotSupportedException>(() => VasContainer.FromBytes(wrongMode));
    var zeroWidth = (byte[])file.Clone();
    zeroWidth[8] = 0;
    Assert.Throws<InvalidDataException>(() => VasContainer.FromBytes(zeroWidth));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 24);
    Assert.Throws<InvalidDataException>(() => VasContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void ZeroGeometryMeansTheFullScreenAsInTheOriginalMovies() {
    var file = _Fixture(0);
    file[8] = file[10] = 0;
    var stream = VasContainer.Streams(VasContainer.FromBytes(file)).Single();
    Assert.That((stream.Width, stream.Height), Is.EqualTo((320, 200)));
  }

  [Test]
  [Category("Unit")]
  public void CompanionPaletteTravelsWithoutRewritingTheMovie() {
    var file = _Fixture(0);
    var palette = Enumerable.Range(0, 768).Select(i => (byte)(i % 64)).ToArray();
    var packed = VasContainer.WithExternalPalette(file, palette);
    var container = VasContainer.FromBytes(packed);
    var stream = VasContainer.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(palette));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(file[..16]));
      Assert.That(VasContainer.ReadPackets(container).Select(p => p.Data.ToArray()),
        Is.EqualTo(VasContainer.ReadPackets(VasContainer.FromBytes(file)).Select(p => p.Data.ToArray())));
      Assert.Throws<InvalidDataException>(() => VasContainer.WithExternalPalette(_Fixture(1), palette));
      Assert.Throws<InvalidDataException>(() => VasContainer.FromBytes(packed[..100]));
    });
  }

  [Test]
  [Category("Unit")]
  public void SignaturelessFormatUsesExtensionWithoutClaimingOtherData() {
    Assert.That(VasContainer.MatchesSignature(_Fixture(0)), Is.Null);
    Assert.That(VideoFormatRegistry.ByExtension(".vas"), Does.Contain(VideoFormat.Vas));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Vas)!.Mux, Is.Not.Null);
  }

  // Mode 1: embedded palette and raw four-byte frames. Mode 0: four single-pixel fill records per
  // frame, each record size counting its eight header bytes; packet tests do not decode them.
  private static byte[] _Fixture(int mode) {
    var start = 24 + mode * 768;
    var size = mode == 1 ? 4 : 36;
    var file = new byte[start + 2 * size];
    file[0] = (byte)mode;
    file[2] = 2;
    file[4] = 123;
    file[8] = 4;
    file[10] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)start);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), (uint)(start + size));
    for (var i = 24; i < start; ++i)
      file[i] = (byte)(i % 64);

    if (mode == 1) {
      for (var i = 0; i < 2 * size; ++i)
        file[start + i] = (byte)i;
      return file;
    }

    for (var i = 0; i < 8; ++i) {
      var offset = start + i * 9;
      file[offset] = 9;
      file[offset + 2] = 1;
      file[offset + 4] = (byte)i;
      file[offset + 8] = 0x40;
    }
    return file;
  }
}

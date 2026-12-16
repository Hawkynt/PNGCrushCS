using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Gng15;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Gng15;

[TestFixture]
public sealed class Gng15ContainerTests {
  [Test]
  [Category("Unit")]
  public void DirectPacketsArePreservedWithoutDecoding() {
    byte[] data = [3, 0, 0, 0, 1, 2, 3, 2, 0, 0, 0, 4, 5];
    var container = Gng15Container.FromBytes(data);
    var stream = Gng15Container.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("gg-15"));
      Assert.That(stream.Width, Is.EqualTo(640));
      Assert.That(stream.Height, Is.EqualTo(480));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(16));
      Assert.That(stream.TimeBase.IsKnown, Is.False);
      Assert.That(Gng15Container.ReadPackets(container).Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 2, 3], [4, 5] }));
    });
  }

  [Test]
  [Category("Unit")]
  public void IndexedPaletteIsPreserved() {
    var data = new byte[518];
    data[2] = 17;
    data[511] = 127;
    data[512] = 2;
    data[516] = 42;
    data[517] = 43;
    var container = Gng15Container.FromBytes(data);
    var stream = Gng15Container.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(240));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(data[..512]));
      Assert.That(Gng15Container.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(data[516..]));
    });
  }

  [Test]
  [Category("Unit")]
  public void AmbiguousLayoutsRequireExplicitSelection() {
    var data = new byte[517];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 513);
    data[512] = 1;
    data[516] = 42;
    Assert.Throws<InvalidDataException>(() => Gng15Container.FromBytes(data));
    Assert.That(Gng15Container.ReadPackets(Gng15Container.FromBytes(data, Gng15Mode.Direct)).Single().Data.Length, Is.EqualTo(513));
    Assert.That(Gng15Container.ReadPackets(Gng15Container.FromBytes(data, Gng15Mode.Indexed)).Single().Data.Length, Is.EqualTo(1));
  }

  [TestCase(0u)]
  [TestCase(2u)]
  [TestCase(uint.MaxValue)]
  [Category("Unit")]
  public void BadLengthDoesNotHideEarlierPacket(uint length) {
    byte[] data = [1, 0, 0, 0, 42, 0, 0, 0, 0, 17];
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(5), length);
    using var packets = Gng15Container.ReadPackets(Gng15Container.FromBytes(data, Gng15Mode.Direct)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 42 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    Assert.Throws<InvalidDataException>(() => Gng15Container.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void RegistryClaimsExtensionNotMagic() {
    Assert.That(Gng15Container.MatchesSignature([1, 0, 0, 0, 42]), Is.Null);
    Assert.That(VideoFormatRegistry.ByExtension(".15"), Does.Contain(VideoFormat.Gng15));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Gng15)!.SupportsWrite, Is.False);
  }
}

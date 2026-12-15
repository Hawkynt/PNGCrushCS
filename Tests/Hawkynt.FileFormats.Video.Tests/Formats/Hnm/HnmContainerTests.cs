using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hnm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hnm;

[TestFixture]
public sealed class HnmContainerTests {

  [TestCase(426)]
  [TestCase(436)]
  [Category("Unit")]
  public void Hnm0PaletteAndControlRecordsSurvivePacketCopy(int headerSize) {
    var file = new byte[headerSize + 12];
    BinaryPrimitives.WriteUInt16LittleEndian(file, (ushort)headerSize);
    file[2] = 0x55;
    file[3] = 0x56;
    file.AsSpan(262, headerSize - 262).Fill(0xFF);
    byte[] records = [6, 0, 0, 0x82, 0, 0xFF, 6, 0, 0, 0x82, 0, 0xFF];
    records.CopyTo(file, headerSize);

    Assert.That(HnmContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Hnm"));
    var container = HnmContainer.FromBytes(file);
    var stream = HnmContainer.Streams(container).Single();
    var packets = HnmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("hnm0")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(200));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(file[2..headerSize]));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { records[2..6], records[8..12] }));
      Assert.That(VideoIO.Mux<HnmWriter>([stream], packets), Is.EqualTo(file));
    });
    file[0] ^= 1;
    Assert.That(HnmContainer.MatchesSignature(file), Is.Not.True);
  }

  [TestCase(108)]
  [TestCase(16384)]
  [Category("Unit")]
  public void Hnm1IndexedFramesKeepPaletteSoundAndGameChunks(int headerSize) {
    var file = _Hnm1(headerSize);
    var container = HnmContainer.FromBytes(file);
    var streams = HnmContainer.Streams(container);
    var packets = HnmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Hnm"));
      Assert.That(streams.Select(s => s.Codec), Is.EqualTo(new[] {
        CodecTag.FromCharacters("hnm1"), CodecTag.FromCharacters("VOC "),
      }));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0xFF }));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(file[(headerSize + 2)..(headerSize + 21)]));
      Assert.That(HnmContainer.ReadPackets(container, 1).Count(), Is.EqualTo(1));
      Assert.That(VideoIO.Mux<HnmWriter>(streams, packets), Is.EqualTo(file));
    });
    file[0] ^= 1;
    Assert.That(HnmContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastSuperchunkLeavesEarlierPacketsReadable() {
    var container = HnmContainer.FromBytes(_Hnm1(108)[..^1]);
    using var packets = HnmContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void CorruptIndexIsRejected() {
    var file = _Hnm1(108);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(100), 0);
    Assert.Throws<InvalidDataException>(() => HnmContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void UnmatchedAudioCannotBeSilentlyDiscarded() {
    var container = HnmContainer.FromBytes(_Hnm1(108));
    var packets = HnmContainer.ReadPackets(container).ToArray();
    packets[0] = packets[0] with { Data = new byte[] { 9 } };
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<HnmWriter>(HnmContainer.Streams(container), packets));
  }

  private static byte[] _Hnm1(int headerSize) {
    byte[] first = [
      25, 0,
      (byte)'p', (byte)'l', 6, 0, 0xFF, 0xFF,
      (byte)'s', (byte)'d', 7, 0, 1, 2, 3,
      (byte)'p', (byte)'t', 6, 0, 4, 5,
      0, 0, 0, 0xFF,
    ];
    byte[] second = [6, 0, 0, 0, 0, 0xFF];
    var file = new byte[headerSize + first.Length + second.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(file, (ushort)headerSize);
    file.AsSpan(2, headerSize - 14).Fill(0xFF);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(headerSize - 8), (uint)first.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(headerSize - 4), (uint)(first.Length + second.Length));
    first.CopyTo(file, headerSize);
    second.CopyTo(file, headerSize + first.Length);
    return file;
  }
}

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

  // Measured from OpenRakis/LOGO LOGO.HNM at be486c4445f001bc07ee9493a77059ee4fbcdd68.
  // Only factual outer record lengths are reproduced; no copyrighted picture or palette data.
  private static readonly int[] _LogoRecordSizes = [
    2516, 1558, 84, 1195, 1255, 1555, 1749, 1952, 2077, 916, 1040,
    6, 6, 6, 6, 6, 6, 6, 1901, 6, 6, 6, 6, 33,
    6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
  ];

  [Test]
  [Category("Unit")]
  public void MeasuredLogoRecordBoundariesAndTerminalRecordArePreserved() {
    var file = new byte[436 + _LogoRecordSizes.Sum() + 2];
    BinaryPrimitives.WriteUInt16LittleEndian(file, 436);
    file[2] = 0x55;
    file[3] = 0x56;
    file.AsSpan(262, 174).Fill(0xFF);
    var at = 436;
    foreach (var size in _LogoRecordSizes) {
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)size);
      at += size;
    }
    Assert.That(at, Is.EqualTo(18417));
    var container = HnmContainer.FromBytes(file);
    var streams = HnmContainer.Streams(container);
    var packets = HnmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.Data.Length + 2), Is.EqualTo(_LogoRecordSizes));
      Assert.That(streams[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[2]));
      Assert.That(VideoIO.Mux<HnmWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void RawHnm0FrameCanBePacketCopiedWithoutTranscoding() {
    var palette = new byte[424];
    palette[0] = 0x55;
    palette[1] = 0x56;
    palette.AsSpan(260).Fill(0xFF);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hnm0"),
      Width = 320, Height = 200, BitsPerPixel = 8, CodecPrivateData = palette,
    };
    // Raw 320x200 record layout established by OpenRakis/LOGO's Hnm0Writer.
    var frame = new byte[8 + 320 * 200];
    BinaryPrimitives.WriteUInt16LittleEndian(frame, 320);
    BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), 0xFEC8);
    frame.AsSpan(8).Fill(0x55);
    var file = VideoIO.Mux<HnmWriter>([stream], [new CodedPacket(0, frame)]);
    var packet = HnmContainer.ReadPackets(HnmContainer.FromBytes(file)).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(frame));
  }

  [Test]
  [Category("Conformance")]
  public void RealDuneFloppyLogoHasMeasuredBoundariesAndRemuxesExactly() {
    var path = Environment.GetEnvironmentVariable("CRYO_HNM0_SAMPLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set CRYO_HNM0_SAMPLE to the 18417-byte OpenRakis LOGO.HNM sample.");
    var file = File.ReadAllBytes(path!);
    Assert.That(file.Length, Is.EqualTo(18417));
    var container = HnmContainer.FromBytes(file);
    var packets = HnmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.Data.Length + 2), Is.EqualTo(_LogoRecordSizes));
      Assert.That(VideoIO.Mux<HnmWriter>(HnmContainer.Streams(container), packets), Is.EqualTo(file));
      Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Hnm"));
    });
  }

  [Test]
  [Category("Unit")]
  public void RawHnm0WithDifferentPaletteLengthIsRecognisedAndPreserved() {
    // OpenRakis raw fixture: 775-byte palette record, then a 64010-byte raw record.
    var file = new byte[775 + 64010];
    BinaryPrimitives.WriteUInt16LittleEndian(file, 775);
    file[3] = 255;
    file[769] = 255;
    file[770] = 1;
    file[774] = 255;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(775), 64010);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(777), 320);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(779), 0xFEC8);
    Assert.That(HnmContainer.MatchesSignature(file.AsSpan(0, 4096)), Is.True);
    var container = HnmContainer.FromBytes(file);
    Assert.That(HnmContainer.Streams(container)[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hnm0")));
    Assert.That(VideoIO.Mux<HnmWriter>(HnmContainer.Streams(container), HnmContainer.ReadPackets(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void ExplicitHnm0AllowsAValidPaletteWithoutLegacyMagic() {
    byte[] file = [8, 0, 1, 1, 4, 5, 6, 255, 6, 0, 0, 0x82, 0, 0xFF];
    var container = HnmContainer.FromBytes(file, 0);
    Assert.That(VideoIO.Mux<HnmWriter>(HnmContainer.Streams(container), HnmContainer.ReadPackets(container)), Is.EqualTo(file));
  }

  [TestCase(64)]
  [TestCase(256)]
  [Category("Unit")]
  public void Hnm1HeaderLengthIsNotRestrictedToTheKnownMagicValues(int size) {
    var file = _Hnm1(size);
    Assert.That(HnmContainer.MatchesSignature(file), Is.True);
    var container = HnmContainer.FromBytes(file);
    Assert.That(VideoIO.Mux<HnmWriter>(HnmContainer.Streams(container), HnmContainer.ReadPackets(container)), Is.EqualTo(file));
    Assert.That(HnmContainer.ReadPacketsAtSuperchunk(container, 1).Single().Data.ToArray(),
      Is.EqualTo(new byte[] { 0, 0, 0, 0xFF }));
    Assert.Throws<ArgumentOutOfRangeException>(() => HnmContainer.ReadPacketsAtSuperchunk(container, 2).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void PaletteReconstructionAppliesCurrentFrameAndRetainsGameColors() {
    // The initial palette sets index 2; frame 1 sets index 2 again and index 3.
    byte[] first = [6, 0, 0, 0, 0, 0xFF];
    byte[] second = [20, 0, (byte)'p', (byte)'l', 14, 0, 2, 2, 7, 8, 9, 10, 11, 12, 255, 255, 0, 0, 0, 0xFF];
    const int size = 64;
    var file = new byte[size + first.Length + second.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(file, size);
    byte[] initial = [2, 1, 1, 2, 3, 255, 255];
    initial.CopyTo(file, 2);
    file.AsSpan(9, size - 12 - 9).Fill(255);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(size - 8), (uint)first.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(size - 4), (uint)(first.Length + second.Length));
    first.CopyTo(file, size);
    second.CopyTo(file, size + first.Length);
    var container = HnmContainer.FromBytes(file);
    var palette = Enumerable.Repeat((byte)42, 768).ToArray();
    HnmContainer.ApplyPaletteAtSuperchunk(container, 0, palette);
    Assert.That(palette[6..12], Is.EqualTo(new byte[] { 1, 2, 3, 42, 42, 42 }));
    HnmContainer.ApplyPaletteAtSuperchunk(container, 1, palette);
    Assert.That(palette[6..12], Is.EqualTo(new byte[] { 7, 8, 9, 10, 11, 12 }));
    Assert.That(palette[0..6], Is.EqualTo(Enumerable.Repeat((byte)42, 6)));
    Assert.That(palette[12..], Is.EqualTo(Enumerable.Repeat((byte)42, 756)));

    var cut = HnmContainer.FromBytes(file[..^1], 1);
    var unchanged = palette.ToArray();
    Assert.Throws<InvalidDataException>(() => HnmContainer.ApplyPaletteAtSuperchunk(cut, 1, palette));
    Assert.That(palette, Is.EqualTo(unchanged));
  }

  [Test]
  [Category("Unit")]
  public void IndexedPacketAccessDoesNotWalkAnEarlierBrokenSuperchunk() {
    var file = _Hnm1(108);
    file[108] = 0;
    var container = HnmContainer.FromBytes(file);
    Assert.That(HnmContainer.ReadPacketsAtSuperchunk(container, 1).Single().Data.ToArray(),
      Is.EqualTo(new byte[] { 0, 0, 0, 0xFF }));
    Assert.Throws<InvalidDataException>(() => HnmContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void BitmaplessSuperchunksAndRmMarkerRoundTripExactly() {
    var file = _BuildHnm1([255, 255], [
      [0x52, 0x4D, 0, 0],
      [(byte)'p', (byte)'l', 11, 0, 4, 1, 21, 22, 23, 255, 255],
      [],
      [(byte)'s', (byte)'d', 5, 0, 12],
    ]);
    var container = HnmContainer.FromBytes(file);
    var packets = HnmContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(x => x.StreamIndex), Is.EqualTo(new[] { 0, 0, 0, 1, 0 }));
      Assert.That(packets.Where(x => x.StreamIndex == 0).All(x => x.Data.IsEmpty), Is.True);
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x52, 0x4D, 0, 0 }));
      Assert.That(VideoIO.Mux<HnmWriter>(HnmContainer.Streams(container), packets), Is.EqualTo(file));
    });
    var palette = new byte[768];
    HnmContainer.ApplyPaletteAtSuperchunk(container, 1, palette);
    Assert.That(palette[12..15], Is.EqualTo(new byte[] { 21, 22, 23 }));
  }

  private static byte[] _BuildHnm1(byte[] palette, byte[][] records) {
    var size = 2 + palette.Length + 4 * (records.Length + 1);
    var file = new byte[size + records.Sum(r => r.Length + 2)];
    BinaryPrimitives.WriteUInt16LittleEndian(file, (ushort)size);
    palette.CopyTo(file, 2);
    var at = size;
    for (var i = 0; i < records.Length; ++i) {
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)(records[i].Length + 2));
      records[i].CopyTo(file, at + 2);
      at += records[i].Length + 2;
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2 + palette.Length + 4 * (i + 1)), (uint)(at - size));
    }
    return file;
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

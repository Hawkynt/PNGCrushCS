using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using FileFormat.Pdv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Pdv;

[TestFixture]
public sealed class PdvContainerTests {

  internal static byte[] Compress(byte value) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.WriteByte(value);
    return output.ToArray();
  }

  private static byte[] _Combined() {
    var intra = Compress(0x55);
    var delta = Compress(0xAA);
    var result = new byte[2 + intra.Length + delta.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)intra.Length);
    intra.CopyTo(result, 2);
    delta.CopyTo(result, 2 + intra.Length);
    return result;
  }

  internal static byte[] Fixture(params (byte Type, byte[] Payload)[] frames) {
    const int gap = 8; // FFmpeg permits reserved index space between the table and first payload.
    var start = 28 + 4 * (frames.Length + 1);
    var file = new byte[start + gap + frames.Sum(f => f.Payload.Length)];
    "Playdate VID\0\0\0\0"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), (ushort)frames.Length);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(20), BitConverter.SingleToInt32Bits(12.5f));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(24), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 1);
    var offset = gap;
    for (var i = 0; i < frames.Length; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28 + 4 * i), ((uint)offset << 2) | frames[i].Type);
      frames[i].Payload.CopyTo(file, start + offset);
      offset += frames[i].Payload.Length;
    }
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28 + 4 * frames.Length), (uint)offset << 2);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void IndexedFramesAndImplicitTimingSurvivePacketCopy() {
    var expected = new[] { Compress(0xF0), Compress(0x0F), _Combined() };
    var bytes = Fixture((1, expected[0]), (2, expected[1]), (3, expected[2]));
    var container = PdvContainer.FromBytes(bytes);
    var stream = PdvContainer.Streams(container).Single();
    var packets = PdvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Pdv));
      Assert.That(VideoFormatRegistry.AllFormats.Count(f => f.MatchesSignature?.Invoke(bytes) == true), Is.EqualTo(1));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("PDV ")));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(1));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(25, 2)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(PdvContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.24)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.Duration), Is.All.EqualTo(1));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(expected));
      Assert.That(PdvContainer.ReadPacket(container, 2).Data.ToArray(), Is.EqualTo(expected[2]));
      Assert.That(PdvContainer.ReadPackets(container, 1), Is.Empty);
    });
    var muxed = VideoIO.Mux<PdvWriter>([stream], packets);
    var reopened = PdvContainer.FromBytes(muxed);
    var copied = PdvContainer.ReadPackets(reopened).ToArray();
    Assert.Multiple(() => {
      Assert.That(PdvContainer.Streams(reopened).Single().FrameRate, Is.EqualTo(stream.FrameRate));
      Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(expected));
      Assert.That(copied.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(new byte[][] { [1], [2], [3] }));
      Assert.That(copied.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
    });
    bytes[0] ^= 1;
    Assert.That(PdvContainer.MatchesSignature(bytes), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedLastPacketDoesNotHideEarlierCompleteFrames() {
    var first = Compress(0xF0);
    var container = PdvContainer.FromBytes(Fixture((1, first), (2, Compress(0xFF)))[..^1]);
    using var walk = PdvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(walk.MoveNext(), Is.True);
    Assert.That(walk.Current.Data.ToArray(), Is.EqualTo(first));
    Assert.Throws<InvalidDataException>(() => walk.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void InvalidHeaderTableAndPacketTypesAreRejected() {
    var file = Fixture((1, Compress(0x55)));
    Assert.Throws<InvalidDataException>(() => PdvContainer.FromBytes(file[..31]));
    var malformed = (byte[])file.Clone();
    BinaryPrimitives.WriteInt32LittleEndian(malformed.AsSpan(20), BitConverter.SingleToInt32Bits(float.NaN));
    Assert.Throws<InvalidDataException>(() => PdvContainer.FromBytes(malformed));
    malformed = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(28), 0);
    Assert.Throws<InvalidDataException>(() => PdvContainer.ReadPackets(PdvContainer.FromBytes(malformed)).ToArray());
    malformed = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(32), 4);
    Assert.Throws<InvalidDataException>(() => PdvContainer.ReadPackets(PdvContainer.FromBytes(malformed)).ToArray());
    var stream = PdvContainer.Streams(PdvContainer.FromBytes(file)).Single();
    Assert.Throws<NotSupportedException>(() => PdvWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var writer = PdvWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, Compress(0), PresentationTimestamp: 4, IsKeyFrame: true)));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, Compress(0), IsKeyFrame: true, ContainerPrivateData: new byte[] { 0 })));
  }
}

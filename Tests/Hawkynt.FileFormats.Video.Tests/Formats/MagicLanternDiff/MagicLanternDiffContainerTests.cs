using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MagicLanternDiff;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MagicLanternDiff;

[TestFixture]
public sealed class MagicLanternDiffContainerTests {

  [Test]
  [Category("Unit")]
  public void SignatureRequiresBothMagicWordsAndRegistryRefusesMux() {
    var file = _File(_Chunk(11, [0, 0, 0, 1, 127]), _Chunk(65535, []));
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.MagicLanternDiff));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.MagicLanternDiff)!.SupportsWrite, Is.False);
    foreach (var offset in new[] { 0, 4 }) {
      var damaged = (byte[])file.Clone();
      damaged[offset] ^= 1;
      Assert.That(MagicLanternDiffContainer.MatchesSignature(damaged), Is.Not.True);
      Assert.That(VideoFormatRegistry.Detect(damaged), Is.Not.EqualTo(VideoFormat.MagicLanternDiff));
    }
    Assert.That(MagicLanternDiffContainer.MatchesSignature(file.AsSpan(0, 7)), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void SetupAndPaletteArePreservedWithTheFrameTheyPrecede() {
    var setup = _Chunk(6, [1]);
    var palette = _Chunk(9, [2, 3]);
    var intra = _Chunk(11, [0, 0, 0, 2, 2, 4, 5, 127]);
    var update = _Chunk(9, [6]);
    var delta = _Chunk(22, [0, 1, 8, 255, 0]);
    var line = _Chunk(12, [0, 0, 0, 1, 1, 9, 127]);
    var file = _File(setup, palette, intra, update, delta, line, _Chunk(65535, []), [1, 2, 3]);
    var container = MagicLanternDiffContainer.FromBytes(file);
    var stream = MagicLanternDiffContainer.Streams(container).Single();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("diff")));
      Assert.That(stream.Width, Is.Zero);
      Assert.That(stream.Height, Is.Zero);
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new byte[30]));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] {
        setup.Concat(palette).Concat(intra).ToArray(), update.Concat(delta).ToArray(), line,
      }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && p.DecodeTimestamp == null && !p.IsKeyFrame), Is.True);
      Assert.That(MagicLanternDiffContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(MagicLanternDiffContainer.ReadChunks(container).Select(c => c.Type),
        Is.EqualTo(new uint[] { 6, 9, 11, 9, 22, 12, 65535 }));
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLaterChunkDoesNotHideEarlierCompleteFrame() {
    var first = _Chunk(11, [0, 0, 0, 1, 127]);
    var second = _Chunk(22, [0, 1, 5]);
    var file = _File(first, second[..^1]);
    using var packets = VideoFormatRegistry.ReadPackets(file).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(first));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void OversizedHeaderAndChunkAndMissingTerminatorAreRejected() {
    var file = _File(_Chunk(11, [0]));
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(file).ToArray());
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(50), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(file).ToArray());
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => MagicLanternDiffContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void UnknownChunkAndUnattachedPaletteAreRefused() {
    var unknown = _File(_Chunk(42, []), _Chunk(65535, []));
    var palette = _File(_Chunk(9, [1]), _Chunk(65535, []));
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.ReadPackets(unknown).ToArray());
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(palette).ToArray());
  }

  private static byte[] _File(params byte[][] chunks) {
    var header = new byte[46];
    "DIFF"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 0x48A89A61);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 30);
    return header.Concat(chunks.SelectMany(c => c)).ToArray();
  }

  private static byte[] _Chunk(uint type, byte[] payload) {
    var chunk = new byte[8 + payload.Length];
    BinaryPrimitives.WriteUInt32BigEndian(chunk, type);
    BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), (uint)payload.Length);
    payload.CopyTo(chunk, 8);
    return chunk;
  }
}

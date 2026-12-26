using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Stargunner;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Stargunner.Tests;

[TestFixture]
public sealed class StargunnerContainerTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void PackedFlicHasTheSameStreamsPacketsAndPictures(bool usePair) {
    var flic = _Flic();
    var packed = _Pack(flic, usePair);
    Assert.That(StargunnerContainer.MatchesSignature(packed), Is.True);
    Assert.That(VideoFormatRegistry.Detect(packed), Is.EqualTo(VideoFormat.Stargunner));
    var expectedStream = VideoFormatRegistry.ReadStreams(flic).Single();
    var actualStream = VideoFormatRegistry.ReadStreams(packed).Single();
    Assert.That(actualStream.Codec, Is.EqualTo(expectedStream.Codec));
    Assert.That(actualStream.Width, Is.EqualTo(expectedStream.Width));
    Assert.That(actualStream.Height, Is.EqualTo(expectedStream.Height));
    Assert.That(actualStream.BitsPerPixel, Is.EqualTo(expectedStream.BitsPerPixel));
    Assert.That(actualStream.TimeBase, Is.EqualTo(expectedStream.TimeBase));
    Assert.That(actualStream.FrameRate, Is.EqualTo(expectedStream.FrameRate));

    var expected = VideoFormatRegistry.ReadPackets(flic).ToArray();
    var actual = VideoFormatRegistry.ReadPackets(packed).ToArray();
    Assert.That(actual, Has.Length.EqualTo(expected.Length));
    for (var i = 0; i < actual.Length; ++i) {
      Assert.That(actual[i].Data.ToArray(), Is.EqualTo(expected[i].Data.ToArray()));
      Assert.That(actual[i].PresentationTimestamp, Is.EqualTo(expected[i].PresentationTimestamp));
      Assert.That(actual[i].DecodeTimestamp, Is.EqualTo(expected[i].DecodeTimestamp));
      Assert.That(actual[i].Duration, Is.EqualTo(expected[i].Duration));
      Assert.That(actual[i].IsKeyFrame, Is.EqualTo(expected[i].IsKeyFrame));
    }

    var pictures = VideoFormatRegistry.DecodeFrames(flic).Select(f => f.Image.PixelData.ToArray()).ToArray();
    Assert.That(VideoFormatRegistry.DecodeFrames(packed).Select(f => f.Image.PixelData.ToArray()).ToArray(), Is.EqualTo(pictures));
  }

  [Test]
  [Category("Unit")]
  public void AGenericPackedResourceIsNotVideo() {
    var packed = _Pack(new byte[128], false);
    Assert.That(StargunnerContainer.MatchesSignature(packed), Is.False);
    Assert.That(VideoFormatRegistry.Detect(packed), Is.Not.EqualTo(VideoFormat.Stargunner));
    Assert.Throws<InvalidDataException>(() => StargunnerContainer.FromBytes(packed));
  }

  [Test]
  [Category("Unit")]
  public void AChangedSignatureIsNotClaimed() {
    var packed = _Pack(_Flic(), false);
    packed[0] ^= 1;
    Assert.That(StargunnerContainer.MatchesSignature(packed), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void ABlockBeyondTheProbeWindowStillDetects() {
    var flic = _Flic();
    Array.Resize(ref flic, 5000);
    BinaryPrimitives.WriteUInt32LittleEndian(flic, (uint)flic.Length);
    var packed = _Pack(flic, false);
    Assert.That(StargunnerContainer.MatchesSignature(packed.AsSpan(0, 4096)), Is.True);
    Assert.That(VideoFormatRegistry.Detect(packed), Is.EqualTo(VideoFormat.Stargunner));
    Assert.That(VideoFormatRegistry.ReadPackets(packed).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void PackedLengthEqualToAutodeskMagicDoesNotConfuseDetection() {
    var flic = _Flic();
    Array.Resize(ref flic, 0xAF12);
    BinaryPrimitives.WriteUInt32LittleEndian(flic, (uint)flic.Length);
    var packed = _Pack(flic, false);
    Assert.That(VideoFormatRegistry.Detect(packed), Is.EqualTo(VideoFormat.Stargunner));

    var resource = _Pack(new byte[0xAF12], false);
    Assert.That(VideoFormatRegistry.Detect(resource), Is.Not.EqualTo(VideoFormat.Fli));
    Assert.That(VideoFormatRegistry.Detect(resource), Is.Not.EqualTo(VideoFormat.Stargunner));
  }

  [Test]
  [Category("Unit")]
  public void PackedFlicCanBeRemuxedAsOrdinaryFlic() {
    var packed = _Pack(_Flic(), true);
    var packets = VideoFormatRegistry.ReadPackets(packed).ToArray();
    var muxed = VideoFormatRegistry.Mux(VideoFormat.Fli, VideoFormatRegistry.ReadStreams(packed), packets);
    Assert.That(VideoFormatRegistry.Detect(muxed), Is.EqualTo(VideoFormat.Fli));
    var roundTrip = VideoFormatRegistry.ReadPackets(muxed).ToArray();
    Assert.That(roundTrip.Length, Is.EqualTo(packets.Length));
    for (var i = 0; i < packets.Length; ++i) {
      Assert.That(roundTrip[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()));
      Assert.That(roundTrip[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp));
      Assert.That(roundTrip[i].Duration, Is.EqualTo(packets[i].Duration));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenFlicPackets_WhenMuxedAsStargunner_ThenPicturesAndTimingMatch() {
    var flic = _Flic();
    var streams = VideoFormatRegistry.ReadStreams(flic);
    var packets = VideoFormatRegistry.ReadPackets(flic).ToArray();

    var packed = VideoFormatRegistry.Mux(VideoFormat.Stargunner, streams, packets);

    Assert.That(VideoFormatRegistry.Detect(packed), Is.EqualTo(VideoFormat.Stargunner));
    Assert.That(packed.Length, Is.LessThan(flic.Length));
    var roundTrip = VideoFormatRegistry.ReadPackets(packed).ToArray();
    Assert.That(roundTrip.Select(p => p.Duration), Is.EqualTo(packets.Select(p => p.Duration)));
    Assert.That(VideoFormatRegistry.DecodeFrames(packed).Select(f => f.Image.PixelData),
      Is.EqualTo(VideoFormatRegistry.DecodeFrames(flic).Select(f => f.Image.PixelData)));
  }

  [TestCase(0)]
  [TestCase(8)]
  [TestCase(15)]
  [TestCase(16)]
  [Category("Unit")]
  public void GivenExistingFlc_WhenPacked_ThenEveryInnerByteSurvives(int storedDepth) {
    var flic = _Flic();
    Array.Resize(ref flic, 8195);
    BinaryPrimitives.WriteUInt32LittleEndian(flic, (uint)flic.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(flic.AsSpan(12), (ushort)storedDepth);
    for (var i = 172; i < 4096; ++i)
      flic[i] = (byte)(i / 4 % 128 + (i < 2048 ? 0 : 128));
    for (var i = 4096; i < 8192; ++i)
      flic[i] = (byte)i;
    flic[^1] = 123;

    var packed = StargunnerWriter.PackFlic(flic);

    Assert.That(packed.Length, Is.LessThan(flic.Length));
    Assert.That(StargunnerContainer.FromBytes(packed).FlicData.ToArray(), Is.EqualTo(flic));
  }

  [Test]
  [Category("Unit")]
  public void GivenRgb555FlicPackets_WhenMuxed_ThenAutodeskDepthAndColorsArePreserved() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLIC"),
      Width = 2, Height = 2, BitsPerPixel = 15, FrameRate = new(25, 1),
    };
    byte[] copy = [14, 0, 0, 0, 16, 0, 0, 124, 224, 3, 31, 0, 255, 127];

    var packed = VideoFormatRegistry.Mux(VideoFormat.Stargunner, [stream], [new(0, copy)]);

    var inner = StargunnerContainer.FromBytes(packed).FlicData.Span;
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(inner[4..]), Is.EqualTo(0xAF12));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(inner[12..]), Is.EqualTo(16));
    Assert.That(VideoFormatRegistry.DecodeFrames(packed).Single().Image.ToRgb24(),
      Is.EqualTo(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255 }));
  }

  [Test]
  [Category("Conformance")]
  public void FreshStargunnerFileDecodesWithNaGameTool() => VerifyWithNaGameTool();

  internal static void VerifyWithNaGameTool() {
    var flic = _Flic();
    var streams = VideoFormatRegistry.ReadStreams(flic);
    var packed = VideoFormatRegistry.Mux(VideoFormat.Stargunner, streams, VideoFormatRegistry.ReadPackets(flic));
    var expected = VideoFormatRegistry.DecodeFrames(flic).SelectMany(f => f.Image.ToRgb24()).ToArray();

    Assert.That(NaGameToolOracle.DecodePictures(packed, ".flc", "sg_flc", 2, 2, 2), Is.EqualTo(expected));
  }

  [TestCase(299, 1799, "0D4A4E1E1084DC42D3ACB474617118EF0DACEABE3028A402DDB109A267441C35")]
  [TestCase(300, 300, "A936C53F66231977A1CD48499579C7956D55A911A63F3E2AA442768A4CAFCDEF")]
  [TestCase(301, 400, "3284BC3B0930892A3BED8A642A43FE730DA8F14E7294E43789055ACF8C0AA99B")]
  [TestCase(302, 300, "C04CDCFD88799E45962E4771FBA5319DB5ECBAB4DE5196DD8F20EA947945F292")]
  [Category("Conformance")]
  public void OriginalFreewareEnvelopeMatchesCamoto(int entry, int frames, string digest) {
    var directory = Environment.GetEnvironmentVariable("STARGUNNER_PGBP_SAMPLES");
    if (string.IsNullOrEmpty(directory))
      Assert.Inconclusive("Set STARGUNNER_PGBP_SAMPLES to a directory with the original DLT entries as {index}.pgbp.flc.");

    var original = StargunnerContainer.FromFile(new(Path.Combine(directory!, $"{entry}.pgbp.flc")));
    Assert.That(StargunnerContainer.Streams(original).Single().DeclaredFrameCount, Is.EqualTo(frames));
    Assert.That(Convert.ToHexString(SHA256.HashData(original.FlicData.Span)), Is.EqualTo(digest));
  }

  [Test]
  [Category("Unit")]
  public void DictionariesResetBetweenGroupsWithinOneBlock() {
    var flic = _Flic();
    var first = _Group(flic.AsSpan(0, 128), true);
    var second = _Group(flic.AsSpan(128), false);
    var packed = _Envelope(flic.Length, [.. first, .. second]);
    Assert.That(VideoFormatRegistry.ReadPackets(packed).Count(), Is.EqualTo(2));
  }

  [TestCase("truncated")]
  [TestCase("trailing")]
  [TestCase("excess")]
  [TestCase("huge")]
  [Category("Unit")]
  public void MalformedEnvelopeIsRejected(string damage) {
    var packed = _Pack(_Flic(), false);
    switch (damage) {
      case "truncated": Array.Resize(ref packed, packed.Length - 1); break;
      case "trailing": Array.Resize(ref packed, packed.Length + 1); break;
      case "excess": BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), 128); break;
      case "huge": BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), uint.MaxValue); break;
    }
    Assert.Throws<InvalidDataException>(() => StargunnerContainer.FromBytes(packed));
  }

  [Test]
  [Category("Unit")]
  public void AUsedCyclicPairIsRejected() {
    // Symbols 0 and 1 expand to one another; token 0 must never recurse indefinitely.
    var packed = _Envelope(128, [1, 1, 2, 0, 2, 255, 130, 252, 1, 0, 0]);
    Assert.Throws<InvalidDataException>(() => StargunnerContainer.FromBytes(packed));
  }

  [Test]
  [Category("Unit")]
  public void ACompleteEnvelopeWithATruncatedSecondFrameReportsTheLazyError() {
    var flic = _Flic();
    Array.Resize(ref flic, flic.Length - 1);
    var container = StargunnerContainer.FromBytes(_Pack(flic, false));
    using var packets = StargunnerContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  private static byte[] _Flic() {
    var data = new byte[128 + 22 + 22];
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 0xAF12);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 40);
    for (var at = 128; at < data.Length; at += 22) {
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), 22);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 4), 0xF1FA);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 6), 1);
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 16), 6);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 20), 13);
    }
    return data;
  }

  private static byte[] _Group(ReadOnlySpan<byte> data, bool usePair) {
    using var group = new MemoryStream();
    if (usePair) {
      // 254 -> 0,0; all other symbols remain identity. Fixture data never contains 254.
      group.Write(new byte[] { 255, 128, 252, 0, 0, 128 });
    } else {
      group.Write(new byte[] { 255, 128, 254 });
    }
    using var tokens = new MemoryStream();
    for (var i = 0; i < data.Length; ++i) {
      if (usePair && data[i] == 0 && i + 1 < data.Length && data[i + 1] == 0) {
        tokens.WriteByte(254);
        ++i;
      } else {
        tokens.WriteByte(data[i]);
      }
    }
    group.WriteByte((byte)tokens.Length);
    group.WriteByte((byte)(tokens.Length >> 8));
    tokens.WriteTo(group);
    return group.ToArray();
  }

  private static byte[] _Envelope(int expandedLength, params byte[][] blocks) {
    using var result = new MemoryStream();
    result.Write("PGBP"u8);
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)expandedLength);
    result.Write(size);
    foreach (var block in blocks) {
      BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)block.Length);
      result.Write(size[..2]);
      result.Write(block);
    }
    return result.ToArray();
  }

  private static byte[] _Pack(byte[] data, bool usePair)
    => _Envelope(data.Length, data.Chunk(4096).Select(block => _Group(block, usePair)).ToArray());
}

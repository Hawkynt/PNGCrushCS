using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Lmlm4;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lmlm4;

[TestFixture]
public sealed class Lmlm4ContainerTests {

  private static readonly byte[] _I = [0, 0, 1, 0xB6, 0x10];
  private static readonly byte[] _P = [0, 0, 1, 0xB6, 0x50];
  private static readonly byte[] _B = [0, 0, 1, 0xB6, 0x90];
  private static readonly byte[] _AUDIO = [0xFF, 0xFD, 0x80, 0x00];

  private static byte[] _Record(ushort type, byte[] payload, ushort channel = 0) {
    var size = payload.Length + 8;
    var record = new byte[(size + 511) & ~511];
    BinaryPrimitives.WriteUInt16BigEndian(record, channel);
    BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(2), type);
    BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), (uint)size);
    payload.CopyTo(record, 8);
    return record;
  }

  [Test]
  [Category("Unit")]
  public void InterleavedPacketsKeepPayloadOrderAndKeyFlagsWithoutInventingTimestamps() {
    byte[] file = [.. _Record(0, _I), .. _Record(4, _AUDIO), .. _Record(1, _P), .. _Record(2, _B)];
    var container = Lmlm4Container.FromBytes(file);
    var streams = Lmlm4Container.Streams(container);
    var packets = Lmlm4Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Codec), Is.EqualTo(new[] { CodecTag.FromCharacters("mp4v"), CodecTag.FromCharacters(".mp2") }));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1001, 30000)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 0 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _I, _AUDIO, _P, _B }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false, false }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && p.DecodeTimestamp == null && p.Duration == null), Is.True);
      Assert.That(Lmlm4Container.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(_AUDIO));
      Assert.That(Lmlm4Container.Metadata(container).Streams, Has.Count.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void BlockAlignedAndMultiBlockPacketsRecoverAfterZeroedSectorRun() {
    var exact = new byte[504];
    _I.CopyTo(exact, 0);
    var multi = new byte[505];
    _P.CopyTo(multi, 0);
    byte[] file = [.. _Record(0, exact), .. new byte[4096], .. _Record(1, multi), .. _Record(0, _I)];
    var packets = Lmlm4Container.ReadPackets(Lmlm4Container.FromBytes(file)).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { exact, multi, _I }));
  }

  [Test]
  [Category("Unit")]
  public void ProbeRequiresSupportedHeaderAndCodedPrefix() {
    Assert.That(Lmlm4Container.MatchesSignature(_Record(0, _I).AsSpan(0, 11)), Is.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(4, _AUDIO)), Is.True);
    Assert.That(Lmlm4Container.MatchesSignature(new byte[512]), Is.Not.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(3, _I)), Is.Not.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(0, [1, 2, 3])), Is.Not.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(0, _I).AsSpan(0, 10)), Is.Not.True);
    var excessive = _Record(0, _I);
    BinaryPrimitives.WriteUInt32BigEndian(excessive.AsSpan(4), uint.MaxValue);
    Assert.That(Lmlm4Container.MatchesSignature(excessive), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void AudioOnlyUsesContiguousStreamIndex() {
    var container = Lmlm4Container.FromBytes(_Record(4, _AUDIO));
    Assert.That(Lmlm4Container.Streams(container).Single().Kind, Is.EqualTo(MediaStreamKind.Audio));
    Assert.That(Lmlm4Container.ReadPackets(container).Single().StreamIndex, Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedFinalRecordIsRejected() {
    byte[] file = [.. _Record(0, _I), .. _Record(1, _P).AsSpan(0, 10)];
    Assert.Throws<InvalidDataException>(() => Lmlm4Container.ReadPackets(Lmlm4Container.FromBytes(file)).ToArray());
  }

  [TestCase(5, "mu-law")]
  [TestCase(6, "ADPCM")]
  [TestCase(7, "7")]
  [Category("Unit")]
  public void UnsupportedAudioOrUnknownTypeIsRefusedByName(int type, string name) {
    byte[] file = [.. _Record(0, _I), .. _Record((ushort)type, _AUDIO)];
    Assert.That(Assert.Throws<NotSupportedException>(() => Lmlm4Container.FromBytes(file))!.Message, Does.Contain(name));
  }

  [Test]
  [Category("Unit")]
  public void NonzeroChannelIsNotSilentlyMerged() {
    byte[] file = [.. _Record(0, _I), .. _Record(0, _I, 1)];
    Assert.Throws<NotSupportedException>(() => Lmlm4Container.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void RegistryRecognizesReaderButDoesNotOfferWriter() {
    var entry = VideoFormatRegistry.GetEntry(VideoFormat.Lmlm4);
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Mux, Is.Null);
    Assert.That(entry.AllExtensions, Is.EqualTo(new[] { ".lmlm4" }));
  }
}

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Lfd.Tests;

[TestFixture]
public sealed class LfdContainerTests {

  [Test]
  [Category("Unit")]
  public void AFilmArchiveExposesEveryNamedResourceInStorageOrder() {
    var file = _Archive(("FILM", "scene", [4, 0, 3, 0, 0, 0]), ("ANIM", "actor", [1, 0]),
      ("DELT", "bg", [2]), ("PLTT", "palette", [0, 0, 1, 2, 3]), ("VOIC", "speech", [4]),
      ("GMID", "music", [5]), ("JUNK", "extra", []));
    var container = LfdContainer.FromBytes(file);
    var streams = LfdContainer.Streams(container);
    var packets = LfdContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Lfd));
      Assert.That(streams.Select(s => s.Name), Is.EqualTo(new[] { "scene", "actor", "bg", "palette", "speech", "music", "extra" }));
      Assert.That(streams.Select(s => s.Codec.ToString()), Is.EqualTo(new[] { "FILM", "ANIM", "DELT", "PLTT", "VOIC", "GMID", "JUNK" }));
      Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(streams[4].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(VideoFormatRegistry.CanDecode(streams[0]), Is.True);
      Assert.That(VideoFormatRegistry.CanDecode(streams[1]), Is.False);
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(LfdContainer.DefaultTicksPerSecond, 1)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(file));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 0, 1, 2, 3, 4, 5, 6 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 4, 0, 3, 0, 0, 0 }));
      Assert.That(packets.Take(3).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Take(3).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets[5].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 2, 3 }));
      Assert.That(packets.Skip(3).All(p => p.PresentationTimestamp == null && !p.IsKeyFrame), Is.True);
      Assert.That(LfdContainer.ReadPackets(container, 4).Single().Data.ToArray(), Is.EqualTo(new byte[] { 4 }));
      Assert.That(LfdContainer.ReadPackets(container, 99), Is.Empty);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Lfd)!.Mux, Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void SoundCompanionIsExplicitlyReadableButNotARecognisedFilm() {
    var file = _Archive(("VOIC", "speech", [1, 2]), ("GMID", "music", [3, 4]));
    Assert.That(LfdContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => LfdContainer.FromBytes(file));
    var companion = LfdContainer.OpenCompanion(file);
    Assert.That(LfdContainer.Streams(companion).Select(s => s.Codec.ToString()), Is.EqualTo(new[] { "VOIC", "GMID" }));
    Assert.That(LfdContainer.ReadPackets(companion, 0).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void ProbeRejectsNonFilmArchivesAndZeroedHeader() {
    var film = _Archive(("FILM", "scene", [4, 0, 0, 0, 0, 0]));
    Assert.That(LfdContainer.MatchesSignature(film), Is.True);
    Array.Clear(film, 0, 16);
    Assert.That(LfdContainer.MatchesSignature(film), Is.Not.True);
    Assert.That(LfdContainer.MatchesSignature(_Archive(("DELT", "bg", []))), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPayloadAndInconsistentDirectoryAreRejected() {
    var film = _Archive(("FILM", "scene", [4, 0, 0, 0, 0, 0]));
    Assert.Throws<InvalidDataException>(() => LfdContainer.FromBytes(film[..^1]));
    var mismatched = film.ToArray();
    mismatched[36] ^= 1;
    Assert.Throws<InvalidDataException>(() => LfdContainer.FromBytes(mismatched));
    BinaryPrimitives.WriteUInt32LittleEndian(film.AsSpan(12), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => LfdContainer.FromBytes(film));
  }

  [Test]
  [Category("Unit")]
  public void OpeningAnArrayRetainsPacketWindowsRatherThanCopyingPayloads() {
    var file = _Archive(("FILM", "scene", [4, 0, 0, 0, 0, 0]), ("JUNK", "test", [1]));
    var container = LfdContainer.FromBytes(file);
    file[^1] = 9;
    Assert.That(LfdContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 9 }));
  }

  private static byte[] _Archive(params (string Type, string Name, byte[] Payload)[] resources) {
    var entries = resources.Select(r => _Header(r.Type, r.Name, r.Payload.Length)).ToArray();
    using var file = new MemoryStream();
    file.Write(_Header("RMAP", "resource", entries.Length * 16));
    foreach (var header in entries)
      file.Write(header);

    for (var i = 0; i < entries.Length; ++i) {
      file.Write(entries[i]);
      file.Write(resources[i].Payload);
    }

    return file.ToArray();
  }

  private static byte[] _Header(string type, string name, int length) {
    var header = new byte[16];
    Encoding.ASCII.GetBytes(type).CopyTo(header, 0);
    Encoding.ASCII.GetBytes(name).CopyTo(header, 4);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), length);
    return header;
  }
}

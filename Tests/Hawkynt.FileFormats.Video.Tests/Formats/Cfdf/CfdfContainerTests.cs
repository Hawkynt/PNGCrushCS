using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Cfdf;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cfdf;

[TestFixture]
public sealed class CfdfContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenV4Movie_WhenDemuxed_ThenFrameOrderAndDurationsFollowTheTable() {
    var header = new byte[0x87c + 84];
    _Put32(header, 0, 0x40000);
    _Put32(header, 0x1c, 3);
    _Put16(header, 0x870, 8);
    _Put16(header, 0x872, 16);
    _Put32(header, 0x878, 2);
    for (var i = 0; i < 2; ++i) {
      var at = 0x87c + 42 * i;
      _Put16(header, at + 8, 8);
      _Put16(header, at + 10, 16);
      _Put32(header, at + 12, 2 - i);
    }
    _Put32(header, 0x87c + 42 + 16, 3);
    var descriptor = new byte[0x42];
    _Put32(descriptor, 2, 5);
    var file = _File("LPPALPPA"u8, header, [8, 0, 16, 0, 11], [8, 0, 16, 0, 22], descriptor);

    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfdf));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("cfdf_video"));
      Assert.That(stream.Width, Is.EqualTo(16));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 60)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(2048));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [8, 0, 16, 0, 22], [8, 0, 16, 0, 11] }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 3 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 3, 5 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Cfdf)!.Mux, Is.Null);
    });

    Array.Clear(file, 0, 16);
    Assert.That(CfdfContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenD5Movie_WhenDemuxed_ThenStepPayloadAndClockArePreserved() {
    var head = _D5("DEHM"u8, 0x7c + 46);
    _Put32(head, 0x1c, 4);
    _Put32(head, 0x78, 1);
    _Put32(head, 0x7c + 0x10, 2);
    _Put32(head, 0x7c + 0x14, 1);
    var logic = _D5("MRFM"u8, 0x2b);
    _Put32(logic, 0x1a, 7);
    var step = _D5("PETS"u8, 0x429);
    _Put16(step, 0x20, 10);
    _Put16(step, 0x22, 20);
    step[^1] = 0x7e;
    var cue = _D5("GRTM"u8, 28);
    var file = _File("EVOMEM5D"u8, head, logic, step, cue);

    var reader = CfdfContainer.FromBytes(file);
    var stream = CfdfContainer.Streams(reader).Single();
    var packet = CfdfContainer.ReadPackets(reader).Single();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfdf));
      Assert.That(stream.Width, Is.EqualTo(20));
      Assert.That(stream.Height, Is.EqualTo(10));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(step));
      Assert.That(packet.Duration, Is.EqualTo(7));
      Assert.That(packet.DecodeTimestamp, Is.Zero);
      Assert.That(packet.IsKeyFrame, Is.True);
    });

    cue[^1] = 1;
    Assert.Throws<NotSupportedException>(() => CfdfContainer.FromBytes(_File("EVOMEM5D"u8, head, logic, step, cue)));
    cue[^1] = 0;
    _Put32(head, 0x7c + 0x14, 0);
    Assert.That(CfdfContainer.ReadPackets(CfdfContainer.FromBytes(_File("EVOMEM5D"u8, head, logic, step, cue))).Single().Duration, Is.EqualTo(4));
  }

  [TestCase(1, 0, "adpcm_cfdf", 3)]
  [TestCase(2, 0, "cfdf_dpcm", 4)]
  [TestCase(2, 1, "adpcm_ima_cfdf", 2)]
  [Category("Unit")]
  public void GivenD5Sound_WhenDemuxed_ThenBlockBoundariesAndSampleClockAreExact(int codec, int alternate, string name, int duration) {
    var bank = _D5("DEHS"u8, 24);
    var sound = _D5("NUOS"u8, 0x34 + 4);
    _Put16(sound, 0x18, alternate);
    _Put16(sound, 0x1a, codec);
    _Put32(sound, 0x1c, 22050);
    _Put32(sound, 0x28, 1);
    _Put32(sound, 0x2c, 0x34);
    _Put32(sound, 0x30, 0x38);
    var file = _File("KARTTS5D"u8, bank, sound);
    var reader = CfdfContainer.FromBytes(file);
    var stream = CfdfContainer.Streams(reader).Single();
    var packet = CfdfContainer.ReadPackets(reader).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(stream.CodecId, Is.EqualTo(name));
      Assert.That(stream.SampleRate, Is.EqualTo(22050));
      Assert.That(stream.Channels, Is.EqualTo(1));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 22050)));
      Assert.That(packet.Data.Length, Is.EqualTo(4));
      Assert.That(packet.Duration, Is.EqualTo(duration));
      Assert.That(packet.IsKeyFrame, Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedResource_WhenOpened_ThenInvalidDataIsReported() {
    var file = _File("KARTTS5D"u8, _D5("DEHS"u8, 24), _D5("NUOS"u8, 0x38));
    var offset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(0x404));
    _Put32(file, offset + 4, int.MaxValue);
    Assert.Throws<InvalidDataException>(() => CfdfContainer.FromBytes(file));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenEarlyMovie_WhenDemuxed_ThenFullCanvasFramesAndClockArePreserved(bool prototype) {
    var table = prototype ? 0x8a2 : 0x8c2;
    var head = new byte[table + 80];
    if (!prototype)
      _Put32(head, 0, 0x10000);
    _Put16(head, prototype ? 0 : 0x18, 1);
    _Put16(head, prototype ? 0x0a : 0x22, 8);
    _Put16(head, prototype ? 0x0c : 0x24, 16);
    _Put32(head, prototype ? 0x0e : 0x26, 3);
    _Put32(head, table + 2, 5);
    _Put32(head, table + 0x1c, 1);
    var file = _File(prototype ? "MOVEDFME"u8 : "LPPALPPA"u8, head, [0, 8, 0, 16, 0x42]);
    if (prototype) {
      // The tagged prototype has native big-endian scalar fields.
      foreach (var at in new[] { 0, 0x0a, 0x0c })
        Array.Reverse(file, 0x410 + at, 2);
      foreach (var at in new[] { 0x0e, table + 2, table + 0x1c })
        Array.Reverse(file, 0x410 + at, 4);
      var image = 0x410 + head.Length;
      foreach (var at in new[] { 0, 4, 0x14, 0x400, 0x404, 0x408, 0x40c, image, image + 4 })
        Array.Reverse(file, at, 4);
    }

    var reader = CfdfContainer.FromBytes(file);
    var stream = CfdfContainer.Streams(reader).Single();
    var packet = CfdfContainer.ReadPackets(reader).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Width, Is.EqualTo(16));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(packet.Duration, Is.EqualTo(5));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0, 8, 0, 16, 0x42 }));
      Assert.That(packet.IsKeyFrame, Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void V4BankStitchesAuthoredLoopOrderAndPreservesIndividualSounds() {
    var head = new byte[52];
    _Put32(head, 0, 0x40000);
    _Put32(head, 0x1c, 1);
    _Put32(head, 0x20, 2);
    head[0x24] = 4;
    "Theme"u8[..4].CopyTo(head.AsSpan(0x25));
    var loop = new byte[0x10e + 2 * 26];
    _Put16(loop, 4, 3);
    _Put16(loop, 6, 2);
    _Put16(loop, 8, 1);
    _Put16(loop, 10, 2);
    _Put32(loop, 0x10a, 2);
    _Put32(loop, 0x10e + 4, 3);
    _Put32(loop, 0x10e + 26 + 4, 4);
    var single = new byte[8 + 26];
    _Put32(single, 4, 1);
    _Put32(single, 12, 5);
    single[18] = 3;
    "hit"u8.CopyTo(single.AsSpan(19));
    var file = _File("LPPALPPA"u8, head, loop, single,
      _LegacySound([1, 2, 3], 2), _LegacySound([4, 5], 2), _LegacySound([6], 2));

    var reader = CfdfContainer.FromBytes(file);
    var streams = CfdfContainer.Streams(reader);
    var packets = CfdfContainer.ReadPackets(reader, 0).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(4));
      Assert.That(streams[0].Name, Is.EqualTo("Them"));
      Assert.That(streams[3].Name, Is.EqualTo("hit"));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [4, 5], [1, 2, 3], [4, 5] }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2, 5 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 2, 3, 2 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
    });

    _Put16(loop, 6, 3);
    Assert.Throws<InvalidDataException>(() => CfdfContainer.FromBytes(_File("LPPALPPA"u8, head, loop, single,
      _LegacySound([1, 2, 3], 2), _LegacySound([4, 5], 2), _LegacySound([6], 2))));
  }

  [Test]
  [Category("Unit")]
  public void RevisionOneBankUsesInlineNamesAndLoopSelectors() {
    var head = new byte[0xba + 3 * 24];
    _Put32(head, 0, 0x10000);
    _Put16(head, 0x18, 1);
    _Put16(head, 0x1a, 2);
    _Put16(head, 0x1c, 2);
    _Put16(head, 0x1e, 2);
    _Put16(head, 0x20, 1);
    head[0xba] = 1;
    head[0xbb] = (byte)'A';
    var reader = CfdfContainer.FromBytes(_File("LPPALPPA"u8, head,
      _LegacySound([1], 2), _LegacySound([2, 3], 2), _LegacySound([4, 5, 6], 2)));
    var streams = CfdfContainer.Streams(reader);
    Assert.That(streams.Count, Is.EqualTo(4));
    Assert.That(streams[1].Name, Is.EqualTo("A"));
    Assert.That(CfdfContainer.ReadPackets(reader, 0).Select(p => p.Duration), Is.EqualTo(new long?[] { 3, 2 }));
  }

  private static byte[] _LegacySound(byte[] data, int codec) {
    var result = new byte[0x30 + data.Length];
    _Put32(result, 0, 0x10000);
    _Put16(result, 0x1a, codec);
    _Put32(result, 0x1c, 22050);
    _Put32(result, 0x24, data.Length * (codec == 2 ? 2 : 1));
    _Put32(result, 0x2c, 0x30);
    data.CopyTo(result, 0x30);
    return result;
  }

  [Test]
  [Category("Unit")]
  public void D5TrackThemeUsesAuthoredSelectorsAndExposesNamedChunks() {
    var head = _D5("DEHS"u8, 52);
    var theme = _D5("MHTS"u8, 0x226 + 2 * 26);
    _Put16(theme, 0x1c, 3);
    _Put16(theme, 0x1e, 2);
    _Put16(theme, 0x20, 1);
    _Put16(theme, 0x22, 2);
    _Put32(theme, 0x222, 2);
    _Put32(theme, 0x226 + 4, 2);
    _Put32(theme, 0x226 + 26 + 4, 3);
    theme[0x226 + 10] = 1;
    theme[0x226 + 11] = (byte)'A';
    theme[0x226 + 26 + 10] = 1;
    theme[0x226 + 26 + 11] = (byte)'B';

    var reader = CfdfContainer.FromBytes(_File("KARTTS5D"u8, head, theme,
      _D5Sound([1, 2, 3]), _D5Sound([4, 5])));
    var streams = CfdfContainer.Streams(reader);
    var packets = CfdfContainer.ReadPackets(reader, 0).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(3));
      Assert.That(streams[1].Name, Is.EqualTo("A"));
      Assert.That(streams[2].Name, Is.EqualTo("B"));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [4, 5], [1, 2, 3], [4, 5] }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2, 5 }));
    });
    _Put16(theme, 0x1e, 3);
    Assert.Throws<InvalidDataException>(() => CfdfContainer.FromBytes(_File("KARTTS5D"u8, head, theme,
      _D5Sound([1, 2, 3]), _D5Sound([4, 5]))));
  }

  private static byte[] _D5Sound(byte[] data) {
    var result = _D5("NUOS"u8, 0x34 + data.Length);
    _Put16(result, 0x1a, 2);
    _Put32(result, 0x1c, 22050);
    _Put32(result, 0x28, 1);
    _Put32(result, 0x2c, 0x34);
    _Put32(result, 0x30, result.Length);
    data.CopyTo(result, 0x34);
    return result;
  }

  [Test]
  [Category("Unit")]
  public void V4MovieSchedulesNamedSoundAtFrameTickAndKeepsUntimedSound() {
    var head = new byte[0x87c + 2 * 42];
    _Put32(head, 0, 0x40000);
    _Put32(head, 0x1c, 3);
    _Put16(head, 0x870, 8);
    _Put16(head, 0x872, 16);
    _Put32(head, 0x878, 2);
    _Put32(head, 0x60, 3);
    for (var i = 0; i < 2; ++i) {
      var at = 0x87c + 42 * i;
      _Put16(head, at + 8, 8);
      _Put16(head, at + 10, 16);
      _Put32(head, at + 12, 1);
    }
    _Put32(head, 0x87c + 42 + 16, 2);
    var logic = new byte[0x42];
    logic[0x12] = 3;
    "hit"u8.CopyTo(logic.AsSpan(0x13));
    logic[6] = 1;
    var directory = new byte[8 + 2 * 42];
    _Put32(directory, 4, 2);
    _Put32(directory, 12, 4);
    directory[18] = 3;
    "HIT"u8.CopyTo(directory.AsSpan(19));
    _Put32(directory, 12 + 42, 5);
    directory[18 + 42] = 4;
    "idle"u8.CopyTo(directory.AsSpan(19 + 42));
    var sound = _LegacySound(new byte[1470], 2);
    var reader = CfdfContainer.FromBytes(_File("LPPALPPA"u8, head, [8, 0, 16, 0], logic, directory,
      sound, _LegacySound([1, 2], 2)));
    var streams = CfdfContainer.Streams(reader);
    var video = CfdfContainer.ReadPackets(reader, 0).ToArray();
    var effect = CfdfContainer.ReadPackets(reader, 1).Single();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(3));
      Assert.That(video.Select(p => p.Duration), Is.EqualTo(new long?[] { 3, 4 }));
      Assert.That(streams[1].Name, Is.EqualTo("HIT"));
      Assert.That(effect.PresentationTimestamp, Is.EqualTo(1103));
      Assert.That(effect.Duration, Is.EqualTo(1470));
      Assert.That(streams[2].Name, Is.EqualTo("idle"));
      Assert.That(CfdfContainer.ReadPackets(reader, 2).Single().PresentationTimestamp, Is.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void V4MovieRepeatsBackgroundPlaylistAndClipsAtMovieEnd() {
    var head = new byte[0x87c + 42];
    _Put32(head, 0, 0x40000);
    _Put32(head, 0x1c, 2);
    _Put16(head, 0x870, 8);
    _Put16(head, 0x872, 16);
    _Put32(head, 0x878, 1);
    _Put16(head, 0x87c + 8, 8);
    _Put16(head, 0x87c + 10, 16);
    _Put32(head, 0x87c + 12, 1);
    _Put32(head, 0x64, 2);
    var playlist = new byte[0x10e + 26];
    _Put16(playlist, 4, 1);
    _Put16(playlist, 6, 1);
    _Put32(playlist, 0x10a, 1);
    _Put32(playlist, 0x10e + 4, 3);
    var reader = CfdfContainer.FromBytes(_File("LPPALPPA"u8, head, [8, 0, 16, 0], playlist,
      _LegacySound(new byte[500], 2)));
    var packets = CfdfContainer.ReadPackets(reader, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 500 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 500, 235 }));
      Assert.That(packets[1].Data.Length, Is.EqualTo(500));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packets[1].ContainerPrivateData.Span), Is.EqualTo(265));
    });
  }

  [Test]
  [Category("Unit")]
  public void D5MovieSchedulesNamedEffectAndFiniteHold() {
    var head = _D5("DEHM"u8, 0x7c + 46);
    _Put32(head, 0x1c, 2);
    _Put32(head, 0x60, 3);
    _Put32(head, 0x78, 1);
    _Put32(head, 0x7c + 0x10, 1);
    _Put32(head, 0x7c + 0x14, 2);
    var step = _D5("PETS"u8, 0x429);
    _Put16(step, 0x20, 2);
    _Put16(step, 0x22, 4);
    var logic = _D5("MRFM"u8, 0x42);
    logic[0x1e] = 1;
    logic[0x2a] = 3;
    "hit"u8.CopyTo(logic.AsSpan(0x2b));
    var names = _D5("DNSM"u8, 0x20 + 48);
    _Put32(names, 0x1c, 1);
    _Put32(names, 0x20 + 10, 4);
    names[0x20 + 16] = 3;
    "hit"u8.CopyTo(names.AsSpan(0x20 + 17));
    var sound = _D5Sound(new byte[1470]);
    var reader = CfdfContainer.FromBytes(_File("EVOMEM5D"u8, head, step, logic, names, sound));
    var packet = CfdfContainer.ReadPackets(reader, 0).Single();
    var effect = CfdfContainer.ReadPackets(reader, 1).Single();
    Assert.Multiple(() => {
      Assert.That(CfdfContainer.Streams(reader).Count, Is.EqualTo(2));
      Assert.That(CfdfContainer.Streams(reader)[1].Name, Is.EqualTo("hit"));
      Assert.That(packet.Duration, Is.EqualTo(4));
      Assert.That(effect.PresentationTimestamp, Is.Zero);
      Assert.That(effect.Duration, Is.EqualTo(1470));
    });

    names[0x20 + 6] = 2;
    Assert.Throws<NotSupportedException>(() => CfdfContainer.FromBytes(_File("EVOMEM5D"u8, head, step, logic, names, sound)));
  }

  [Test]
  [Category("Unit")]
  public void D5MovieThemeRepeatsTailAndStopsAtPictureEnd() {
    var head = _D5("DEHM"u8, 0x7c + 46);
    _Put32(head, 0x1c, 2);
    _Put32(head, 0x64, 2);
    _Put32(head, 0x78, 1);
    _Put32(head, 0x7c + 0x10, 1);
    var step = _D5("PETS"u8, 0x429);
    _Put16(step, 0x20, 2);
    _Put16(step, 0x22, 4);
    var theme = _D5("MHTM"u8, 0x226 + 34);
    _Put16(theme, 0x1c, 1);
    _Put16(theme, 0x1e, 1);
    _Put32(theme, 0x222, 1);
    _Put32(theme, 0x226 + 12, 3);
    var reader = CfdfContainer.FromBytes(_File("EVOMEM5D"u8, head, step, theme, _D5Sound(new byte[500])));
    var packets = CfdfContainer.ReadPackets(reader, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 500, 235 }));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packets[1].ContainerPrivateData.Span), Is.EqualTo(265));
    });
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void DFileReservedPositionsDoNotBecomeResources(int type) {
    var file = _File("KARTTS5D"u8, _D5("DEHS"u8, 24), new byte[8], new byte[8], _D5Sound([4, 5]));
    _Put32(file, 0x18, type);
    _Put32(file, 0x1c, 2);
    // Type 0 skips both header offsets. Type 1 has one reserved slot; its other
    // resource is a valid, unrecognised record. Type 2 skips both declared slots.
    if (type != 1)
      _Put32(file, 0x404, 0x400);
    _Put32(file, 0x408, 0x123);
    Assert.That(CfdfContainer.MatchesSignature(file), Is.True);
    var reader = CfdfContainer.FromBytes(file);
    Assert.That(CfdfContainer.ReadPackets(reader).Single().Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
  }

  [Test]
  [Category("Unit")]
  public void RevisionOneMovieSchedulesGroupSelectorsAndHold() {
    var head = new byte[0x8c2 + 2 * 80];
    _Put32(head, 0, 0x10000);
    _Put16(head, 0x18, 2);
    _Put16(head, 0x1a, 1);
    _Put16(head, 0x1c, 1);
    _Put16(head, 0x22, 8);
    _Put16(head, 0x24, 16);
    _Put32(head, 0x26, 2);
    _Put16(head, 0x34, 1);
    _Put16(head, 0x83e, 1);
    _Put32(head, 0x8c2 + 0x1c, 3);
    _Put32(head, 0x8c2 + 0x20, 1);
    _Put16(head, 0x8c2 + 0x1a, 1);
    _Put32(head, 0x8c2 + 80 + 0x1c, 3);
    var reader = CfdfContainer.FromBytes(_File("LPPALPPA"u8, head,
      _LegacySound(new byte[1470], 2), _LegacySound(new byte[500], 2), [8, 0, 16, 0]));
    Assert.Multiple(() => {
      Assert.That(CfdfContainer.ReadPackets(reader, 0).Select(p => p.Duration), Is.EqualTo(new long?[] { 4, 2 }));
      Assert.That(CfdfContainer.ReadPackets(reader, 1).Single().Duration, Is.EqualTo(1470));
      Assert.That(CfdfContainer.ReadPackets(reader, 2).Select(p => p.Duration), Is.EqualTo(new long?[] { 500, 500, 500, 500, 205 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void PrototypeBankExposesOrderedThemeAndIndependentV40Chunks() {
    var header = new byte[0x86];
    BinaryPrimitives.WriteUInt16BigEndian(header, 1);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), 1);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), 1);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), 1);
    // Seed plus five repeats of 64, then 49 => 370 samples.
    byte[] sound = [0, 1, 64, 255, 255, 255, 255, 255, 240];
    var file = _File("MOVEDFME"u8, header, sound, sound);
    foreach (var at in new[] { 0, 4, 0x14, 0x400, 0x404, 0x408 })
      Array.Reverse(file, at, 4);
    var position = 0x40c;
    foreach (var size in new[] { header.Length, sound.Length, sound.Length }) {
      Array.Reverse(file, position, 4);
      Array.Reverse(file, position + 4, 4);
      position += size + 8;
    }
    var reader = CfdfContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(CfdfContainer.Streams(reader).Count, Is.EqualTo(3));
      Assert.That(CfdfContainer.Streams(reader)[0].SampleRate, Is.EqualTo(22255));
      Assert.That(CfdfContainer.ReadPackets(reader, 0).Select(p => p.Duration), Is.EqualTo(new long?[] { 370, 370 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void V4MovieRebasesDistinctWindowOriginsAndSizes() {
    var first = new byte[0x87c + 42];
    var second = new byte[first.Length];
    foreach (var header in new[] { first, second }) {
      _Put32(header, 0, 0x40000);
      _Put32(header, 0x1c, 1);
      _Put16(header, 0x870, 1);
      _Put32(header, 0x878, 1);
      _Put16(header, 0x87c + 8, 1);
      _Put32(header, 0x87c + 12, 1);
    }
    _Put16(first, 0x872, 4);
    _Put16(first, 0x87c + 10, 4);
    _Put16(first, 0x24, 10);
    _Put32(first, 0x2c, 2);
    _Put16(second, 0x872, 2);
    _Put16(second, 0x87c + 10, 2);
    _Put16(second, 0x24, 8);
    var reader = CfdfContainer.FromBytes(_File("LPPALPPA"u8, first, [1, 0, 4, 0], second, [1, 0, 2, 0]));
    var stream = CfdfContainer.Streams(reader).Single();
    var packets = CfdfContainer.ReadPackets(reader).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Width, Is.EqualTo(6));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(packets[0].ContainerPrivateData.Span[12..]), Is.EqualTo(2));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(packets[1].ContainerPrivateData.Span[12..]), Is.Zero);
    });
  }

  [TestCase("LPPALPPA")]
  [TestCase("EVOMEM5D")]
  [TestCase("KARTTS5D")]
  [Category("Unit")]
  public void TaggedDFileSignatureOutranksHeuristicElementaryStreamProbes(string identity) {
    var file = _File(System.Text.Encoding.ASCII.GetBytes(identity), new byte[0x90], new byte[4]);
    Assert.That(CfdfContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfdf));
    Array.Clear(file, 0, 16);
    Assert.That(CfdfContainer.MatchesSignature(file), Is.False);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Cfdf));
  }

  private static byte[] _D5(ReadOnlySpan<byte> tag, int length) {
    var result = new byte[length];
    _Put32(result, 0, 0x50000);
    tag.CopyTo(result.AsSpan(4));
    return result;
  }

  private static byte[] _File(ReadOnlySpan<byte> tag, params byte[][] resources) {
    var start = 0x400 + resources.Length * 4;
    var file = new byte[start + resources.Sum(p => p.Length + 8)];
    _Put32(file, 0, 0x10000);
    _Put32(file, 4, file.Length);
    _Put32(file, 0x14, resources.Length);
    tag.CopyTo(file.AsSpan(0x20));
    for (var i = 0; i < resources.Length; ++i) {
      _Put32(file, 0x400 + 4 * i, start);
      _Put32(file, start, i);
      _Put32(file, start + 4, resources[i].Length);
      resources[i].CopyTo(file, start + 8);
      start += 8 + resources[i].Length;
    }
    return file;
  }

  private static void _Put16(byte[] data, int offset, int value)
    => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);

  private static void _Put32(byte[] data, int offset, int value)
    => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
}

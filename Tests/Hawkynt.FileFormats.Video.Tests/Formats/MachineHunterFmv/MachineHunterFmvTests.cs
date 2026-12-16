using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.MachineHunterFmv.Tests;

[TestFixture]
public sealed class MachineHunterFmvTests {

  [Test]
  [Category("Unit")]
  public void GivenTwoFrames_WhenDemuxed_ThenHeaderAndPacketsArePreserved() {
    var file = _File();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.MachineHunterFmv));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("mh-fmv"));
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(file[6..776]));
      Assert.That(stream.TimeBase.IsKnown, Is.False);
    });
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file[776..792]));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(file[792..]));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long[] { 0, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    });
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.MachineHunterFmv, [stream], packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstPacketSurvives() {
    var container = MachineHunterFmvContainer.FromBytes(_File()[..^1]);
    using var packets = MachineHunterFmvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongSignatureOrShortHeader_WhenOpening_ThenRefused() {
    var file = _File();
    file[0] ^= 1;
    Assert.That(MachineHunterFmvContainer.MatchesSignature(file), Is.False);
    Assert.Throws<InvalidDataException>(() => MachineHunterFmvContainer.FromBytes(file));
    Assert.Throws<InvalidDataException>(() => MachineHunterFmvContainer.FromBytes(_File()[..775]));
  }

  [Test]
  [Category("Unit")]
  public void GivenImpossibleLengthOrRun_WhenWalking_ThenRefused() {
    var file = _File();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(776), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => MachineHunterFmvContainer.ReadPackets(MachineHunterFmvContainer.FromBytes(file)).ToArray());
    file = _File();
    file[785] = 255;
    Assert.Throws<InvalidDataException>(() => MachineHunterFmvContainer.ReadPackets(MachineHunterFmvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenAdditionalAudio_WhenCreatingWriter_ThenRefused() {
    var stream = VideoFormatRegistry.ReadStreams(_File()).Single();
    Assert.Throws<NotSupportedException>(() => MachineHunterFmvWriter.Create(
      [stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
  }

  [Test]
  [Category("ExternalTool")]
  public void GivenRealCorpus_WhenRemuxed_ThenEveryByteIsPreserved() {
    var directory = Environment.GetEnvironmentVariable("MACHINE_HUNTER_FMV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set MACHINE_HUNTER_FMV_SAMPLES to the directory of original AFMV samples.");

    var files = Directory.EnumerateFiles(directory!)
      .Where(file => string.Equals(Path.GetExtension(file), ".fmv", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MachineHunterFmv), path);
      var streams = VideoFormatRegistry.ReadStreams(data);
      var packets = VideoFormatRegistry.ReadPackets(data).ToArray();
      Assert.That(packets.LongLength, Is.EqualTo(streams[0].DeclaredFrameCount), path);
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.MachineHunterFmv, streams, packets,
        VideoFormatRegistry.ReadMetadata(data)), Is.EqualTo(data), path);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoLiteralRuns_WhenApplied_ThenOnlyThosePixelsChange() {
    // One quad: skip four, copy four, skip eight, copy four.
    byte[] packet = [12, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 1, 2, 3, 4, 5, 6, 7, 8, 9];
    var pixels = new byte[24];
    Array.Fill(pixels, (byte)17);
    MachineHunterFmvFrameCoding.Apply(packet, pixels);
    Assert.That(pixels, Is.EqualTo(new byte[] {
      17, 17, 17, 17, 2, 3, 4, 5, 17, 17, 17, 17,
      17, 17, 17, 17, 6, 7, 8, 9, 17, 17, 17, 17,
    }));

    byte[] skipOnly = [4, 0, 0, 0, 1, 0, 0, 0, 6, 0, 0, 0];
    var previous = pixels.ToArray();
    MachineHunterFmvFrameCoding.Apply(skipOnly, pixels);
    Assert.That(pixels, Is.EqualTo(previous));
  }

  [Test]
  [Category("Unit")]
  public void GivenMultipleQuads_WhenApplied_ThenThePixelCursorContinuesAcrossQuads() {
    byte[] packet = [16, 0, 0, 0, 2, 0, 0, 0,
      0, 1, 1, 0, 1, 2, 3, 4,
      1, 0, 0, 1, 5, 6, 7, 8];
    var pixels = new byte[16];
    MachineHunterFmvFrameCoding.Apply(packet, pixels);
    Assert.That(pixels, Is.EqualTo(new byte[] { 1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 5, 6, 7, 8 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenOutOfBoundsOrTruncatedRun_WhenApplied_ThenPixelsRemainUnchanged() {
    byte[] packet = [8, 0, 0, 0, 1, 0, 0, 0, 0, 1, 2, 0, 1, 2, 3, 4];
    byte[] pixels = [9, 9, 9, 9];
    Assert.Throws<InvalidDataException>(() => MachineHunterFmvFrameCoding.Apply(packet, pixels));
    Assert.That(pixels, Is.EqualTo(new byte[] { 9, 9, 9, 9 }));
    Assert.Throws<InvalidDataException>(() => MachineHunterFmvFrameCoding.Apply(packet[..^1], pixels));
    Assert.That(pixels, Is.EqualTo(new byte[] { 9, 9, 9, 9 }));
  }

  private static byte[] _File() {
    var header = new byte[776];
    "AFMV"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 2);
    header[6] = 17;
    header[7] = 42;
    header[775] = 99;
    return [..header,
      8, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 2, 3, 4, 5,
      4, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0];
  }
}

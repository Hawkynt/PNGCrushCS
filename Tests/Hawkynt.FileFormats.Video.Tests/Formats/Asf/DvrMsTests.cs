using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Asf.Tests;

[TestFixture]
public sealed class DvrMsTests {

  [TestCase(0x0050)]
  [TestCase(0x2000)]
  [Category("Unit")]
  public void EmbeddedAudioDeclaration_IsReadAsAudio(int formatTag) {
    var file = _Recording((ushort)formatTag);
    var container = AsfReader.FromBytes(file);
    var audio = AsfContainer.Streams(container)[1];

    Assert.Multiple(() => {
      Assert.That(container.StreamInfos[0].Codec, Is.EqualTo(CodecTag.FromCharacters("DVR ")));
      Assert.That(VideoFormatRegistry.CanDecode(container.StreamInfos[0]), Is.True);
      Assert.That(audio.Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(audio.Codec, Is.EqualTo(new CodecTag((uint)formatTag)));
      Assert.That(audio.CodecPrivateData.Length, Is.EqualTo(18));
      Assert.That(audio.ContainerPrivateData.Length, Is.EqualTo(82));
      Assert.That(AsfContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(container.FileMetadata.Title, Is.EqualTo("News"));
      Assert.That(container.FileMetadata.TextEntries.Any(t => t.Keyword == "WM/MediaStationName" && t.Text == "Station"), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void EncryptedRecording_IsRefusedByName() {
    var error = Assert.Throws<NotSupportedException>(() => AsfReader.FromBytes(_Recording(0x2000, encrypted: true)));
    Assert.That(error!.Message, Does.Contain("DRM"));
  }

  [Test]
  [Category("Unit")]
  public void EncryptedNativeVideo_IsRefusedByName() {
    var file = AsfTestContainer.Build([new AsfTestStream { FourCharacterCode = "DVR ", Encrypted = true }]);
    var error = Assert.Throws<NotSupportedException>(() => AsfReader.FromBytes(file));
    Assert.That(error!.Message, Does.Contain("DRM"));
  }

  [Test]
  [Category("Unit")]
  public void ProtectionAttribute_IsRefusedByName() {
    var file = AsfTestContainer.Build([new AsfTestStream { FourCharacterCode = "DVR " }], descriptors: [
      ("WM/WMRVContentProtected", (ushort)2, new byte[] { 1, 0, 0, 0 })
    ]);

    var error = Assert.Throws<NotSupportedException>(() => AsfReader.FromBytes(file));
    Assert.That(error!.Message, Does.Contain("DRM"));
  }

  [Test]
  [Category("Unit")]
  public void ProtectedPlainAsf_IsStillReadAsAsf() {
    // An ordinary .wmv/.wma with every protection marker DVR-MS refuses: an encrypted stream, a
    // Content Encryption Object and the recorded-TV protection attributes. Plain ASF walks past them.
    var file = AsfTestContainer.Build(
      [new AsfTestStream { Number = 2, Encrypted = true }],
      [new AsfTestPacket { Payloads = [new AsfTestPayload { Stream = 2, Data = new byte[40], KeyFrame = true }] }],
      descriptors: [
        ("WM/WMRVContentProtected", (ushort)2, new byte[] { 1, 0, 0, 0 }),
        ("Is_Protected", (ushort)0, Encoding.Unicode.GetBytes("1\0")),
        ("WM/Flag", (ushort)2, new byte[] { 1, 0 }),
      ],
      recordingMetadata: [("Title", (ushort)0, Encoding.Unicode.GetBytes("Library\0"))],
      padding: 16);
    var padding = file.AsSpan().IndexOf(new Guid("1806D474-CADF-4509-A4BA-9AABCB96AAE8").ToByteArray());
    new Guid("2211B3FB-BD23-11D2-B4B7-00A0C955FC6E").TryWriteBytes(file.AsSpan(padding, 16));

    var container = AsfReader.FromBytes(file);
    var texts = container.FileMetadata.TextEntries;
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Asf));
      Assert.That(AsfContainer.Streams(container).Single().CodecId, Is.Null);
      Assert.That(AsfContainer.ReadPackets(container).Single().Data.Length, Is.EqualTo(40));
      Assert.That(texts.Any(t => t.Keyword == "WM/WMRVContentProtected" && t.Text == "True"), Is.True);
      Assert.That(texts.Any(t => t.Keyword == "Is_Protected" && t.Text == "1"), Is.True);
      Assert.That(texts.Any(t => t.Keyword == "WM/Flag"), Is.False);
      Assert.That(container.FileMetadata.Title, Is.Null);
      Assert.That(container.FileMetadata.ContainerEntries, Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void PlainAsfWriter_IgnoresRecordingRules() {
    var source = AsfReader.FromBytes(AsfTestContainer.Build(
      [new AsfTestStream { Media = AsfTestMedia.Command, Name = "cmd" }],
      [new AsfTestPacket { Payloads = [new AsfTestPayload { Data = [1, 2, 3], KeyFrame = true }] }]));
    var metadata = new VideoMetadata {
      TextEntries = [new("WM/MediaStationName", "Station"), new("WM/WMRVContentProtected", "True")],
      ContainerEntries = [new("ASF/MetadataLibrary", "WM/WMRVContentProtected", 2, new byte[] { 1, 0 })],
    };
    var writer = AsfWriter.Create(source.StreamInfos, metadata);
    foreach (var packet in AsfContainer.ReadPackets(source))
      writer.WritePacket(packet);

    var copy = AsfReader.FromBytes(writer.Finish());
    Assert.Multiple(() => {
      Assert.That(copy.StreamInfos.Single().Kind, Is.EqualTo(MediaStreamKind.Data));
      Assert.That(copy.StreamInfos.Single().Name, Is.Null);
      Assert.That(copy.FileMetadata.TextEntries, Is.Empty);
      Assert.That(AsfContainer.ReadPackets(copy).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedEmbeddedAudio_IsRefused() {
    var file = _Recording(0x0050);
    var audio = file.AsSpan().IndexOf(new Guid("31178C9D-03E1-4528-B582-3DF9DB22F503").ToByteArray());
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(audio - 14), 64);
    Assert.Throws<System.IO.InvalidDataException>(() => AsfReader.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void RecordingAnnotationsAndPackets_SurviveAsfRemux() {
    var source = AsfReader.FromBytes(_Recording(0x2000));
    var writer = AsfWriter.Create(source.StreamInfos, source.FileMetadata);
    foreach (var packet in AsfContainer.ReadPackets(source))
      writer.WritePacket(packet);

    var copy = AsfReader.FromBytes(writer.Finish());
    Assert.Multiple(() => {
      Assert.That(copy.FileMetadata.Title, Is.EqualTo("News"));
      Assert.That(copy.StreamInfos[1].ContainerPrivateData.ToArray(), Is.EqualTo(source.StreamInfos[1].ContainerPrivateData.ToArray()));
      Assert.That(copy.StreamInfos[1].CodecPrivateData.ToArray(), Is.EqualTo(source.StreamInfos[1].CodecPrivateData.ToArray()));
      Assert.That(copy.FileMetadata.TextEntries.Any(t => t.Keyword == "WM/MediaStationName" && t.Text == "Station"), Is.True);
      Assert.That(AsfContainer.ReadPackets(copy, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void RecordingExtension_UsesItsOwnRegistryEntry() {
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.ByExtension(".dvr-ms"), Is.EqualTo(new[] { VideoFormat.DvrMs }));
      Assert.That(VideoFormatRegistry.ByMimeType("video/x-ms-dvr"), Is.EqualTo(VideoFormat.DvrMs));
      Assert.That(VideoFormatRegistry.Detect(_Recording(0x0050)), Is.EqualTo(VideoFormat.DvrMs));
      Assert.That(VideoFormatRegistry.Detect(AsfTestContainer.Build([new AsfTestStream()])), Is.EqualTo(VideoFormat.Asf));
    });
  }

  [Test]
  [Category("Unit")]
  public void OrdinaryMpeg2Stream_CanBeAuthoredAsDvrMs() {
    byte[] data = [0, 0, 1, 0, 0, 8, 0, 0, 1, 1, 0xAA];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var file = VideoFormatRegistry.Mux(VideoFormat.DvrMs, [stream], [new CodedPacket(0, data, 0, IsKeyFrame: true)],
      new VideoMetadata { Title = "Recording" });
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.DvrMs));
      Assert.That(VideoFormatRegistry.ReadStreams(file).Single().Codec, Is.EqualTo(CodecTag.FromCharacters("DVR ")));
      Assert.That(VideoFormatRegistry.ReadPackets(file).Single().Data.ToArray(), Is.EqualTo(data));
      Assert.That(VideoFormatRegistry.ReadMetadata(file).Title, Is.EqualTo("Recording"));
    });
  }

  [Test]
  [Category("Unit")]
  public void DvrMsWriter_RefusesUnrelatedVideoCodec() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("WMV3"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25),
    };
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.DvrMs, [stream], []))!.Message,
      Does.Contain("WMV3"));
  }

  [TestCase(40L, 9u, true)]
  [TestCase(80L, 10u, false)]
  [TestCase(-40L, 9u, true)]
  [TestCase(-1L, 1u, false)]
  [Category("Unit")]
  public void NativeExtensions_OverrideTimestampAndKeyFrame(long time, uint frameFlags, bool keyFrame) {
    var extensions = new byte[2 + 3 + 48 + 4];
    BinaryPrimitives.WriteUInt16LittleEndian(extensions, 3);
    BinaryPrimitives.WriteInt64LittleEndian(extensions.AsSpan(5 + 8),
      time == -1 ? -1 : (time + AsfTestContainer.PREROLL) * 10_000);
    BinaryPrimitives.WriteUInt32LittleEndian(extensions.AsSpan(53), frameFlags);
    var file = AsfTestContainer.Build(
      [new AsfTestStream {
        FourCharacterCode = "DVR ",
        PayloadExtensions = [
          (Guid.Empty, ushort.MaxValue),
          (new Guid("FD3CC02A-06DB-4CFA-801C-7212D38745E4"), 48),
          (new Guid("DD6432CC-E229-40DB-80F6-D26328D2761F"), 4),
        ],
      }],
      [new AsfTestPacket { Payloads = [new AsfTestPayload {
        PresentationTime = 500, KeyFrame = true, ReplicatedExtensions = extensions, Data = [1, 2, 3],
      }] }]);

    var source = AsfReader.FromBytes(file);
    var packet = AsfContainer.ReadPackets(source).Single();
    var writer = AsfWriter.Create(source.StreamInfos, source.FileMetadata);
    writer.WritePacket(packet);
    var copy = AsfContainer.ReadPackets(AsfReader.FromBytes(writer.Finish())).Single();
    Assert.Multiple(() => {
      if (time == -1)
        Assert.That(packet.PresentationTimestamp, Is.Null);
      else
        Assert.That(packet.PresentationTimestamp, Is.EqualTo(time));
      Assert.That(packet.IsKeyFrame, Is.EqualTo(keyFrame));
      Assert.That(copy.PresentationTimestamp, Is.EqualTo(packet.PresentationTimestamp));
      Assert.That(copy.IsKeyFrame, Is.EqualTo(packet.IsKeyFrame));
      Assert.That(copy.Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void MetadataLibrary_ExposesRecordingAttributes() {
    var channel = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(channel, 42);
    var file = AsfTestContainer.Build([new AsfTestStream { FourCharacterCode = "DVR " }],
      recordingMetadata: [
        ("Title", (ushort)0, Encoding.Unicode.GetBytes("News\0")),
        ("WM/MediaOriginalChannel", (ushort)3, channel),
      ]);
    var metadata = AsfReader.FromBytes(file).FileMetadata;
    Assert.Multiple(() => {
      Assert.That(metadata.Title, Is.EqualTo("News"));
      Assert.That(metadata.TextEntries.Any(t => t.Keyword == "WM/MediaOriginalChannel" && t.Text == "42"), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void MetadataLibrary_RefusesProtection() {
    var file = AsfTestContainer.Build([new AsfTestStream { FourCharacterCode = "DVR " }],
      recordingMetadata: [("WM/WMRVContentProtected", (ushort)2, new byte[] { 1, 0, 0, 0 })]);
    Assert.That(Assert.Throws<NotSupportedException>(() => AsfReader.FromBytes(file))!.Message, Does.Contain("DRM"));
  }

  [Test]
  [Category("Unit")]
  public void PicturesSpanningMediaObjects_AreAssembledWithoutChangingBytes() {
    byte[] first = [0, 0, 1, 0xB3, 0x11, 0x22, 0, 0, 1, 0, 0, 8, 0, 0, 1, 1, 0xAB, 0xCD];
    byte[] second = [0, 0, 1, 0, 0, 16, 0, 0, 1, 1, 0xEE, 0, 0, 1, 0xB7];
    var file = AsfTestContainer.Build(
      [new AsfTestStream { FourCharacterCode = "DVR " }],
      [
        new AsfTestPacket { Payloads = [new AsfTestPayload {
          Data = first[..11], PresentationTime = 10, KeyFrame = true, MediaObjectNumber = 1,
        }] },
        new AsfTestPacket { Payloads = [new AsfTestPayload {
          Data = [..first[11..], ..second[..2]], PresentationTime = 40, KeyFrame = true, MediaObjectNumber = 2,
        }] },
        new AsfTestPacket { Payloads = [new AsfTestPayload {
          Data = second[2..], PresentationTime = 80, KeyFrame = true, MediaObjectNumber = 3,
        }] },
      ]);

    var packets = AsfContainer.ReadPackets(AsfReader.FromBytes(file)).ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(first));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(second));
      Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(10L));
      Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(40L));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TwoPicturesInOneObject_ClaimTimestampOnlyOnce() {
    byte[] first = [0, 0, 1, 0, 0, 8, 0, 0, 1, 1, 0xAA];
    byte[] second = [0, 0, 1, 0, 0, 16, 0, 0, 1, 1, 0xBB];
    var file = AsfTestContainer.Build(
      [new AsfTestStream { FourCharacterCode = "DVR " }],
      [new AsfTestPacket { Payloads = [new AsfTestPayload {
        Data = [..first, ..second], PresentationTime = 12, KeyFrame = true,
      }] }]);

    var packets = AsfContainer.ReadPackets(AsfReader.FromBytes(file)).ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(first));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(second));
      Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(12L));
      Assert.That(packets[1].PresentationTimestamp, Is.Null);
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });
  }

  [TestCase(0x0050, 0x2000)]
  [TestCase(0x2000, 0x0050)]
  [Category("Unit")]
  public void EmbeddedAudioTag_UsesConsecutiveFrameEvidence(int declared, int actual) {
    // 32 kb/s, 48 kHz AC-3: 128 bytes; 128 kb/s, 48 kHz MPEG-1 Layer II: 384 bytes.
    var frame = new byte[actual == 0x2000 ? 128 : 384];
    (actual == 0x2000 ? new byte[] { 0x0B, 0x77, 0, 0, 0, 0x40 }
                      : new byte[] { 0xFF, 0xFD, 0x84, 0 }).CopyTo(frame, 0);
    var file = _Recording((ushort)declared, audio: [..frame, ..frame]);
    var source = AsfReader.FromBytes(file);
    Assert.That(source.StreamInfos[1].Codec, Is.EqualTo(new CodecTag((uint)actual)));
    var writer = AsfWriter.Create(source.StreamInfos, source.FileMetadata);
    foreach (var packet in AsfContainer.ReadPackets(source))
      writer.WritePacket(packet);

    var copy = AsfReader.FromBytes(writer.Finish());
    Assert.Multiple(() => {
      Assert.That(copy.StreamInfos[1].Codec, Is.EqualTo(new CodecTag((uint)actual)));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(copy.StreamInfos[1].CodecPrivateData.Span), Is.EqualTo(actual));
    });
  }

  [Test]
  [Category("Unit")]
  public void CommandStream_KeepsItsTypeAndOpaquePackets() {
    var file = AsfTestContainer.Build(
      [new AsfTestStream { FourCharacterCode = "DVR " }, new AsfTestStream { Number = 2, Media = AsfTestMedia.Command }],
      [new AsfTestPacket { Payloads = [new AsfTestPayload { Stream = 2, Data = [1, 2, 3], KeyFrame = true }] }]);
    var source = AsfReader.FromBytes(file);
    var writer = AsfWriter.Create(source.StreamInfos, source.FileMetadata);
    foreach (var packet in AsfContainer.ReadPackets(source))
      writer.WritePacket(packet);

    var copy = AsfReader.FromBytes(writer.Finish());
    Assert.Multiple(() => {
      Assert.That(copy.StreamInfos[1].CodecId, Is.EqualTo("59DACFC0-59E6-11D0-A3AC-00A0C90348F6"));
      Assert.That(AsfContainer.ReadPackets(copy, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
  }

  [TestCase("670AEA80-3A82-11D0-B79B-00AA003767A7", "DVR-MS/NTSC-CC")]
  [TestCase("B88B8A89-B049-4C80-ADCF-5898985E22C1", "DVR-MS/ATSC-CC")]
  [Category("Unit")]
  public void CaptionStream_KeepsNativeDeclarationAndPacket(string identifier, string codecId) {
    var file = _Recording(0x0050);
    var position = file.AsSpan().IndexOf(new Guid("31178C9D-03E1-4528-B582-3DF9DB22F503").ToByteArray());
    new Guid(identifier).TryWriteBytes(file.AsSpan(position, 16));

    var source = AsfReader.FromBytes(file);
    var stream = source.StreamInfos[1];
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Subtitle));
      Assert.That(stream.CodecId, Is.EqualTo(codecId));
    });

    var result = VideoFormatRegistry.Mux(VideoFormat.DvrMs, source.StreamInfos, AsfContainer.ReadPackets(source), source.FileMetadata);
    var copy = AsfReader.FromBytes(result);
    Assert.Multiple(() => {
      Assert.That(copy.StreamInfos[1].Kind, Is.EqualTo(MediaStreamKind.Subtitle));
      Assert.That(copy.StreamInfos[1].CodecId, Is.EqualTo(codecId));
      Assert.That(copy.StreamInfos[1].CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(AsfContainer.ReadPackets(copy, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void TypedMetadata_KeepsRawRecordAndStreamAssociation() {
    var data = new byte[] { 0x12, 0x34, 0x56 };
    var file = AsfTestContainer.Build(
      [new AsfTestStream { FourCharacterCode = "DVR " }],
      [new AsfTestPacket { Payloads = [new AsfTestPayload { Data = [1, 2, 3] }] }],
      descriptors: [("WM/WMRVEndTime", (ushort)4, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })],
      recordingMetadata: [("WM/PrivateCaptionData", (ushort)1, data)],
      recordingMetadataStream: 1);

    var source = AsfReader.FromBytes(file);
    var copy = AsfReader.FromBytes(VideoFormatRegistry.Mux(VideoFormat.DvrMs, source.StreamInfos,
      AsfContainer.ReadPackets(source), source.FileMetadata));
    var typed = copy.FileMetadata.ContainerEntries.Single(e => e.Name == "WM/WMRVEndTime");
    var stream = copy.FileMetadata.ContainerEntries.Single(e => e.Name == "WM/PrivateCaptionData");
    Assert.Multiple(() => {
      Assert.That(typed.DataType, Is.EqualTo(4));
      Assert.That(typed.StreamIndex, Is.Null);
      Assert.That(typed.Value.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
      Assert.That(stream.DataType, Is.EqualTo(1));
      Assert.That(stream.StreamIndex, Is.EqualTo(0));
      Assert.That(stream.Value.ToArray(), Is.EqualTo(data));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Seek_UsesValidIndexOrScansWhenDamaged(bool damaged) {
    byte[] first = [0, 0, 1, 0xB3, 0x11, 0x22, 0, 0, 1, 0, 0, 8, 0, 0, 1, 1, 0xAA];
    byte[] second = [..first[..^1], 0xBB];
    byte[] third = [..first[..^1], 0xCC];
    var file = AsfTestContainer.Build(
      [new AsfTestStream { FourCharacterCode = "DVR " }],
      [
        new AsfTestPacket { Payloads = [new AsfTestPayload { Data = first, PresentationTime = 0, KeyFrame = true, MediaObjectNumber = 1 }] },
        new AsfTestPacket { Payloads = [new AsfTestPayload { Data = second, PresentationTime = 1000, KeyFrame = true, MediaObjectNumber = 2 }] },
        new AsfTestPacket { Payloads = [new AsfTestPayload { Data = third, PresentationTime = 2000, KeyFrame = true, MediaObjectNumber = 3 }] },
      ], preroll: 0);

    // Simple Index Object: file identifier (zero in the fixture), one-second interval,
    // maximum packet count, three entries of packet number + packet count.
    var index = new byte[24 + 32 + 3 * 6];
    new Guid("33000890-E5B1-11CF-89F4-00A0C90349CB").TryWriteBytes(index);
    BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16), (ulong)index.Length);
    BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(40), 10_000_000);
    BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(48), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(52), 3);
    for (var i = 0; i < 3; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(56 + i * 6), damaged ? uint.MaxValue : (uint)i);
      BinaryPrimitives.WriteUInt16LittleEndian(index.AsSpan(60 + i * 6), 1);
    }

    var source = FileFormat.DvrMs.DvrMsContainer.FromBytes([..file, ..index]);
    var packets = FileFormat.DvrMs.DvrMsContainer.ReadPacketsFrom(source, 0, 1500).ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(second));
      Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(1000L));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(third));
    });
  }

  [Test]
  [Category("Unit")]
  public void TypedProtection_CannotBeAuthored() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25),
    };
    var metadata = new VideoMetadata {
      ContainerEntries = [new("ASF/MetadataLibrary", "WM/WMRVContentProtected", 2, new byte[] { 1, 0 })],
    };
    var error = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.DvrMs, [stream],
      [new CodedPacket(0, new byte[] { 1, 2, 3 }, 0)], metadata));
    Assert.That(error!.Message, Does.Contain("DRM"));
  }

  private static byte[] _Recording(ushort formatTag, bool encrypted = false, byte[]? audio = null) {
    var file = AsfTestContainer.Build(
      [
        new AsfTestStream { FourCharacterCode = "DVR " },
        new AsfTestStream {
          Number = 2, Media = AsfTestMedia.Audio, FormatTag = formatTag,
          DeclaredInsideExtendedProperties = true, Encrypted = encrypted, ExtraFormatData = new byte[64],
        },
      ],
      [new AsfTestPacket { Payloads = [new AsfTestPayload { Stream = 2, Data = audio ?? [1, 2, 3] }] }],
      title: "News",
      descriptors: [("WM/MediaStationName", (ushort)0, Encoding.Unicode.GetBytes("Station\0"))]);

    // Replace the ordinary audio declaration with the SBE embedded media layout.
    var type = file.AsSpan().IndexOf(new Guid("F8699E40-5B4D-11CF-A8FD-00805F5C442B").ToByteArray());
    new Guid("3AFB65E2-47EF-40F2-AC2C-70A90D71D343").TryWriteBytes(file.AsSpan(type, 16));
    var data = file.AsSpan(type + 54, 82);
    BinaryPrimitives.WriteUInt16LittleEndian(data[16..], 0);
    data[..18].CopyTo(data[64..]);
    data[..64].Clear();
    new Guid("31178C9D-03E1-4528-B582-3DF9DB22F503").TryWriteBytes(data);
    return file;
  }
}

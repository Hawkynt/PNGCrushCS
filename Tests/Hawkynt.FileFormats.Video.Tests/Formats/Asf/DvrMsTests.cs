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
    var file = AsfTestContainer.Build([new AsfTestStream()], descriptors: [
      ("WM/WMRVContentProtected", (ushort)2, new byte[] { 1, 0, 0, 0 })
    ]);

    var error = Assert.Throws<NotSupportedException>(() => AsfReader.FromBytes(file));
    Assert.That(error!.Message, Does.Contain("DRM"));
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
      Assert.That(copy.FileMetadata.TextEntries.Any(t => t.Keyword == "WM/MediaStationName" && t.Text == "Station"), Is.True);
      Assert.That(AsfContainer.ReadPackets(copy, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void RecordingExtension_UsesTheAsfFamily()
    => Assert.That(VideoFormatRegistry.ByExtension(".dvr-ms"), Does.Contain(VideoFormat.Asf));

  private static byte[] _Recording(ushort formatTag, bool encrypted = false) {
    var file = AsfTestContainer.Build(
      [
        new AsfTestStream { FourCharacterCode = "DVR " },
        new AsfTestStream {
          Number = 2, Media = AsfTestMedia.Audio, FormatTag = formatTag,
          DeclaredInsideExtendedProperties = true, Encrypted = encrypted, ExtraFormatData = new byte[64],
        },
      ],
      [new AsfTestPacket { Payloads = [new AsfTestPayload { Stream = 2, Data = [1, 2, 3] }] }],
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

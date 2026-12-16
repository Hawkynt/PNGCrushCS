using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.KnowledgeAdventure;

namespace Hawkynt.FileFormats.Video.Tests.Formats.KnowledgeAdventure;

[TestFixture]
public sealed class Lzh3ArchiveTests {

  [Test]
  [Category("Unit")]
  public void InterleavedFragmentsReassembleAllMembersInHeaderOrder() {
    var file = _Header("../movie.mov", "audio.wav");
    _Fragment(file, 0, [0x52, 0x49]);
    _Fragment(file, 1, [0x4C, 0x7A]);
    _Fragment(file, 0, [0x46, 0x46, 0x01]);
    _Fragment(file, 1, [0x48, 0x32, 0x02]);
    file.Write([0, 0, 0]);

    var members = Lzh3Archive.Extract(file.ToArray());
    Assert.Multiple(() => {
      Assert.That(members, Has.Length.EqualTo(2));
      Assert.That(members[0].Name, Is.EqualTo("../movie.mov"u8.ToArray()));
      Assert.That(members[0].Data, Is.EqualTo(new byte[] { 0x4C, 0x7A, 0x48, 0x32, 0x02 }));
      Assert.That(members[1].Name, Is.EqualTo("audio.wav"u8.ToArray()));
      Assert.That(members[1].Data, Is.EqualTo(new byte[] { 0x52, 0x49, 0x46, 0x46, 0x01 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void CompleteEofRetainsUnidentifiedMember() {
    var file = _Header("unknown");
    _Fragment(file, 0, [0x12, 0x34]);
    var members = Lzh3Archive.Extract(file.ToArray());
    Assert.That(members[0].Data, Is.EqualTo(new byte[] { 0x12, 0x34 }));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)]
  [Category("Unit")]
  public void PartialFragmentIsRefused(int length) {
    var file = _Header("video");
    byte[] fragment = [0, 1, 0, 0, 0, 0x41, 0x42];
    // Zero bytes is clean EOF; truncate at least one byte of the fragment.
    file.Write(fragment.AsSpan(0, length + 1));
    Assert.Throws<InvalidDataException>(() => Lzh3Archive.Extract(file.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void InvalidMemberSelectorIsRefused() {
    var file = _Header("video");
    _Fragment(file, 1, [1, 2]);
    Assert.Throws<InvalidDataException>(() => Lzh3Archive.Extract(file.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void MissingNameTerminatorIsRefused() {
    var file = _Header("video").ToArray();
    Assert.Throws<InvalidDataException>(() => Lzh3Archive.Extract(file.AsSpan(0, file.Length - 1)));
  }

  [TestCase(0u)]
  [TestCase(9u)]
  [TestCase(uint.MaxValue)]
  [Category("Unit")]
  public void UnsupportedMemberCountIsRefused(uint count) {
    var file = _Header("video").ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), count);
    Assert.Throws<InvalidDataException>(() => Lzh3Archive.Extract(file));
  }

  [Test]
  [Category("Unit")]
  public void DifferentSignatureIsRefused() {
    var file = _Header("video").ToArray();
    "KAMv"u8.CopyTo(file);
    Assert.Throws<InvalidDataException>(() => Lzh3Archive.Extract(file));
  }

  private static MemoryStream _Header(params string[] names) {
    var result = new MemoryStream();
    var header = new byte[64 + names.Length * 8];
    "LzH3"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)names.Length);
    result.Write(header);
    foreach (var name in names) {
      result.Write(System.Text.Encoding.ASCII.GetBytes(name));
      result.WriteByte(0);
    }
    return result;
  }

  private static void _Fragment(MemoryStream output, byte selector, byte[] payload) {
    Span<byte> prefix = stackalloc byte[5];
    prefix.Clear();
    prefix[0] = selector;
    BinaryPrimitives.WriteUInt16LittleEndian(prefix[1..], checked((ushort)(payload.Length - 1)));
    output.Write(prefix);
    output.Write(payload);
  }
}

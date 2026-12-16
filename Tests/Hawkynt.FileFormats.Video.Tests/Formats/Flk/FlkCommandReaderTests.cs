using System;
using System.IO;
using FileFormat.Flk;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Flk;

[TestFixture]
public sealed class FlkCommandReaderTests {

  [TestCase(0x00, -1, FlkOperation.Literal, 0)]
  [TestCase(0x1F, -1, FlkOperation.Literal, 31)]
  [TestCase(0x21, 0x02, FlkOperation.Literal, 258)]
  [TestCase(0x3F, 0xFF, FlkOperation.Literal, 8191)]
  [TestCase(0x45, -1, FlkOperation.Repeat, 5)]
  [TestCase(0x61, 0x23, FlkOperation.Repeat, 291)]
  [TestCase(0x80, -1, FlkOperation.Restore, 0)]
  [TestCase(0xA2, 0x34, FlkOperation.Restore, 564)]
  [TestCase(0xDF, -1, FlkOperation.SkipPixels, 31)]
  [TestCase(0xFF, 0xFF, FlkOperation.SkipPixels, 8191)]
  [TestCase(0xC0, 0x00, FlkOperation.EndLine, 0)]
  [TestCase(0xC0, 0x01, FlkOperation.SkipLines, 1)]
  [TestCase(0xC0, 0xFE, FlkOperation.SkipLines, 254)]
  [TestCase(0xC0, 0xFF, FlkOperation.EndFrame, 0)]
  [Category("Unit")]
  public void GivenDocumentedCommand_WhenRead_ThenOperationAndCountMatch(
    int first, int second, FlkOperation operation, int count) {
    byte[] data = second < 0 ? [(byte)first] : [(byte)first, (byte)second];
    var offset = 0;
    Assert.That(FlkCommandReader.TryRead(data, ref offset, out var command), Is.True);
    Assert.Multiple(() => {
      Assert.That(command.Operation, Is.EqualTo(operation));
      Assert.That(command.Count, Is.EqualTo(count));
      Assert.That(offset, Is.EqualTo(data.Length));
    });
    Assert.That(FlkCommandReader.TryRead(data, ref offset, out _), Is.False);
  }

  [TestCase(0x20)]
  [TestCase(0x60)]
  [TestCase(0xA0)]
  [TestCase(0xC0)]
  [TestCase(0xE0)]
  [Category("Unit")]
  public void GivenIncompleteCommand_WhenRead_ThenCursorDoesNotAdvance(int first) {
    byte[] data = [0x01, (byte)first];
    var offset = 1;
    Assert.Throws<InvalidDataException>(() => FlkCommandReader.TryRead(data, ref offset, out _));
    Assert.That(offset, Is.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void GivenMixedCommands_WhenRead_ThenOnlyCommandBytesAreConsumed() {
    byte[] data = [0x02, 0x61, 0x00, 0xC0, 0xFF, 0x01];
    var offset = 0;
    Assert.That(FlkCommandReader.TryRead(data, ref offset, out var literal), Is.True);
    Assert.That(literal.Count, Is.EqualTo(2));
    Assert.That(FlkCommandReader.TryRead(data, ref offset, out var repeat), Is.True);
    Assert.That(repeat.Count, Is.EqualTo(256));
    Assert.That(FlkCommandReader.TryRead(data, ref offset, out var end), Is.True);
    Assert.That(end.Operation, Is.EqualTo(FlkOperation.EndFrame));
    Assert.That(offset, Is.EqualTo(5));
  }

  [TestCase(-1)]
  [TestCase(2)]
  [Category("Unit")]
  public void InvalidCursorIsRejected(int offset) {
    byte[] data = [0x01];
    Assert.Throws<ArgumentOutOfRangeException>(() => FlkCommandReader.TryRead(data, ref offset, out _));
  }
}

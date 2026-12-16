using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace FileFormat.Lfd.Tests;

[TestFixture]
public sealed class LfdFilmScriptTests {

  [Test]
  [Category("Unit")]
  public void CommandsPreserveTimingLayerAndUnknownOperands() {
    var film = LfdFilmScript.Parse(_Script());
    var actor = film.Objects.Single();

    Assert.Multiple(() => {
      Assert.That(film.DurationTicks, Is.EqualTo(12));
      Assert.That(actor.Type.ToString(), Is.EqualTo("ANIM"));
      Assert.That(actor.Name, Is.EqualTo("actor"));
      Assert.That(actor.ObjectType, Is.EqualTo(3));
      Assert.That(actor.Commands.Select(c => c.Opcode), Is.EqualTo(new ushort[] { 3, 6, 99, 2 }));
      Assert.That(actor.Commands.Select(c => c.Tick), Is.EqualTo(new ushort[] { 7, 7, 7, 7 }));
      Assert.That(actor.Commands[1].Operands, Is.EqualTo(new short[] { -2 }));
      Assert.That(actor.Commands[2].Operands, Is.EqualTo(new short[] { 123, -1 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedObjectsAndMalformedCommandsAreRejected() {
    var bytes = _Script();
    Assert.Throws<InvalidDataException>(() => LfdFilmScript.Parse(bytes[..^1]));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 3);
    Assert.Throws<InvalidDataException>(() => LfdFilmScript.Parse(bytes));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedFilmVersionIsNamed() {
    var bytes = _Script();
    bytes[0] = 5;
    Assert.Throws<NotSupportedException>(() => LfdFilmScript.Parse(bytes));
  }

  private static byte[] _Script() {
    // Version 4, duration 12, one object (ANIM actor), 24 command bytes.
    var bytes = new byte[52];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, 4);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 12);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 1);
    "ANIMactor"u8.CopyTo(bytes.AsSpan(6));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(18), 46);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(24), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 24);

    // TIME(7), LAYER(-2), unknown opcode 99(123, -1), END.
    ReadOnlySpan<byte> commands = [6, 0, 3, 0, 7, 0, 6, 0, 6, 0, 254, 255,
      8, 0, 99, 0, 123, 0, 255, 255, 4, 0, 2, 0];
    commands.CopyTo(bytes.AsSpan(28));
    return bytes;
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Lfd.Tests;

[TestFixture]
public sealed class LfdFilmRendererTests {

  [Test]
  [Category("Unit")]
  public void LayerPositionVisibilityAndPaletteProduceIndependentFrames() {
    var back = _Object("DELT", "back", 3, [3, 0], [6, 100], [13, 1], [2]);
    var front = _Object("DELT", "front", 3, [3, 0], [4, 1, 0, 0, 0], [13, 1], [3, 1], [13, 0], [2]);
    var palette = _Object("PLTT", "colors", 4, [3, 1], [15, 0], [2]);
    var archive = _Archive(("FILM", "scene", _Film(back, front, palette)),
      ("DELT", "back", _Delt(1, 1, 1)), ("DELT", "front", _Delt(2, 2)),
      ("PLTT", "colors", [1, 1, 10, 20, 30]));
    var frames = LfdFilmRenderer.Render(LfdContainer.FromBytes(archive), 0, new byte[768], 3, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(frames.Length, Is.EqualTo(2));
      Assert.That(frames[0].PixelData, Is.EqualTo(new byte[] { 1, 2, 2 }));
      Assert.That(frames[1].PixelData, Is.EqualTo(new byte[] { 1, 1, 1 }));
      Assert.That(frames[0].Palette![3], Is.Zero);
      Assert.That(frames[1].Palette![3..6], Is.EqualTo(new byte[] { 10, 20, 30 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedCommandsAndMissingResourcesAreNamed() {
    var view = _Object("VIEW", "untitled", 2, [3, 0], [18, 12, 4], [2]);
    var archive = _Archive(("FILM", "scene", _Film(view)));
    var error = Assert.Throws<NotSupportedException>(() =>
      LfdFilmRenderer.Render(LfdContainer.FromBytes(archive), 0, new byte[768], 3, 1).ToArray());
    Assert.That(error!.Message, Does.Contain("18").And.Contain("untitled"));

    var actor = _Object("DELT", "absent", 3, [3, 0], [13, 1], [2]);
    archive = _Archive(("FILM", "scene", _Film(actor)));
    var missing = Assert.Throws<InvalidDataException>(() =>
      LfdFilmRenderer.Render(LfdContainer.FromBytes(archive), 0, new byte[768], 3, 1).ToArray());
    Assert.That(missing!.Message, Does.Contain("absent"));
  }

  [Test]
  [Category("Unit")]
  public void IntegerMotionAndClipAdvanceAtEachTick() {
    var actor = _Object("DELT", "actor", 3, [3, 0], [5, 1, 0, 0, 0], [11, 0, 0, 2, 1], [13, 1], [2]);
    var archive = _Archive(("FILM", "scene", _Film(actor)), ("DELT", "actor", _Delt(1, 2)));
    var frames = LfdFilmRenderer.Render(LfdContainer.FromBytes(archive), 0, new byte[768], 3, 1).ToArray();
    Assert.That(frames[0].PixelData, Is.EqualTo(new byte[] { 1, 2, 0 }));
    Assert.That(frames[1].PixelData, Is.EqualTo(new byte[] { 0, 1, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void RegistryRendersFilmWithItsResourceDependenciesAndRawTickIndices() {
    var actor = _Object("DELT", "actor", 3, [3, 0], [13, 1], [3, 1], [4, 1, 0, 0, 0], [2]);
    var palette = _Object("PLTT", "colors", 4, [3, 0], [15, 0], [2]);
    var archive = _Archive(("FILM", "scene", _Film(actor, palette)), ("DELT", "actor", _Delt(1)),
      ("PLTT", "colors", [1, 1, 10, 20, 30, 0]));
    var frames = VideoFormatRegistry.DecodeFrames(archive).ToArray();
    Assert.Multiple(() => {
      Assert.That(frames.Length, Is.EqualTo(2));
      Assert.That(frames.Select(f => f.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(frames[0].Image.Width, Is.EqualTo(320));
      Assert.That(frames[0].Image.PixelData[0], Is.EqualTo(1));
      Assert.That(frames[1].Image.PixelData[0], Is.Zero);
      Assert.That(frames[1].Image.PixelData[1], Is.EqualTo(1));
      Assert.That(frames[1].Image.Palette![3..6], Is.EqualTo(new byte[] { 10, 20, 30 }));
      Assert.That(VideoFormatRegistry.ReadPackets(archive, 0).Single().Data.ToArray(), Is.EqualTo(_Film(actor, palette)));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnimationAdvancesAndWrapsUsingIndividualDarkForcesFrames() {
    var actor = _Object("ANIM", "actor", 3, [3, 0], [7, 1, 0], [8, 1, 0], [13, 1], [2]);
    var first = _Delt(1, 2);
    var second = _Delt(3);
    using var anim = new MemoryStream();
    anim.Write([2, 0]);
    foreach (var frame in new[] { first, second }) {
      var length = new byte[4];
      BinaryPrimitives.WriteInt32LittleEndian(length, frame.Length);
      anim.Write(length);
      anim.Write(frame);
    }
    var archive = _Archive(("FILM", "scene", _Film(actor)), ("ANIM", "actor", anim.ToArray()));
    var frames = LfdFilmRenderer.Render(LfdContainer.FromBytes(archive), 0, new byte[768], 2, 1).ToArray();
    Assert.That(frames[0].PixelData, Is.EqualTo(new byte[] { 3, 0 }));
    Assert.That(frames[1].PixelData, Is.EqualTo(new byte[] { 1, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void VisualPreviewPreservesSoundAndMusicEventsWithoutRequiringExternalAudio() {
    var voice = _Object("VOIC", "speech", 5, [3, 0], [25, 1, 100, 0, 0], [3, 1], [25, 0, 0, 0, 0], [2]);
    var music = _Object("CUST", "CUSTOM", 3, [3, 0], [9, 7], [2]);
    var actor = _Object("DELT", "actor", 3, [3, 0], [13, 1], [2]);
    var script = _Film(voice, music, actor);
    var archive = _Archive(("FILM", "scene", script), ("DELT", "actor", _Delt(1)));
    var events = LfdFilmScript.Parse(script).AudioEvents().ToArray();
    Assert.That(events.Select(e => e.Command.Opcode), Is.EqualTo(new ushort[] { 25, 9, 25 }));
    Assert.That(events.Select(e => e.Command.Tick), Is.EqualTo(new ushort[] { 0, 0, 1 }));
    Assert.That(events[0].Name, Is.EqualTo("speech"));
    Assert.That(VideoFormatRegistry.DecodeFrames(archive).Count(), Is.EqualTo(2));
    Assert.Throws<NotSupportedException>(() =>
      LfdFilmRenderer.Render(LfdContainer.FromBytes(archive), 0, new byte[768], 2, 1).ToArray());
  }

  private static byte[] _Delt(params byte[] pixels) {
    var bytes = new byte[16 + pixels.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)(pixels.Length - 1));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), (ushort)(pixels.Length * 2));
    pixels.CopyTo(bytes, 14);
    return bytes;
  }

  private static byte[] _Object(string type, string name, ushort objectType, params short[][] commands) {
    var length = commands.Sum(c => 2 + 2 * c.Length);
    var bytes = new byte[22 + length];
    Encoding.ASCII.GetBytes(type).CopyTo(bytes, 0);
    Encoding.ASCII.GetBytes(name).CopyTo(bytes, 4);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), bytes.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), objectType);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), (ushort)commands.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), (ushort)length);
    var at = 22;
    foreach (var command in commands) {
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)(2 + 2 * command.Length));
      at += 2;
      foreach (var word in command) {
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at), word);
        at += 2;
      }
    }
    return bytes;
  }

  private static byte[] _Film(params byte[][] objects) {
    var header = new byte[6];
    header[0] = 4;
    header[2] = 2;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)objects.Length);
    return header.Concat(objects.SelectMany(x => x)).ToArray();
  }

  private static byte[] _Archive(params (string Type, string Name, byte[] Payload)[] resources) {
    static byte[] Header(string type, string name, int length) {
      var header = new byte[16];
      Encoding.ASCII.GetBytes(type).CopyTo(header, 0);
      Encoding.ASCII.GetBytes(name).CopyTo(header, 4);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), length);
      return header;
    }
    using var file = new MemoryStream();
    file.Write(Header("RMAP", "resource", resources.Length * 16));
    foreach (var item in resources)
      file.Write(Header(item.Type, item.Name, item.Payload.Length));
    foreach (var item in resources) {
      file.Write(Header(item.Type, item.Name, item.Payload.Length));
      file.Write(item.Payload);
    }
    return file.ToArray();
  }
}

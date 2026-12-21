using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.DiabloCel;

namespace FileFormat.DiabloCl2.Tests;

[TestFixture]
public sealed class DiabloCl2Tests {

  /// <summary>
  /// Two groups, built by hand. Group 1: one 3x34 frame with frame header; every line a fill of
  /// index line+1, except line 1 (clear) and line 33 (literals 20, 21, 22). Group 2: one 3x2 frame,
  /// five clear pixels wrapping onto the second line, then index 30.
  /// </summary>
  private const string _CL2 = "0800000063000000010000000c0000005b0000000a004900000000000000bc0103bc03bc04bc05bc06bc07bc08bc09bc0abc0bbc0cbc0dbc0ebc0fbc10bc11bc12bc13bc14bc15bc16bc17bc18bc19bc1abc1bbc1cbc1dbc1ebc1fbc20bc21fd141516010000000c000000190000000a00000000000000000005ff1e";

  /// <summary>
  /// DevilutionX's cl22clx --width 3 and clx2png (Unlicense, run locally): the groups side by side,
  /// rows from the top, 0xFF where nothing is drawn.
  /// </summary>
  private const string _ORACLE = "141516ffff1e212121ffffff202020ffffff1f1f1fffffff1e1e1effffff1d1d1dffffff1c1c1cffffff1b1b1bffffff1a1a1affffff191919ffffff181818ffffff171717ffffff161616ffffff151515ffffff141414ffffff131313ffffff121212ffffff111111ffffff101010ffffff0f0f0fffffff0e0e0effffff0d0d0dffffff0c0c0cffffff0b0b0bffffff0a0a0affffff090909ffffff080808ffffff070707ffffff060606ffffff050505ffffff040404ffffff030303ffffffffffffffffff010101ffffff";

  private static byte[] _Hex(string hex) => Convert.FromHexString(hex);

  private static byte _At(DiabloFrame frame, int x, int y) => frame.Opaque[y * frame.Width + x] ? frame.Pixels[y * frame.Width + x] : (byte)0xFF;

  [Test]
  [Category("Unit")]
  public void Groups_AndFramesMatchDevilutionXTools() {
    var file = DiabloCl2Reader.FromBytes(_Hex(_CL2));
    var oracle = _Hex(_ORACLE);
    var tall = file.Groups[0][0];
    var small = file.Groups[1][0];
    Assert.Multiple(() => {
      Assert.That(file.Grouped, Is.True);
      Assert.That((tall.Width, tall.Height, small.Width, small.Height), Is.EqualTo((3, 34, 3, 2)));
      for (var y = 0; y < 34; ++y)
        for (var x = 0; x < 6; ++x) {
          var expected = oracle[y * 6 + x];
          var actual = x < 3 ? _At(tall, x, y) : y < 2 ? _At(small, x - 3, y) : (byte)0xFF;
          Assert.That(actual, Is.EqualTo(expected), $"({x},{y})");
        }
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_RoundTripsAndUsesFills() {
    var file = DiabloCl2Reader.FromBytes(_Hex(_CL2));
    var bytes = DiabloCl2Writer.ToBytes(file);
    var back = DiabloCl2Reader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(back.Frames.Select(f => (f.Width, f.Height)), Is.EqualTo(file.Frames.Select(f => (f.Width, f.Height))));
      for (var i = 0; i < file.Frames.Count; ++i) {
        Assert.That(back.Frames[i].Opaque, Is.EqualTo(file.Frames[i].Opaque), $"frame {i}");
        Assert.That(back.Frames[i].Pixels.Where((_, j) => file.Frames[i].Opaque[j]), Is.EqualTo(file.Frames[i].Pixels.Where((_, j) => file.Frames[i].Opaque[j])), $"frame {i}");
      }

      Assert.That(bytes.Length, Is.LessThan(_Hex(_CL2).Length + 64));
    });
  }

  [Test]
  [Category("Unit")]
  public void WidthOfShortFrames_ComesFromTheOpaqueRuns() {
    // One frame, header without a second block, five literals: only width 5 keeps the run on one line.
    var data = _Hex("010000000c0000001c0000000a000000000000000000fb0102030405");
    Assert.That(DiabloCl2Reader.FromBytes(data).Frames[0].Width, Is.EqualTo(5));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Hex(_CL2);
    for (var length = 0; length < bytes.Length; length += 3)
      Assert.That(DiabloCl2Reader.IsValid(bytes.AsSpan(0, length)), Is.False, $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdGroupList_IsRefusedBeforeAllocating() {
    var bytes = _Hex(_CL2);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x7FFFFFFC);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => DiabloCl2Reader.FromBytes(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Vp3;

/// <summary>Writes a Husqvarna Viking / Pfaff VP3 embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>Vp3Writer.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt):
/// the same blocks in the same order. Two things differ on purpose: positions are written exactly
/// (pyembroidery truncates the centre and each block start to whole units), and a stitch longer than
/// a signed 16-bit move is split.
/// </remarks>
public static class Vp3Writer {

  private const int _MaximumShortStep = 127;
  private const int _MaximumLongStep = short.MaxValue;

  /// <summary>The most colour blocks the 16-bit count holds.</summary>
  public const int MaximumBlocks = ushort.MaxValue;

  /// <summary>How far right of and below the pixel the digitizer places its stitches, in units: 1/1000 mm.</summary>
  internal const double PixelOffset = 0.01;

  public static byte[] ToBytes(Vp3File file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!EmbroideryCanvas.Sews(file.Stitches))
      throw new ArgumentException("VP3 requires at least one stitch.", nameof(file));

    var blocks = _Blocks(file.Stitches);
    if (blocks.Count > MaximumBlocks)
      throw new ArgumentException($"VP3 holds at most {MaximumBlocks} colour blocks; this design has {blocks.Count}.", nameof(file));

    var (minX, minY, maxX, maxY) = _Bounds(file.Stitches);
    var width = maxX - minX;
    var height = maxY - minY;
    var centerX = Math.Truncate(maxX - width / 2);
    var centerY = Math.Truncate(maxY - height / 2);
    var ends = 0;
    foreach (var s in file.Stitches)
      if (s.Command == EmbroideryCommand.End)
        ++ends;

    using var output = new MemoryStream();
    output.Write(Vp3File.Signature);
    _String16(output, file.Producer);
    output.Write([0x00, 0x02, 0x00]);
    var fileBlock = _Placeholder(output);
    _String16(output, file.FileNotes);
    _Int32(output, _Scaled(maxX));
    _Int32(output, _Scaled(-minY));
    _Int32(output, _Scaled(minX));
    _Int32(output, _Scaled(-maxY));
    _Int32(output, file.Stitches.Count - ends);
    output.WriteByte(0);
    output.WriteByte((byte)blocks.Count);
    output.WriteByte(12);
    output.WriteByte(0);
    output.WriteByte(1); // one design

    output.Write([0x00, 0x03, 0x00]);
    var designBlock = _Placeholder(output);
    _Int32(output, _Scaled(centerX));
    _Int32(output, _Scaled(-centerY));
    output.Write([0x00, 0x00, 0x00]);
    _Int32(output, (int)Math.Truncate(width / 2) * -100);
    _Int32(output, (int)Math.Truncate(width / 2) * 100);
    _Int32(output, (int)Math.Truncate(height / 2) * -100);
    _Int32(output, (int)Math.Truncate(height / 2) * 100);
    _Int32(output, (int)Math.Truncate(width) * 100);
    _Int32(output, (int)Math.Truncate(height) * 100);
    _String16(output, file.DesignNotes);
    output.Write([0x64, 0x64]);
    _Int32(output, 4096);
    _Int32(output, 0);
    _Int32(output, 0);
    _Int32(output, 4096);
    output.Write("xxPP\x01\0"u8);
    _String16(output, file.DesignProducer);
    _Int16(output, blocks.Count);

    for (var b = 0; b < blocks.Count; ++b) {
      var thread = b < file.Threads.Count ? file.Threads[b] : new EmbroideryThread(EmbroideryCanvas.ThreadColor(file.Threads, b));
      var detail = file.ThreadDetails.Count == blocks.Count ? file.ThreadDetails[b] : null;
      _ColorBlock(output, blocks[b], centerX, centerY, thread, detail);
    }

    _Patch(output, designBlock);
    _Patch(output, fileBlock);
    return output.ToArray();
  }

  /// <summary>A colour block: where it starts and the entries it writes.</summary>
  private sealed record _Block(double StartX, double StartY, List<EmbroideryStitch> Entries);

  /// <summary>Splits the list at colour changes; each block starts where its first stitch starts from.</summary>
  private static List<_Block> _Blocks(IReadOnlyList<EmbroideryStitch> stitches) {
    var blocks = new List<_Block>();
    double x = 0, y = 0;
    var current = new List<EmbroideryStitch>();
    double startX = 0, startY = 0;
    var started = false;

    foreach (var s in stitches) {
      if (s.Command == EmbroideryCommand.ColorChange) {
        blocks.Add(new(started ? startX : x, started ? startY : y, current));
        current = [];
        started = false;
        x = s.X;
        y = s.Y;
        continue;
      }

      if (!started) {
        if (s.Command is EmbroideryCommand.Jump or EmbroideryCommand.SequinEject or EmbroideryCommand.SequinMode or EmbroideryCommand.Stop) {
          x = s.X;
          y = s.Y;
          continue;
        }

        started = true;
        startX = x;
        startY = y;
      }

      current.Add(s);
      x = s.X;
      y = s.Y;
      if (s.Command == EmbroideryCommand.End)
        break;
    }

    blocks.Add(new(started ? startX : x, started ? startY : y, current));
    return blocks;
  }

  private static void _ColorBlock(MemoryStream output, _Block block, double centerX, double centerY, EmbroideryThread thread, Vp3ThreadDetail? detail) {
    output.Write([0x00, 0x05, 0x00]);
    var colorBlock = _Placeholder(output);
    _Int32(output, _Scaled(block.StartX - centerX));
    _Int32(output, _Scaled(-(block.StartY - centerY)));

    if (detail is { Colors.Count: > 0 }) {
      output.WriteByte((byte)detail.Colors.Count);
      output.WriteByte(detail.Transition);
      for (var i = 0; i < detail.Colors.Count; ++i) {
        var c = detail.Colors[i];
        _Int24(output, i == detail.Colors.Count - 1 ? thread.Color : c.Color);
        output.WriteByte(c.Parts);
        _Int16(output, c.Length);
      }

      output.WriteByte(detail.Type);
      output.WriteByte(detail.Weight);
    } else {
      output.Write([0x01, 0x00]);
      _Int24(output, thread.Color);
      output.Write([0x00, 0x00, 0x00, 0x05, 0x28]);
    }

    _String8(output, thread.Catalog);
    _String8(output, thread.Description);
    _String8(output, thread.Brand);

    var lastX = block.StartX;
    var lastY = block.StartY;
    foreach (var s in block.Entries)
      if (s.Command == EmbroideryCommand.Stitch) {
        lastX = s.X;
        lastY = s.Y;
      }

    _Int32(output, _Scaled(lastX - block.StartX));
    _Int32(output, _Scaled(-(lastY - block.StartY)));

    output.Write([0x00, 0x01, 0x00]);
    var stitchBlock = _Placeholder(output);
    output.Write([0x0A, 0xF6, 0x00]);

    var x = block.StartX;
    var y = block.StartY;
    foreach (var s in block.Entries) {
      switch (s.Command) {
        case EmbroideryCommand.End:
          // pyembroidery adds a trim here; a list read from a VP3 already carries the one its file
          // had, if any, so writing only what the list says keeps a file read and written the same.
          goto done;
        case EmbroideryCommand.Trim:
          output.Write([0x80, 0x03]);
          continue;
        case EmbroideryCommand.Stitch:
          break;
        default:
          continue; // VP3 has no jump: the next stitch makes the move.
      }

      var dx = EmbroideryCanvas.Round(s.X - x);
      var dy = EmbroideryCanvas.Round(s.Y - y);
      x += dx;
      y += dy;
      if (Math.Abs(dx) <= _MaximumShortStep && Math.Abs(dy) <= _MaximumShortStep) {
        output.WriteByte((byte)(sbyte)dx);
        output.WriteByte((byte)(sbyte)dy);
        continue;
      }

      do {
        var stepX = Math.Clamp(dx, -_MaximumLongStep, _MaximumLongStep);
        var stepY = Math.Clamp(dy, -_MaximumLongStep, _MaximumLongStep);
        output.Write([0x80, 0x01]);
        _Int16(output, stepX);
        _Int16(output, stepY);
        output.Write([0x80, 0x02]);
        dx -= stepX;
        dy -= stepY;
      } while (dx != 0 || dy != 0);
    }

    done:
    _Patch(output, stitchBlock);
    output.WriteByte(0);
    _Patch(output, colorBlock);
  }

  /// <summary>Plans a picture: one colour block per horizontal run, so that no travel is sewn.</summary>
  internal static Vp3File Digitize(RawImage image) {
    var plan = EmbroideryDigitizer.Digitize(image, "VP3", 10_000, MaximumBlocks, Pec.PecWriter.NamedChart, MaximumBlocks);
    var stitches = new List<EmbroideryStitch>();
    var threads = new List<EmbroideryThread>();
    foreach (var block in plan.Blocks)
    foreach (var (start, end, row) in block.Runs) {
      if (threads.Count != 0)
        stitches.Add(stitches[^1] with { Command = EmbroideryCommand.ColorChange });
      stitches.Add(new(start + PixelOffset, row + PixelOffset, EmbroideryCommand.Jump));
      stitches.Add(new(end + PixelOffset, row + PixelOffset, EmbroideryCommand.Stitch));
      threads.Add(new(block.Color));
    }

    // An empty block at the far corner keeps the canvas when the last rows or columns are bare.
    var cornerX = plan.Width - 1 + PixelOffset;
    var cornerY = plan.Height - 1 + PixelOffset;
    stitches.Add(stitches[^1] with { Command = EmbroideryCommand.ColorChange });
    stitches.Add(new(cornerX, cornerY, EmbroideryCommand.Jump));
    stitches.Add(new(cornerX, cornerY, EmbroideryCommand.End));
    threads.Add(threads[^1]);

    if (threads.Count > MaximumBlocks)
      throw new ArgumentException($"VP3 holds at most {MaximumBlocks} colour blocks and this picture needs one per run, {threads.Count}.", nameof(image));

    return new Vp3File { Stitches = stitches, Threads = threads };
  }

  private static int _Scaled(double value) => checked((int)Math.Round(value * 100, MidpointRounding.ToEven));

  private static long _Placeholder(MemoryStream output) {
    var at = output.Position;
    _Int32(output, 0);
    return at;
  }

  private static void _Patch(MemoryStream output, long at) {
    var end = output.Position;
    output.Position = at;
    _Int32(output, checked((int)(end - at - 4)));
    output.Position = end;
  }

  private static void _Int16(Stream s, int value) {
    Span<byte> b = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(b, unchecked((ushort)value));
    s.Write(b);
  }

  private static void _Int24(Stream s, int value) {
    s.WriteByte((byte)(value >> 16));
    s.WriteByte((byte)(value >> 8));
    s.WriteByte((byte)value);
  }

  private static void _Int32(Stream s, int value) {
    Span<byte> b = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(b, value);
    s.Write(b);
  }

  private static void _String16(Stream s, string value) {
    var bytes = Encoding.BigEndianUnicode.GetBytes(value);
    if (bytes.Length > ushort.MaxValue)
      throw new ArgumentException("VP3 strings hold at most 65535 bytes.", nameof(value));
    _Int16(s, bytes.Length);
    s.Write(bytes);
  }

  private static void _String8(Stream s, string value) {
    var bytes = Encoding.UTF8.GetBytes(value);
    if (bytes.Length > ushort.MaxValue)
      throw new ArgumentException("VP3 strings hold at most 65535 bytes.", nameof(value));
    _Int16(s, bytes.Length);
    s.Write(bytes);
  }

  private static (double MinX, double MinY, double MaxX, double MaxY) _Bounds(IReadOnlyList<EmbroideryStitch> stitches) {
    double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
    double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
    foreach (var s in stitches) {
      minX = Math.Min(minX, s.X);
      minY = Math.Min(minY, s.Y);
      maxX = Math.Max(maxX, s.X);
      maxY = Math.Max(maxY, s.Y);
    }

    return (minX, minY, maxX, maxY);
  }
}

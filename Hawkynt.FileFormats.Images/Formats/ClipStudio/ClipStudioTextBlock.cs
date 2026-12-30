using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.ClipStudio;

/// <summary>A piece of text: what it says, and the picture the application has made of it.</summary>
/// <param name="Text">What it says.</param>
/// <param name="Picture">The number of the stored pixels, or 0.</param>
/// <param name="Left">Where the picture has its left edge.</param>
/// <param name="Top">Where the picture has its upper edge.</param>
/// <param name="IsInBalloon">Whether the place counts from a balloon instead of the layer's origin.</param>
internal sealed record ClipStudioTextBlock(string Text, long Picture, int Left, int Top, bool IsInBalloon) {

  private const int _Bounds = 42;
  private const int _Balloon = 45;
  private const int _Picture = 50;

  /// <summary>Reads the first text of a layer and those that were added to it.</summary>
  public static IReadOnlyList<ClipStudioTextBlock> ReadAll(byte[]? text, byte[]? attributes, byte[]? moreTexts, byte[]? moreAttributes) {
    List<ClipStudioTextBlock> result = [];
    if (text != null || attributes != null)
      result.Add(_Read(text, attributes));

    var (texts, settings) = (_Split(moreTexts), _Split(moreAttributes));
    for (var i = 0; i < Math.Max(texts.Count, settings.Count); ++i)
      result.Add(_Read(i < texts.Count ? texts[i] : default, i < settings.Count ? settings[i] : default));
    return result;
  }

  /// <summary>Takes apart a list whose parts each have their length before them.</summary>
  private static List<ReadOnlyMemory<byte>> _Split(byte[]? data) {
    List<ReadOnlyMemory<byte>> result = [];
    for (var position = 0; data != null && position < data.Length;) {
      var length = _Number(data, position);
      position += 4;
      if (length < 0 || length > data.Length - position)
        throw new InvalidDataException("A list of texts is cut off.");

      result.Add(data.AsMemory(position, length));
      position += length;
    }

    return result;
  }

  private static ClipStudioTextBlock _Read(ReadOnlyMemory<byte> text, ReadOnlyMemory<byte> attributes) {
    var (picture, left, top, isInBalloon) = (0L, 0, 0, false);
    var data = attributes.Span;
    for (var position = 0; position < data.Length;) {
      var id = _Number(data, position);
      var length = _Number(data, position + 4);
      position += 8;
      if (length < 0 || length > data.Length - position)
        throw new InvalidDataException("The settings of a text are cut off.");

      switch (id) {
        case _Bounds when length >= 8:
          (left, top) = (_Number(data, position), _Number(data, position + 4));
          break;
        case _Balloon when length >= 4:
          isInBalloon = _Number(data, position) > 0;
          break;
        case _Picture when length >= 4:
          picture = _Number(data, position);
          break;
      }

      position += length;
    }

    return new(Encoding.UTF8.GetString(text.Span), picture, left, top, isInBalloon);
  }

  private static int _Number(ReadOnlySpan<byte> data, int offset)
    => offset <= data.Length - 4 ? BinaryPrimitives.ReadInt32LittleEndian(data[offset..]) : throw new InvalidDataException("The settings of a text are cut off.");
}

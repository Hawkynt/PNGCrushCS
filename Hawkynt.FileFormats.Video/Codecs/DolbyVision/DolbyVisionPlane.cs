using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>A component of a layer, read at the positions of the luma samples of the base layer.</summary>
internal sealed class DolbyVisionPlane {

  /// <summary>For each target position the first of two neighbouring samples and the weight of the second.</summary>
  private readonly record struct _Axis(int[] Index, float[] Weight);

  private readonly ReadOnlyMemory<byte> _samples;
  private readonly int _width;
  private readonly int _height;
  private readonly _Axis _x;
  private readonly _Axis _y;

  private DolbyVisionPlane(ReadOnlyMemory<byte> samples, int width, int height, _Axis x, _Axis y) {
    this._samples = samples;
    this._width = width;
    this._height = height;
    this._x = x;
    this._y = y;
  }

  /// <summary>The bits per sample and the chroma subsampling of a planar format.</summary>
  /// <exception cref="NotSupportedException">The format is none a Dolby Vision layer can have.</exception>
  internal static (int Depth, int ShiftX, int ShiftY) Describe(PixelFormat format) => format switch {
    PixelFormat.Yuv420P10 => (10, 1, 1),
    PixelFormat.Yuv420P12 => (12, 1, 1),
    PixelFormat.Yuv422P10 => (10, 1, 0),
    PixelFormat.Yuv422P12 => (12, 1, 0),
    PixelFormat.Yuv444P10 => (10, 0, 0),
    PixelFormat.Yuv444P12 => (12, 0, 0),
    _ => throw new NotSupportedException($"A Dolby Vision layer of {format} samples is not described anywhere; they have at least ten bits."),
  };

  /// <summary>Opens the three components of a layer for reading at the size of the base layer.</summary>
  /// <param name="layer">The layer, planar with two bytes a sample, the lower one first.</param>
  /// <param name="width">The width of the base layer.</param>
  /// <param name="height">The height of the base layer.</param>
  /// <param name="location">Where the chroma samples of the layer lie.</param>
  internal static DolbyVisionPlane[] Open(RawImage layer, int width, int height, RawChromaLocation location) {
    var (_, shiftX, shiftY) = Describe(layer.Format);

    // A smaller layer lies on the first column of each pair and between the rows.
    var (layerX, layerY) = (layer.Width < width ? -0.5f : 0, 0f);
    var scaleX = layer.Width < width ? 0.5f : 1;
    var scaleY = layer.Height < height ? 0.5f : 1;
    var (chromaX, chromaY) = location switch {
      RawChromaLocation.Center => (0f, 0f),
      RawChromaLocation.TopLeft => (-0.5f, -0.5f),
      RawChromaLocation.Top => (0f, -0.5f),
      RawChromaLocation.BottomLeft => (-0.5f, 0.5f),
      RawChromaLocation.Bottom => (0f, 0.5f),
      _ => (-0.5f, 0f),
    };

    var chromaWidth = (layer.Width + (1 << shiftX) - 1) >> shiftX;
    var chromaHeight = (layer.Height + (1 << shiftY) - 1) >> shiftY;
    var luma = new DolbyVisionPlane(
      layer.PixelData, layer.Width, layer.Height,
      _Map(width, layer.Width, scaleX, layerX), _Map(height, layer.Height, scaleY, layerY));

    var x = _Map(width, chromaWidth, shiftX == 0 ? scaleX : scaleX / 2, shiftX == 0 ? layerX : layerX + chromaX / scaleX);
    var y = _Map(height, chromaHeight, shiftY == 0 ? scaleY : scaleY / 2, shiftY == 0 ? layerY : layerY + chromaY / scaleY);
    var lumaSize = layer.Width * layer.Height * 2;
    var chromaSize = chromaWidth * chromaHeight * 2;
    return [
      luma,
      new(layer.PixelData.AsMemory(lumaSize, chromaSize), chromaWidth, chromaHeight, x, y),
      new(layer.PixelData.AsMemory(lumaSize + chromaSize, chromaSize), chromaWidth, chromaHeight, x, y),
    ];
  }

  private static _Axis _Map(int length, int samples, float scale, float shift) {
    var index = new int[length];
    var weight = new float[length];
    for (var i = 0; i < length; ++i) {
      var position = Math.Clamp((i + 0.5f - shift) * scale - 0.5f, 0, samples - 1);
      index[i] = Math.Min((int)position, Math.Max(samples - 2, 0));
      weight[i] = position - index[i];
    }

    return new(index, weight);
  }

  /// <summary>Reads one row, interpolated between the nearest samples.</summary>
  internal void ReadRow(int row, Span<float> target) {
    var upper = this._Line(this._y.Index[row]);
    var lower = this._Line(Math.Min(this._y.Index[row] + 1, this._height - 1));
    var down = this._y.Weight[row];
    var right = Math.Min(1, this._width - 1);
    for (var i = 0; i < target.Length; ++i) {
      var index = this._x.Index[i];
      var weight = this._x.Weight[i];
      var top = _Mix(_Sample(upper, index), _Sample(upper, index + right), weight);
      target[i] = down == 0 ? top : _Mix(top, _Mix(_Sample(lower, index), _Sample(lower, index + right), weight), down);
    }
  }

  private ReadOnlySpan<byte> _Line(int row) => this._samples.Span.Slice(row * this._width * 2, this._width * 2);

  private static float _Sample(ReadOnlySpan<byte> line, int index) => BinaryPrimitives.ReadUInt16LittleEndian(line[(index * 2)..]);

  private static float _Mix(float first, float second, float weight) => first + (second - first) * weight;
}

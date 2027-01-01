using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Av2;

/// <summary>Decodes AV2 temporal units into pictures in output order.</summary>
/// <remarks>
/// Every extended layer is a video of its own with its own references. The pictures of the lowest one that
/// appears are handed out; of its embedded layers that show the same moment, the highest.
/// </remarks>
internal sealed class Av2Decoder {
  private const int _GlobalLayer = 31;

  private readonly List<Av2Picture> _ready = [];
  private Av2Picture? _latest;
  private Av2FrameDecoder? _frames;
  private int _layer = -1;
  private bool _awaitsKeyFrame;

  /// <summary>Decodes one temporal unit: open bitstream units, each with its length before it.</summary>
  /// <exception cref="InvalidDataException">The unit is damaged. Decoding goes on at the next key frame.</exception>
  public void Decode(ReadOnlyMemory<byte> unit) {
    var data = unit.ToArray();
    this._latest = null;
    try {
      foreach (var (start, end) in Av2UnitReader.Split(data))
        this._DecodeUnit(data, start, end);
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or NullReferenceException or ArithmeticException) {
      this._awaitsKeyFrame = true;
      this._frames?.Forget();
      if (e is InvalidDataException or NotSupportedException)
        throw;

      throw new InvalidDataException("The AV2 data is damaged.", e);
    }
  }

  /// <summary>Hands out the pictures that wait for a later one.</summary>
  public void Flush() {
    this._latest = null;
    this._frames?.Flush();
  }

  public bool TryTakePicture(out Av2Picture picture) {
    picture = null!;
    if (this._ready.Count == 0)
      return false;

    picture = this._ready[0];
    this._ready.RemoveAt(0);
    return true;
  }

  private void _DecodeUnit(byte[] data, int start, int end) {
    var (type, layer) = Av2UnitReader.ReadHeader(data, start, end);
    if (layer != _GlobalLayer) {
      if (this._layer < 0)
        this._layer = layer;
      if (layer != this._layer)
        return;
    }

    if (this._awaitsKeyFrame) {
      if (type is Av2Constants.ObuClosedLoopKey or Av2Constants.ObuOpenLoopKey)
        this._awaitsKeyFrame = false;
      else if (Av2UnitReader.IsFrame(type))
        return;
    }

    this._frames ??= new(this._Show);
    this._frames.DecodeUnit(data, start, end);
  }

  /// <summary>Queues a picture; within a temporal unit a higher layer takes the place of the one before it.</summary>
  private void _Show(Av2Picture picture) {
    if (this._latest is { } latest && latest.Layer < picture.Layer)
      this._ready.RemoveAt(this._ready.Count - 1);
    this._ready.Add(picture);
    this._latest = picture;
  }
}

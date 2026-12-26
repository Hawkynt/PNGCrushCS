using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// Reassembles an elementary stream delivered in arbitrary pieces into the units the decoder takes,
/// each ending just before the picture start code or sequence header that follows its picture.
/// </summary>
/// <remarks>
/// The cut is FFmpeg's <c>cavs_find_frame_end</c>: once a picture start code (<c>B3</c> or <c>B6</c>)
/// has been seen, the next <c>B3</c>, <c>B6</c> or <c>B0</c> begins the next unit. Containers that
/// deliver whole pictures (the raw stream, a transport stream's PES packets, an AVI chunk) and those
/// that do not (a program stream's 2 KiB packs) then decode alike, because a unit is only complete
/// once the start code after it has arrived — or the stream has ended.
/// </remarks>
internal sealed class CavsUnitAssembler {

  private byte[] _buffer = new byte[4096];
  private int _length;
  private int _scanned;
  private bool _pictureFound;

  /// <summary>Appends bytes and returns every unit they complete.</summary>
  public List<byte[]> Push(ReadOnlySpan<byte> data) {
    if (this._length + data.Length > this._buffer.Length) {
      var size = this._buffer.Length;
      while (size < this._length + data.Length)
        size = checked(size * 2);
      Array.Resize(ref this._buffer, size);
    }

    data.CopyTo(this._buffer.AsSpan(this._length));
    this._length += data.Length;

    var units = new List<byte[]>();
    while (this._TryCut(out var unit))
      units.Add(unit);
    return units;
  }

  /// <summary>Hands back whatever remains as the last unit, if it holds a picture.</summary>
  public byte[]? Finish() {
    var unit = this._buffer.AsSpan(0, this._length).ToArray();
    this._length = 0;
    this._scanned = 0;
    this._pictureFound = false;
    return unit.Length > 0 ? unit : null;
  }

  private bool _TryCut(out byte[] unit) {
    unit = [];
    var data = this._buffer.AsSpan(0, this._length);
    var i = Math.Max(this._scanned, 0);
    for (; i + 3 < data.Length; ++i) {
      if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
        continue;

      var code = data[i + 3];
      if (!this._pictureFound) {
        if (code is CavsDecoderCore.IntraPictureStartCode or CavsDecoderCore.InterPictureStartCode) {
          this._pictureFound = true;
          i += 3;
        }

        continue;
      }

      if (code is CavsDecoderCore.IntraPictureStartCode or CavsDecoderCore.InterPictureStartCode or CavsDecoderCore.SequenceStartCode) {
        unit = data[..i].ToArray();
        data[i..].CopyTo(this._buffer);
        this._length -= i;
        this._scanned = 0;
        this._pictureFound = false;
        return true;
      }
    }

    this._scanned = Math.Max(0, data.Length - 3);
    return false;
  }
}

using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Asf;

/// <summary>Assembles native DVR MPEG video access units from consecutive ASF media objects.</summary>
/// <remarks>
/// H.262 picture, sequence and GOP start codes determine the boundaries; a media object's
/// timestamp belongs to the first unit beginning in that object. The three unscanned bytes
/// at the tail allow a start-code prefix to cross an object boundary.
/// </remarks>
internal sealed class DvrMsPictureAssembler(int streamIndex) {

  private const int _MAX_PENDING = 32 * 1024 * 1024;
  private readonly MemoryStream _buffer = new();
  private readonly List<Mark> _marks = [];
  private long _origin;
  private long _claimed = -1;
  private int _scan;
  private int _start;
  private int _picture = -1;
  private Mark _unitMark;

  private readonly record struct Mark(long Offset, long? Pts, long? Dts, bool Key);

  internal IReadOnlyList<CodedPacket> Add(CodedPacket packet) {
    if (packet.Data.IsEmpty)
      return [];
    if (packet.Data.Length > _MAX_PENDING - this._buffer.Length)
      throw new InvalidDataException("DVR-MS MPEG access unit exceeds the 32 MiB buffering limit.");

    var offset = this._origin + this._buffer.Length;
    this._marks.Add(new(offset, packet.PresentationTimestamp, packet.DecodeTimestamp, packet.IsKeyFrame));
    if (this._buffer.Length == 0)
      this._unitMark = this._Claim(offset);

    this._buffer.Write(packet.Data.Span);
    var result = new List<CodedPacket>();
    var length = (int)this._buffer.Length;
    var bytes = this._buffer.GetBuffer();
    while (this._scan <= length - 4) {
      var at = this._scan++;
      if (bytes[at] != 0 || bytes[at + 1] != 0 || bytes[at + 2] != 1)
        continue;

      var code = bytes[at + 3];
      if (this._picture >= 0 && code is 0 or 0xB3 or 0xB8) {
        result.Add(this._Emit(at));
        this._start = at;
        this._picture = -1;
        this._unitMark = this._Claim(this._origin + at);
      }

      if (code == 0)
        this._picture = at;

      this._scan = at + 3;
    }

    // Keep only the mark covering the next unscanned byte, and any later marks.
    // Earlier media objects cannot introduce a start code that has not already been seen.
    var last = this._marks.FindLastIndex(mark => mark.Offset <= this._origin + this._scan);
    if (last > 0)
      this._marks.RemoveRange(0, last);

    if (this._start != 0) {
      var consumed = this._start;
      var remaining = length - consumed;
      bytes.AsSpan(consumed, remaining).CopyTo(bytes);
      this._buffer.SetLength(remaining);
      this._buffer.Position = remaining;
      this._origin += consumed;
      this._scan -= consumed;
      if (this._picture >= 0)
        this._picture -= consumed;
      this._start = 0;
    }

    return result;
  }

  internal CodedPacket? Finish() => this._buffer.Length == 0 ? null : this._Emit((int)this._buffer.Length);

  private Mark _Claim(long offset) {
    var index = this._marks.FindLastIndex(mark => mark.Offset <= offset);
    if (index < 0 || this._marks[index].Offset <= this._claimed)
      return default;

    var mark = this._marks[index];
    this._claimed = mark.Offset;
    return mark;
  }

  private CodedPacket _Emit(int end) {
    var bytes = this._buffer.GetBuffer();
    // temporal_reference is 10 bits, followed by the three-bit picture_coding_type.
    var key = this._picture >= 0 && end - this._picture >= 6
      ? ((bytes[this._picture + 5] >> 3) & 7) == 1
      : this._unitMark.Key;
    return new(streamIndex, bytes.AsSpan(this._start, end - this._start).ToArray(),
      this._unitMark.Pts, this._unitMark.Dts, IsKeyFrame: key);
  }
}

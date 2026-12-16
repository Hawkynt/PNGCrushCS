using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.J2v;

/// <summary>A forward-only window onto one of the four interleaved logical zlib streams.</summary>
internal sealed class J2vChunkStream(ReadOnlyMemory<byte> data, int index) : Stream {
  private int _at = J2vContainer.HeaderSize;
  private int _part;
  private ReadOnlyMemory<byte> _remaining;

  public override bool CanRead => true;
  public override bool CanSeek => false;
  public override bool CanWrite => false;
  public override long Length => throw new NotSupportedException();
  public override long Position {
    get => throw new NotSupportedException();
    set => throw new NotSupportedException();
  }

  public override int Read(byte[] buffer, int offset, int count) => this.Read(buffer.AsSpan(offset, count));

  public override int Read(Span<byte> buffer) {
    var written = 0;
    while (!buffer.IsEmpty) {
      if (this._remaining.IsEmpty && !this._Next())
        break;
      var count = Math.Min(buffer.Length, this._remaining.Length);
      this._remaining.Span[..count].CopyTo(buffer);
      this._remaining = this._remaining[count..];
      buffer = buffer[count..];
      written += count;
    }
    return written;
  }

  private bool _Next() {
    while (data.Length - this._at >= 4) {
      var declared = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[this._at..]);
      this._at += 4;
      var count = (int)Math.Min(declared, (uint)(data.Length - this._at));
      var at = this._at;
      var part = this._part;
      this._at += count;
      this._part = (this._part + 1) & 3;
      if (part != index || count == 0)
        continue;
      this._remaining = data.Slice(at, count);
      return true;
    }
    return false;
  }

  // This deliberately runs after the frame walk, so a short last chunk does not hide intact
  // earlier frames. A physical truncation is an error even if the inflater found enough pixels.
  internal static bool IsComplete(ReadOnlyMemory<byte> data) {
    var at = J2vContainer.HeaderSize;
    var parts = 0;
    while (at < data.Length) {
      if (data.Length - at < 4)
        return false;
      var count = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);
      at += 4;
      if (count > data.Length - at)
        return false;
      at += (int)count;
      parts = (parts + 1) & 3;
    }
    return parts == 0;
  }

  public override void Flush() { }
  public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
  public override void SetLength(long value) => throw new NotSupportedException();
  public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

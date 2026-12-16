using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Imd;

/// <summary>Read-only Coktel Vision IMD animation container.</summary>
[FormatMimeType("video/x-imd")]
[FormatDetectionPriority(999)]
public sealed class ImdContainer : IVideoContainerReader<ImdContainer> {
  private const int _FIXED_HEADER = 786;
  private static readonly CodecTag _VIDEO = CodecTag.FromCharacters("IMD ");
  private static readonly CodecTag _AUDIO = new(1); // WAVE_FORMAT_PCM (8-bit unsigned)

  private readonly record struct Rectangle(int X, int Y, int Width, int Height);
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _firstFrame;
  private readonly int _positionTable;
  private readonly int _coordinateTable;
  private readonly Rectangle _canvas;
  private readonly Rectangle? _standard;
  private readonly int[] _offsets;
  private readonly int _sliceSize;
  private readonly int _initialSlices;

  public int Version { get; }
  public int Features { get; }
  public int Flags { get; }
  public int FrameCount { get; }
  public int Width => this._canvas.Width;
  public int Height => this._canvas.Height;
  public int X => this._canvas.X;
  public int Y => this._canvas.Y;
  public int AudioSampleRate { get; }
  public ReadOnlyMemory<byte> Palette => this._data.Slice(18, 768);
  public IReadOnlyList<int> FrameOffsets => Array.AsReadOnly(this._offsets);

  public static string PrimaryExtension => ".imd";
  public static string[] FileExtensions => [".imd"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    // No magic: require the known version range, zero handle, plausible dimensions and VGA palette.
    if (header.Length < _FIXED_HEADER || _Word(header, 0) != 0 || header[2] is < 2 or > 4
        || _Word(header, 4) == 0 || _Signed(header, 10) <= 0 || _Signed(header, 12) <= 0
        || _Word(header, 16) < _FIXED_HEADER)
      return null;
    foreach (var channel in header.Slice(18, 768))
      if (channel > 63)
        return null;
    return true;
  }

  public static ImdContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static ImdContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static ImdContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private ImdContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    _Require(0, _FIXED_HEADER, span.Length);
    this.Version = span[2];
    if (_Word(span, 0) != 0 || this.Version < 2)
      throw new NotSupportedException("Not a headered Coktel Vision IMD (zero handle, version >= 2). Pre-IMD is not supported.");
    this.Features = span[3];
    this.Flags = _Word(span, 14);
    this.FrameCount = _Word(span, 4);
    this._canvas = new(_Signed(span, 6), _Signed(span, 8), _Signed(span, 10), _Signed(span, 12));
    if (this.Width <= 0 || this.Height <= 0 || this.FrameCount == 0)
      throw new InvalidDataException("Invalid IMD geometry or frame count.");
    this._firstFrame = _Word(span, 16);
    if (this._firstFrame < _FIXED_HEADER || this._firstFrame >= span.Length)
      throw new InvalidDataException("IMD first-frame offset is outside the file.");
    var header = span[..this._firstFrame];
    var at = _FIXED_HEADER;
    if (this.Version >= 3) {
      var count = _TakeWord(header, ref at);
      if (count > 1)
        throw new InvalidDataException("IMD has more than one standard rectangle.");
      if (count == 1) {
        _Require(at, 8, header.Length);
        this._standard = new(_Signed(header, at), _Signed(header, at + 2), _Signed(header, at + 4), _Signed(header, at + 6));
        at += 8;
      }
    }

    if (this.Version >= 4)
      this._positionTable = _TakeOffset(header, ref at);
    if ((this.Features & 0x80) != 0) {
      this._coordinateTable = _TakeOffset(header, ref at);
      if (this._coordinateTable == 0)
        throw new InvalidDataException("IMD coordinate feature has no coordinate table.");
    }

    if ((this.Features & 0x40) != 0) {
      this.AudioSampleRate = Math.Abs((int)(short)_TakeWord(header, ref at));
      this._sliceSize = (short)_TakeWord(header, ref at);
      var count = (short)_TakeWord(header, ref at);
      this._initialSlices = count < 0 ? -count - 1 : count;
      if (this.AudioSampleRate == 0 || this._sliceSize <= 0 || this._initialSlices > 40)
        throw new InvalidDataException("Invalid IMD audio slice geometry.");
    }

    if ((this.Features & 0x20) != 0) {
      var size = _TakeWord(header, ref at);
      _Require(at, size == 0 ? 8 : 2, header.Length);
      at += size == 0 ? 8 : 2;
    }

    this._offsets = this._positionTable == 0 ? [] : new int[this.FrameCount];
    if (this._positionTable != 0) {
      _Require(this._positionTable, this.FrameCount * 4, span.Length);
      for (var i = 0; i < this.FrameCount; ++i) {
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(span[(this._positionTable + i * 4)..]);
        if (offset < this._firstFrame || offset >= span.Length)
          throw new InvalidDataException("IMD frame position is outside the file.");
        this._offsets[i] = (int)offset;
      }
    }
    if (this._coordinateTable != 0)
      _Require(this._coordinateTable, this.FrameCount * 8, span.Length);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(ImdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var rate = container.AudioSampleRate == 0 ? 12 : container.AudioSampleRate;
    var scale = container.AudioSampleRate == 0 ? 1 : container._sliceSize;
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = _VIDEO, Width = container.Width,
      Height = container.Height, BitsPerPixel = 8, FrameRate = new(rate, scale),
      TimeBase = new(scale, rate), DeclaredFrameCount = container.FrameCount,
      CodecPrivateData = container._data[..container._firstFrame],
    };
    return container.AudioSampleRate == 0 ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = _AUDIO, CodecId = "pcm_u8",
      TimeBase = new(1, rate), SampleRate = rate, Channels = 1, BitsPerSample = 8,
    }];
  }

  public static VideoMetadata Metadata(ImdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var rate = container.AudioSampleRate == 0 ? 12 : container.AudioSampleRate;
    var scale = container.AudioSampleRate == 0 ? 1 : container._sliceSize;
    return new() {
      Duration = TimeSpan.FromSeconds((double)container.FrameCount * scale / rate),
      Streams = container.AudioSampleRate == 0
        ? [new(0, MediaStreamKind.Video, _VIDEO)]
        : [new(0, MediaStreamKind.Video, _VIDEO), new(1, MediaStreamKind.Audio, _AUDIO)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(ImdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._ReadPackets();
  }

  private IEnumerable<CodedPacket> _ReadPackets() {
    var at = this._firstFrame;
    long samples = 0;
    var silence = new byte[this._sliceSize];
    Array.Fill(silence, (byte)128);
    var useIndex = true;
    var logicalFrame = 0;
    for (var frame = 0; frame < this.FrameCount && logicalFrame < this.FrameCount; ++frame, ++logicalFrame) {
      if (frame != 0 && useIndex && this._offsets.Length != 0)
        at = this._offsets[logicalFrame];

      ReadOnlyMemory<byte> palette = default;
      ReadOnlyMemory<byte> picture = default;
      HashSet<int>? visited = null;
      var redirected = false;
      while (true) {
        var recordStart = at;
        var end = this._PacketLimit(at);
        var command = _TakeWord(this._data.Span[..end], ref at);
        if (command == 0xFFF0) {
          _Take(ref at, 2, end);
          command = _TakeWord(this._data.Span[..end], ref at);
        }

        if (command is 0xFFF1 or 0xFFF2 or 0xFFF3) {
          var skip = command switch {
            0xFFF2 => (long)_TakeWord(this._data.Span[..end], ref at),
            0xFFF3 => _TakeDword(this._data.Span[..end], ref at),
            _ => 0,
          };
          _Take(ref at, skip, end);
          break;
        }

        if (command is 0xFF00 or 0xFF01) {
          if (this.AudioSampleRate == 0)
            throw new InvalidDataException("IMD audio command without audio header.");
          var length = this._sliceSize * (command == 0xFF01 ? this._initialSlices : 1);
          var audioAt = _Take(ref at, length, end);
          if (!redirected && length != 0) {
            yield return new(1, this._data.Slice(audioAt, length), samples, samples, length, true);
            samples += length;
          }
          command = _TakeWord(this._data.Span[..end], ref at);
        } else if (!redirected && this.AudioSampleRate != 0) {
          yield return new(1, silence, samples, samples, silence.Length, true);
          samples += silence.Length;
        }

        if (command == 0xFFF4) {
          _Take(ref at, 2, end);
          palette = this._data.Slice(_Take(ref at, 768, end), 768);
          command = _TakeWord(this._data.Span[..end], ref at);
        }

        if (command == 0xFFFD) {
          var target = (short)_TakeWord(this._data.Span[..end], ref at);
          if (this._offsets.Length == 0)
            break;
          if (target < 0 || target >= this._offsets.Length)
            throw new InvalidDataException($"IMD playback jump target {target} is outside the position table.");
          visited ??= [recordStart];
          at = this._offsets[target];
          if (!visited.Add(at))
            throw new InvalidDataException("Cyclic IMD playback jump within one picture.");
          logicalFrame = target - 1;
          redirected = true;
          useIndex = false;
          continue;
        }

        var size = command switch {
          0 => 0L,
          0xFFFC => (long)_TakeDword(this._data.Span[..end], ref at) + 2,
          _ => command + 2L,
        };
        picture = this._data.Slice(_Take(ref at, size, end), (int)size);
        break;
      }
      yield return new(0, picture, frame, frame, 1, frame == 0,
        ContainerPrivateData: this._PictureMetadata(logicalFrame, palette));
    }
  }

  private int _PacketLimit(int offset) {
    var limit = this._data.Length;
    _RestrictToTable(this._positionTable, this.FrameCount * 4);
    _RestrictToTable(this._coordinateTable, this.FrameCount * 8);
    return limit;

    void _RestrictToTable(int table, int size) {
      if (table == 0)
        return;
      if (offset >= table && offset < table + size)
        throw new InvalidDataException("IMD frame starts inside a header table.");
      if (table > offset)
        limit = Math.Min(limit, table);
    }
  }

  private byte[] _PictureMetadata(int frame, ReadOnlyMemory<byte> palette) {
    var rectangle = this._canvas;
    if (frame > 0) {
      rectangle = this._standard ?? rectangle;
      if (this._coordinateTable != 0) {
        var entry = this._data.Span[(this._coordinateTable + frame * 8)..];
        var left = _Signed(entry, 0);
        if (left != -1) {
          var top = _Signed(entry, 2);
          rectangle = new(left, top, _Signed(entry, 4) - left + 1, _Signed(entry, 6) - top + 1);
        }
      }
    }
    // Four signed 32-bit words (x, y, width, height), followed by an optional complete VGA palette.
    var result = new byte[16 + palette.Length];
    BinaryPrimitives.WriteInt32LittleEndian(result, rectangle.X);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), rectangle.Y);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), rectangle.Width);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12), rectangle.Height);
    palette.Span.CopyTo(result.AsSpan(16));
    return result;
  }

  private static ushort _Word(ReadOnlySpan<byte> span, int at) => BinaryPrimitives.ReadUInt16LittleEndian(span[at..]);
  private static short _Signed(ReadOnlySpan<byte> span, int at) => BinaryPrimitives.ReadInt16LittleEndian(span[at..]);

  private static ushort _TakeWord(ReadOnlySpan<byte> span, ref int at)
    => _Word(span, _Take(ref at, 2, span.Length));

  private static uint _TakeDword(ReadOnlySpan<byte> span, ref int at)
    => BinaryPrimitives.ReadUInt32LittleEndian(span[_Take(ref at, 4, span.Length)..]);

  private static int _TakeOffset(ReadOnlySpan<byte> span, ref int at) {
    var offset = _TakeDword(span, ref at);
    if (offset > int.MaxValue)
      throw new InvalidDataException("IMD table offset exceeds the supported file size.");
    return (int)offset;
  }

  private static int _Take(ref int at, long length, int limit) {
    _Require(at, length, limit);
    var start = at;
    at += (int)length;
    return start;
  }

  private static void _Require(int at, long length, int limit) {
    if (at < 0 || length < 0 || at > limit || length > limit - at)
      throw new InvalidDataException($"Truncated or out-of-range IMD structure at byte {at} (length {length}).");
  }
}

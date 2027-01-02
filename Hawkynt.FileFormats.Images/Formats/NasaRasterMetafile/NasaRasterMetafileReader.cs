using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.NasaRasterMetafile;

/// <summary>Reads NASA raster metafiles, after NASA-TM-102588 (1989), Appendix A; see SPEC.md.</summary>
public static class NasaRasterMetafileReader {

  internal const int RecordSize = 512;
  internal const int HeaderWords = 128;
  internal const ushort HeaderOpcode = 0xE000;
  internal const ushort NoOperation = 0xFFFF;
  internal const int MaxChannels = 16;

  /// <summary>Samples a file may always state, whatever its length.</summary>
  private const long _AlwaysAllowedSamples = 1L << 24;

  /// <summary>Samples a file may state for each of its bytes: a run of 4095 pixels takes four.</summary>
  private const long _SamplesPerByte = 1024;

  public static NasaRasterMetafileFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Raster metafile not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static NasaRasterMetafileFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static NasaRasterMetafileFile FromBytes(byte[] data) => FromSpan(data);

  public static NasaRasterMetafileFile FromSpan(ReadOnlySpan<byte> data) {
    if (Claims(data) != true)
      throw new InvalidDataException("This is no raster metafile: it does not open with a header record.");

    // Hypothesis (SPEC.md): little-endian as on the VAX the RMT was defined on; a file opening E0 00 is big-endian.
    var isBigEndian = data[0] == 0xE0;
    var images = new List<NasaRasterImage>();
    var at = 0;
    _Builder? image = null;
    var samplesLeft = Math.Max(_AlwaysAllowedSamples, data.Length * _SamplesPerByte);
    while (at + 2 <= data.Length) {
      var word = _Word(data, at, isBigEndian);
      if (word == HeaderOpcode) {
        if (image != null)
          images.Add(image.Build());
        if (at + RecordSize > data.Length)
          throw new InvalidDataException($"The header record at {at} is cut off.");

        image = new(data.Slice(at, RecordSize), isBigEndian);
        samplesLeft -= image.SampleCount;
        if (samplesLeft < 0)
          throw new InvalidDataException($"The images state more pixels than a file of {data.Length} bytes can draw.");

        at += RecordSize;
        continue;
      }

      if (word == NoOperation) {
        at += 2;
        continue;
      }

      if (image == null)
        throw new InvalidDataException($"The opcode at {at} comes before any header.");

      at = image.Step(data, at, isBigEndian);
    }

    if (image != null)
      images.Add(image.Build());

    return new() { Images = images, IsBigEndian = isBigEndian };
  }

  /// <summary>Whether the bytes open with a header record that makes sense.</summary>
  internal static bool? Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 32)
      return data.Length >= 2 && (data[0], data[1]) is (0x00, 0xE0) or (0xE0, 0x00) ? null : false;

    bool isBigEndian;
    if (data[0] == 0x00 && data[1] == 0xE0)
      isBigEndian = false;
    else if (data[0] == 0xE0 && data[1] == 0x00)
      isBigEndian = true;
    else
      return false;

    if (data[2] != 0 || data[3] != 0)
      return false;

    return _Long(data, 2, isBigEndian) is >= 1 and <= int.MaxValue && _Long(data, 3, isBigEndian) is >= 1 and <= int.MaxValue
      && _Long(data, 4, isBigEndian) <= 1 && _Long(data, 5, isBigEndian) <= 1 && _Long(data, 6, isBigEndian) <= 16
      && _Long(data, 7, isBigEndian) is >= 1 and <= MaxChannels && _Long(data, 8, isBigEndian) <= 24;
  }

  /// <summary>Header word <paramref name="number"/>, counted from 1 as the TM counts them.</summary>
  internal static uint _Long(ReadOnlySpan<byte> header, int number, bool isBigEndian)
    => isBigEndian ? BinaryPrimitives.ReadUInt32BigEndian(header[((number - 1) * 4)..]) : BinaryPrimitives.ReadUInt32LittleEndian(header[((number - 1) * 4)..]);

  internal static ushort _Word(ReadOnlySpan<byte> data, int at, bool isBigEndian)
    => isBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

  /// <summary>The image being read: its header, its table and the channels drawn so far.</summary>
  private sealed class _Builder {

    private readonly int _width, _height, _channelCount, _bitsPerEntry, _dataBits;
    private readonly bool _isColorTable, _isColor;
    private readonly int[] _background;
    private readonly List<int> _table = [];
    private readonly List<int[]> _channels = [];
    private int[]? _current;
    private int _x, _y;

    public _Builder(ReadOnlySpan<byte> header, bool isBigEndian) {
      var words = new int[25];
      for (var number = 2; number <= 24; ++number) {
        var value = _Long(header, number, isBigEndian);
        words[number] = value > int.MaxValue ? throw new InvalidDataException($"Header word {number} is out of range.") : (int)value;
      }

      this._width = words[2];
      this._height = words[3];
      NasaRasterImage.CheckedArea(this._width, this._height);
      this._isColorTable = words[4] == 1;
      this._isColor = words[5] == 1;
      this._bitsPerEntry = words[6];
      this._channelCount = words[7];
      this._dataBits = words[8];
      if (this._channelCount is < 1 or > MaxChannels)
        throw new InvalidDataException($"A raster metafile image has 1 to {MaxChannels} channels, not {this._channelCount}.");

      this._background = words[9..(9 + this._channelCount)];
    }

    /// <summary>The samples of all channels together.</summary>
    public long SampleCount => (long)this._width * this._height * this._channelCount;

    /// <summary>Reads one opcode (two with a continuation) and says where the next one is.</summary>
    public int Step(ReadOnlySpan<byte> data, int at, bool isBigEndian) {
      var (tag, value, next) = _Read(data, at, isBigEndian);
      switch (tag) {
        case NasaRasterMetafileOpcode.ApplicationData:
          return _NextRecord(at);
        case NasaRasterMetafileOpcode.Map:
          this._table.Add(value);
          return next;
        case NasaRasterMetafileOpcode.StartFrame:
          this._EndChannel();
          if (this._channels.Count >= this._channelCount)
            throw new InvalidDataException($"The image has more channels than the {this._channelCount} its header states.");

          this._current = new int[this._width * this._height];
          this._current.AsSpan().Fill(this._background[this._channels.Count]);
          (this._x, this._y) = (0, 0);
          return next;
        case NasaRasterMetafileOpcode.EndFrame:
          this._EndChannel();
          return _NextRecord(at);
        case NasaRasterMetafileOpcode.RunLength: {
          if (next + 2 > data.Length)
            throw new InvalidDataException($"The run at {at} has no intensity or colour number.");

          var (valueTag, run, after) = _Read(data, next, isBigEndian);
          if (valueTag is not (NasaRasterMetafileOpcode.Intensity or NasaRasterMetafileOpcode.ColorNumber))
            throw new InvalidDataException($"The run at {at} is followed by {valueTag}, not by an intensity or a colour number.");

          this._Pixels(value, run);
          return after;
        }
        case NasaRasterMetafileOpcode.PixelData:
          this._Pixels(1, value);
          return next;
        case NasaRasterMetafileOpcode.LoadX:
          this._Pixels(value, this._Background);
          return next;
        case NasaRasterMetafileOpcode.EndLine:
          this._NewLine();
          return next;
        case NasaRasterMetafileOpcode.LoadY:
          if (this._x > 0)
            this._NewLine();

          this._y += value;
          return next;
        case NasaRasterMetafileOpcode.Header or NasaRasterMetafileOpcode.NoOperation:
          return next;
        default:
          throw new InvalidDataException($"The opcode {(int)tag:X} at {at} is not one the raster metafile defines in that place.");
      }
    }

    private int _Background => this._background[Math.Min(this._channels.Count, this._background.Length - 1)];

    private void _Pixels(int count, int value) {
      if (this._current == null)
        throw new InvalidDataException("Pixels come before the start of a channel.");
      if (count < 1)
        throw new InvalidDataException("A run of no pixels is not allowed.");

      // What lies past the right edge or the last line is dropped.
      if (this._y < this._height) {
        var row = this._current.AsSpan(this._y * this._width, this._width);
        var start = Math.Min(this._x, this._width);
        row[start..Math.Min(this._width, (int)Math.Min((long)this._x + count, int.MaxValue))].Fill(value);
      }

      this._x = (int)Math.Min((long)this._x + count, int.MaxValue);
    }

    private void _NewLine() {
      this._x = 0;
      ++this._y;
    }

    private void _EndChannel() {
      if (this._current == null)
        return;

      this._channels.Add(this._current);
      this._current = null;
    }

    public NasaRasterImage Build() {
      this._EndChannel();
      var channels = this._channels.ToList();
      for (var c = channels.Count; c < this._channelCount; ++c) {
        var missing = new int[this._width * this._height];
        missing.AsSpan().Fill(this._background[c]);
        channels.Add(missing);
      }

      return new() {
        Width = this._width,
        Height = this._height,
        IsColorTable = this._isColorTable,
        IsColor = this._isColor,
        BitsPerEntry = this._bitsPerEntry,
        DataBits = this._dataBits,
        Background = this._background,
        ColorTable = this._table.ToArray(),
        Channels = channels,
      };
    }

    private static int _NextRecord(int at) => (at / RecordSize + 1) * RecordSize;

    /// <summary>An opcode and its data, with the high twelve bits of a continuation before it.</summary>
    private static (NasaRasterMetafileOpcode Tag, int Value, int Next) _Read(ReadOnlySpan<byte> data, int at, bool isBigEndian) {
      var word = _Word(data, at, isBigEndian);
      var tag = (NasaRasterMetafileOpcode)(word >> 12);
      if (tag != NasaRasterMetafileOpcode.Continuation || word == NoOperation)
        return (tag, word & 0xFFF, at + 2);

      if (at + 4 > data.Length)
        throw new InvalidDataException($"The continuation at {at} has nothing after it.");

      var low = _Word(data, at + 2, isBigEndian);
      return ((NasaRasterMetafileOpcode)(low >> 12), (word & 0xFFF) << 12 | low & 0xFFF, at + 4);
    }
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.JpegLs;
using FileFormat.Png;

namespace FileFormat.Flir;

/// <summary>Reads FLIR FFF frames: bare (.fff), concatenated (.seq, .csq) or split across the APP1 "FLIR" segments of a
/// radiometric JPEG.</summary>
/// <remarks>Layout from ExifTool's FLIR module and flirpy (see SPEC.md). Frames follow one another: each ends at the
/// furthest of its directory's end and its records' ends, as flirpy walks a SEQ; nothing is found by searching.</remarks>
public static class FlirReader {

  private const int _HeaderSize = 0x40;
  private const int _EntrySize = 0x20;
  private const int _RecordHeaderSize = 0x20;
  private const int _MaxRecords = 4096;
  private const int _MaxFrames = 1 << 20;
  private const long _MaxPixels = 64L << 20;
  private const int _TailSlack = 16;
  private static ReadOnlySpan<byte> _PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

  public static FlirFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static FlirFile FromBytes(byte[] data) => FromSpan(data);

  public static FlirFile FromSpan(ReadOnlySpan<byte> data) {
    if (IsRadiometricJpeg(data)) {
      var fff = JoinJpegSegments(data);
      var frames = _Frames(fff, single: true);
      return new() { Frames = frames, Container = FlirContainer.RadiometricJpeg, Jpeg = data.ToArray() };
    }

    if (!IsFff(data))
      throw new InvalidDataException("Not a FLIR FFF file, sequence or radiometric JPEG.");
    return new() { Frames = _Frames(data, single: false), Container = FlirContainer.Fff };
  }

  /// <summary>Whether the bytes begin an FFF header whose version (100–199) reads in either byte order.</summary>
  public static bool IsFff(ReadOnlySpan<byte> data)
    => data.Length >= _HeaderSize && data[0] == 'F' && data[1] == 'F' && data[2] == 'F' && data[3] == 0 && _VersionOrder(data) is not null;

  /// <summary>Whether a JPEG's marker segments, before its scan, hold an APP1 "FLIR\0" segment. Only the segment's first
  /// eight bytes need be present, so a prefix of the file suffices.</summary>
  public static bool IsRadiometricJpeg(ReadOnlySpan<byte> data) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      return false;
    var at = 2;
    for (var segments = 0; at + 4 <= data.Length && segments < 4096; ++segments) {
      if (data[at] != 0xFF)
        return false;
      int marker = data[at + 1];
      if (marker == 0xFF) {
        ++at;
        continue;
      }
      if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) {
        at += 2;
        continue;
      }
      if (marker is 0xD9 or 0xDA)
        return false;
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
      if (length < 2)
        return false;
      if (marker == 0xE1 && length >= 10 && at + 12 <= data.Length && data.Slice(at + 4, 5).SequenceEqual("FLIR\0"u8))
        return true;
      at += 2 + length;
    }

    return false;
  }

  /// <summary>Joins the FFF data a radiometric JPEG carries in its APP1 "FLIR" segments, ordered by part number.</summary>
  public static byte[] JoinJpegSegments(ReadOnlySpan<byte> data) {
    var parts = new SortedDictionary<int, byte[]>();
    var total = -1;
    foreach (var (marker, payload) in _Segments(data)) {
      if (marker == 0xDA)
        break;
      if (marker != 0xE1 || payload.Length < 8 || !payload[..5].SequenceEqual("FLIR\0"u8))
        continue;
      int part = payload[6], last = payload[7];
      if (total < 0)
        total = last + 1;
      else if (total != last + 1)
        throw new InvalidDataException($"FLIR JPEG segment {part} says {last + 1} parts where the first said {total}.");
      if (part >= total)
        throw new InvalidDataException($"FLIR JPEG segment number {part} exceeds the {total} parts declared.");
      if (!parts.TryAdd(part, payload[8..].ToArray()))
        throw new InvalidDataException($"FLIR JPEG segment {part} appears twice.");
    }

    if (total < 0)
      throw new InvalidDataException("JPEG has no FLIR segment.");
    if (parts.Count != total)
      throw new InvalidDataException($"FLIR JPEG has {parts.Count} of its {total} parts.");
    using var joined = new MemoryStream();
    foreach (var part in parts.Values)
      joined.Write(part);
    return joined.ToArray();
  }

  /// <summary>The header-only facts: geometry of the first frame and how many frames the directories describe.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> data) {
    try {
      ReadOnlySpan<byte> fff;
      byte[]? joined = null;
      if (IsRadiometricJpeg(data)) {
        joined = JoinJpegSegments(data);
        fff = joined;
      } else if (IsFff(data)) {
        fff = data;
      } else {
        return null;
      }

      var (width, height, encoding) = _RawGeometry(fff, 0) ?? throw new InvalidDataException("FLIR frame has no raw data record.");
      var frames = joined is null ? _FrameExtents(fff, single: false).Count : 1;
      return new(width, height, 16, "Gray", encoding.ToString(), frames);
    } catch (InvalidDataException) {
      return null;
    }
  }

  // ------------------------------------------------------------------------------------------------

  private static IEnumerable<(int Marker, byte[] Payload)> _Segments(ReadOnlySpan<byte> data) {
    var list = new List<(int, byte[])>();
    var at = 2;
    while (at + 4 <= data.Length && list.Count < 4096) {
      if (data[at] != 0xFF)
        break;
      int marker = data[at + 1];
      if (marker == 0xFF) {
        ++at;
        continue;
      }
      if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) {
        at += 2;
        continue;
      }
      if (marker == 0xD9)
        break;
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
      if (length < 2 || at + 2 + length > data.Length)
        break;
      list.Add((marker, data.Slice(at + 4, length - 2).ToArray()));
      if (marker == 0xDA)
        break;
      at += 2 + length;
    }

    return list;
  }

  /// <summary>True for a big-endian header, false for little-endian, null where neither reading gives a version.</summary>
  private static bool? _VersionOrder(ReadOnlySpan<byte> header) {
    var little = BinaryPrimitives.ReadUInt32LittleEndian(header[0x14..]);
    if (little is >= 100 and < 200)
      return false;
    var big = BinaryPrimitives.ReadUInt32BigEndian(header[0x14..]);
    return big is >= 100 and < 200 ? true : null;
  }

  private readonly record struct Entry(int Type, int Subtype, uint Version, uint Index, long Offset, long Length, uint Parent, uint Object, uint Checksum);

  private static (bool BigEndian, int Version, string Creator, List<Entry> Entries, long End) _Directory(ReadOnlySpan<byte> data, long frame) {
    if (frame + _HeaderSize > data.Length)
      throw new InvalidDataException("FLIR FFF header lies outside the file.");
    var header = data.Slice((int)frame, _HeaderSize);
    if (!(header[0] == 'F' && header[1] == 'F' && header[2] == 'F' && header[3] == 0))
      throw new InvalidDataException($"No FFF header at {frame}.");
    var big = _VersionOrder(header) ?? throw new InvalidDataException("FLIR FFF version is not one of 100–199.");
    uint U32(ReadOnlySpan<byte> s, int at) => big ? BinaryPrimitives.ReadUInt32BigEndian(s[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(s[at..]);
    int U16(ReadOnlySpan<byte> s, int at) => big ? BinaryPrimitives.ReadUInt16BigEndian(s[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(s[at..]);

    var version = (int)U32(header, 0x14);
    var directory = (long)U32(header, 0x18);
    var count = (long)U32(header, 0x1C);
    if (count > _MaxRecords)
      throw new InvalidDataException($"FLIR FFF directory claims {count} records.");
    var directoryEnd = directory + count * _EntrySize;
    if (directory < _HeaderSize || frame + directoryEnd > data.Length)
      throw new InvalidDataException("FLIR FFF record directory lies outside the file.");
    var creatorSpan = header.Slice(4, 16);
    var nul = creatorSpan.IndexOf((byte)0);
    var creator = Encoding.Latin1.GetString(nul < 0 ? creatorSpan : creatorSpan[..nul]);

    var entries = new List<Entry>();
    var end = directoryEnd;
    for (var i = 0; i < count; ++i) {
      var e = data.Slice((int)(frame + directory + i * _EntrySize), _EntrySize);
      var type = U16(e, 0);
      if (type == 0)
        continue;
      var entry = new Entry(type, U16(e, 2), U32(e, 4), U32(e, 8), U32(e, 0x0C), U32(e, 0x10), U32(e, 0x14), U32(e, 0x18), U32(e, 0x1C));
      var overrun = frame + entry.Offset + entry.Length - data.Length;
      // A record must start inside the data; only its end may reach into the slack.
      if (entry.Offset < _HeaderSize || frame + entry.Offset > data.Length || overrun > _TailSlack)
        throw new InvalidDataException($"FLIR record {i} (type 0x{type:X2}) runs past the end of the file.");
      end = Math.Max(end, entry.Offset + entry.Length);
      if (overrun > 0)
        // The last frame of a sequence may count padding its file lacks (a CSQ ending in its JPEG-LS end marker,
        // four bytes short): the record keeps what is there, and its codec decides whether that is whole.
        entry = entry with { Length = entry.Length - overrun };
      entries.Add(entry);
    }

    return (big, version, creator, entries, end);
  }

  private static List<(long Offset, long Length)> _FrameExtents(ReadOnlySpan<byte> data, bool single) {
    var frames = new List<(long, long)>();
    long at = 0;
    while (at + _HeaderSize <= data.Length && frames.Count < _MaxFrames) {
      var (_, _, _, _, end) = _Directory(data, at);
      frames.Add((at, end));
      if (single)
        break;
      at += end;
      if (at + _HeaderSize > data.Length)
        break;
      if (!IsFff(data[(int)at..]))
        break;
    }

    if (frames.Count == 0)
      throw new InvalidDataException("FLIR data holds no frame.");
    return frames;
  }

  private static (int Width, int Height, FlirRawEncoding Encoding)? _RawGeometry(ReadOnlySpan<byte> data, long frame) {
    var (big, _, _, entries, _) = _Directory(data, frame);
    foreach (var entry in entries) {
      if (entry.Type != FlirRecord.RawData)
        continue;
      var record = data.Slice((int)(frame + entry.Offset), (int)entry.Length);
      var (width, height, _) = _RawHeader(record, big);
      var body = record[_RecordHeaderSize..];
      var encoding = body.Length >= 8 && body[..8].SequenceEqual(_PngSignature) ? FlirRawEncoding.Png
        : body.Length >= 3 && body[0] == 0xFF && body[1] == 0xD8 && body[2] == 0xFF ? FlirRawEncoding.JpegLs
        : FlirRawEncoding.Uncompressed;
      return (width, height, encoding);
    }

    return null;
  }

  /// <summary>The 32-byte header of a raw data record: word 0 is 2 in the record's own byte order, then width and height.</summary>
  private static (int Width, int Height, bool Little) _RawHeader(ReadOnlySpan<byte> record, bool bigDirectory) {
    if (record.Length < _RecordHeaderSize)
      throw new InvalidDataException("FLIR raw data record is shorter than its header.");
    var mark = bigDirectory ? BinaryPrimitives.ReadUInt16BigEndian(record) : BinaryPrimitives.ReadUInt16LittleEndian(record);
    var little = bigDirectory ? mark >= 0x100 : mark < 0x100;
    var head = record[.._RecordHeaderSize].ToArray();
    int U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(at));
    if (U16(0) != 2)
      throw new InvalidDataException("FLIR raw data record has no byte order mark.");
    int width = U16(2), height = U16(4);
    if (width < 1 || height < 1 || (long)width * height > _MaxPixels)
      throw new InvalidDataException($"FLIR raw image geometry {width}×{height} is not plausible.");
    return (width, height, little);
  }

  private static List<FlirFrame> _Frames(ReadOnlySpan<byte> data, bool single) {
    var frames = new List<FlirFrame>();
    foreach (var (offset, _) in _FrameExtents(data, single))
      frames.Add(_Frame(data, offset));
    return frames;
  }

  private static FlirFrame _Frame(ReadOnlySpan<byte> data, long frame) {
    var (big, version, creator, entries, _) = _Directory(data, frame);
    var records = new List<FlirRecord>(entries.Count);
    var previews = new List<byte[]>();
    FlirCameraInfo? camera = null;
    (int Width, int Height, ushort[] Counts, FlirRawEncoding Encoding)? raw = null;
    foreach (var entry in entries) {
      var bytes = data.Slice((int)(frame + entry.Offset), (int)entry.Length).ToArray();
      records.Add(new(entry.Type, entry.Subtype, entry.Version, entry.Index, entry.Parent, entry.Object, entry.Checksum, bytes));
      switch (entry.Type) {
        case FlirRecord.RawData when raw is null:
          raw = _Counts(bytes, big);
          break;
        case FlirRecord.CameraInfo when camera is null && bytes.Length > 0:
          // A short or broken calibration record leaves the counts readable, only without temperatures.
          try {
            camera = FlirCameraInfo.FromRecord(bytes);
          } catch (InvalidDataException) {
            camera = null;
          }
          break;
        case FlirRecord.EmbeddedImage when bytes.Length > _RecordHeaderSize:
          var picture = bytes.AsSpan(_RecordHeaderSize);
          if ((picture.Length >= 3 && picture[0] == 0xFF && picture[1] == 0xD8 && picture[2] == 0xFF) || (picture.Length >= 8 && picture[..8].SequenceEqual(_PngSignature)))
            previews.Add(picture.ToArray());
          break;
      }
    }

    if (raw is not { } r)
      throw new InvalidDataException("FLIR frame has no raw data record.");
    return new() {
      Width = r.Width,
      Height = r.Height,
      Counts = r.Counts,
      Encoding = r.Encoding,
      CameraInfo = camera,
      Previews = previews,
      Records = records,
      BigEndianDirectory = big,
      FormatVersion = version,
      Creator = creator,
    };
  }

  private static (int Width, int Height, ushort[] Counts, FlirRawEncoding Encoding) _Counts(byte[] record, bool bigDirectory) {
    var (width, height, little) = _RawHeader(record, bigDirectory);
    var body = record.AsSpan(_RecordHeaderSize);
    var count = width * height;
    if (body.Length >= 8 && body[..8].SequenceEqual(_PngSignature)) {
      var png = _Embedded("PNG", body, static b => PngFile.ToRawImage(PngReader.FromSpan(b)));
      _CheckGeometry(png, width, height, "PNG");
      var grey = png.Format == PixelFormat.Gray16 ? png.PixelData : throw new InvalidDataException($"FLIR raw PNG is {png.Format}, not sixteen-bit grey.");
      var counts = new ushort[count];
      // FLIR writes the PNG's sixteen-bit samples byte-swapped: the PNG's big-endian word holds a little-endian count.
      for (var i = 0; i < count; ++i)
        counts[i] = BinaryPrimitives.ReadUInt16LittleEndian(grey.AsSpan(i * 2));
      return (width, height, counts, FlirRawEncoding.Png);
    }

    if (body.Length >= 3 && body[0] == 0xFF && body[1] == 0xD8 && body[2] == 0xFF) {
      var jls = _Embedded("JPEG-LS", body, static b => JpegLsFile.ToRawImage(JpegLsReader.FromSpan(b)));
      _CheckGeometry(jls, width, height, "JPEG-LS");
      if (jls.Format != PixelFormat.Gray16)
        throw new InvalidDataException($"FLIR raw JPEG-LS is {jls.Format}, not sixteen-bit grey.");
      var counts = new ushort[count];
      for (var i = 0; i < count; ++i)
        counts[i] = BinaryPrimitives.ReadUInt16BigEndian(jls.PixelData.AsSpan(i * 2));
      return (width, height, counts, FlirRawEncoding.JpegLs);
    }

    // Checked before allocating: a short record cannot make the reader reserve room for a full sensor.
    if (body.Length < count * 2L)
      throw new InvalidDataException($"FLIR raw data holds {body.Length} bytes for {width}×{height} sixteen-bit counts.");
    var samples = new ushort[count];
    for (var i = 0; i < count; ++i)
      samples[i] = little ? BinaryPrimitives.ReadUInt16LittleEndian(body[(i * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(body[(i * 2)..]);
    return (width, height, samples, FlirRawEncoding.Uncompressed);
  }

  /// <summary>Decodes a picture embedded in a record; whatever a broken stream makes the codec throw becomes the reader's own error.</summary>
  internal static RawImage _Embedded(string codec, ReadOnlySpan<byte> stream, Func<byte[], RawImage> decode) {
    var bytes = stream.ToArray();
    try {
      return decode(bytes);
    } catch (Exception ex) when (ex is not InvalidDataException and not OutOfMemoryException) {
      throw new InvalidDataException($"FLIR embedded {codec} stream is broken: {ex.Message}", ex);
    }
  }

  private static void _CheckGeometry(RawImage image, int width, int height, string codec) {
    if (image.Width != width || image.Height != height)
      throw new InvalidDataException($"FLIR raw {codec} is {image.Width}×{image.Height}; its record says {width}×{height}.");
  }
}

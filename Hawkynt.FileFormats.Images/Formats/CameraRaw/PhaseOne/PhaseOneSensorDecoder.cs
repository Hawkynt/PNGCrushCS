using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace FileFormat.CameraRaw;

/// <summary>Phase One private Raw directory and EIP package reader.</summary>
/// <remarks>Rung 1: LibRaw's parse_phase_one and Phase One loaders, and RawSpeed's IiqDecoder.
/// See THIRD-PARTY-NOTICE.PhaseOne.txt for provenance.</remarks>
internal static class PhaseOneSensorDecoder {
  private const int _MaxSamples = 1 << 28;
  private const int _MaxPackageMember = 1 << 29;

  internal static bool Claims(ReadOnlySpan<byte> data) => _FindHeader(data) >= 0;
  internal static bool IsZip(ReadOnlySpan<byte> data) => data.StartsWith("PK\x03\x04"u8);

  private static int _FindHeader(ReadOnlySpan<byte> data) {
    for (var at = 0; at < 32 && at <= data.Length - 8; ++at) {
      var mark = data.Slice(at, 4);
      if (mark.SequenceEqual("IIII"u8) && data.Slice(at + 5, 3).SequenceEqual("waR"u8)
          || mark.SequenceEqual("MMMM"u8) && data.Slice(at + 4, 3).SequenceEqual("Raw"u8))
        return at;
    }
    return -1;
  }

  private static bool _IsRawMember(ZipArchiveEntry entry)
    => entry.Name.EndsWith(".iiq", StringComparison.OrdinalIgnoreCase) || entry.Name.EndsWith(".cap", StringComparison.OrdinalIgnoreCase);

  private static ZipArchiveEntry _Member(ZipArchive zip) {
    ZipArchiveEntry? found = null;
    foreach (var entry in zip.Entries) {
      if (!_IsRawMember(entry))
        continue;
      if (found != null)
        throw new InvalidDataException("A Phase One EIP must contain exactly one IIQ or CAP member.");
      found = entry;
    }
    if (found == null || found.Length < 12 || found.Length > _MaxPackageMember)
      throw new InvalidDataException("The EIP contains no supported Phase One raw member, or the member is too large.");
    return found;
  }

  internal static bool ClaimsPackage(ReadOnlySpan<byte> data) {
    if (!IsZip(data))
      return false;
    try {
      using var stream = new MemoryStream(data.ToArray(), false);
      using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
      var entry = _Member(zip);
      using var raw = entry.Open();
      Span<byte> header = stackalloc byte[(int)Math.Min(40, entry.Length)];
      raw.ReadExactly(header);
      return Claims(header);
    } catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException) {
      return false;
    }
  }

  private static byte[] _Unwrap(byte[] data) {
    if (!IsZip(data))
      return data;
    using var stream = new MemoryStream(data, false);
    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
    var entry = _Member(zip);
    using var raw = entry.Open();
    var inner = new byte[(int)entry.Length];
    try {
      raw.ReadExactly(inner);
      if (raw.ReadByte() != -1)
        throw new InvalidDataException("The EIP raw member exceeds its stated size.");
    } catch (EndOfStreamException ex) {
      throw new InvalidDataException("The EIP raw member is truncated.", ex);
    }
    if (!Claims(inner))
      throw new InvalidDataException("The EIP's raw member has no Phase One directory.");
    return inner;
  }

  internal static CameraRawSensor ReadHeader(byte[] data) => _Read(_Unwrap(data), false).Sensor;
  internal static CameraRawSensor Decode(byte[] data) => _Read(_Unwrap(data), true).Sensor;

  internal static CameraRawFile ReadImage(byte[] data) {
    var (sensor, model) = _Read(_Unwrap(data), true);
    var (width, height, rgb) = SensorRenderer.Render(sensor);
    return new() {
      Width = width, Height = height, PixelData = rgb, Manufacturer = CameraRawManufacturer.PhaseOne,
      Model = model, Sensor = sensor,
    };
  }

  private static (CameraRawSensor Sensor, string Model) _Read(byte[] data, bool decode) {
    var directory = new Directory(data);
    var width = directory.Number(0x108);
    var height = directory.Number(0x109);
    if (width is <= 0 or > 32768 || height is <= 0 or > 32768 || (long)width * height > _MaxSamples)
      throw new InvalidDataException("Invalid Phase One sensor dimensions.");

    var format = directory.Number(0x10e, -1);
    var codec = format switch {
      0 => "Phase One uncompressed", 1 => "Phase One RAW 1", 2 => "Phase One RAW 2",
      3 => "Phase One IIQ L", 5 => "Phase One IIQ S", 6 => "Phase One IIQ Sv2", 8 => "Phase One IIQ L16",
      _ => throw new NotSupportedException($"Phase One RawFormat {format} is not supported."),
    };
    var left = directory.Number(0x10a);
    var top = directory.Number(0x10b);
    var cropWidth = directory.Number(0x10c, width - left);
    var cropHeight = directory.Number(0x10d, height - top);
    if (left < 0 || top < 0 || cropWidth <= 0 || cropHeight <= 0 || (long)left + cropWidth > width || (long)top + cropHeight > height)
      throw new InvalidDataException("Invalid Phase One active sensor area.");

    var black = directory.Number(0x21d);
    var splitColumn = directory.Number(0x222);
    var splitRow = directory.Number(0x224);
    if (black is < 0 or > 65535 || (uint)splitColumn > width || (uint)splitRow > height)
      throw new InvalidDataException("Invalid Phase One black level or quadrant split.");

    var model = directory.String(0x301);
    // CFA phase follows the camera model, not the compression. The older CCD back phases
    // are recorded in RawSpeed's cameras.xml; the later IQ models use RGGB.
    byte[] pattern = model switch {
      var name when name.StartsWith("P20", StringComparison.OrdinalIgnoreCase) || name.StartsWith("P25", StringComparison.OrdinalIgnoreCase) => [1, 2, 0, 1],
      var name when name.StartsWith("P30", StringComparison.OrdinalIgnoreCase) || name.StartsWith("P45", StringComparison.OrdinalIgnoreCase) => [1, 0, 2, 1],
      _ => [0, 1, 1, 2],
    };
    float[]? balance = null;
    if (directory.Has(0x107)) {
      var wb = directory.Block(0x107);
      if (wb.Length < 12)
        throw new InvalidDataException("Truncated Phase One white balance.");
      balance = [directory.Float(wb), directory.Float(wb[4..]), directory.Float(wb[8..])];
      if (balance.Any(static x => !float.IsFinite(x) || x <= 0))
        throw new InvalidDataException("Invalid Phase One white balance.");
    }

    ushort[] samples = [];
    ushort[]? calibrated = null;
    short[]? rowBlack = null, columnBlack = null;
    if (decode) {
      var raw = directory.Block(0x10f);
      var pixels = width * height;
      if (format <= 2) {
        if (raw.Length < 2L * pixels)
          throw new InvalidDataException("Truncated Phase One uncompressed sensor.");
        samples = new ushort[pixels];
        for (var i = 0; i < pixels; ++i)
          samples[i] = directory.U16(raw[(2 * i)..]);
        if (format != 0) {
          if ((pixels & 1) != 0)
            throw new InvalidDataException("Phase One RAW 1/2 require pairs of samples.");
          var key = directory.Inline(0x112);
          var akey = directory.U16(key);
          var bkey = directory.U16(key[2..]);
          var mask = format == 1 ? 0x5555 : 0x1354;
          for (var i = 0; i < pixels; i += 2) {
            var a = samples[i] ^ akey;
            var b = samples[i + 1] ^ bkey;
            samples[i] = (ushort)((a & mask) | (b & ~mask));
            samples[i + 1] = (ushort)((b & mask) | (a & ~mask));
          }
        }
      } else {
        var table = directory.Block(0x21c);
        if (table.Length < 4L * height || raw.Length < (pixels + 31L) / 32)
          throw new InvalidDataException("Truncated Phase One row table or sensor data.");
        var rows = new (int Offset, int Row)[height];
        for (var row = 0; row < height; ++row) {
          var offset = directory.U32(table[(row * 4)..]);
          if (offset >= raw.Length)
            throw new InvalidDataException("Phase One row lies outside the raw payload.");
          rows[row] = ((int)offset, row);
        }
        Array.Sort(rows, static (a, b) => a.Offset.CompareTo(b.Offset));
        samples = new ushort[pixels];
        for (var i = 0; i < height; ++i) {
          var (offset, row) = rows[i];
          var end = i + 1 == height ? raw.Length : rows[i + 1].Offset;
          if (end <= offset)
            throw new InvalidDataException("Duplicate Phase One row offset.");
          PhaseOneDecompressor.Decode(raw.Slice(offset, end - offset), samples.AsSpan(row * width, width), format, directory.LittleEndian);
        }
      }
      rowBlack = directory.BlackTable(0x223, height);
      columnBlack = directory.BlackTable(0x225, width);
      if (directory.Has(0x110))
        calibrated = PhaseOneCalibration.Apply(directory.Block(0x110), samples, width, height, pattern, splitColumn, splitRow, black, rowBlack, columnBlack);
    }

    return (new() {
      Width = width, Height = height, BitsPerSample = format is 3 or 5 or 6 ? 14 : 16,
      Samples = samples, CfaWidth = 2, CfaHeight = 2, CfaPattern = pattern,
      CropLeft = left, CropTop = top, CropWidth = cropWidth, CropHeight = cropHeight,
      BlackLevels = [black], WhiteLevel = format is 3 or 5 or 6 ? 65532 : 65535,
      WhiteBalance = balance, Codec = codec, DevelopedSamples = calibrated,
      PhaseOneRowBlack = rowBlack,
      PhaseOneColumnBlack = columnBlack,
      PhaseOneSplitColumn = splitColumn, PhaseOneSplitRow = splitRow,
    }, model);
  }

  private sealed class Directory {
    private readonly byte[] _data;
    private readonly int _base;
    private readonly Dictionary<uint, (uint Length, uint Value, int At)> _tags = [];
    public bool LittleEndian { get; }

    public Directory(byte[] data) {
      this._data = data;
      this._base = _FindHeader(data);
      if (this._base < 0 || data.Length - this._base < 12)
        throw new InvalidDataException("Missing or truncated Phase One Raw header.");
      this.LittleEndian = data[this._base] == (byte)'I';
      var at = this._Range(this.U32(data.AsSpan(this._base + 8)), 8);
      var count = this.U32(data.AsSpan(at));
      if (count > 8192 || at + 8L + count * 16L > data.Length)
        throw new InvalidDataException("Truncated or oversized Phase One directory.");
      for (var i = 0; i < count; ++i) {
        var pos = at + 8 + i * 16;
        var tag = this.U32(data.AsSpan(pos));
        var length = this.U32(data.AsSpan(pos + 8));
        var value = this.U32(data.AsSpan(pos + 12));
        if (!this._tags.TryAdd(tag, (length, value, pos + 12)) && tag is >= 0x107 and <= 0x112 or 0x21c or 0x21d or >= 0x222 and <= 0x225)
          throw new InvalidDataException($"Duplicate Phase One directory tag {tag:X}.");
      }
    }

    public ushort U16(ReadOnlySpan<byte> bytes) => this.LittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
    public uint U32(ReadOnlySpan<byte> bytes) => this.LittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
    public float Float(ReadOnlySpan<byte> bytes) => BitConverter.Int32BitsToSingle((int)this.U32(bytes));
    public bool Has(uint tag) => this._tags.ContainsKey(tag);

    public int Number(uint tag, int fallback = 0) {
      if (!this._tags.TryGetValue(tag, out var item))
        return fallback;
      if (item.Value > int.MaxValue)
        throw new InvalidDataException($"Phase One tag {tag:X} exceeds the supported range.");
      return (int)item.Value;
    }

    private int _Range(uint offset, uint length) {
      var at = this._base + (long)offset;
      if (at + length > this._data.Length)
        throw new InvalidDataException("Phase One directory offset or size lies outside the file.");
      return (int)at;
    }

    public ReadOnlySpan<byte> Block(uint tag) {
      if (!this._tags.TryGetValue(tag, out var item) || item.Length == 0)
        throw new InvalidDataException($"Missing Phase One block {tag:X}.");
      return this._data.AsSpan(this._Range(item.Value, item.Length), (int)item.Length);
    }

    public ReadOnlySpan<byte> Inline(uint tag) => this._tags.TryGetValue(tag, out var item)
      ? this._data.AsSpan(item.At, 4) : throw new InvalidDataException($"Missing Phase One key tag {tag:X}.");

    public string String(uint tag) {
      if (!this.Has(tag))
        return string.Empty;
      var bytes = this.Block(tag);
      var length = bytes.IndexOf((byte)0);
      return Encoding.ASCII.GetString(length < 0 ? bytes : bytes[..length]).Trim();
    }

    public short[]? BlackTable(uint tag, int count) {
      if (!this.Has(tag))
        return null;
      var bytes = this.Block(tag);
      if (bytes.Length < 4L * count)
        throw new InvalidDataException("Truncated Phase One black-level table.");
      var table = new short[count * 2];
      for (var i = 0; i < table.Length; ++i)
        table[i] = (short)this.U16(bytes[(i * 2)..]);
      return table;
    }
  }
}

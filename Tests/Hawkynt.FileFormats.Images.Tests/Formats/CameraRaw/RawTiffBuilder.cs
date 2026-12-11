using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FileFormat.CameraRaw.Tests;

/// <summary>
/// Lays out a TIFF-shaped raw file the way cameras do, for fixtures: any byte order, any magic word
/// in place of 42, any number of directories, sub-directories and maker-note blocks, and data blocks
/// placed where a test says.
/// </summary>
/// <remarks>
/// Camera raws are TIFFs whose makers changed the details a TIFF writer would never produce — the
/// magic word, private tags with private types, directories nested inside maker notes — so the
/// fixtures have to be assembled by hand. Each directory is a list of entries; values that do not fit
/// the four-byte field go into a block after the directory, and a <see cref="Blob"/> value is placed
/// at the end of the file and its offset written into the entry, which is how strips are named.
/// </remarks>
internal sealed class RawTiffBuilder {

  /// <summary>A data block placed at the end of the file; the entry holding it is a LONG and receives its offset (pair it with a byte-count tag).</summary>
  internal sealed record Blob(byte[] Bytes);

  /// <summary>A nested directory placed in the file; the entry holding it receives its offset.</summary>
  internal sealed record SubDirectory(Ifd Directory);

  /// <summary>One directory: entries by tag. Values are <see cref="ushort"/>[], <see cref="uint"/>[], <see cref="int"/>[] (SLONG), string (ASCII), byte[] (UNDEFINED), (uint, uint)[] (RATIONAL), (int, int)[] (SRATIONAL), <see cref="Blob"/>, <see cref="SubDirectory"/>.</summary>
  internal sealed class Ifd {
    public readonly SortedDictionary<ushort, object> Entries = new();
    public Ifd Set(ushort tag, object value) { this.Entries[tag] = value; return this; }
  }

  private readonly bool _littleEndian;
  private readonly ushort _magic;
  private readonly byte[]? _headerOverride;

  public List<Ifd> Chain { get; } = [];

  /// <param name="littleEndian">II or MM.</param>
  /// <param name="magic">What goes where TIFF puts 42.</param>
  /// <param name="headerOverride">Replaces the first bytes of the header (e.g. "IIRO" for Olympus), keeping the IFD offset.</param>
  public RawTiffBuilder(bool littleEndian = true, ushort magic = 42, byte[]? headerOverride = null) {
    this._littleEndian = littleEndian;
    this._magic = magic;
    this._headerOverride = headerOverride;
  }

  public Ifd Add() {
    var ifd = new Ifd();
    this.Chain.Add(ifd);
    return ifd;
  }

  public byte[] Build() {
    var file = new List<byte>(new byte[8]);
    var blobs = new List<(int Patch, byte[] Bytes)>();

    var firstOffsetPatch = 4;
    var previousNextPatch = firstOffsetPatch;
    foreach (var ifd in this.Chain) {
      var at = this._WriteIfd(file, ifd, blobs);
      this._Patch(file, previousNextPatch, (uint)at);
      previousNextPatch = at + 2 + ifd.Entries.Count * 12;
    }

    foreach (var (patch, bytes) in blobs) {
      if ((file.Count & 1) != 0)
        file.Add(0);

      this._Patch(file, patch, (uint)file.Count);
      file.AddRange(bytes);
    }

    var result = file.ToArray();
    result[0] = result[1] = (byte)(this._littleEndian ? 'I' : 'M');
    this._Write16(result, 2, this._magic);
    if (this._headerOverride != null)
      this._headerOverride.CopyTo(result, 0);

    return result;
  }

  private int _WriteIfd(List<byte> file, Ifd ifd, List<(int Patch, byte[] Bytes)> blobs) {
    if ((file.Count & 1) != 0)
      file.Add(0);

    var at = file.Count;
    var count = ifd.Entries.Count;
    file.AddRange(new byte[2 + count * 12 + 4]);
    var tmp = new byte[2];
    this._Write16(tmp, 0, (ushort)count);
    file[at] = tmp[0];
    file[at + 1] = tmp[1];

    var subDirectories = new List<(int Patch, Ifd Directory)>();
    var index = 0;
    foreach (var (tag, value) in ifd.Entries) {
      var entry = at + 2 + index++ * 12;
      var (type, itemCount, payload) = this._Encode(value);
      var head = new byte[8];
      this._Write16(head, 0, tag);
      this._Write16(head, 2, type);
      this._Write32(head, 4, itemCount);
      for (var i = 0; i < 8; ++i)
        file[entry + i] = head[i];

      switch (value) {
        case Blob blob:
          blobs.Add((entry + 8, blob.Bytes));
          continue;
        case SubDirectory sub:
          subDirectories.Add((entry + 8, sub.Directory));
          continue;
      }

      if (payload.Length <= 4) {
        for (var i = 0; i < payload.Length; ++i)
          file[entry + 8 + i] = payload[i];
      } else {
        blobs.Add((entry + 8, payload));
      }
    }

    foreach (var (patch, directory) in subDirectories) {
      var subAt = this._WriteIfd(file, directory, blobs);
      this._Patch(file, patch, (uint)subAt);
    }

    return at;
  }

  private (ushort Type, uint Count, byte[] Payload) _Encode(object value) {
    switch (value) {
      case ushort[] shorts: {
        var bytes = new byte[shorts.Length * 2];
        for (var i = 0; i < shorts.Length; ++i)
          this._Write16(bytes, i * 2, shorts[i]);
        return (3, (uint)shorts.Length, bytes);
      }
      case uint[] longs: {
        var bytes = new byte[longs.Length * 4];
        for (var i = 0; i < longs.Length; ++i)
          this._Write32(bytes, i * 4, longs[i]);
        return (4, (uint)longs.Length, bytes);
      }
      case int[] slongs: {
        var bytes = new byte[slongs.Length * 4];
        for (var i = 0; i < slongs.Length; ++i)
          this._Write32(bytes, i * 4, (uint)slongs[i]);
        return (9, (uint)slongs.Length, bytes);
      }
      case string text: {
        var bytes = Encoding.ASCII.GetBytes(text + "\0");
        return (2, (uint)bytes.Length, bytes);
      }
      case byte[] raw:
        return (7, (uint)raw.Length, raw);
      case (uint, uint)[] rationals: {
        var bytes = new byte[rationals.Length * 8];
        for (var i = 0; i < rationals.Length; ++i) {
          this._Write32(bytes, i * 8, rationals[i].Item1);
          this._Write32(bytes, i * 8 + 4, rationals[i].Item2);
        }
        return (5, (uint)rationals.Length, bytes);
      }
      case (int, int)[] srationals: {
        var bytes = new byte[srationals.Length * 8];
        for (var i = 0; i < srationals.Length; ++i) {
          this._Write32(bytes, i * 8, (uint)srationals[i].Item1);
          this._Write32(bytes, i * 8 + 4, (uint)srationals[i].Item2);
        }
        return (10, (uint)srationals.Length, bytes);
      }
      case Blob:
        return (4, 1, []);
      case SubDirectory:
        return (13, 1, []);
      default:
        throw new ArgumentException($"No TIFF encoding for {value.GetType()}.");
    }
  }

  private void _Patch(List<byte> file, int at, uint value) {
    var bytes = new byte[4];
    this._Write32(bytes, 0, value);
    for (var i = 0; i < 4; ++i)
      file[at + i] = bytes[i];
  }

  private void _Write16(byte[] target, int at, ushort value) {
    if (this._littleEndian)
      BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(at), value);
    else
      BinaryPrimitives.WriteUInt16BigEndian(target.AsSpan(at), value);
  }

  private void _Write32(byte[] target, int at, uint value) {
    if (this._littleEndian)
      BinaryPrimitives.WriteUInt32LittleEndian(target.AsSpan(at), value);
    else
      BinaryPrimitives.WriteUInt32BigEndian(target.AsSpan(at), value);
  }
}

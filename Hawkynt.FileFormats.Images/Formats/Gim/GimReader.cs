using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Gim;

/// <summary>Reads Sony GIM picture files from bytes, streams, or file paths.</summary>
/// <remarks>
/// A GIM file is a 16-byte signature followed by a tree of chunks. Every chunk starts with a
/// 16-byte header — type, total size including children, the offset of its first child (or its
/// own size for a leaf) and the offset of its payload — so the tree can be walked without knowing
/// every chunk type, and chunks may come in any order.
/// </remarks>
public static class GimReader {

  internal const int SignatureSize = 16;
  internal const int ChunkHeaderSize = 16;
  internal const int BlockHeaderSize = 0x40;

  internal const ushort RootChunk = 0x02;
  internal const ushort PictureChunk = 0x03;
  internal const ushort ImageChunk = 0x04;
  internal const ushort PaletteChunk = 0x05;
  internal const ushort FileInfoChunk = 0xFF;

  /// <summary>How deep chunks may nest; real files go three deep.</summary>
  private const int _MAX_DEPTH = 8;

  /// <summary>How many chunks one file may hold before it is taken as malformed.</summary>
  private const int _MAX_CHUNKS = 4096;

  internal static ReadOnlySpan<byte> LittleEndianMagic => "MIG.00.1"u8;
  internal static ReadOnlySpan<byte> BigEndianMagic => ".GIM1.00"u8;

  public static GimFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GIM file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static GimFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static GimFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GimFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < SignatureSize + ChunkHeaderSize)
      throw new InvalidDataException("Data too small for a GIM file.");

    bool bigEndian;
    if (data.StartsWith(LittleEndianMagic))
      bigEndian = false;
    else if (data.StartsWith(BigEndianMagic))
      bigEndian = true;
    else
      throw new InvalidDataException("Not a GIM file: the signature is neither MIG.00.1 nor .GIM1.00.");

    var state = new _State(bigEndian);
    var rootType = state.U16(data, SignatureSize);
    if (rootType != RootChunk)
      throw new InvalidDataException($"A GIM file must start with a root chunk (0x02), not 0x{rootType:X2}.");

    state.Walk(data, SignatureSize, data.Length, 0, null);
    if (state.Pictures.Count == 0)
      throw new InvalidDataException("The GIM file holds no image block.");

    return new() {
      BigEndian = bigEndian, Pictures = state.Pictures,
      OriginalName = state.Info[0], User = state.Info[1], Timestamp = state.Info[2], Program = state.Info[3],
    };
  }

  private sealed class _State(bool bigEndian) {

    public readonly List<GimPicture> Pictures = [];
    public readonly string?[] Info = new string?[4];
    private int _chunks;

    public ushort U16(ReadOnlySpan<byte> data, int at)
      => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

    public uint U32(ReadOnlySpan<byte> data, int at)
      => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

    /// <summary>Walks the chunks from <paramref name="start"/> up to <paramref name="end"/>.</summary>
    /// <param name="picture">The picture an image or palette block found here belongs to, or <see langword="null"/> outside one.</param>
    public void Walk(ReadOnlySpan<byte> data, int start, int end, int depth, _Picture? picture) {
      if (depth > _MAX_DEPTH)
        throw new InvalidDataException("GIM chunks nest too deeply.");

      var at = start;
      while (at + ChunkHeaderSize <= end) {
        if (++this._chunks > _MAX_CHUNKS)
          throw new InvalidDataException("The GIM file holds implausibly many chunks.");

        var type = this.U16(data, at);
        var size = this.U32(data, at + 4);
        var next = this.U32(data, at + 8);
        var payload = this.U32(data, at + 12);
        if (size < ChunkHeaderSize || size > (uint)(end - at))
          throw new InvalidDataException($"GIM chunk 0x{type:X2} at {at} claims {size} bytes, outside its parent.");

        var chunkEnd = at + (int)size;
        switch (type) {
          case RootChunk:
          case PictureChunk: {
            if (next < ChunkHeaderSize || next > size)
              throw new InvalidDataException($"GIM container chunk 0x{type:X2} at {at} has its children outside itself.");

            if (type == PictureChunk) {
              var own = new _Picture();
              this.Walk(data, at + (int)next, chunkEnd, depth + 1, own);
              own.AddTo(this.Pictures, data);
            } else
              this.Walk(data, at + (int)next, chunkEnd, depth + 1, picture);
            break;
          }
          case ImageChunk:
          case PaletteChunk: {
            var block = this._ReadBlock(data, at, chunkEnd, payload, type);
            if (picture != null) {
              if (type == ImageChunk)
                picture.Image ??= block;
              else
                picture.Palette ??= block;
            } else if (type == ImageChunk) {
              // An image block outside a picture block is a picture by itself.
              new _Picture { Image = block }.AddTo(this.Pictures, data);
            }
            break;
          }
          case FileInfoChunk:
            this._ReadInfo(data[(at + ChunkHeaderSize)..chunkEnd]);
            break;
        }

        at = chunkEnd;
      }
    }

    /// <summary>Reads the common header of an image or palette block and slices out its first level.</summary>
    private _Block _ReadBlock(ReadOnlySpan<byte> data, int at, int chunkEnd, uint payload, ushort type) {
      if (payload < ChunkHeaderSize || payload > (uint)(chunkEnd - at) || chunkEnd - at - (int)payload < BlockHeaderSize)
        throw new InvalidDataException($"GIM block 0x{type:X2} at {at} is too small for its header.");

      var h = at + (int)payload;
      var format = (GimPixelFormat)this.U16(data, h + 4);
      var swizzled = this.U16(data, h + 6) == 1;
      int width = this.U16(data, h + 8), height = this.U16(data, h + 10);
      int pitchAlign = this.U16(data, h + 14), heightAlign = this.U16(data, h + 16);
      var indexStart = this.U32(data, h + 0x18);

      // The first entry of the level/frame offset table points at the first level of the first
      // frame; a table outside the block falls back to the fixed place every known writer uses.
      var pixelsAt = (uint)BlockHeaderSize;
      if (indexStart >= 0x18 && indexStart <= (uint)(chunkEnd - h - 4))
        pixelsAt = this.U32(data, h + (int)indexStart);
      if (pixelsAt < 0x18 || pixelsAt > (uint)(chunkEnd - h))
        throw new InvalidDataException($"GIM block 0x{type:X2} at {at} points its pixels outside itself.");

      var available = chunkEnd - h - (int)pixelsAt;
      return new(format, swizzled, width, height, pitchAlign, heightAlign, h + (int)pixelsAt, available);
    }

    private void _ReadInfo(ReadOnlySpan<byte> payload) {
      var field = 0;
      var start = 0;
      for (var i = 0; i < payload.Length && field < this.Info.Length; ++i) {
        if (payload[i] != 0)
          continue;
        this.Info[field++] = Encoding.ASCII.GetString(payload[start..i]);
        start = i + 1;
      }
    }

    public sealed class _Picture {
      public _Block? Image;
      public _Block? Palette;

      public void AddTo(List<GimPicture> pictures, ReadOnlySpan<byte> data) {
        if (this.Image is not { } image)
          return;
        pictures.Add(image.ToPicture(this.Palette, data));
      }
    }

    /// <summary>One image or palette block: its header fields and where its first level lies.</summary>
    public sealed record _Block(GimPixelFormat Format, bool Swizzled, int Width, int Height, int PitchAlignment, int HeightAlignment, int Offset, int Available) {

      public GimPicture ToPicture(_Block? palette, ReadOnlySpan<byte> data) {
        if (!GimPicture.IsKnown(this.Format))
          throw new NotSupportedException($"GIM pixel format 0x{(ushort)this.Format:X4} is not decoded.");
        if (this.Width == 0 || this.Height == 0)
          throw new InvalidDataException($"The GIM picture has no area ({this.Width}×{this.Height}).");

        var picture = new GimPicture {
          PixelFormat = this.Format, Width = this.Width, Height = this.Height, Swizzled = this.Swizzled,
          PitchAlignment = Math.Max(1, this.PitchAlignment), HeightAlignment = Math.Max(1, this.HeightAlignment),
        };

        // Sizes are checked against what the block holds before anything is allocated.
        var rows = GimPicture.IsDxt(this.Format) ? GimPicture.RoundUp(picture.StoredRows, 4) : picture.StoredRows;
        var needed = (long)picture.Stride * rows;
        if (needed > this.Available)
          throw new InvalidDataException($"The GIM picture needs {needed} bytes of pixels but its block holds {this.Available}.");

        var paletteBytes = Array.Empty<byte>();
        var paletteFormat = GimPixelFormat.Rgba8888;
        if (palette != null && GimPicture.IsIndexed(this.Format)) {
          paletteFormat = palette.Format;
          if (paletteFormat is not (GimPixelFormat.Rgba5650 or GimPixelFormat.Rgba5551 or GimPixelFormat.Rgba4444 or GimPixelFormat.Rgba8888))
            throw new NotSupportedException($"GIM palette format 0x{(ushort)paletteFormat:X4} is not decoded.");

          // A palette block is one row of Width entries. PuyoTools states 256 entries but stores only
          // the colours it used and reads whatever the block holds; so do we, in whole entries.
          var entryBytes = GimPicture.BitsOf(paletteFormat) / 8;
          var length = Math.Min((long)palette.Width * entryBytes, palette.Available / entryBytes * entryBytes);
          paletteBytes = data.Slice(palette.Offset, (int)length).ToArray();
        }

        return picture with { PixelData = data.Slice(this.Offset, (int)needed).ToArray(), PaletteFormat = paletteFormat, Palette = paletteBytes };
      }
    }
  }
}

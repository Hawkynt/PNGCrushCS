using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Eidos Escape 122 — palettised 2x2 macroblocks in 8x8 superblocks — as the ARMovie/RPL
/// frames <see cref="Escape122VideoDecoder"/> and NihAV's Escape decoder read.
/// </summary>
/// <remarks>
/// The bitstream is the one in <c>Codecs/Escape122.md</c>. The framing follows the original Big Red
/// Racing film: the codec marker 0x116 and the inclusive frame length, a palette update stated as a
/// byte count followed by entries from zero and padded so the bitstream starts on a four-byte
/// boundary, and the frame padded with zeros to a multiple of four bytes. The palette part states
/// entries zero to the highest one that changed (two padding bytes when none did), six bits a
/// component, widened by bit replication as the decoder and NihAV do; see
/// <see cref="VgaIndexedPicture"/>.
/// <para/>
/// Superblocks identical to the previous picture are skipped through the tiered skip code; a run
/// longer than the code's 4,230 is broken by coding one superblock with no updates. A changed
/// superblock rewrites only the macroblocks that changed: macroblock values needed three or more
/// times (or wherever it is cheaper) go into the shared pass with a sixteen-bit placement mask, the
/// rest into the individual pass. A macroblock holds one index (seven bits plus the mask that sets
/// the eighth) or two indices and a four-bit selection, so every 2x2 block of at most two indices is
/// written exactly. A block of three or four indices cannot be: it is reduced to the pair of its
/// own indices that is closest in RGB, which is what the format can hold. Dimensions must be
/// multiples of eight; partial superblocks have no representation.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Escape122VideoEncoder : IVideoCodecEncoder<Escape122VideoEncoder> {

  private static readonly CodecTag _Tag = new(122);
  private const uint _MARKER = 0x116;
  private const int _MAX_PIXELS = 16_777_216;
  private const int _LONGEST_SKIP = 135 + 4095;

  private readonly MediaStreamInfo _request;
  private readonly int _width;
  private readonly int _height;
  private readonly int _superblocksWide;
  private readonly int _superblockCount;
  private byte[] _palette = new byte[VgaIndexedPicture.PaletteBytes];
  private byte[]? _previous;

  private Escape122VideoEncoder(MediaStreamInfo request) {
    this._request = request;
    this._width = request.Width;
    this._height = request.Height;
    this._superblocksWide = request.Width / 8;
    this._superblockCount = this._superblocksWide * (request.Height / 8);
  }

  public static string CodecName => Escape122VideoDecoder.CodecName;

  public static CodecTag Codec => _Tag;

  public static Escape122VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Escape 122 encodes video streams only.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > _MAX_PIXELS)
      throw new NotSupportedException($"Escape 122 picture {stream.Width}x{stream.Height} is outside the supported raster bounds.");
    if ((stream.Width & 7) != 0 || (stream.Height & 7) != 0)
      throw new NotSupportedException($"Escape 122 codes whole 8x8 superblocks; {stream.Width}x{stream.Height} leaves a partial one.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"Escape 122 is eight-bit indexed video, not {stream.BitsPerPixel}-bit.");
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var (indices, palette) = VgaIndexedPicture.Index(frame, this._width, this._height, this._palette, VgaExpansion.Replicate, false, CodecName);

    // Entries from zero to the highest changed one; the first picture states every entry in use.
    var entries = 0;
    for (var i = VgaIndexedPicture.Entries - 1; i >= 0; --i)
      if (!palette.AsSpan(i * 3, 3).SequenceEqual(this._palette.AsSpan(i * 3, 3))) {
        entries = i + 1;
        break;
      }
    if (this._previous == null) {
      var highest = 0;
      foreach (var index in indices)
        highest = Math.Max(highest, index);
      entries = Math.Max(entries, highest + 1);
    }
    var padding = (4 - (2 + 3 * entries) % 4) % 4;
    if (padding == 3) {
      // Three spare bytes would read as one more entry; state that entry instead.
      ++entries;
      padding = 0;
    }

    var expanded = VgaIndexedPicture.ExpandPalette(palette, VgaExpansion.Replicate);
    var reconstruction = this._previous == null ? new byte[indices.Length] : (byte[])this._previous.Clone();
    var bits = new BitWriter();
    this._WriteSuperblocks(bits, indices, reconstruction, expanded);

    var paletteBytes = 3 * entries + padding;
    var bitstream = bits.ToArray();
    var length = (10 + paletteBytes + bitstream.Length + 3) & ~3;
    var data = new byte[length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, _MARKER);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)length);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)paletteBytes);
    palette.AsSpan(0, 3 * entries).CopyTo(data.AsSpan(10));
    bitstream.CopyTo(data, 10 + paletteBytes);

    var key = this._previous == null;
    this._previous = reconstruction;
    this._palette = palette;
    packet = new(this._request.Index, data, presentationTimestamp, presentationTimestamp, 1, IsKeyFrame: key);
    return true;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._request.Index,
    Kind = MediaStreamKind.Video,
    Codec = _Tag,
    Handler = _Tag,
    TimeBase = this._request.TimeBase,
    FrameRate = this._request.FrameRate,
    DeclaredFrameCount = this._request.DeclaredFrameCount,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 8,
    Language = this._request.Language,
    Name = this._request.Name,
  };

  private void _WriteSuperblocks(BitWriter bits, byte[] indices, byte[] reconstruction, byte[] palette) {
    // What each macroblock becomes, so an unchanged lossy block is recognised as unchanged.
    var wanted = new uint[this._superblockCount * 16];
    for (var block = 0; block < this._superblockCount; ++block) {
      var origin = this._Origin(block);
      for (var i = 0; i < 16; ++i)
        wanted[block * 16 + i] = _Representable(this._Read(indices, this._MacroblockAt(origin, i)), palette);
    }

    for (var block = 0; block < this._superblockCount;) {
      var run = 0;
      if (this._previous != null)
        while (block + run < this._superblockCount && this._Unchanged(wanted, reconstruction, block + run))
          ++run;

      if (run > 0) {
        var skipped = Math.Min(run, _LONGEST_SKIP);
        _WriteSkip(bits, skipped);
        block += skipped;
        if (block == this._superblockCount)
          break;
        if (skipped < run) {
          // The skip code is exhausted: a superblock with no updates returns to skip-reading.
          bits.Write(1, 1);
          bits.Write(1, 1);
          ++block;
          continue;
        }
      } else
        _WriteSkip(bits, 0);

      this._WriteSuperblock(bits, reconstruction, block, wanted.AsSpan(block * 16, 16));
      ++block;
    }
  }

  private int _Origin(int block) => block / this._superblocksWide * 8 * this._width + block % this._superblocksWide * 8;

  private int _MacroblockAt(int origin, int index) => origin + (index / 4) * 2 * this._width + (index % 4) * 2;

  private bool _Unchanged(uint[] wanted, byte[] reconstruction, int block) {
    var origin = this._Origin(block);
    for (var i = 0; i < 16; ++i)
      if (wanted[block * 16 + i] != this._Read(reconstruction, this._MacroblockAt(origin, i)))
        return false;
    return true;
  }

  private uint _Read(byte[] pixels, int at)
    => pixels[at] | ((uint)pixels[at + 1] << 8) | ((uint)pixels[at + this._width] << 16) | ((uint)pixels[at + this._width + 1] << 24);

  private void _Write(byte[] pixels, int at, uint value) {
    pixels[at] = (byte)value;
    pixels[at + 1] = (byte)(value >> 8);
    pixels[at + this._width] = (byte)(value >> 16);
    pixels[at + this._width + 1] = (byte)(value >> 24);
  }

  private void _WriteSuperblock(BitWriter bits, byte[] reconstruction, int block, ReadOnlySpan<uint> wanted) {
    var origin = this._Origin(block);
    var needed = 0;
    for (var i = 0; i < 16; ++i)
      if (wanted[i] != this._Read(reconstruction, this._MacroblockAt(origin, i)))
        needed |= 1 << i;

    // Shared pass: one macroblock value and the places it goes, wherever that beats coding each.
    var remaining = needed;
    while (remaining != 0) {
      var bestValue = 0u;
      var bestMask = 0;
      var bestSaving = 0;
      for (var i = 0; i < 16; ++i) {
        if ((remaining & (1 << i)) == 0)
          continue;
        var value = wanted[i];
        var mask = 0;
        var count = 0;
        for (var j = 0; j < 16; ++j)
          if ((remaining & (1 << j)) != 0 && wanted[j] == value) {
            mask |= 1 << j;
            ++count;
          }
        var size = _Size(value);
        var saving = count * size - (1 + size + 16);
        if (saving > bestSaving)
          (bestValue, bestMask, bestSaving) = (value, mask, saving);
      }
      if (bestSaving <= 0)
        break;
      bits.Write(0, 1);
      _WriteMacroblock(bits, bestValue);
      bits.Write((uint)bestMask, 16);
      for (var i = 0; i < 16; ++i)
        if ((bestMask & (1 << i)) != 0)
          this._Write(reconstruction, this._MacroblockAt(origin, i), bestValue);
      remaining &= ~bestMask;
    }
    bits.Write(1, 1);

    if (remaining == 0) {
      bits.Write(1, 1);
      return;
    }
    bits.Write(0, 1);
    bits.Write((uint)remaining, 16);
    for (var i = 0; i < 16; ++i)
      if ((remaining & (1 << i)) != 0) {
        _WriteMacroblock(bits, wanted[i]);
        this._Write(reconstruction, this._MacroblockAt(origin, i), wanted[i]);
      }
  }

  /// <summary>Bits a macroblock takes: four of mask and seven of index for one index, four and sixteen for two.</summary>
  private static int _Size(uint value) => _IsSolid(value) ? 11 : 20;

  private static bool _IsSolid(uint value) => value == (value & 0xFF) * 0x01010101u;

  private static void _WriteMacroblock(BitWriter bits, uint value) {
    var a = (byte)value;
    if (_IsSolid(value)) {
      bits.Write((a & 1) != 0 ? 15u : 0u, 4);
      bits.Write((uint)(a >> 1), 7);
      return;
    }
    var b = a;
    for (var i = 1; i < 4; ++i)
      if ((byte)(value >> (8 * i)) != a) {
        b = (byte)(value >> (8 * i));
        break;
      }
    var mask = 0u;
    for (var i = 0; i < 4; ++i)
      if ((byte)(value >> (8 * i)) == b)
        mask |= 1u << i;
    bits.Write(mask, 4);
    bits.Write(a, 8);
    bits.Write(b, 8);
  }

  /// <summary>The block itself when it holds at most two indices, else the closest two-index block built from its own indices.</summary>
  private static uint _Representable(uint value, byte[] palette) {
    Span<byte> pixels = [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    var distinct = 1;
    for (var i = 1; i < 4; ++i) {
      var seen = false;
      for (var j = 0; j < i; ++j)
        seen |= pixels[j] == pixels[i];
      if (!seen)
        ++distinct;
    }
    if (distinct <= 2)
      return value;

    var bestError = long.MaxValue;
    var best = value;
    for (var a = 0; a < 4; ++a)
    for (var b = a + 1; b < 4; ++b) {
      if (pixels[a] == pixels[b])
        continue;
      long error = 0;
      var candidate = 0u;
      for (var i = 0; i < 4; ++i) {
        var ea = _Distance(palette, pixels[i], pixels[a]);
        var eb = _Distance(palette, pixels[i], pixels[b]);
        var chosen = eb < ea ? pixels[b] : pixels[a];
        error += Math.Min(ea, eb);
        candidate |= (uint)chosen << (8 * i);
      }
      if (error < bestError)
        (bestError, best) = (error, candidate);
    }
    return best;
  }

  private static int _Distance(byte[] palette, byte x, byte y) {
    var dr = palette[x * 3] - palette[y * 3];
    var dg = palette[x * 3 + 1] - palette[y * 3 + 1];
    var db = palette[x * 3 + 2] - palette[y * 3 + 2];
    return dr * dr + dg * dg + db * db;
  }

  private static void _WriteSkip(BitWriter bits, int count) {
    if (count == 0) {
      bits.Write(0, 1);
      return;
    }
    bits.Write(1, 1);
    if (count < 8) {
      bits.Write((uint)(count - 1), 3);
      return;
    }
    bits.Write(7, 3);
    if (count < 135) {
      bits.Write((uint)(count - 8), 7);
      return;
    }
    bits.Write(127, 7);
    bits.Write((uint)(count - 135), 12);
  }

  /// <summary>Least-significant-bit-first writer; the first bit written is a field's bit zero.</summary>
  private sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private int _position;

    internal void Write(uint value, int count) {
      for (var i = 0; i < count; ++i) {
        if ((this._position & 7) == 0)
          this._bytes.Add(0);
        if (((value >> i) & 1) != 0)
          this._bytes[^1] |= (byte)(1 << (this._position & 7));
        ++this._position;
      }
    }

    internal byte[] ToArray() => [.. this._bytes];
  }
}

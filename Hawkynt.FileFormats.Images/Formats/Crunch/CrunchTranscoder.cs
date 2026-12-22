using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Crunch;

/// <summary>Turns a crunch stream back into the DXT or ETC blocks it was made from.</summary>
/// <remarks>
/// A C# conversion of the transcoder in <c>crn_decomp.h</c>: Binomial's public-domain original for
/// <see cref="CrunchVariant.Binomial"/> and Unity's zlib-licensed fork for <see cref="CrunchVariant.Unity"/>.
/// Both share the header, the Huffman tables, the endpoint palettes and the table stream; they differ
/// in how the selector palettes are coded and how blocks pick palette entries. See SPEC.md.
/// </remarks>
internal sealed class CrunchTranscoder {

  /// <summary>DXT1 selector code for each linear selector, 0 nearest the first endpoint (<c>g_dxt1_from_linear</c>).</summary>
  private static readonly byte[] _Dxt1FromLinear = [0, 2, 3, 1];

  /// <summary>DXT5 alpha selector code for each linear selector (<c>g_dxt5_from_linear</c>).</summary>
  private static readonly byte[] _Dxt5FromLinear = [0, 2, 3, 4, 5, 6, 7, 1];

  /// <summary>Which of a chunk's four blocks (top-left, top-right, bottom-left, bottom-right) uses which tile (<c>g_crnd_chunk_encoding_tiles</c>).</summary>
  private static readonly byte[][] _ChunkTiles = [
    [0, 0, 0, 0], [0, 0, 1, 1], [0, 1, 0, 1], [0, 0, 1, 2],
    [1, 2, 0, 0], [0, 1, 0, 2], [1, 0, 2, 0], [0, 1, 2, 3],
  ];

  /// <summary>Number of tiles of each chunk encoding (<c>g_crnd_chunk_encoding_num_tiles</c>).</summary>
  private static readonly byte[] _ChunkTileCount = [1, 2, 2, 3, 3, 3, 3, 4];

  private readonly byte[] _data;
  private readonly CrunchHeader _header;
  private readonly CrunchVariant _variant;
  private readonly bool _etc;
  private readonly bool _subBlocks;

  private CrunchHuffmanModel _referenceModel = CrunchHuffmanModel.Empty;
  private readonly CrunchHuffmanModel[] _endpointDeltaModel = [CrunchHuffmanModel.Empty, CrunchHuffmanModel.Empty];
  private readonly CrunchHuffmanModel[] _selectorDeltaModel = [CrunchHuffmanModel.Empty, CrunchHuffmanModel.Empty];

  private uint[] _colorEndpoints = [];
  private uint[] _colorSelectors = [];
  private ushort[] _alphaEndpoints = [];
  private ushort[] _alphaSelectors = [];

  // Unity's per-column memory of the row above, kept across levels as its decoder keeps it.
  private ushort[] _bufferReference = [];
  private ushort[] _bufferColor = [];
  private ushort[] _bufferAlpha0 = [];
  private ushort[] _bufferAlpha1 = [];

  /// <summary>Whole bytes left unread at the ends of the palette and level streams; a clean stream leaves next to none.</summary>
  public long UnreadBytes { get; private set; }

  /// <summary>Bytes of a 4x4 block in the transcoded format.</summary>
  public static int BlockSize(CrunchFormat format)
    => format is CrunchFormat.Dxt1 or CrunchFormat.Dxt5A or CrunchFormat.Etc1 or CrunchFormat.Etc2 or CrunchFormat.Etc1S ? 8 : 16;

  /// <summary>Whether a variant can transcode a format at all.</summary>
  public static bool Supports(CrunchVariant variant, CrunchFormat format) => format switch {
    CrunchFormat.Dxt3 => false,
    > CrunchFormat.Etc2AS => false,
    >= CrunchFormat.Etc1 => variant == CrunchVariant.Unity,
    _ => true,
  };

  public CrunchTranscoder(byte[] data, CrunchHeader header, CrunchVariant variant) {
    this._data = data;
    this._header = header;
    this._variant = variant;
    if (!Supports(variant, header.Format))
      throw new NotSupportedException($"Crunch format {header.Format} cannot be transcoded by the {variant} codec.");

    this._etc = header.Format >= CrunchFormat.Etc1;
    this._subBlocks = header.Format is CrunchFormat.Etc1 or CrunchFormat.Etc2 or CrunchFormat.Etc2A;
    this._ReadTables();
    this._ReadPalettes();
  }

  /// <summary>Decodes the Huffman tables of the level streams.</summary>
  /// <remarks>
  /// Binomial calls the first one the chunk encoding table, Unity the reference encoding table; the
  /// stream is the same.
  /// </remarks>
  private void _ReadTables() {
    var reader = this._Section(this._header.TablesOffset, this._header.TablesSize);
    this._referenceModel = reader.ReadModel();
    if (this._header.ColorEndpoints.Count == 0 && this._header.AlphaEndpoints.Count == 0)
      throw new InvalidDataException("Crunch file has neither color nor alpha endpoints.");
    if (this._header.ColorEndpoints.Count != 0) {
      this._endpointDeltaModel[0] = reader.ReadModel();
      this._selectorDeltaModel[0] = reader.ReadModel();
    }

    if (this._header.AlphaEndpoints.Count != 0) {
      this._endpointDeltaModel[1] = reader.ReadModel();
      this._selectorDeltaModel[1] = reader.ReadModel();
    }

    this._Done(reader);
  }

  private void _ReadPalettes() {
    if (this._header.ColorEndpoints.Count != 0) {
      this._ReadColorEndpoints();
      if (this._variant == CrunchVariant.Unity)
        this._ReadColorSelectorsUnity();
      else
        this._ReadColorSelectorsBinomial();
    }

    if (this._header.AlphaEndpoints.Count != 0) {
      this._ReadAlphaEndpoints();
      if (this._variant == CrunchVariant.Binomial)
        this._ReadAlphaSelectorsBinomial();
      else if (this._header.Format == CrunchFormat.Etc2AS)
        this._ReadAlphaSelectorsEtcS();
      else if (this._header.Format == CrunchFormat.Etc2A)
        this._ReadAlphaSelectorsEtc();
      else
        this._ReadAlphaSelectorsUnity();
    }
  }

  private CrunchSymbolReader _Section(int offset, int size) {
    if (offset < this._header.HeaderSize || size <= 0 || offset > this._header.DataSize - size)
      throw new InvalidDataException("Crunch stream section lies outside the data.");
    return new(this._data, offset, size);
  }

  private CrunchSymbolReader _Section(CrunchPalette palette) => this._Section(palette.Offset, palette.Size);

  private void _Done(CrunchSymbolReader reader) {
    if (reader.OverrunBits > 0)
      throw new InvalidDataException("Crunch stream ends before its last symbol.");
    this.UnreadBytes += reader.UnreadBytes;
  }

  private void _ReadColorEndpoints() {
    var count = this._header.ColorEndpoints.Count;
    var reader = this._Section(this._header.ColorEndpoints);
    var model0 = reader.ReadModel();
    var model1 = this._etc ? CrunchHuffmanModel.Empty : reader.ReadModel();
    var endpoints = new uint[count];
    uint a = 0, b = 0, c = 0, d = 0, e = 0, f = 0;
    for (var i = 0; i < count; ++i) {
      if (this._etc) {
        // Four bytes added as one word: carries between them are part of the format.
        for (var shift = 0; shift < 32; shift += 8)
          a += (uint)reader.Decode(model0) << shift;
        a &= 0x1F1F1F1F;
        endpoints[i] = this._subBlocks
          ? a
          : (a & 0x07000000) << 5 | (a & 0x07000000) << 2 | 0x02000000 | (a & 0x001F1F1F) << 3;
        continue;
      }

      a = (a + (uint)reader.Decode(model0)) & 31;
      b = (b + (uint)reader.Decode(model1)) & 63;
      c = (c + (uint)reader.Decode(model0)) & 31;
      d = (d + (uint)reader.Decode(model0)) & 31;
      e = (e + (uint)reader.Decode(model1)) & 63;
      f = (f + (uint)reader.Decode(model0)) & 31;
      endpoints[i] = c | b << 5 | a << 11 | f << 16 | e << 21 | d << 27;
    }

    this._Done(reader);
    this._colorEndpoints = endpoints;
  }

  private void _ReadAlphaEndpoints() {
    var count = this._header.AlphaEndpoints.Count;
    var reader = this._Section(this._header.AlphaEndpoints);
    var model = reader.ReadModel();
    var endpoints = new ushort[count];
    uint a = 0, b = 0;
    for (var i = 0; i < count; ++i) {
      a = (a + (uint)reader.Decode(model)) & 255;
      b = (b + (uint)reader.Decode(model)) & 255;
      endpoints[i] = (ushort)(a | b << 8);
    }

    this._Done(reader);
    this._alphaEndpoints = endpoints;
  }

  /// <summary>Binomial: each symbol moves two linear selectors by -3..3 from the previous entry's.</summary>
  private void _ReadColorSelectorsBinomial() {
    var count = this._header.ColorSelectors.Count;
    var reader = this._Section(this._header.ColorSelectors);
    var model = reader.ReadModel();
    var selectors = new uint[count];
    Span<int> current = stackalloc int[16];
    for (var i = 0; i < count; ++i) {
      for (var j = 0; j < 8; ++j) {
        var symbol = reader.Decode(model);
        if (symbol >= 49)
          throw new InvalidDataException("Crunch color selector delta is out of range.");
        current[2 * j] = (current[2 * j] + symbol % 7 - 3) & 3;
        current[2 * j + 1] = (current[2 * j + 1] + symbol / 7 - 3) & 3;
      }

      uint word = 0;
      for (var p = 0; p < 16; ++p)
        word |= (uint)_Dxt1FromLinear[current[p]] << (2 * p);
      selectors[i] = word;
    }

    this._Done(reader);
    this._colorSelectors = selectors;
  }

  /// <summary>Binomial: each symbol moves two linear selectors by -7..7 from the previous entry's.</summary>
  private void _ReadAlphaSelectorsBinomial() {
    var count = this._header.AlphaSelectors.Count;
    var reader = this._Section(this._header.AlphaSelectors);
    var model = reader.ReadModel();
    var selectors = new ushort[count * 3];
    Span<int> current = stackalloc int[16];
    for (var i = 0; i < count; ++i) {
      for (var j = 0; j < 8; ++j) {
        var symbol = reader.Decode(model);
        if (symbol >= 225)
          throw new InvalidDataException("Crunch alpha selector delta is out of range.");
        current[2 * j] = (current[2 * j] + symbol % 15 - 7) & 7;
        current[2 * j + 1] = (current[2 * j + 1] + symbol / 15 - 7) & 7;
      }

      ulong bits = 0;
      for (var p = 0; p < 16; ++p)
        bits |= (ulong)_Dxt5FromLinear[current[p]] << (3 * p);
      selectors[3 * i] = (ushort)bits;
      selectors[3 * i + 1] = (ushort)(bits >> 16);
      selectors[3 * i + 2] = (ushort)(bits >> 32);
    }

    this._Done(reader);
    this._alphaSelectors = selectors;
  }

  /// <summary>Unity: each entry is the previous one XORed with eight 4-bit symbols, kept in a Gray-like code.</summary>
  private void _ReadColorSelectorsUnity() {
    var count = this._header.ColorSelectors.Count;
    var reader = this._Section(this._header.ColorSelectors);
    var model = reader.ReadModel();
    var selectors = new uint[this._subBlocks ? count * 2 : count];
    uint s = 0;
    for (var i = 0; i < count; ++i) {
      for (var j = 0; j < 32; j += 4)
        s ^= (uint)reader.Decode(model) << j;

      if (!this._etc) {
        selectors[i] = ((s ^ s << 1) & 0xAAAAAAAA) | (s >> 1 & 0x55555555);
        continue;
      }

      // ETC selectors are column-major with the MSB and LSB planes in separate halves; a sub-block
      // file keeps a transposed copy for flipped blocks first.
      var selector = (~s & 0xAAAAAAAA) | (~(s ^ s >> 1) & 0x55555555);
      uint t = 8;
      for (var h = 0; h < 4; ++h, t -= 15)
        for (var w = 0; w < 4; ++w, t += 4) {
          if (this._subBlocks) {
            var s0 = selector >> (w << 3 | h << 1);
            selectors[i << 1] |= ((s0 >> 1 & 1) | (s0 & 1) << 16) << (int)(t & 15);
          }

          var s1 = selector >> (h << 3 | w << 1);
          selectors[this._subBlocks ? i << 1 | 1 : i] |= ((s1 >> 1 & 1) | (s1 & 1) << 16) << (int)(t & 15);
        }
    }

    this._Done(reader);
    this._colorSelectors = selectors;
  }

  /// <summary>Unity, DXT5 alpha: two 24-bit halves, each XORed with four 6-bit symbols.</summary>
  private void _ReadAlphaSelectorsUnity() {
    var count = this._header.AlphaSelectors.Count;
    var reader = this._Section(this._header.AlphaSelectors);
    var model = reader.ReadModel();
    Span<byte> fromLinear = stackalloc byte[64];
    for (var i = 0; i < 64; ++i)
      fromLinear[i] = (byte)(_Dxt5FromLinear[i & 7] | _Dxt5FromLinear[i >> 3] << 3);

    var selectors = new ushort[count * 3];
    uint linear0 = 0, linear1 = 0;
    for (var i = 0; i < selectors.Length;) {
      uint s0 = 0, s1 = 0;
      for (var j = 0; j < 24; j += 6) {
        linear0 ^= (uint)reader.Decode(model) << j;
        s0 |= (uint)fromLinear[(int)(linear0 >> j & 0x3F)] << j;
      }

      for (var j = 0; j < 24; j += 6) {
        linear1 ^= (uint)reader.Decode(model) << j;
        s1 |= (uint)fromLinear[(int)(linear1 >> j & 0x3F)] << j;
      }

      selectors[i++] = (ushort)s0;
      selectors[i++] = (ushort)(s0 >> 16 | s1 << 8);
      selectors[i++] = (ushort)(s1 >> 8);
    }

    this._Done(reader);
    this._alphaSelectors = selectors;
  }

  /// <summary>Unity, ETC2 alpha with sub-blocks: each entry holds the EAC selectors for an unflipped and a flipped block.</summary>
  private void _ReadAlphaSelectorsEtc() {
    var count = this._header.AlphaSelectors.Count;
    var reader = this._Section(this._header.AlphaSelectors);
    var model = reader.ReadModel();
    var bytes = new byte[count * 12];
    Span<byte> linear = stackalloc byte[8];
    for (var at = 0; at < bytes.Length; at += 12) {
      var group = 0;
      for (var p = 0; p < 16; ++p) {
        group = (p & 1) != 0 ? group >> 3 : linear[p >> 1] ^= (byte)reader.Decode(model);
        var s = (byte)(group & 7);
        if (s <= 3)
          s = (byte)(3 - s);
        var d = 3 * (p + 1);
        _Put(bytes, at, d, s);
        d += 9 * ((p & 3) - (p >> 2));
        _Put(bytes, at + 6, d, s);
      }
    }

    this._Done(reader);
    this._alphaSelectors = _Words(bytes);
  }

  /// <summary>Unity, ETC2 alpha without sub-blocks: only the transposed copy.</summary>
  private void _ReadAlphaSelectorsEtcS() {
    var count = this._header.AlphaSelectors.Count;
    var reader = this._Section(this._header.AlphaSelectors);
    var model = reader.ReadModel();
    var bytes = new byte[count * 6];
    Span<byte> linear = stackalloc byte[8];
    for (var at = 0; at < bytes.Length; at += 6) {
      var group = 0;
      for (var p = 0; p < 16; ++p) {
        group = (p & 1) != 0 ? group >> 3 : linear[p >> 1] ^= (byte)reader.Decode(model);
        var s = (byte)(group & 7);
        if (s <= 3)
          s = (byte)(3 - s);
        _Put(bytes, at, 3 * (p + 1) + 9 * ((p & 3) - (p >> 2)), s);
      }
    }

    this._Done(reader);
    this._alphaSelectors = _Words(bytes);
  }

  /// <summary>ORs a 3-bit EAC selector into the big-endian 48-bit selector field, <paramref name="end"/> bits from its start.</summary>
  private static void _Put(byte[] bytes, int at, int end, byte s) {
    var byteOffset = end >> 3;
    var bitOffset = end & 7;

    // The last selector ends on a byte boundary: its high part shifts out to nothing, which the
    // reference ORs into the byte past the field (the next entry's, or past the palette).
    if (bitOffset != 0)
      bytes[at + byteOffset] |= (byte)(s << (8 - bitOffset));
    if (bitOffset < 3)
      bytes[at + byteOffset - 1] |= (byte)(s >> bitOffset);
  }

  private static ushort[] _Words(byte[] bytes) {
    var words = new ushort[bytes.Length / 2];
    for (var i = 0; i < words.Length; ++i)
      words[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2 * i));
    return words;
  }

  /// <summary>Transcodes one level: an array of blocks, rows top first, for each face.</summary>
  public byte[][] UnpackLevel(int level) {
    var width = Math.Max(1, this._header.Width >> level);
    var height = Math.Max(1, this._header.Height >> level);
    var blocksX = (width + 3) >> 2;
    var blocksY = (height + 3) >> 2;
    var blockSize = BlockSize(this._header.Format);
    var start = this._header.LevelOffsets[level];
    var end = level + 1 < this._header.Levels ? this._header.LevelOffsets[level + 1] : this._header.DataSize;

    // Every 2x2 chunk costs at least four one-bit symbols in either codec: a level too short for
    // its chunks claims a size it cannot hold, and is refused before its blocks are allocated.
    var chunks = (long)((blocksX + 1) >> 1) * ((blocksY + 1) >> 1) * this._header.Faces;
    if ((long)(end - start) * 8 < chunks * 4)
      throw new InvalidDataException($"Crunch level {level} holds {end - start} bytes, too few for {width}x{height}.");

    var faces = new byte[this._header.Faces][];
    for (var f = 0; f < faces.Length; ++f)
      faces[f] = new byte[blocksX * blocksY * blockSize];

    var reader = this._Section(start, end - start);
    var output = new BlockWriter(faces, blocksX, blockSize);
    if (this._variant == CrunchVariant.Binomial)
      this._UnpackBinomial(reader, output, blocksX, blocksY);
    else
      this._UnpackUnity(reader, output, blocksX, blocksY);

    this._Done(reader);
    return faces;
  }

  /// <summary>Writes 32-bit little-endian words of one block.</summary>
  private readonly struct BlockWriter(byte[][] faces, int blocksX, int blockSize) {
    public void Write(int face, int x, int y, int word, uint value)
      => BinaryPrimitives.WriteUInt32LittleEndian(faces[face].AsSpan((y * blocksX + x) * blockSize + 4 * word), value);
  }

  private static void _Limit(ref int index, int count) {
    if (index >= count)
      index -= count;
    if (index >= count)
      throw new InvalidDataException("Crunch palette index delta exceeds the palette.");
  }

  private void _UnpackBinomial(CrunchSymbolReader reader, BlockWriter output, int blocksX, int blocksY) {
    var format = this._header.Format;
    var chunksX = (blocksX + 1) >> 1;
    var chunksY = (blocksY + 1) >> 1;
    var colorEndpointCount = this._colorEndpoints.Length;
    var colorSelectorCount = this._colorSelectors.Length;
    var alphaEndpointCount = this._alphaEndpoints.Length;
    var alphaSelectorCount = this._header.AlphaSelectors.Count;
    var hasColor = format is CrunchFormat.Dxt1 or >= CrunchFormat.Dxt5 and <= CrunchFormat.Dxt5AGBR;
    var alphaBlocks = format switch {
      CrunchFormat.Dxt1 => 0,
      CrunchFormat.DxnXY or CrunchFormat.DxnYX => 2,
      _ => 1,
    };
    if ((hasColor && (colorEndpointCount == 0 || colorSelectorCount == 0)) || (alphaBlocks > 0 && (alphaEndpointCount == 0 || alphaSelectorCount == 0)))
      throw new InvalidDataException($"Crunch {format} file lacks a palette it needs.");

    var colorWord = alphaBlocks == 1 && hasColor ? 2 : 0;
    var chunkBits = 1;
    int colorEndpoint = 0, colorSelector = 0;
    Span<int> alphaEndpoint = stackalloc int[2];
    Span<int> alphaSelector = stackalloc int[2];
    Span<uint> colorTiles = stackalloc uint[4];
    Span<uint> alphaTiles = stackalloc uint[8];

    for (var f = 0; f < this._header.Faces; ++f)
      for (var cy = 0; cy < chunksY; ++cy) {
        var skipBottom = cy == chunksY - 1 && (blocksY & 1) != 0;
        var reverse = (cy & 1) != 0;
        for (var step = 0; step < chunksX; ++step) {
          var cx = reverse ? chunksX - 1 - step : step;
          if (chunkBits == 1)
            chunkBits = reader.Decode(this._referenceModel) | 512;
          var encoding = chunkBits & 7;
          chunkBits >>= 3;
          var tiles = _ChunkTileCount[encoding];
          var tileOf = _ChunkTiles[encoding];
          var skipRight = (blocksX & 1) != 0 && cx == chunksX - 1;

          for (var a = 0; a < alphaBlocks; ++a)
            for (var t = 0; t < tiles; ++t) {
              alphaEndpoint[a] += reader.Decode(this._endpointDeltaModel[1]);
              _Limit(ref alphaEndpoint[a], alphaEndpointCount);
              alphaTiles[4 * a + t] = this._alphaEndpoints[alphaEndpoint[a]];
            }

          if (hasColor)
            for (var t = 0; t < tiles; ++t) {
              colorEndpoint += reader.Decode(this._endpointDeltaModel[0]);
              _Limit(ref colorEndpoint, colorEndpointCount);
              colorTiles[t] = this._colorEndpoints[colorEndpoint];
            }

          for (var by = 0; by < 2; ++by)
            for (var bx = 0; bx < 2; ++bx) {
              for (var a = 0; a < alphaBlocks; ++a) {
                alphaSelector[a] += reader.Decode(this._selectorDeltaModel[1]);
                _Limit(ref alphaSelector[a], alphaSelectorCount);
              }

              if (hasColor) {
                colorSelector += reader.Decode(this._selectorDeltaModel[0]);
                _Limit(ref colorSelector, colorSelectorCount);
              }

              if ((bx != 0 && skipRight) || (by != 0 && skipBottom))
                continue;
              var tile = tileOf[bx + by * 2];
              var x = 2 * cx + bx;
              var y = 2 * cy + by;
              for (var a = 0; a < alphaBlocks; ++a)
                this._WriteAlpha(output, f, x, y, 2 * a, alphaTiles[4 * a + tile], alphaSelector[a] * 3);
              if (hasColor) {
                output.Write(f, x, y, colorWord, colorTiles[tile]);
                output.Write(f, x, y, colorWord + 1, this._colorSelectors[colorSelector]);
              }
            }
        }
      }
  }

  private void _WriteAlpha(BlockWriter output, int face, int x, int y, int word, uint endpoints, int selector) {
    output.Write(face, x, y, word, endpoints | (uint)this._alphaSelectors[selector] << 16);
    output.Write(face, x, y, word + 1, this._alphaSelectors[selector + 1] | (uint)this._alphaSelectors[selector + 2] << 16);
  }

  private void _UnpackUnity(CrunchSymbolReader reader, BlockWriter output, int blocksX, int blocksY) {
    var format = this._header.Format;
    var width = (blocksX + 1) & ~1;
    var height = (blocksY + 1) & ~1;
    var sub = format is CrunchFormat.Etc1 or CrunchFormat.Etc2 or CrunchFormat.Etc2A;
    var columns = sub ? width << 1 : width;
    if (this._bufferReference.Length < columns) {
      Array.Resize(ref this._bufferReference, columns);
      Array.Resize(ref this._bufferColor, columns);
      Array.Resize(ref this._bufferAlpha0, columns);
      Array.Resize(ref this._bufferAlpha1, columns);
    }

    var hasColor = format is CrunchFormat.Dxt1 or >= CrunchFormat.Dxt5 and <= CrunchFormat.Dxt5AGBR or >= CrunchFormat.Etc1;
    var alphaBlocks = format switch {
      CrunchFormat.Dxt1 or CrunchFormat.Etc1 or CrunchFormat.Etc2 or CrunchFormat.Etc1S => 0,
      CrunchFormat.DxnXY or CrunchFormat.DxnYX => 2,
      _ => 1,
    };
    var colorEndpointCount = this._colorEndpoints.Length;
    var alphaEndpointCount = this._alphaEndpoints.Length;
    if ((hasColor && (colorEndpointCount == 0 || this._colorSelectors.Length == 0)) || (alphaBlocks > 0 && (alphaEndpointCount == 0 || this._alphaSelectors.Length == 0)))
      throw new InvalidDataException($"Crunch {format} file lacks a palette it needs.");

    if (sub) {
      this._UnpackUnityEtc(reader, output, blocksX, blocksY, width, height, alphaBlocks == 1);
      return;
    }

    var colorWord = alphaBlocks == 1 && hasColor ? 2 : 0;
    var alphaSelectorStride = 3;
    var colorEndpoint = 0;
    Span<int> alphaEndpoint = stackalloc int[2];
    var group = 0;
    for (var f = 0; f < this._header.Faces; ++f)
      for (var y = 0; y < height; ++y) {
        var visible = y < blocksY;
        for (var x = 0; x < width; ++x) {
          visible = visible && x < blocksX;
          if ((y & 1) == 0 && (x & 1) == 0)
            group = reader.Decode(this._referenceModel);

          int reference;
          if ((y & 1) != 0)
            reference = this._bufferReference[x];
          else {
            reference = group & 3;
            group >>= 2;
            this._bufferReference[x] = (ushort)(group & 3);
            group >>= 2;
          }

          if (reference == 0) {
            if (hasColor) {
              colorEndpoint += reader.Decode(this._endpointDeltaModel[0]);
              _Limit(ref colorEndpoint, colorEndpointCount);
              this._bufferColor[x] = (ushort)colorEndpoint;
            }

            for (var a = 0; a < alphaBlocks; ++a) {
              alphaEndpoint[a] += reader.Decode(this._endpointDeltaModel[1]);
              _Limit(ref alphaEndpoint[a], alphaEndpointCount);
              (a == 0 ? this._bufferAlpha0 : this._bufferAlpha1)[x] = (ushort)alphaEndpoint[a];
            }
          } else if (reference == 1) {
            this._bufferColor[x] = (ushort)colorEndpoint;
            this._bufferAlpha0[x] = (ushort)alphaEndpoint[0];
            this._bufferAlpha1[x] = (ushort)alphaEndpoint[1];
          } else {
            colorEndpoint = this._bufferColor[x];
            alphaEndpoint[0] = this._bufferAlpha0[x];
            alphaEndpoint[1] = this._bufferAlpha1[x];
          }

          var colorSelector = hasColor ? reader.Decode(this._selectorDeltaModel[0]) : 0;
          Span<int> alphaSelector = [0, 0];
          for (var a = 0; a < alphaBlocks; ++a)
            alphaSelector[a] = reader.Decode(this._selectorDeltaModel[1]);

          if (!visible)
            continue;
          if (hasColor && (colorEndpoint >= colorEndpointCount || colorSelector >= this._colorSelectors.Length))
            throw new InvalidDataException("Crunch block refers past the color palettes.");
          for (var a = 0; a < alphaBlocks; ++a) {
            if (alphaEndpoint[a] >= alphaEndpointCount || (alphaSelector[a] + 1) * alphaSelectorStride > this._alphaSelectors.Length)
              throw new InvalidDataException("Crunch block refers past the alpha palettes.");
            this._WriteAlpha(output, f, x, y, 2 * a, this._alphaEndpoints[alphaEndpoint[a]], alphaSelector[a] * alphaSelectorStride);
          }

          if (hasColor) {
            output.Write(f, x, y, colorWord, this._colorEndpoints[colorEndpoint]);
            output.Write(f, x, y, colorWord + 1, this._colorSelectors[colorSelector]);
          }
        }
      }
  }

  /// <summary>Unity's ETC1, ETC2 and ETC2A: two endpoints per block, one per sub-block, with a diagonal reference.</summary>
  private void _UnpackUnityEtc(CrunchSymbolReader reader, BlockWriter output, int blocksX, int blocksY, int width, int height, bool alpha) {
    var colorEndpointCount = this._colorEndpoints.Length;
    var alphaEndpointCount = this._alphaEndpoints.Length;
    int color = 0, diagonalColor = 0, alpha0 = 0, diagonalAlpha0 = 0;
    var colorWord = alpha ? 2 : 0;
    Span<byte> e0 = stackalloc byte[4];
    Span<byte> e1 = stackalloc byte[4];
    Span<byte> block = stackalloc byte[4];
    for (var f = 0; f < this._header.Faces; ++f)
      for (var y = 0; y < height; ++y) {
        var visible = y < blocksY;
        for (var x = 0; x < width; ++x) {
          visible = visible && x < blocksX;
          var here = x << 1;
          var diagonal = x << 1 | 1;
          int reference;
          if ((y & 1) != 0)
            reference = this._bufferReference[here];
          else {
            var group = reader.Decode(this._referenceModel);
            reference = (group & 3) | (group >> 2 & 12);
            this._bufferReference[here] = (ushort)((group >> 2 & 3) | (group >> 4 & 12));
          }

          switch (reference & 3) {
            case 0:
              color += reader.Decode(this._endpointDeltaModel[0]);
              _Limit(ref color, colorEndpointCount);
              if (alpha) {
                alpha0 += reader.Decode(this._endpointDeltaModel[1]);
                _Limit(ref alpha0, alphaEndpointCount);
              }

              this._bufferColor[here] = (ushort)color;
              this._bufferAlpha0[here] = (ushort)alpha0;
              break;
            case 1:
              this._bufferColor[here] = (ushort)color;
              this._bufferAlpha0[here] = (ushort)alpha0;
              break;
            case 3:
              this._bufferColor[here] = (ushort)(color = diagonalColor);
              this._bufferAlpha0[here] = (ushort)(alpha0 = diagonalAlpha0);
              break;
            default:
              color = this._bufferColor[here];
              alpha0 = this._bufferAlpha0[here];
              break;
          }

          reference >>= 2;
          if (color >= colorEndpointCount)
            throw new InvalidDataException("Crunch block refers past the color endpoints.");
          BinaryPrimitives.WriteUInt32LittleEndian(e0, this._colorEndpoints[color]);
          var colorSelector = reader.Decode(this._selectorDeltaModel[0]);
          var alphaSelector = alpha ? reader.Decode(this._selectorDeltaModel[1]) : 0;
          if (reference != 0) {
            color += reader.Decode(this._endpointDeltaModel[0]);
            _Limit(ref color, colorEndpointCount);
          }

          if (color >= colorEndpointCount)
            throw new InvalidDataException("Crunch block refers past the color endpoints.");
          BinaryPrimitives.WriteUInt32LittleEndian(e1, this._colorEndpoints[color]);
          diagonalColor = this._bufferColor[diagonal];
          diagonalAlpha0 = this._bufferAlpha0[diagonal];
          this._bufferColor[diagonal] = (ushort)color;
          this._bufferAlpha0[diagonal] = (ushort)alpha0;
          if (!visible)
            continue;

          var flip = (reference >> 1) ^ 1;
          var differential = true;
          for (var c = 0; differential && c < 3; ++c)
            differential = e0[c] + 3 >= e1[c] && e1[c] + 4 >= e0[c];
          for (var c = 0; c < 3; ++c)
            block[c] = differential
              ? (byte)(e0[c] << 3 | ((e1[c] - e0[c]) & 7))
              : (byte)((e0[c] << 3 & 0xF0) | e1[c] >> 1);
          block[3] = (byte)(e0[3] << 5 | e1[3] << 2 | (differential ? 2 : 0) | flip);

          if ((colorSelector << 1 | 1) >= this._colorSelectors.Length)
            throw new InvalidDataException("Crunch block refers past the color selectors.");
          if (alpha) {
            if (alpha0 >= alphaEndpointCount || alphaSelector * 6 + 6 > this._alphaSelectors.Length)
              throw new InvalidDataException("Crunch block refers past the alpha palettes.");
            this._WriteAlpha(output, f, x, y, 0, this._alphaEndpoints[alpha0], alphaSelector * 6 + (flip != 0 ? 3 : 0));
          }

          output.Write(f, x, y, colorWord, BinaryPrimitives.ReadUInt32LittleEndian(block));
          output.Write(f, x, y, colorWord + 1, this._colorSelectors[colorSelector << 1 | flip]);
        }
      }
  }
}

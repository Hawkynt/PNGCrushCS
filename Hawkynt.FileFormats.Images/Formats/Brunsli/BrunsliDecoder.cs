using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace FileFormat.Brunsli;

/// <summary>Parses a Brunsli stream back into the <see cref="BrunsliJpegData"/> it was made from.</summary>
/// <remarks>
/// Converted from google/brunsli <c>brunsli_decode.cc</c> (MIT). The reference is a resumable state
/// machine for streamed input; this takes the whole file at once, so every "need more input" of the
/// reference is an error here, the same verdict the reference reaches on a complete but truncated file.
/// </remarks>
internal sealed class BrunsliDecoder {

  internal const int SignatureTag = 1;
  internal const int HeaderTag = 2;
  internal const int MetaDataTag = 3;
  internal const int JpegInternalsTag = 4;
  internal const int QuantDataTag = 5;
  internal const int HistogramDataTag = 6;
  internal const int DcDataTag = 7;
  internal const int AcDataTag = 8;
  internal const int OriginalJpegTag = 9;

  internal const int HeaderWidthTag = 1;
  internal const int HeaderHeightTag = 2;
  internal const int HeaderVersionAndComponentsTag = 3;
  internal const int HeaderSubsamplingTag = 4;

  internal const int MaxSampling = 15;
  internal const int MaxDimension = 65535;
  internal const int MaxBlocksPerComponent = 1 << 21;
  internal const int MaxDhtTables = 512;
  internal const int ShortMarkerLimit = 0x40 + 3 * 0x100;
  internal const int MultibyteMarkerLimit = 0x400;

  /// <summary>The six bytes every Brunsli stream starts with: section 1 holding "B\xD2\xD5N".</summary>
  internal static ReadOnlySpan<byte> Signature => [0x0A, 0x04, 0x42, 0xD2, 0xD5, 0x4E];

  private const uint _KNOWN_SECTION_TAGS = 1u << SignatureTag | 1u << HeaderTag | 1u << MetaDataTag | 1u << JpegInternalsTag
    | 1u << QuantDataTag | 1u << HistogramDataTag | 1u << DcDataTag | 1u << AcDataTag | 1u << OriginalJpegTag;

  private const uint _KNOWN_HEADER_TAGS = 1u << HeaderWidthTag | 1u << HeaderHeightTag | 1u << HeaderVersionAndComponentsTag | 1u << HeaderSubsamplingTag;

  // Each block costs at least one arithmetic-coded bit, and a bit at the most lopsided probability
  // the model reaches (255/256) costs 1/177 of a bit; this bounds the blocks a DC section can hold.
  private const int _MAX_BLOCKS_PER_DC_BYTE = 2048;

  // Binary trees: positive entries step to the children, others are minus the leaf value.
  private static readonly sbyte[] _HistogramLengthTree = [
    1, 2, 3, 4, 5, 6, 7, -10, -11, -12, -13, -14, -15, 2, 3, -9, -16, 2, 3, -8, -17, 2, 3, -5, -6, -7, 1, -18, 1, -3, -4,
  ];

  private static readonly sbyte[] _LogCountTree = [1, 2, 3, -6, 3, 4, 5, -4, -5, -7, -8, 2, 3, -1, -2, -3, 1, 0, 1, -9, -10];

  private readonly byte[] _data;
  private readonly BrunsliJpegData _jpeg = new();
  private int _position;
  private uint _tagsMet;
  private bool _useLegacyContextModel;
  private byte[] _contextMap = [];
  private BrunsliAnsTable[] _entropyCodes = [];
  private _ComponentMeta[] _meta = [];
  private bool _isStorageAllocated;

  private sealed class _ComponentMeta {
    public int ContextOffset;
    public int ContextBits;
    public int HorizontalSampling;
    public int VerticalSampling;
    public int WidthInBlocks;
    public int HeightInBlocks;
    public short[] Coefficients = [];
    public byte[] BlockState = [];
    public int[] Quant = new int[64];
  }

  private BrunsliDecoder(byte[] data) => this._data = data;

  public static bool HasSignature(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

  /// <summary>Decodes a complete stream.</summary>
  /// <exception cref="InvalidDataException">The stream is not valid Brunsli.</exception>
  public static BrunsliJpegData Decode(ReadOnlySpan<byte> data) {
    var decoder = new BrunsliDecoder(data.ToArray());
    decoder._Decode();
    return decoder._jpeg;
  }

  /// <summary>Reads only the header section: the picture's size and component count, or null.</summary>
  public static (int Width, int Height, int Components, bool IsFallback)? ReadHeader(ReadOnlySpan<byte> data) {
    if (!HasSignature(data))
      return null;

    try {
      var decoder = new BrunsliDecoder(data[..Math.Min(data.Length, 256)].ToArray()) { _position = Signature.Length };
      var values = decoder._ReadHeaderValues(out var tagsMet);
      if ((tagsMet & 1u << HeaderVersionAndComponentsTag) == 0)
        return null;

      // A fallback header still names the stored picture's size where the encoder could read it.
      var versionAndComponents = values[HeaderVersionAndComponentsTag];
      return ((int)Math.Min(values[HeaderWidthTag], int.MaxValue), (int)Math.Min(values[HeaderHeightTag], int.MaxValue),
        (int)(versionAndComponents & 3) + 1, versionAndComponents >> 2 == BrunsliJpegData.FallbackVersion);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private void _Decode() {
    if (!HasSignature(this._data))
      throw BrunsliError.Invalid("missing signature");

    this._position = Signature.Length;
    this._tagsMet = 1u << SignatureTag;
    this._DecodeHeader();

    if (this._jpeg.Version == BrunsliJpegData.FallbackVersion) {
      this._DecodeOriginalJpeg();
      if (this._position != this._data.Length)
        throw BrunsliError.Invalid("data after the stored JPEG");

      return;
    }

    while (true) {
      if (this._position == this._data.Length)
        throw BrunsliError.Invalid("the stream ends before the AC section");

      var (tag, isSection) = this._ReadTag(ref this._tagsMet);
      if (!isSection) {
        if ((_KNOWN_SECTION_TAGS & 1u << tag) != 0)
          throw BrunsliError.Invalid($"section {tag} stored as a value");

        this._ReadBase128();
        continue;
      }

      var end = this._EnterSection();
      if ((_KNOWN_SECTION_TAGS & 1u << tag) == 0) {
        this._position = end;
        continue;
      }

      switch (tag) {
        case MetaDataTag:
          this._DecodeMetaData(end);
          break;
        case JpegInternalsTag:
          this._DecodeJpegInternals(end);
          break;
        case QuantDataTag:
          this._Require(JpegInternalsTag);
          this._DecodeQuantData(end);
          break;
        case HistogramDataTag:
          this._Require(JpegInternalsTag);
          this._DecodeHistogramData(end);
          break;
        case DcDataTag:
          this._Require(HistogramDataTag);
          this._Require(QuantDataTag);
          this._PrepareCoefficients(end);
          this._DecodeDc(end);
          break;
        case AcDataTag:
          this._Require(DcDataTag);
          this._PrepareCoefficients(end);
          this._DecodeAc(end);
          break;
        default:
          throw BrunsliError.Invalid($"unexpected section {tag}");
      }

      if (this._position != end)
        throw BrunsliError.Invalid($"section {tag} does not end where its length says");

      if (tag != AcDataTag)
        continue;

      if (this._position != this._data.Length)
        throw BrunsliError.Invalid("data after the AC section");

      return;
    }
  }

  private void _Require(int tag) {
    if ((this._tagsMet & 1u << tag) == 0)
      throw BrunsliError.Invalid($"section {tag} is missing before it is needed");
  }

  #region Section framing

  private ulong _ReadBase128() {
    ulong value = 0;
    var i = 0;
    ulong last = 0x80;
    while (i < 9 && (last & 0x80) != 0) {
      if (this._position + i >= this._data.Length)
        throw BrunsliError.Invalid("truncated number");

      last = this._data[this._position + i];
      value |= (last & 0x7F) << (i * 7);
      ++i;
    }

    if ((last & 0x80) != 0)
      throw BrunsliError.Invalid("unterminated number");

    this._position += i;
    return value;
  }

  private (int Tag, bool IsSection) _ReadTag(ref uint tagsMet) {
    if (this._position >= this._data.Length)
      throw BrunsliError.Invalid("truncated section marker");

    var marker = this._data[this._position++];
    var tag = marker >> 3;
    if (tag is 0 or > 15)
      throw BrunsliError.Invalid($"bad section marker 0x{marker:X2}");

    var wiring = marker & 7;
    if (wiring is not (0 or 2))
      throw BrunsliError.Invalid($"bad wiring type in marker 0x{marker:X2}");

    var bit = 1u << tag;
    if ((tagsMet & bit) != 0)
      throw BrunsliError.Invalid($"duplicate marker 0x{marker:X2}");

    tagsMet |= bit;
    return (tag, wiring == 2);
  }

  /// <summary>Reads a section length and returns where the section ends.</summary>
  private int _EnterSection() {
    var length = this._ReadBase128();
    if (length > (ulong)(this._data.Length - this._position))
      throw BrunsliError.Invalid("section runs past the end of the stream");

    return this._position + (int)length;
  }

  private ulong[] _ReadHeaderValues(out uint tagsMet) {
    var (tag, isSection) = this._ReadTag(ref this._tagsMet);
    if (tag != HeaderTag || !isSection)
      throw BrunsliError.Invalid("the header section must come first");

    var end = this._EnterSection();
    var values = new ulong[16];
    tagsMet = 0;
    while (this._position != end) {
      if (this._position > end)
        throw BrunsliError.Invalid("header item runs past its section");

      var (itemTag, itemIsSection) = this._ReadTag(ref tagsMet);
      if (!itemIsSection) {
        values[itemTag] = this._ReadBase128();
        continue;
      }

      if ((_KNOWN_HEADER_TAGS & 1u << itemTag) != 0)
        throw BrunsliError.Invalid($"header value {itemTag} stored as a section");

      var skip = this._ReadBase128();
      if (skip > (ulong)(this._data.Length - this._position))
        throw BrunsliError.Invalid("truncated header");

      this._position += (int)skip;
    }

    return values;
  }

  #endregion

  #region Header and fallback

  private void _DecodeHeader() {
    var values = this._ReadHeaderValues(out var tagsMet);
    if ((tagsMet & 1u << HeaderVersionAndComponentsTag) == 0)
      throw BrunsliError.Invalid("the header has no version");

    var versionAndComponents = values[HeaderVersionAndComponentsTag];
    var version = versionAndComponents >> 2;
    if (version == BrunsliJpegData.FallbackVersion) {
      this._jpeg.Version = BrunsliJpegData.FallbackVersion;
      return;
    }

    // Bit 0 is the fallback, which combines with nothing; only three bits are defined.
    if ((version & 1) != 0 || (version & ~7UL) != 0)
      throw BrunsliError.Invalid($"unknown version {version}");

    this._jpeg.Version = (int)version;
    this._useLegacyContextModel = (version & 2) == 0;
    // A regular stream may not also carry a stored original.
    this._tagsMet |= 1u << OriginalJpegTag;

    if ((tagsMet & 1u << HeaderWidthTag) == 0 || (tagsMet & 1u << HeaderHeightTag) == 0)
      throw BrunsliError.Invalid("the header has no size");

    var width = values[HeaderWidthTag];
    var height = values[HeaderHeightTag];
    if (width is 0 or > MaxDimension || height is 0 or > MaxDimension)
      throw BrunsliError.Invalid($"unsupported size {width}x{height}");

    this._jpeg.Width = (int)width;
    this._jpeg.Height = (int)height;

    if ((tagsMet & 1u << HeaderSubsamplingTag) == 0)
      throw BrunsliError.Invalid("the header has no subsampling");

    var subsampling = values[HeaderSubsamplingTag];
    var componentCount = (int)(versionAndComponents & 3) + 1;
    for (var i = 0; i < componentCount; ++i) {
      var component = new BrunsliComponent {
        VerticalSampling = (int)(subsampling & 0xF) + 1,
        HorizontalSampling = (int)(subsampling >> 4 & 0xF) + 1,
      };
      subsampling >>= 8;
      if (component.VerticalSampling > MaxSampling || component.HorizontalSampling > MaxSampling)
        throw BrunsliError.Invalid("sampling factor out of range");

      this._jpeg.Components.Add(component);
    }

    if (!UpdateSubsamplingDerivatives(this._jpeg))
      throw BrunsliError.Invalid("too many blocks");

    this._meta = new _ComponentMeta[componentCount];
    for (var i = 0; i < componentCount; ++i) {
      var component = this._jpeg.Components[i];
      this._meta[i] = new() {
        HorizontalSampling = component.HorizontalSampling,
        VerticalSampling = component.VerticalSampling,
        WidthInBlocks = component.WidthInBlocks,
        HeightInBlocks = component.HeightInBlocks,
      };
    }
  }

  /// <summary>Derives the MCU grid and each component's block grid from the sampling factors.</summary>
  internal static bool UpdateSubsamplingDerivatives(BrunsliJpegData jpeg) {
    foreach (var component in jpeg.Components) {
      jpeg.MaxHorizontalSampling = Math.Max(jpeg.MaxHorizontalSampling, component.HorizontalSampling);
      jpeg.MaxVerticalSampling = Math.Max(jpeg.MaxVerticalSampling, component.VerticalSampling);
    }

    jpeg.McuRows = _DivCeil(jpeg.Height, jpeg.MaxVerticalSampling * 8);
    jpeg.McuColumns = _DivCeil(jpeg.Width, jpeg.MaxHorizontalSampling * 8);
    foreach (var component in jpeg.Components) {
      component.WidthInBlocks = jpeg.McuColumns * component.HorizontalSampling;
      component.HeightInBlocks = jpeg.McuRows * component.VerticalSampling;
      var blocks = (long)component.WidthInBlocks * component.HeightInBlocks;
      if (blocks > MaxBlocksPerComponent)
        return false;

      component.BlockCount = (int)blocks;
    }

    return true;
  }

  private static int _DivCeil(int a, int b) => (a + b - 1) / b;

  private void _DecodeOriginalJpeg() {
    var (tag, isSection) = this._ReadTag(ref this._tagsMet);
    if (tag != OriginalJpegTag || !isSection)
      throw BrunsliError.Invalid("a fallback stream must hold the original JPEG next");

    var end = this._EnterSection();
    this._jpeg.OriginalJpeg = this._data[this._position..end];
    this._position = end;
  }

  #endregion

  #region Metadata

  private void _DecodeMetaData(int end) {
    var length = end - this._position;
    if (length == 0)
      return;

    if (length == 1) {
      _ParseMetaData([this._data[this._position++]], this._jpeg);
      return;
    }

    var declared = this._ReadBase128();
    if (this._position >= end)
      throw BrunsliError.Invalid("metadata section holds no compressed data");

    // Bounded by what a JPEG can carry: 0x400 APPn and 0x400 COM segments of 64 KiB, and a tail.
    if (declared > 1 << 28)
      throw BrunsliError.Invalid($"metadata of {declared} bytes");

    var metadata = _Unbrotli(this._data.AsSpan(this._position, end - this._position), (int)declared);
    this._position = end;
    _ParseMetaData(metadata, this._jpeg);
  }

  /// <summary>Decompresses a whole Brotli stream that must fill exactly <paramref name="expected"/> bytes.</summary>
  private static byte[] _Unbrotli(ReadOnlySpan<byte> compressed, int expected) {
    using var decoder = new BrotliDecoder();
    var output = new MemoryStream();
    var chunk = ArrayPool<byte>.Shared.Rent(64 * 1024);
    try {
      while (true) {
        var status = decoder.Decompress(compressed, chunk, out var consumed, out var written);
        compressed = compressed[consumed..];
        if (output.Length + written > expected)
          throw BrunsliError.Invalid("metadata larger than declared");

        output.Write(chunk, 0, written);
        switch (status) {
          case OperationStatus.Done:
            if (!compressed.IsEmpty)
              throw BrunsliError.Invalid("data after the compressed metadata");
            if (output.Length != expected)
              throw BrunsliError.Invalid("metadata smaller than declared");

            return output.ToArray();
          case OperationStatus.DestinationTooSmall:
            continue;
          case OperationStatus.NeedMoreData:
            throw BrunsliError.Invalid("truncated compressed metadata");
          default:
            throw BrunsliError.Invalid("corrupt compressed metadata");
        }
      }
    } finally {
      ArrayPool<byte>.Shared.Return(chunk);
    }
  }

  /// <summary>Splits the decompressed metadata into APPn, COM and tail data.</summary>
  /// <remarks>
  /// A byte below 0x40 stands for a whole JFIF APP0 segment; 0x80, 0x81 and 0x82 and the byte after
  /// them for a stock ICC, Ducky or Adobe segment; 0xD9 starts the tail; 0xE0..0xEF and 0xFE start a
  /// segment stored whole.
  /// </remarks>
  private static void _ParseMetaData(ReadOnlySpan<byte> data, BrunsliJpegData jpeg) {
    var shortMarkers = 0;
    var position = 0;
    while (position < data.Length) {
      var marker = data[position++];
      if (marker == 0xD9) {
        jpeg.TailData = data[position..].ToArray();
        return;
      }

      if (marker < 0x40 || marker is >= 0x80 and <= 0x82) {
        if (++shortMarkers > ShortMarkerLimit)
          throw BrunsliError.Invalid("too many short markers");

        if (marker < 0x40) {
          jpeg.AppData.Add(GenerateApp0(marker));
          continue;
        }

        if (position >= data.Length)
          throw BrunsliError.Invalid("truncated short marker");

        jpeg.AppData.Add(GenerateAppMarker(marker, data[position++]));
        continue;
      }

      if (marker != 0xFE && marker >> 4 != 0xE)
        throw BrunsliError.Invalid($"unknown metadata marker 0x{marker:X2}");

      if (position + 2 > data.Length)
        throw BrunsliError.Invalid("truncated metadata segment");

      var length = data[position] << 8 | data[position + 1];
      if (length < 2)
        throw BrunsliError.Invalid("metadata segment too short");

      var target = marker == 0xFE ? jpeg.ComData : jpeg.AppData;
      var counted = marker == 0xFE ? target.Count : target.Count - shortMarkers;
      if (counted >= MultibyteMarkerLimit)
        throw BrunsliError.Invalid("too many metadata segments");

      if (position + length > data.Length)
        throw BrunsliError.Invalid("truncated metadata segment");

      var segment = new byte[length + 1];
      segment[0] = marker;
      data.Slice(position, length).CopyTo(segment.AsSpan(1));
      target.Add(segment);
      position += length;
    }
  }

  internal static byte[] GenerateApp0(int status) {
    var segment = (byte[])BrunsliTables.App0Template.Clone();
    segment[9] = (byte)((status & 1) != 0 ? 2 : 1);
    segment[10] = (byte)(status >> 1 & 3);
    var density = BrunsliTables.App0Densities[status >> 3];
    segment[11] = segment[13] = (byte)(density >> 8);
    segment[12] = segment[14] = (byte)density;
    return segment;
  }

  internal static byte[] GenerateAppMarker(int marker, byte code) {
    var (template, at) = marker switch {
      0x80 => (BrunsliTables.App2Template, 84),
      0x81 => (BrunsliTables.App12Template, 15),
      _ => (BrunsliTables.App14Template, 10),
    };
    var segment = (byte[])template.Clone();
    segment[at] = code;
    return segment;
  }

  #endregion

  #region JPEG internals

  private void _DecodeJpegInternals(int end) {
    var jpeg = this._jpeg;
    var reader = new BrunsliBitReader(this._data, this._position, end - this._position);
    void Check() {
      if (!reader.IsHealthy)
        throw BrunsliError.Invalid("JPEG internals section too short");
    }

    var haveDri = false;
    var dhtCount = 0;
    var scanCount = 0;
    while (true) {
      var marker = (byte)(0xC0 + reader.Read(6));
      Check();
      jpeg.MarkerOrder.Add(marker);
      switch (marker) {
        case 0xC4:
          ++dhtCount;
          break;
        case 0xDD:
          haveDri = true;
          break;
        case 0xDA:
          ++scanCount;
          break;
      }

      if (marker == 0xD9)
        break;
    }

    if (haveDri)
      jpeg.RestartInterval = (int)reader.Read(16);

    this._DecodeHuffmanCodes(reader, dhtCount);
    Check();
    for (var i = 0; i < scanCount; ++i) {
      jpeg.Scans.Add(_DecodeScanInfo(reader));
      Check();
    }

    var quantCount = (int)reader.Read(2) + 1;
    for (var i = 0; i < quantCount; ++i) {
      var table = new BrunsliQuantTable { Index = (int)reader.Read(2) };
      table.IsLast = i == quantCount - 1 || reader.ReadBit();
      table.Precision = (int)reader.Read(4);
      if (table.Precision > 1)
        throw BrunsliError.Invalid($"quantization table precision {table.Precision}");

      jpeg.QuantTables.Add(table);
    }

    var idScheme = (int)reader.Read(2);
    ReadOnlySpan<int> minimumComponents = [3, 1, 3, 0];
    if (jpeg.Components.Count < minimumComponents[idScheme])
      throw BrunsliError.Invalid("too few components for the component-id scheme");

    switch (idScheme) {
      case 0:
        for (var i = 0; i < 3; ++i)
          jpeg.Components[i].Id = i + 1;
        break;
      case 1:
        jpeg.Components[0].Id = 1;
        break;
      case 2:
        jpeg.Components[0].Id = 'R';
        jpeg.Components[1].Id = 'G';
        jpeg.Components[2].Id = 'B';
        break;
      default:
        foreach (var component in jpeg.Components)
          component.Id = (int)reader.Read(8);
        break;
    }

    var paddingBits = reader.ReadLimitedVarint(8, 4);
    jpeg.HasZeroPaddingBit = paddingBits > 0;
    if (paddingBits > jpeg.PaddingBitsLimit || paddingBits > 8L * (end - this._position))
      throw BrunsliError.Invalid($"{paddingBits} padding bits");

    for (var i = 0L; i < paddingBits; ++i)
      jpeg.PaddingBits.Add((byte)reader.Read(1));

    if (!reader.FinishByte())
      throw BrunsliError.Invalid("JPEG internals bit stream is corrupt");

    this._position += reader.BytesConsumed;
    foreach (var marker in jpeg.MarkerOrder) {
      if (marker != 0xFF)
        continue;

      var length = this._ReadBase128();
      if (length > (ulong)(end - this._position))
        throw BrunsliError.Invalid("inter-marker data runs past its section");

      jpeg.InterMarkerData.Add(this._data[this._position..(this._position + (int)length)]);
      this._position += (int)length;
    }
  }

  private void _DecodeHuffmanCodes(BrunsliBitReader reader, int dhtCount) {
    var codes = this._jpeg.HuffmanCodes;
    var terminalCount = 0;
    while (true) {
      var isKnownLast = reader.ReadBit();
      var code = new BrunsliHuffmanCode();
      codes.Add(code);
      code.SlotId = (int)reader.Read(2);
      var isDc = !reader.ReadBit();
      if (!isDc)
        code.SlotId += 0x10;

      code.IsLast = isKnownLast || reader.ReadBit();
      if (reader.ReadBit()) {
        var stock = (int)reader.Read(1);
        var counts = isDc ? BrunsliTables.StockDcCounts : BrunsliTables.StockAcCounts;
        var values = isDc ? BrunsliTables.StockDcValues : BrunsliTables.StockAcValues;
        var valueCount = values.Length / 2;
        for (var i = 0; i < 16; ++i)
          code.Counts[i + 1] = counts[stock * 16 + i];
        for (var i = 0; i < valueCount; ++i)
          code.Values[i] = values[stock * valueCount + i];
      } else
        _DecodeHuffmanCode(reader, code, isDc);

      if (!reader.IsHealthy)
        throw BrunsliError.Invalid("truncated Huffman table");

      if (code.IsLast)
        ++terminalCount;
      if (isKnownLast)
        break;
      if (codes.Count >= MaxDhtTables)
        throw BrunsliError.Invalid("too many Huffman tables");
    }

    if (terminalCount != dhtCount)
      throw BrunsliError.Invalid("the Huffman tables do not match the DHT markers");
  }

  private static void _DecodeHuffmanCode(BrunsliBitReader reader, BrunsliHuffmanCode code, bool isDc) {
    var maxLength = (int)reader.Read(4) + 1;
    var totalCount = 0;
    var maxCount = isDc ? 12 : 256;
    var space = (1 << 16) - (1 << (16 - maxLength));
    for (var i = 1; i <= maxLength; ++i) {
      var shift = 16 - i;
      var limit = Math.Min(maxCount - totalCount, space >> shift);
      if (limit <= 0)
        continue;

      var count = (int)reader.Read(BrunsliContext.Log2Floor((uint)limit) + 1);
      if (count > limit)
        throw BrunsliError.Invalid("Huffman code lengths overflow");

      code.Counts[i] = count;
      totalCount += count;
      space -= count << shift;
    }

    ++code.Counts[maxLength];

    // Symbols are picked by their rank among those not yet used, starting from a typical order.
    var remaining = new List<byte>(isDc ? BrunsliTables.DefaultDcValues : BrunsliTables.DefaultAcValues);
    for (var i = 0; i < totalCount; ++i) {
      var bits = remaining.Count <= 1 ? 0 : BrunsliContext.Log2Floor((uint)remaining.Count - 1) + 1;
      var rank = reader.ReadLimitedVarint(2, (bits + 1) >> 1);
      if (rank >= remaining.Count)
        throw BrunsliError.Invalid("Huffman symbol out of range");

      code.Values[i] = remaining[(int)rank];
      remaining.RemoveAt((int)rank);
    }

    code.Values[totalCount] = 256;
  }

  private static BrunsliScan _DecodeScanInfo(BrunsliBitReader reader) {
    var scan = new BrunsliScan {
      SpectralStart = (int)reader.Read(6),
      SpectralEnd = (int)reader.Read(6),
      SuccessiveHigh = (int)reader.Read(4),
      SuccessiveLow = (int)reader.Read(4),
    };
    var count = (int)reader.Read(2) + 1;
    for (var i = 0; i < count; ++i)
      scan.Components.Add(new((int)reader.Read(2), (int)reader.Read(2), (int)reader.Read(2)));

    const int limit = 1 << 30;
    var last = -1;
    while (reader.ReadBit()) {
      last += reader.ReadVarint(28) + 1;
      scan.ResetPoints.Add(last);
      if (last > limit || !reader.IsHealthy)
        throw BrunsliError.Invalid("bad reset point");
    }

    last = 0;
    var runs = 0;
    while (reader.ReadBit()) {
      var block = last + reader.ReadVarint(28);
      if (block > last && runs > 0) {
        scan.ExtraZeroRuns.Add(new(last, runs));
        runs = 0;
      }

      ++runs;
      last = block;
      if (last > limit || !reader.IsHealthy)
        throw BrunsliError.Invalid("bad extra zero run");
    }

    if (runs > 0)
      scan.ExtraZeroRuns.Add(new(last, runs));

    return scan;
  }

  #endregion

  #region Quantization

  private void _DecodeQuantData(int end) {
    var jpeg = this._jpeg;
    var reader = new BrunsliBitReader(this._data, this._position, end - this._position);
    var count = (int)reader.Read(2) + 1;
    if (count != jpeg.QuantTables.Count)
      throw BrunsliError.Invalid("quantization table count mismatch");

    var predictor = new byte[64];
    for (var i = 0; i < count; ++i) {
      var table = jpeg.QuantTables[i];
      var precision = 0;
      if (!reader.ReadBit()) {
        var stock = (int)reader.Read(3);
        var source = BrunsliTables.StockQuantTables.AsSpan(((i > 0 ? 8 : 0) + stock) * 64, 64);
        for (var k = 0; k < 64; ++k)
          table.Values[k] = source[k];
      } else {
        FillQuantMatrix(i > 0, (int)reader.Read(6), predictor);
        var delta = 0;
        for (var j = 0; j < 64; ++j) {
          if (reader.ReadBit()) {
            var sign = reader.ReadBit() ? -1 : 1;
            delta += sign * (reader.ReadVarint(16) + 1);
          }

          var k = BrunsliTables.NaturalOrder[j];
          var value = predictor[k] + delta;
          table.Values[k] = value;
          if (value is <= 0 or >= 65536)
            throw BrunsliError.Invalid("quantization value out of range");
          if (value >= 256)
            precision = 1;
        }
      }

      if (table.Precision < precision)
        throw BrunsliError.Invalid("quantization value exceeds its table's precision");
      if (!reader.IsHealthy)
        throw BrunsliError.Invalid("truncated quantization data");
    }

    foreach (var component in jpeg.Components) {
      component.QuantIndex = (int)reader.Read(2);
      if (component.QuantIndex >= count)
        throw BrunsliError.Invalid("component refers to a missing quantization table");
    }

    if (!reader.FinishByte())
      throw BrunsliError.Invalid("quantization bit stream is corrupt");

    this._position += reader.BytesConsumed;
  }

  /// <summary>The IJG base table scaled by q/64, clamped to 1..255.</summary>
  internal static void FillQuantMatrix(bool isChroma, int q, Span<byte> target) {
    var source = BrunsliTables.DefaultQuantMatrix.AsSpan(isChroma ? 64 : 0, 64);
    for (var i = 0; i < 64; ++i)
      target[i] = (byte)Math.Clamp((source[i] * q + 32) >> 6, 1, 255);
  }

  #endregion

  #region Histograms

  private void _DecodeHistogramData(int end) {
    var reader = new BrunsliBitReader(this._data, this._position, end - this._position);
    var contextCount = this._meta.Length;
    foreach (var meta in this._meta) {
      var scheme = (int)reader.Read(3);
      if (scheme >= BrunsliContext.SchemeCount)
        throw BrunsliError.Invalid($"context scheme {scheme}");

      meta.ContextBits = scheme;
      meta.ContextOffset = contextCount;
      contextCount += BrunsliTables.NonzeroContextSkip[scheme];
    }

    var histogramCount = reader.ReadVarLenUint8() + 1;
    if (!reader.IsHealthy)
      throw BrunsliError.Invalid("truncated histogram section");

    this._contextMap = new byte[contextCount * BrunsliContext.AverageContextCount];
    if (histogramCount > 1) {
      var maxRunLengthPrefix = reader.ReadBit() ? (int)reader.Read(4) + 1 : 0;
      var code = BrunsliPrefixCode.Read(histogramCount + maxRunLengthPrefix, reader)
                 ?? throw BrunsliError.Invalid("bad context map code");
      _DecodeContextMap(code, maxRunLengthPrefix, this._contextMap, reader);
      foreach (var entry in this._contextMap)
        if (entry >= histogramCount)
          throw BrunsliError.Invalid("context map refers to a missing histogram");
    }

    this._entropyCodes = new BrunsliAnsTable[histogramCount];
    var counts = new int[BrunsliContext.CoefficientAlphabetSize];
    for (var i = 0; i < histogramCount; ++i) {
      if (!_ReadHistogram(counts, reader))
        throw BrunsliError.Invalid("bad histogram");

      var table = new BrunsliAnsTable();
      if (!table.Init(counts))
        throw BrunsliError.Invalid("histogram does not fill its table");

      this._entropyCodes[i] = table;
    }

    if (!reader.FinishByte())
      throw BrunsliError.Invalid("histogram bit stream is corrupt");

    this._position += reader.BytesConsumed;
  }

  private static void _DecodeContextMap(BrunsliPrefixCode code, int maxRunLengthPrefix, byte[] map, BrunsliBitReader reader) {
    var i = 0;
    while (i < map.Length) {
      if (!reader.IsHealthy)
        throw BrunsliError.Invalid("truncated context map");

      var symbol = code.ReadSymbol(reader);
      if (symbol == 0) {
        map[i++] = 0;
        continue;
      }

      if (symbol > maxRunLengthPrefix) {
        map[i++] = (byte)(symbol - maxRunLengthPrefix);
        continue;
      }

      var zeros = (1 << symbol) + (int)reader.Read(symbol);
      if (i + zeros > map.Length)
        throw BrunsliError.Invalid("context map run too long");

      map.AsSpan(i, zeros).Clear();
      i += zeros;
    }

    if (reader.ReadBit())
      _InverseMoveToFront(map);

    if (!reader.IsHealthy)
      throw BrunsliError.Invalid("truncated context map");
  }

  private static void _InverseMoveToFront(byte[] values) {
    Span<byte> mtf = stackalloc byte[256];
    for (var i = 0; i < 256; ++i)
      mtf[i] = (byte)i;

    for (var i = 0; i < values.Length; ++i) {
      var index = values[i];
      var value = mtf[index];
      values[i] = value;
      if (index == 0)
        continue;

      mtf[..index].CopyTo(mtf[1..]);
      mtf[0] = value;
    }
  }

  private static int _ReadShortCode(BrunsliBitReader reader, sbyte[] tree) {
    var position = 0;
    int delta = 1;
    while (delta > 0) {
      position += delta + (int)reader.Read(1);
      delta = tree[position];
    }

    return -delta;
  }

  /// <summary>Reads one ANS histogram of 10-bit precision into <paramref name="counts"/>.</summary>
  private static bool _ReadHistogram(int[] counts, BrunsliBitReader reader) {
    const int space = BrunsliAnsDecoder.TableSize;
    Array.Clear(counts);
    if (reader.ReadBit()) {
      var symbolCount = (int)reader.Read(1) + 1;
      // Bits enough for the largest symbol, 17.
      const int maxBits = 5;
      Span<int> symbols = stackalloc int[2];
      for (var i = 0; i < symbolCount; ++i)
        symbols[i] = (int)(reader.Read(maxBits) % (uint)counts.Length);

      if (symbolCount == 1)
        counts[symbols[0]] = space;
      else {
        if (symbols[0] == symbols[1])
          return false;

        var value = (int)reader.Read(BrunsliAnsDecoder.LogTableSize);
        counts[symbols[0]] = value;
        counts[symbols[1]] = space - value;
      }

      return reader.IsHealthy;
    }

    var length = _ReadShortCode(reader, _HistogramLengthTree);
    Span<int> logCounts = stackalloc int[BrunsliContext.CoefficientAlphabetSize];
    var omitted = 0;
    for (var i = 0; i < length; ++i) {
      logCounts[i] = _ReadShortCode(reader, _LogCountTree);
      if (logCounts[i] > logCounts[omitted])
        omitted = i;
    }

    var total = 0;
    for (var i = 0; i < length; ++i) {
      var code = logCounts[i];
      if (i == omitted || code == 0)
        continue;

      if (code == 1)
        counts[i] = 1;
      else {
        var bitCount = code >> 1;
        counts[i] = (1 << (code - 1)) + ((int)reader.Read(bitCount) << (code - 1 - bitCount));
      }

      total += counts[i];
    }

    if (total >= space)
      return false;

    counts[omitted] = space - total;
    return reader.IsHealthy;
  }

  #endregion

  #region Coefficients

  /// <summary>Allocates the coefficient planes once, refusing more blocks than the DC section can code.</summary>
  private void _PrepareCoefficients(int end) {
    if (this._isStorageAllocated)
      return;

    var blocks = 0L;
    foreach (var meta in this._meta)
      blocks += (long)meta.WidthInBlocks * meta.HeightInBlocks;

    if (blocks > (end - this._position + 16L) * _MAX_BLOCKS_PER_DC_BYTE)
      throw BrunsliError.Invalid($"{blocks} blocks cannot be coded in {end - this._position} bytes");

    for (var i = 0; i < this._meta.Length; ++i) {
      var meta = this._meta[i];
      var component = this._jpeg.Components[i];
      var count = meta.WidthInBlocks * meta.HeightInBlocks;
      component.Coefficients = meta.Coefficients = new short[count * 64];
      meta.BlockState = new byte[count];
      this._jpeg.QuantTables[component.QuantIndex].Values.CopyTo(meta.Quant, 0);
    }

    this._isStorageAllocated = true;
  }

  private BrunsliWordSource _OpenWordSource(int end) {
    if (((end - this._position) & 1) != 0)
      throw BrunsliError.Invalid("coefficient section of odd length");

    return new(this._data, this._position, end - this._position);
  }

  private void _CloseWordSource(BrunsliWordSource input, in BrunsliAnsDecoder ans, in BrunsliBitSource bits) {
    if (!ans.CheckSignature() || !bits.Finish() || input.Overrun)
      throw BrunsliError.Invalid("coefficient data is corrupt");

    this._position += input.Position;
  }

  private void _DecodeDc(int end) {
    var input = this._OpenWordSource(end);
    var ans = new BrunsliAnsDecoder();
    var bits = new BrunsliBitSource();
    var arithmetic = new BrunsliArithmeticDecoder();
    ans.Init(input);
    bits.Init(input);
    arithmetic.Init(input);

    var meta = this._meta;
    var states = new BrunsliDcState[meta.Length];
    for (var i = 0; i < meta.Length; ++i)
      states[i] = new(meta[i].WidthInBlocks);

    var mcuRows = meta[0].HeightInBlocks / meta[0].VerticalSampling;
    for (var mcuY = 0; mcuY < mcuRows; ++mcuY)
    for (var i = 0; i < meta.Length; ++i) {
      var c = states[i];
      var m = meta[i];
      var contextMapOffset = i * BrunsliContext.AverageContextCount;
      var stride = m.WidthInBlocks * 64;
      for (var iy = 0; iy < m.VerticalSampling; ++iy) {
        var y = mcuY * m.VerticalSampling + iy;
        for (var x = 0; x < m.WidthInBlocks; ++x) {
          if (input.Overrun)
            throw BrunsliError.Invalid("DC data truncated");

          var emptyContext = BrunsliContext.IsEmptyBlockContext(c.PreviousIsNonEmpty, x);
          var isEmpty = arithmetic.ReadBit(ref c.IsEmptyBlock[emptyContext], input) == 0;
          c.PreviousIsNonEmpty[x + 1] = isEmpty ? 0 : 1;
          m.BlockState[y * m.WidthInBlocks + x] = (byte)(isEmpty ? 1 : 0);

          var absolute = 0;
          var sign = 0;
          if (!isEmpty && arithmetic.ReadBit(ref c.IsZero, input) == 0) {
            var averageContext = BrunsliContext.WeightedAverageContextDc(c.PreviousAbsolute, x);
            var signContext = c.PreviousSign[x + 1] * 3 + c.PreviousSign[x];
            sign = arithmetic.ReadBit(ref c.Sign[signContext], input);
            var code = ans.ReadSymbol(this._entropyCodes[this._contextMap[contextMapOffset + averageContext]], input);
            absolute = _ReadMagnitude(code, ref c.FirstExtraBit[Math.Max(code - BrunsliContext.DirectCodes, 0)], ref arithmetic, ref bits, input);
          }

          c.PreviousAbsolute[x + 2] = absolute;
          c.PreviousSign[x + 1] = absolute != 0 ? sign + 1 : 0;
          var at = y * stride + x * 64;
          m.Coefficients[at] = (short)((1 - 2 * sign) * absolute + BrunsliContext.PredictDc(m.Coefficients, at, x, y, stride));
        }
      }
    }

    this._CloseWordSource(input, ans, bits);
  }

  /// <summary>Turns a magnitude symbol into the magnitude: 1..8 directly, beyond that as extra bits.</summary>
  private static int _ReadMagnitude(int code, ref BrunsliProbability firstExtraBit, ref BrunsliArithmeticDecoder arithmetic, ref BrunsliBitSource bits, BrunsliWordSource input) {
    if (code < BrunsliContext.DirectCodes)
      return code + 1;

    var extraBits = code - BrunsliContext.DirectCodes;
    var value = arithmetic.ReadBit(ref firstExtraBit, input) << extraBits;
    if (extraBits > 0)
      value |= (int)bits.ReadBits(extraBits, input);

    return BrunsliContext.DirectCodes - 1 + (2 << extraBits) + value;
  }

  private void _DecodeAc(int end) {
    var input = this._OpenWordSource(end);
    var ans = new BrunsliAnsDecoder();
    var bits = new BrunsliBitSource();
    var arithmetic = new BrunsliArithmeticDecoder();
    ans.Init(input);
    bits.Init(input);
    arithmetic.Init(input);

    var meta = this._meta;
    var states = new BrunsliAcState[meta.Length];
    for (var i = 0; i < meta.Length; ++i) {
      states[i] = new(meta[i].WidthInBlocks);
      BrunsliContext.ComputeAcPredictMultipliers(meta[i].Quant, states[i].MultiplierRow, states[i].MultiplierColumn);
    }

    foreach (var state in states)
      if (!_DecodeCoefficientOrder(state.Order, ref bits, input) || input.Overrun)
        throw BrunsliError.Invalid("bad coefficient order");

    var contextModes = this._useLegacyContextModel ? 64 : 0;
    var mcuRows = meta[0].HeightInBlocks / meta[0].VerticalSampling;
    for (var mcuY = 0; mcuY < mcuRows; ++mcuY)
    for (var i = 0; i < meta.Length; ++i) {
      var c = states[i];
      var m = meta[i];
      var width = m.WidthInBlocks;
      var stride = width * 64;
      var contextMapOffset = m.ContextOffset * BrunsliContext.AverageContextCount;
      var y = mcuY * m.VerticalSampling;
      var previousRowDelta = (1 - 2 * (y & 1)) * (width + 3) * 64;
      for (var iy = 0; iy < m.VerticalSampling; ++iy, ++y) {
        var previousSign = 64;
        var previousAbsolute = ((y & 1) * (width + 3) + 2) * 64;
        for (var x = 0; x < width; ++x) {
          var at = y * stride + x * 64;
          if (m.BlockState[y * width + x] != 0) {
            c.PreviousSign.AsSpan(previousSign + 1, 63).Clear();
            c.PreviousAbsolute.AsSpan(previousAbsolute + 1, 63).Clear();
            c.PreviousNumNonzeros[x] = 0;
          } else {
            if (input.Overrun)
              throw BrunsliError.Invalid("AC data truncated");

            c.PreviousNumNonzeros[x] = (byte)this._DecodeAcBlock(c, m, x, y, at, previousSign, previousAbsolute, previousRowDelta,
              contextModes, contextMapOffset, ref ans, ref bits, ref arithmetic, input);
          }

          previousSign += 64;
          previousAbsolute += 64;
        }

        previousRowDelta = -previousRowDelta;
      }
    }

    this._CloseWordSource(input, ans, bits);
  }

  private int _DecodeAcBlock(BrunsliAcState c, _ComponentMeta m, int x, int y, int at, int previousSign, int previousAbsolute,
    int previousRowDelta, int contextModes, int contextMapOffset,
    ref BrunsliAnsDecoder ans, ref BrunsliBitSource bits, ref BrunsliArithmeticDecoder arithmetic, BrunsliWordSource input) {
    var coefficients = m.Coefficients;
    var stride = m.WidthInBlocks * 64;
    var nonzeroContext = BrunsliContext.NumNonzerosContext(c.PreviousNumNonzeros, x, y);
    var lastNonzero = _DecodeNumNonzeros(c.NumNonzeros, nonzeroContext * BrunsliContext.NonzeroTreeSize, ref arithmetic, input);
    for (var k = lastNonzero + 1; k < 64; ++k) {
      c.PreviousSign[previousSign + k] = 0;
      c.PreviousAbsolute[previousAbsolute + k] = 0;
    }

    var nonzeros = 0;
    for (var k = lastNonzero; k > 0; --k) {
      var isZero = 0;
      if (k < lastNonzero) {
        var bucket = BrunsliTables.NonzeroBuckets[nonzeros - 1];
        isZero = arithmetic.ReadBit(ref c.IsZero[bucket * 64 + k], input);
      }

      var natural = c.Order[k];
      if (isZero != 0) {
        c.PreviousSign[previousSign + k] = 0;
        c.PreviousAbsolute[previousAbsolute + k] = 0;
        continue;
      }

      var contextType = BrunsliTables.ContextAlgorithm[contextModes + natural];
      var averageContext = 0;
      var signContext = BrunsliContext.MaxAverageContext;
      if ((contextType & 1) != 0 && y > 0) {
        var offset = natural & 7;
        (averageContext, signContext) = BrunsliContext.AcPredictContextRow(coefficients, at - stride + offset, coefficients, at + offset, c.MultiplierColumn, offset * 8);
      } else if ((contextType & 2) != 0 && x > 0) {
        var offset = natural & ~7;
        (averageContext, signContext) = BrunsliContext.AcPredictContextColumn(coefficients, at - 64 + offset, coefficients, at + offset, c.MultiplierRow, offset);
      } else if (contextType == 0) {
        averageContext = BrunsliContext.WeightedAverageContext(c.PreviousAbsolute, previousAbsolute + k, previousRowDelta);
        signContext = c.PreviousSign[previousSign + k] * 3 + c.PreviousSign[previousSign + k - 64];
      }

      var sign = arithmetic.ReadBit(ref c.Sign[signContext * 64 + k], input);
      c.PreviousSign[previousSign + k] = sign + 1;
      var zeroDensityContext = BrunsliContext.ZeroDensityContext(nonzeros, k, m.ContextBits);
      var histogram = this._contextMap[contextMapOffset + zeroDensityContext * BrunsliContext.AverageContextCount + averageContext];
      var code = ans.ReadSymbol(this._entropyCodes[histogram], input);
      var absolute = _ReadMagnitude(code, ref c.FirstExtraBit[k * 10 + Math.Max(code - BrunsliContext.DirectCodes, 0)], ref arithmetic, ref bits, input);
      ++nonzeros;
      coefficients[at + natural] = (short)((1 - 2 * sign) * absolute);
      c.PreviousAbsolute[previousAbsolute + k] = absolute;
    }

    return nonzeros;
  }

  /// <summary>Reads the index of the last non-zero coefficient, six bits down a binary tree of contexts.</summary>
  private static int _DecodeNumNonzeros(BrunsliProbability[] probabilities, int offset, ref BrunsliArithmeticDecoder arithmetic, BrunsliWordSource input) {
    // One-based tree indexing: node n has children 2n and 2n + 1.
    var node = 1;
    for (var b = 0; b < BrunsliContext.NonzeroBits; ++b)
      node = 2 * node + arithmetic.ReadBit(ref probabilities[offset + node - 1], input);

    return node - (1 << BrunsliContext.NonzeroBits);
  }

  /// <summary>Reads the order in which a component's coefficients are coded, as a Lehmer code over zigzag positions.</summary>
  private static bool _DecodeCoefficientOrder(int[] order, ref BrunsliBitSource bits, BrunsliWordSource input) {
    Span<int> lehmer = stackalloc int[64];
    lehmer.Clear();
    for (var i = 0; i < 64; i += 16) {
      if (bits.ReadBits(1, input) == 0)
        continue;

      for (var j = i > 0 ? i : 1; j < i + 16; ++j) {
        var value = 0;
        while (value <= 64) {
          var chunk = (int)bits.ReadBits(3, input);
          value += chunk;
          if (chunk < 7)
            break;
        }

        if (value > 64)
          return false;

        lehmer[j] = value;
      }
    }

    var end = 63;
    while (end >= 1 && lehmer[end] == 0)
      --end;
    if (lehmer[end] == 1)
      return false;

    for (var i = 1; i <= end; ++i) {
      if (lehmer[i] == 0)
        return false;

      --lehmer[i];
    }

    var items = new List<int>(64);
    for (var i = 0; i < 64; ++i)
      items.Add(i);

    for (var i = 0; i < 64; ++i) {
      if (lehmer[i] >= items.Count)
        return false;

      order[i] = BrunsliTables.NaturalOrder[items[lehmer[i]]];
      items.RemoveAt(lehmer[i]);
    }

    return true;
  }

  #endregion
}

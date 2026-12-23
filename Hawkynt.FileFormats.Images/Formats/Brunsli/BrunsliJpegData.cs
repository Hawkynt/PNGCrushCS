using System.Collections.Generic;

namespace FileFormat.Brunsli;

/// <summary>A JPEG file taken apart into everything needed to write it back byte for byte.</summary>
/// <remarks>
/// Besides the coefficients and tables this keeps what a decoder throws away: the order of the
/// marker segments, the bytes between them, the padding bits at the end of each entropy-coded run,
/// where the original encoder reset its end-of-band run and where it wrote a zero run that a
/// tidier encoder would have folded into the end of the block. That is the model Brunsli stores
/// and rebuilds; see google/brunsli <c>jpeg_data.h</c>.
/// </remarks>
internal sealed class BrunsliJpegData {

  /// <summary>Version 1 is the verbatim fallback; bit 1 selects the JPEG XL context layout.</summary>
  public const int FallbackVersion = 1;

  public int Width { get; set; }
  public int Height { get; set; }
  public int Version { get; set; } = 2;
  public int MaxHorizontalSampling { get; set; } = 1;
  public int MaxVerticalSampling { get; set; } = 1;
  public int McuRows { get; set; }
  public int McuColumns { get; set; }
  public int RestartInterval { get; set; }

  /// <summary>Each APPn segment as its marker byte, its two length bytes and its payload.</summary>
  public List<byte[]> AppData { get; } = [];

  /// <summary>Each COM segment as its marker byte, its two length bytes and its payload.</summary>
  public List<byte[]> ComData { get; } = [];

  public List<BrunsliQuantTable> QuantTables { get; } = [];
  public List<BrunsliHuffmanCode> HuffmanCodes { get; } = [];
  public List<BrunsliComponent> Components { get; } = [];
  public List<BrunsliScan> Scans { get; } = [];

  /// <summary>The second byte of every marker in file order; 0xFF stands for bytes found between two markers.</summary>
  public List<byte> MarkerOrder { get; } = [];

  public List<byte[]> InterMarkerData { get; } = [];

  /// <summary>Whatever followed the EOI marker.</summary>
  public byte[] TailData { get; set; } = [];

  /// <summary>The stored file itself, when the stream is the verbatim fallback.</summary>
  public byte[]? OriginalJpeg { get; set; }

  /// <summary>Whether any padding bit was not a one, which is the only case the padding is stored.</summary>
  public bool HasZeroPaddingBit { get; set; }

  public List<byte> PaddingBits { get; } = [];

  /// <summary>Refuses more padding bits than the picture could have produced.</summary>
  public long PaddingBitsLimit => 7L * ((this.Width + 15L) >> 3) * ((this.Height + 15L) >> 3) * this.Components.Count + 256;
}

/// <summary>One DQT table: its 64 values in natural order, its precision bit and destination slot.</summary>
internal sealed class BrunsliQuantTable {
  public int[] Values { get; } = new int[64];
  public int Precision { get; set; }
  public int Index { get; set; }

  /// <summary>Whether this is the last table of its DQT segment.</summary>
  public bool IsLast { get; set; } = true;
}

/// <summary>One DHT table as stored, plus the all-ones sentinel code every table is given.</summary>
internal sealed class BrunsliHuffmanCode {

  /// <summary>Number of codes of each length 1..16 (index 0 unused), counting the sentinel.</summary>
  public int[] Counts { get; } = new int[17];

  /// <summary>The symbols in code order, closed by the sentinel 256.</summary>
  public int[] Values { get; } = new int[257];

  /// <summary>Table class in bit 4 (set for AC) and destination in the low bits, as in the DHT segment.</summary>
  public int SlotId { get; set; }

  /// <summary>Whether this is the last table of its DHT segment.</summary>
  public bool IsLast { get; set; } = true;
}

/// <summary>One frame component and its coefficients, 64 a block in raster order of blocks.</summary>
internal sealed class BrunsliComponent {
  public int Id { get; set; }
  public int HorizontalSampling { get; set; } = 1;
  public int VerticalSampling { get; set; } = 1;

  /// <summary>Index into <see cref="BrunsliJpegData.QuantTables"/> (not the DQT destination slot).</summary>
  public int QuantIndex { get; set; }

  public int WidthInBlocks { get; set; }
  public int HeightInBlocks { get; set; }
  public int BlockCount { get; set; }
  public short[] Coefficients { get; set; } = [];
}

/// <summary>A scan's component and the destinations of its two Huffman tables.</summary>
internal readonly record struct BrunsliScanComponent(int ComponentIndex, int DcTable, int AcTable);

/// <summary>Where an encoder wrote a run of sixteen zeros that the end-of-block code would have covered.</summary>
internal readonly record struct BrunsliExtraZeroRun(int BlockIndex, int Count);

/// <summary>One SOS segment and the irregularities of its entropy-coded data.</summary>
internal sealed class BrunsliScan {
  public int SpectralStart { get; set; }
  public int SpectralEnd { get; set; }
  public int SuccessiveHigh { get; set; }
  public int SuccessiveLow { get; set; }
  public List<BrunsliScanComponent> Components { get; } = [];

  /// <summary>Blocks before which the original encoder flushed its end-of-band run.</summary>
  public List<int> ResetPoints { get; } = [];

  public List<BrunsliExtraZeroRun> ExtraZeroRuns { get; } = [];
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cine;

/// <summary>A Phantom Cine tagged information record, including its original reserved field.</summary>
public readonly record struct CineTaggedBlock(ushort Type, ushort Reserved, ReadOnlyMemory<byte> Data);

/// <summary>Indexed Vision Research Phantom camera images. Packed and compressed packets remain opaque.</summary>
[FormatMimeType("video/x-phantom-cine")]
[FormatDetectionPriority(500)]
public sealed class CineContainer : IVideoContainerReader<CineContainer> {

  internal static readonly CodecTag RawCodec = CodecTag.FromCharacters("CINE");
  internal static readonly CodecTag LeadCodec = CodecTag.FromCharacters("LEAD");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo _stream;
  private readonly int _index;
  private readonly int _indexEnd;
  private readonly int _entrySize;
  private readonly ReadOnlyMemory<byte> _setup;

  private CineContainer(ReadOnlyMemory<byte> data, bool headerOnly) {
    var span = data.Span;
    if (span.Length < 44 || MatchesSignature(span) != true)
      throw new InvalidDataException("Invalid Phantom Cine file header.");

    this.Version = _U16(span, 6);
    this.Compression = _U16(span, 4);
    this.FrameCount = (int)_U32(span, 20);
    this.FirstMovieImage = _I32(span, 8);
    this.TotalImageCount = _U32(span, 12);
    this.FirstImageNumber = _I32(span, 16);
    this.TriggerTime = BinaryPrimitives.ReadUInt64LittleEndian(span[36..]);
    var bitmap = (long)_U32(span, 24);
    var setup = (long)_U32(span, 28);
    var index = (long)_U32(span, 32);
    this._entrySize = this.Version == 0 ? 4 : 8;
    var indexEnd = index + (long)this._entrySize * _U32(span, 20);
    if (this.FrameCount <= 0 || bitmap < _U16(span, 2) || setup < bitmap + 40
        || index < setup + 144 || index > span.Length
        || (!headerOnly && indexEnd > span.Length) || indexEnd > int.MaxValue
        || (headerOnly && index != span.Length))
      throw new InvalidDataException("Phantom Cine header or image index exceeds its enclosing structure.");

    this._data = data;
    this._index = (int)index;
    this._indexEnd = (int)indexEnd;
    var imageHeader = span.Slice((int)bitmap, 40);
    var imageHeaderLength = _U32(imageHeader, 0);
    var width = _I32(imageHeader, 4);
    var height = _I32(imageHeader, 8);
    var bitCount = _U16(imageHeader, 14);
    if (imageHeaderLength < 40 || bitmap + imageHeaderLength > setup
        || width <= 0 || height is 0 or int.MinValue || _U16(imageHeader, 12) != 1 || bitCount == 0)
      throw new InvalidDataException("Invalid Phantom Cine bitmap header.");

    if (_U16(span, (int)setup + 140) != 0x5453)
      throw new InvalidDataException("Phantom Cine SETUP marker is not ST.");
    var setupLength = _U16(span, (int)setup + 142);
    if (setupLength < 144 || setup + setupLength > index)
      throw new InvalidDataException("Phantom Cine SETUP length exceeds its enclosing structure.");
    this._setup = data.Slice((int)setup, setupLength);
    var settings = this._setup.Span;
    var rate = _OptionalU32(settings, 0x300);
    if (rate == 0)
      rate = _U16(settings, 0);
    this.ColorFilterArray = _OptionalU32(settings, 0x328);
    this.ActualBitDepth = _OptionalU32(settings, 0x380);
    this.BitmapCompression = _U32(imageHeader, 16);

    var tags = new List<CineTaggedBlock>();
    for (var at = (int)setup + setupLength; at < this._index;) {
      if (this._index - at < 8)
        throw new InvalidDataException("Truncated Phantom Cine tagged block header.");
      var length = _U32(span, at);
      if (length < 8 || length > this._index - at)
        throw new InvalidDataException("Invalid Phantom Cine tagged block length.");
      tags.Add(new(_U16(span, at + 4), _U16(span, at + 6), data.Slice(at + 8, (int)length - 8)));
      at += (int)length;
    }
    this.TaggedBlocks = tags.AsReadOnly();

    var codec = this.Compression == 1 ? LeadCodec : RawCodec;
    this._stream = new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = codec,
      CodecId = this.Compression == 1 ? "LEAD compressed Cine" : "cine",
      Width = width, Height = Math.Abs(height), BitsPerPixel = bitCount,
      FrameRate = rate == 0 ? Rational.Unknown : new Rational(rate, 1),
      TimeBase = rate == 0 ? Rational.Unknown : new Rational(1, rate),
      DeclaredFrameCount = this.FrameCount,
      CodecPrivateData = _PixelDescription(this.Compression, bitCount, this.BitmapCompression,
        this.ColorFilterArray, this.ActualBitDepth, height < 0 || ((settings.Length >= 0x2FC && _U32(settings, 0x2F8) != 0) ^ (this.BitmapCompression is 0x100 or 0x400))),
      ContainerPrivateData = data[..this._index],
    };
  }

  public ushort Version { get; }
  public ushort Compression { get; }
  public uint BitmapCompression { get; }
  public int FrameCount { get; }
  public int FirstMovieImage { get; }
  public uint TotalImageCount { get; }
  public int FirstImageNumber { get; }
  /// <summary>Raw TIME64 including the status bits in the fraction.</summary>
  public ulong TriggerTime { get; }
  public uint ColorFilterArray { get; }
  public uint ActualBitDepth { get; }
  public IReadOnlyList<CineTaggedBlock> TaggedBlocks { get; }
  /// <summary>Original variable-length camera SETUP, including extension fields.</summary>
  public ReadOnlyMemory<byte> Setup => this._setup;

  public static string PrimaryExtension => ".cine";
  public static string[] FileExtensions => [".cine"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 36 && header[..2].SequenceEqual("CI"u8)
      && _U16(header, 2) >= 44 && _U16(header, 4) <= 2 && _U16(header, 6) <= 1
      && _U32(header, 20) != 0 && _U32(header, 24) >= _U16(header, 2)
      && _U32(header, 28) >= _U16(header, 2) && _U32(header, 32) >= _U16(header, 2) ? true : null;

  public static CineContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray(), false);

  public static CineContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, false);
  }

  public static CineContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  internal static CineContainer ReadHeader(ReadOnlyMemory<byte> header) => new(header, true);

  public static IReadOnlyList<MediaStreamInfo> Streams(CineContainer container) => [container._stream];

  /// <summary>Accesses one frame without walking any preceding packets.</summary>
  public CodedPacket ReadFrame(int frame) {
    this._CheckFrame(frame);
    var span = this._data.Span;
    var entry = this._index + frame * this._entrySize;
    var offset = this._entrySize == 4 ? _U32(span, entry) : BinaryPrimitives.ReadUInt64LittleEndian(span[entry..]);
    if (offset < (ulong)this._indexEnd || offset > (ulong)(span.Length - 8))
      throw new InvalidDataException($"Phantom Cine frame {frame} has an invalid image offset.");
    var start = (int)offset;
    var annotationSize = _U32(span, start);
    if (annotationSize < 8 || annotationSize > span.Length - start)
      throw new InvalidDataException($"Phantom Cine frame {frame} has an invalid annotation length.");
    var payloadAt = start + (int)annotationSize;
    var payloadSize = _U32(span, payloadAt - 4);
    if (payloadSize == 0 || payloadSize > span.Length - payloadAt)
      throw new InvalidDataException($"Phantom Cine frame {frame} has a truncated image payload.");
    return new(0, this._data.Slice(payloadAt, (int)payloadSize), frame, frame,
      Duration: 1, IsKeyFrame: true,
      ContainerPrivateData: this._data.Slice(start + 4, (int)annotationSize - 8));
  }

  public static IEnumerable<CodedPacket> ReadPackets(CineContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    for (var i = 0; i < container.FrameCount; ++i)
      yield return container.ReadFrame(i);
  }

  public static IEnumerable<CodedPacket> ReadPackets(CineContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Returns the stored TIME64 for a saved frame, without discarding its status bits.</summary>
  public ulong? ReadTimestamp(int frame) {
    this._CheckFrame(frame);
    foreach (var tag in this.TaggedBlocks)
      if (tag.Type == 1002 && tag.Data.Length == (long)this.FrameCount * 8)
        return BinaryPrimitives.ReadUInt64LittleEndian(tag.Data.Span[(frame * 8)..]);
    var recorded = (long)this.FirstImageNumber - this.FirstMovieImage + frame;
    foreach (var tag in this.TaggedBlocks)
      if (tag.Type == 1001 && recorded >= 0 && recorded < this.TotalImageCount
          && tag.Data.Length >= (long)this.TotalImageCount * 8)
        return BinaryPrimitives.ReadUInt64LittleEndian(tag.Data.Span[(int)(recorded * 8)..]);
    return null;
  }

  /// <summary>Returns exposure as an unsigned binary fraction of one second.</summary>
  public uint? ReadExposureFraction(int frame) {
    this._CheckFrame(frame);
    foreach (var tag in this.TaggedBlocks)
      if (tag.Type == 1003 && tag.Data.Length == (long)this.FrameCount * 4)
        return _U32(tag.Data.Span, frame * 4);
    var recorded = (long)this.FirstImageNumber - this.FirstMovieImage + frame;
    foreach (var tag in this.TaggedBlocks)
      if (tag.Type == 1001 && recorded >= 0 && recorded < this.TotalImageCount
          && tag.Data.Length == (long)this.TotalImageCount * 12)
        return _U32(tag.Data.Span, (int)((long)this.TotalImageCount * 8 + recorded * 4));
    return null;
  }

  private void _CheckFrame(int frame) {
    if ((uint)frame >= (uint)this.FrameCount)
      throw new ArgumentOutOfRangeException(nameof(frame));
  }

  public static VideoMetadata Metadata(CineContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var settings = container._setup.Span;
    var text = new List<TextMetadataEntry> {
      new("first_image_number", container.FirstImageNumber.ToString(CultureInfo.InvariantCulture)),
      new("cfa", container.ColorFilterArray.ToString(CultureInfo.InvariantCulture)),
      new("real_bpp", container.ActualBitDepth.ToString(CultureInfo.InvariantCulture)),
    };
    if (settings.Length >= 0x338)
      text.Add(new("gamma", _I32(settings, 0x334).ToString(CultureInfo.InvariantCulture)));
    if (settings.Length >= 0x35C) {
      text.Add(new("wbgain[0].r", BitConverter.Int32BitsToSingle(_I32(settings, 0x354)).ToString("R", CultureInfo.InvariantCulture)));
      text.Add(new("wbgain[0].b", BitConverter.Int32BitsToSingle(_I32(settings, 0x358)).ToString("R", CultureInfo.InvariantCulture)));
    }
    var trigger = container.TriggerTime;
    DateTimeOffset? time = trigger == 0 ? null
      : DateTimeOffset.FromUnixTimeSeconds((long)(trigger >> 32))
        .AddTicks((long)((trigger & 0xFFFFFFFCUL) * (ulong)TimeSpan.TicksPerSecond >> 32));
    return new() {
      CreationTime = time,
      Duration = container._stream.TimeBase.Denominator > 0 && container._stream.TimeBase.Numerator > 0
        ? TimeSpan.FromSeconds((double)container.FrameCount * container._stream.TimeBase.Numerator / container._stream.TimeBase.Denominator) : null,
      TextEntries = text,
      Streams = [new(0, MediaStreamKind.Video, container._stream.Codec)],
    };
  }

  /// <summary>Describes new tightly packed mono or Bayer raw frames, in top-down row order.</summary>
  /// <param name="width">Picture width in pixels.</param>
  /// <param name="height">Picture height in pixels.</param>
  /// <param name="depth">Bits per stored sample, 8 or 16.</param>
  /// <param name="framesPerSecond">Recording rate; one frame is one tick of the stream's time base.</param>
  /// <param name="cfa">0 for mono; 3 GBRG, 4 RGGB, 5 GRBG, 6 BGGR.</param>
  public static MediaStreamInfo CreateRawStream(int width, int height, int depth, uint framesPerSecond, uint cfa = 0) {
    if (width <= 0 || height <= 0 || depth is not (8 or 16) || framesPerSecond == 0 || cfa is not (0 or 3 or 4 or 5 or 6))
      throw new ArgumentOutOfRangeException(nameof(depth), "Cine raw streams need positive geometry and rate, 8/16 bits and a recognized CFA.");
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = RawCodec, CodecId = "cine",
      Width = width, Height = height, BitsPerPixel = depth,
      FrameRate = new Rational(framesPerSecond, 1), TimeBase = new Rational(1, framesPerSecond),
      CodecPrivateData = _PixelDescription(cfa == 0 ? (ushort)0 : (ushort)2, (ushort)depth, 0, cfa, (uint)depth, true),
    };
  }

  // Codec configuration is separate from the original container prefix; the latter includes tags.
  internal static byte[] _PixelDescription(ushort compression, ushort depth, uint bitmapCompression, uint cfa, uint actualDepth, bool flipped) {
    var result = new byte[20];
    BinaryPrimitives.WriteUInt16LittleEndian(result, compression);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), depth);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), bitmapCompression);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), cfa);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), actualDepth);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), flipped ? 1u : 0u);
    return result;
  }

  internal static ushort _U16(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(span[offset..]);
  internal static uint _U32(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
  internal static int _I32(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadInt32LittleEndian(span[offset..]);
  private static uint _OptionalU32(ReadOnlySpan<byte> span, int offset) => span.Length >= offset + 4 ? _U32(span, offset) : 0;
}

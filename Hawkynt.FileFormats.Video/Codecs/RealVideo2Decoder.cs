using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.RealVideo;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes RealVideo 2 (RealVideo G2), named <c>RV20</c> or <c>RVTR</c> by RealMedia containers.</summary>
/// <remarks>
/// RealVideo 2 is H.263 with RealNetworks' own slice header in place of H.263's picture and group
/// headers, Annex I advanced intra coding in every intra picture, Annex T modified quantisation, the
/// Annex J loop filter on every picture and, from minor bitstream version 2, H.263 B pictures with
/// MPEG-4 style direct mode. Converted from FFmpeg's <c>rv10.c</c> (RV20 picture header, slice walk,
/// sub-version and size-table handling) and the H.263 macroblock layer it drives, LGPL-2.1-or-later;
/// see <c>Codecs/RealVideo/RV20-SPEC.md</c> and THIRD-PARTY-NOTICE.FFmpeg-RV20.txt.
/// <para/>
/// Pictures are handed out as 8-bit 4:2:0 YUV. A stream of minor version 2 or later may carry B
/// pictures, so each reference picture is held back until the next one arrives, as FFmpeg holds it;
/// <see cref="Flush"/> hands out the last one, which FFmpeg's decoder never returns. How far the
/// output has been checked against FFmpeg, and where it is known to differ, is stated in the spec.
/// </remarks>
public sealed class RealVideo2Decoder : IVideoCodecDecoder<RealVideo2Decoder> {

  private static readonly CodecTag[] _Tags = [
    CodecTag.FromCharacters("RV20"),
    CodecTag.FromCharacters("RVTR"),
  ];

  /// <summary>The most macroblocks a slice header's position field can address.</summary>
  private const int _MAX_MACROBLOCKS = 1 << 14;

  private readonly byte[] _privateData;
  private readonly int _minor;
  private readonly int _sizeChoices;
  private readonly bool _longVectors;
  private readonly bool _lowDelay;
  private readonly int _originalWidth;
  private readonly int _originalHeight;
  private int _width;
  private int _height;

  private Rv20Frame? _past;
  private Rv20Frame? _future;
  private bool _futureShown;

  private long _time;
  private long _lastReferenceTime;
  private ushort _pastToFuture;
  private ushort _pastToCurrent;

  private RealVideo2Decoder(byte[] privateData, int width, int height) {
    this._privateData = privateData;
    var version = BinaryPrimitives.ReadUInt32BigEndian(privateData.AsSpan(4));
    this._minor = (int)((version >> 20) & 0xFF);
    this._sizeChoices = privateData[1] & 7;
    this._longVectors = (privateData[3] & 1) != 0;
    this._lowDelay = this._minor < 2;
    this._originalWidth = this._width = width;
    this._originalHeight = this._height = height;
  }

  /// <summary>The newest reference picture, which an encoder driving this decoder predicts from next.</summary>
  internal Rv20Frame? CurrentReference => this._future;

  public static string CodecName => "RealVideo 2 (RV20/RVTR)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;

    foreach (var tag in _Tags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return false;
  }

  public static RealVideo2Decoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    var privateData = stream.CodecPrivateData.ToArray();
    if (privateData.Length < 8)
      throw new NotSupportedException(
        $"This RealVideo 2 stream carries {privateData.Length} byte(s) of codec private data; the bitstream version "
        + "the decoder needs sits in bytes 4 to 7 of it.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(privateData.AsSpan(4));
    if (version >> 28 != 2)
      throw new NotSupportedException(
        $"This stream is named {stream.Codec} but its private data states bitstream version 0x{version:X8}, whose "
        + "major version is not RealVideo 2's.");

    _RequireSize(stream.Width, stream.Height);
    return new(privateData, stream.Width, stream.Height);
  }

  private static void _RequireSize(int width, int height) {
    if (width <= 0 || height <= 0)
      throw new NotSupportedException(
        $"This RealVideo 2 stream states a picture size of {width}x{height}. The bitstream carries no size of its "
        + "own, so the container's is the only one there is.");

    var macroblocks = (long)((width + 15) >> 4) * ((height + 15) >> 4);
    if (macroblocks > _MAX_MACROBLOCKS)
      throw new NotSupportedException(
        $"A {width}x{height} picture holds {macroblocks} macroblocks; a RealVideo 2 slice header can address at most "
        + $"{_MAX_MACROBLOCKS}.");
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    if (!this._DecodePicture(data, packet.Fragments, out var kind, out var picture))
      return false;

    Rv20Frame? shown;
    if (kind == Rv20PictureKind.Bidirectional) {
      shown = picture;
    } else {
      var held = this._future;
      var heldShown = this._futureShown;
      this._past = this._future;
      this._future = picture;
      if (this._lowDelay) {
        this._futureShown = true;
        shown = picture;
      } else {
        this._futureShown = false;
        shown = held != null && !heldShown ? held : null;
      }
    }

    if (shown == null)
      return false;

    frame = shown.ToImage();
    return true;
  }

  /// <summary>Hands out the reference picture still held back for B pictures that never came.</summary>
  public IEnumerable<RawImage> Flush() {
    if (this._future != null && !this._futureShown) {
      this._futureShown = true;
      yield return this._future.ToImage();
    }
  }

  private bool _DecodePicture(
    ReadOnlySpan<byte> data, IReadOnlyList<int> fragments, out Rv20PictureKind kind, out Rv20Frame picture) {
    kind = default;
    picture = null!;
    Rv20PictureDecoder? decoder = null;

    var slices = this._SliceStarts(data, fragments);
    var count = slices.Count;
    for (var i = 0; i < count; ++i) {
      var (offset, isCut) = slices[i];
      var size = (i + 1 == count ? data.Length : slices[i + 1].Offset) - offset;
      var extended = (i + 2 >= count ? data.Length : slices[i + 2].Offset) - offset;
      var reader = new Rv20BitReader(data.Slice(offset, Math.Max(size, extended)));
      if (!this._ReadHeader(ref reader, data.Length, decoder == null, out var header))
        return false;

      if (decoder == null) {
        if (header.FirstMacroblock != 0)
          throw new InvalidDataException(
            $"The first slice of this RealVideo 2 picture begins at macroblock {header.FirstMacroblock}; the macroblocks "
            + "before it are missing.");

        kind = header.Kind;
        picture = new Rv20Frame(this._width, this._height);
        decoder = this._BeginPicture(header, picture);
      } else if (header.Kind != kind) {
        throw new InvalidDataException(
          $"Slice {i} of a RealVideo 2 picture states a {header.Kind} picture where the first slice stated {kind}.");
      }

      var used = decoder.DecodeSlice(ref reader, size, extended, header.FirstMacroblock, header.Quantiser);
      if (used > 8 * size)
        ++i;

      // Every byte of a cut slice belongs to its macroblocks. What a finished picture leaves over may be
      // parity; else a piece was no rest of this slice but a slice of its own whose header is damaged.
      else if (isCut && reader.Position <= 8 * (size - 1)) {
        var end = offset + (reader.Position + 7) / 8;
        if (decoder.IsComplete && _IsParityFrom(data, fragments, end))
          break;

        throw new InvalidDataException(
          $"Slice {i} of a RealVideo 2 picture ends {offset + size - end} byte(s) before the pieces it was cut into do.");
      }
    }

    if (decoder == null || !decoder.IsComplete)
      throw new InvalidDataException("This RealVideo 2 picture's slices do not cover all of its macroblocks.");

    decoder.Finish();
    return true;
  }

  /// <summary>
  /// Where the slices of a picture begin, and which of them the container cut into several pieces.
  /// </summary>
  /// <remarks>
  /// A container's piece is usually a slice, but RealNetworks' packetiser also cuts a slice that is a few
  /// bytes longer than a packet, and nothing in the container tells the two apart. The header does: a
  /// slice repeats the picture's type, sequence number and size and starts further on than the one
  /// before it. FFmpeg finds out from a macroblock that runs past the piece instead, which fails
  /// when a macroblock ends exactly where the piece does; it then drops the picture.
  /// </remarks>
  private List<(int Offset, bool IsCut)> _SliceStarts(ReadOnlySpan<byte> data, IReadOnlyList<int> fragments) {
    var result = new List<(int Offset, bool IsCut)>(fragments.Count);
    _SliceMark first = default, previous = default;
    for (var i = 0; i < fragments.Count; ++i) {
      var offset = fragments[i];
      if (offset < 0 || offset >= data.Length || (i > 0 && offset <= fragments[i - 1]))
        throw new InvalidDataException(
          $"Slice {i} of a RealVideo 2 picture is said to begin at byte {offset} of {data.Length}.");

      var mark = this._ReadMark(data[offset..]);
      if (i == 0) {
        first = mark;
      } else if (!mark.IsPlausible || mark.Kind != first.Kind || mark.Sequence != first.Sequence
                 || mark.SizeChoice != first.SizeChoice || mark.FirstMacroblock <= previous.FirstMacroblock) {
        result[^1] = (result[^1].Offset, true);
        continue;
      }

      previous = mark;
      result.Add((offset, false));
    }

    return result;
  }

  /// <summary>Reads what tells a slice from the rest of one, without touching the decoder's state.</summary>
  private _SliceMark _ReadMark(ReadOnlySpan<byte> data) {
    var reader = new Rv20BitReader(data);
    var kind = Math.Max(1, reader.Read(2));
    var isReserved = reader.ReadBit() != 0;
    var quantiser = reader.Read(5);
    if (this._minor >= 2)
      reader.Skip(1);

    var sequence = reader.Read(this._minor <= 1 ? 8 : 13);
    var choice = this._sizeChoices == 0 ? 0 : reader.Read(this._SizeChoiceBits);
    var (width, height) = this._SizeOf(choice);
    var macroblocks = ((width + 15) >> 4) * ((height + 15) >> 4);
    var first = reader.Read(Rv20Tables.MacroblockAddressBits(macroblocks));
    return new(!isReserved && quantiser != 0 && first < macroblocks && reader.Position <= reader.Length,
      kind, sequence, choice, first);
  }

  /// <summary>
  /// Whether the pieces from the end of the picture on are parity slices, which RealNetworks' encoder
  /// adds against packet loss: the first byte of a slice with the reserved bit set, then the slices of
  /// a group combined by exclusive or. A picture that lacks nothing has no use for them.
  /// </summary>
  private static bool _IsParityFrom(ReadOnlySpan<byte> data, IReadOnlyList<int> fragments, int end) {
    const int reservedBit = 0x20;
    var isFound = false;
    foreach (var offset in fragments) {
      if (offset < end)
        continue;
      if (data[offset] != (data[0] | reservedBit) || (!isFound && offset > end + 1))
        return false;
      isFound = true;
    }

    return isFound;
  }

  private int _SizeChoiceBits => 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)this._sizeChoices);

  /// <summary>The picture size a choice names; nothing for one the size table does not hold.</summary>
  private (int Width, int Height) _SizeOf(int choice)
    => choice == 0 ? (this._originalWidth, this._originalHeight)
      : this._privateData.Length < 8 + 2 * choice ? default
      : (4 * this._privateData[6 + 2 * choice], 4 * this._privateData[7 + 2 * choice]);

  private readonly record struct _SliceMark(
    bool IsPlausible, int Kind, int Sequence, int SizeChoice, int FirstMacroblock);

  private Rv20PictureDecoder _BeginPicture(in Rv20SliceHeader header, Rv20Frame picture) {
    switch (header.Kind) {
      case Rv20PictureKind.Intra:
        return new(picture, header.Kind, null, null, header.NoRounding, this._longVectors, 0, 0);

      case Rv20PictureKind.Predicted:
        if (this._future == null || this._future.Width != this._width || this._future.Height != this._height)
          throw new InvalidDataException(
            "A RealVideo 2 predicted picture arrived with no reference picture of its size to predict from. Decoding "
            + "must begin at an intra picture.");
        return new(picture, header.Kind, this._future, null, header.NoRounding, this._longVectors, 0, 0);

      default:
        // Both references go when a picture changes the size, and only the first slice tells that it does.
        if (this._past == null || this._future == null)
          throw new InvalidDataException(
            "A RealVideo 2 B picture is of another size than the two reference pictures it lies between.");
        return new(picture, header.Kind, this._past, this._future, header.NoRounding, this._longVectors,
          this._pastToFuture, this._pastToCurrent);
    }
  }

  /// <summary>
  /// Reads a slice header: FFmpeg's <c>rv20_decode_picture_header</c>. False means the picture is one
  /// FFmpeg also drops — a B picture before two references, or one whose timing is out of order.
  /// </summary>
  private bool _ReadHeader(ref Rv20BitReader reader, int pictureBytes, bool firstSlice, out Rv20SliceHeader header) {
    header = default;
    var kind = reader.Read(2) switch {
      0 or 1 => Rv20PictureKind.Intra,
      2 => Rv20PictureKind.Predicted,
      _ => Rv20PictureKind.Bidirectional,
    };

    if (kind == Rv20PictureKind.Bidirectional) {
      if (this._lowDelay)
        throw new InvalidDataException(
          $"This RealVideo 2 stream is of minor version {this._minor}, which has no B pictures, yet a slice names one.");
      if (this._past == null)
        return false;
    }

    if (reader.ReadBit() != 0)
      throw new InvalidDataException("The reserved bit of a RealVideo 2 slice header is set.");

    var quantiser = reader.Read(5);
    if (quantiser == 0)
      throw new InvalidDataException("A RealVideo 2 slice header states a quantiser of zero.");

    if (this._minor >= 2)
      reader.Skip(1); // loop filter flag; the filter runs regardless, as in FFmpeg

    long sequence = this._minor <= 1 ? reader.Read(8) << 7 : reader.Read(13) << 2;

    if (this._sizeChoices != 0) {
      var choice = reader.Read(this._SizeChoiceBits);
      var (width, height) = this._SizeOf(choice);
      if (width == 0 && height == 0)
        throw new InvalidDataException(
          $"A RealVideo 2 slice chooses picture size {choice}, which the stream's size table does not hold.");

      if (width != this._width || height != this._height) {
        if (!firstSlice)
          throw new InvalidDataException("A RealVideo 2 picture changes its size between two of its slices.");
        _RequireSize(width, height);
        if (pictureBytes < ((width + 15) >> 4) * ((height + 15) >> 4) / 8)
          throw new InvalidDataException("This RealVideo 2 picture is too short for the size it changes to.");
        this._width = width;
        this._height = height;
        this._past = this._future = null;
      }
    }

    var macroblocks = ((this._width + 15) >> 4) * ((this._height + 15) >> 4);
    if (pictureBytes < macroblocks / 8)
      throw new InvalidDataException(
        $"This RealVideo 2 picture is {pictureBytes} byte(s), fewer than one bit per macroblock of a picture of {macroblocks}.");

    var first = reader.Read(Rv20Tables.MacroblockAddressBits(macroblocks));
    if (first >= macroblocks)
      throw new InvalidDataException(
        $"A RealVideo 2 slice begins at macroblock {first} of a picture of {macroblocks}.");

    sequence |= this._time & ~0x7FFFL;
    if (sequence - this._time > 0x4000)
      sequence -= 0x8000;
    if (sequence - this._time < -0x4000)
      sequence += 0x8000;

    if (sequence != this._time) {
      if (kind != Rv20PictureKind.Bidirectional) {
        this._time = sequence;
        this._pastToFuture = unchecked((ushort)(this._time - this._lastReferenceTime));
        this._lastReferenceTime = this._time;
      } else {
        this._time = sequence;
        this._pastToCurrent = unchecked((ushort)(this._pastToFuture - (this._lastReferenceTime - this._time)));
      }
    }

    if (kind == Rv20PictureKind.Bidirectional) {
      int pp = this._pastToFuture, pb = this._pastToCurrent;
      if (pp <= pb || pp <= pp - pb || pp <= 0)
        return false;
    }

    var noRounding = reader.ReadBit() != 0;
    if (this._minor <= 1 && kind == Rv20PictureKind.Bidirectional)
      reader.Skip(5);

    reader.RequireWithin(reader.Length, "slice header");
    header = new(kind, quantiser, first, noRounding);
    return true;
  }
}

/// <summary>What one RealVideo 2 slice header states.</summary>
internal readonly record struct Rv20SliceHeader(Rv20PictureKind Kind, int Quantiser, int FirstMacroblock, bool NoRounding);

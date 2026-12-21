using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Vas;

namespace FileFormat.Codecs;

/// <summary>Decodes VAS raw four-plane frames (mode 1) and run-length/XOR-delta plane records (mode 0).</summary>
public sealed class VasVideoDecoder : IVideoCodecDecoder<VasVideoDecoder> {

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("VAS ");
  private readonly int _width;
  private readonly int _height;
  private readonly int _planeSize;
  private readonly byte[] _palette;
  private readonly bool _raw;
  private byte[]? _previous;

  private VasVideoDecoder(int width, int height, int planeSize, byte[] palette, bool raw) {
    this._width = width;
    this._height = height;
    this._planeSize = planeSize;
    this._palette = palette;
    this._raw = raw;
  }

  public static string CodecName => "Lords of the Realm VAS";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_CODEC);

  public static VasVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var size = (long)(stream.Width / 4) * stream.Height;
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width % 4 != 0 || size > ushort.MaxValue)
      throw new NotSupportedException("VAS requires four equal VGA planes with 16-bit decoded lengths.");

    if (stream.CodecPrivateData.Length != 768)
      throw new NotSupportedException("VAS requires an embedded or supplied 768-byte .256 palette.");

    var palette = stream.CodecPrivateData.ToArray();
    for (var i = 0; i < palette.Length; ++i) {
      if (palette[i] > 63)
        throw new NotSupportedException("VAS palette is not the supported six-bit VGA RGB subset.");

      palette[i] = ChannelScaling.Expand6(palette[i]);
    }

    // The container's header says how frames are stored; without one, frames are plane records.
    var header = stream.ContainerPrivateData.Span;
    var raw = header.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(header) == 1;
    return new(stream.Width, stream.Height, (int)size, palette, raw);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (this._raw) {
      if (data.Length != this._planeSize * 4)
        throw new InvalidDataException("VAS raw frame does not hold exactly four picture planes.");
      return this._Emit(data.ToArray(), out frame);
    }

    var planes = this._previous is { } previous ? (byte[])previous.Clone() : new byte[this._planeSize * 4];
    var offset = 0;
    for (var plane = 0; plane < 4; ++plane) {
      var record = VasFrameLayout.ReadPlane(data, ref offset);
      if (record.DecodedSize != this._planeSize)
        throw new InvalidDataException("VAS plane decoded length disagrees with the picture dimensions.");
      if (record.Method == 1 && this._previous == null)
        throw new InvalidDataException("VAS delta picture has no previous reference plane.");

      VasPlaneRle.Decode(record.Method, data.Slice(record.PayloadOffset, record.CodedSize),
        planes.AsSpan(plane * this._planeSize, this._planeSize), record.Fill1, record.Fill2);
    }

    if (offset != data.Length)
      throw new InvalidDataException("VAS picture has trailing bytes after its four planes.");

    return this._Emit(planes, out frame);
  }

  private bool _Emit(byte[] planes, out RawImage frame) {
    var pixels = new byte[planes.Length];
    for (var p = 0; p < 4; ++p)
      for (var i = 0; i < this._planeSize; ++i)
        pixels[i * 4 + p] = planes[p * this._planeSize + i];

    this._previous = planes;
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }
}

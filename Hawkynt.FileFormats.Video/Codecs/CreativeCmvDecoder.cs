using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.CreativeCmv;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes a JPEG whose vertical slots are successive Creative ZEN video pictures.</summary>
public sealed class CreativeCmvDecoder : IVideoCodecDecoder<CreativeCmvDecoder>, IVideoMultiFrameDecoder {

  private readonly int _width;
  private readonly int _height;
  private readonly int _paddedWidth;
  private readonly int _paddedHeight;
  private readonly int _slots;

  private CreativeCmvDecoder(MediaStreamInfo stream) {
    var config = stream.CodecPrivateData.Span;
    if (config.Length != 9 || stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException("Creative CMV JPEG stack configuration is missing.");
    var alignX = CreativeCmvLayout.ReadUInt24(config);
    var alignY = CreativeCmvLayout.ReadUInt24(config[3..]);
    this._slots = CreativeCmvLayout.ReadUInt24(config[6..]);
    if (alignX == 0 || alignY == 0 || this._slots == 0)
      throw new InvalidDataException("Creative CMV JPEG stack alignment is invalid.");
    this._width = stream.Width;
    this._height = stream.Height;
    var paddedWidth = CreativeCmvLayout.RoundUp(stream.Width, alignX);
    var paddedHeight = CreativeCmvLayout.RoundUp(stream.Height, alignY);
    var stackHeight = paddedHeight * this._slots;
    if (paddedWidth > ushort.MaxValue || stackHeight > ushort.MaxValue || paddedWidth * stackHeight > 16_777_216)
      throw new NotSupportedException("Creative CMV JPEG stack exceeds supported dimensions.");
    this._paddedWidth = (int)paddedWidth;
    this._paddedHeight = (int)paddedHeight;
  }

  public static string CodecName => "Creative ZEN CMV stacked JPEG";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec == CodecTag.FromCharacters("ZCMV");
  public static CreativeCmvDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Duration != 1)
      throw new NotSupportedException("Creative CMV packets containing multiple pictures require DecodePacket.");
    using var pictures = this.DecodePacket(packet).GetEnumerator();
    if (!pictures.MoveNext())
      throw new InvalidDataException("Creative CMV packet contains no pictures.");
    frame = pictures.Current;
    return true;
  }

  public IEnumerable<RawImage> DecodePacket(CodedPacket packet) {
    if (packet.Duration is not > 0 || packet.Duration > this._slots)
      throw new InvalidDataException("Creative CMV packet has an invalid visible frame count.");
    var expectedHeight = this._paddedHeight * this._slots;
    _CheckGeometry(packet.Data.Span, this._paddedWidth, expectedHeight);
    var image = JpegFile.ToRawImage(JpegReader.FromSpan(packet.Data.Span));
    if (image.Width != this._paddedWidth || image.Height != expectedHeight)
      throw new InvalidDataException("Creative CMV JPEG dimensions disagree with the stack configuration.");
    var pixels = image.ToRgb24();
    var stride = this._paddedWidth * 3;
    var visibleStride = this._width * 3;
    for (var slot = 0; slot < packet.Duration.Value; ++slot) {
      var cropped = new byte[visibleStride * this._height];
      for (var y = 0; y < this._height; ++y)
        pixels.AsSpan((slot * this._paddedHeight + y) * stride, visibleStride).CopyTo(cropped.AsSpan(y * visibleStride));
      yield return new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = cropped };
    }
  }

  // Validate the entire marker stream: a later SOF must not override the checked geometry.
  private static void _CheckGeometry(ReadOnlySpan<byte> jpeg, int width, int height) {
    if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
      throw new InvalidDataException("Creative CMV JPEG is missing SOI.");
    var found = false;
    for (var at = 2; at < jpeg.Length;) {
      if (jpeg[at++] != 0xFF)
        continue;
      while (at < jpeg.Length && jpeg[at] == 0xFF)
        ++at;
      if (at >= jpeg.Length)
        break;
      var marker = jpeg[at++];
      if (marker == 0xD9) {
        if (found && at == jpeg.Length)
          return;
        break;
      }
      if (marker is 0 or >= 0xD0 and <= 0xD7)
        continue;
      if (jpeg.Length - at < 2)
        break;
      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[at..]);
      if (length < 2 || length > jpeg.Length - at)
        break;
      if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) {
        if (found || marker is not (0xC0 or 0xC1 or 0xC2) || length < 11
            || jpeg[at + 2] != 8 || BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 3)..]) != height
            || BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 5)..]) != width)
          throw new InvalidDataException("Creative CMV JPEG SOF does not describe the declared stack.");
        var components = jpeg[at + 7];
        if (components is not (1 or 3) || length != 8 + 3 * components)
          throw new InvalidDataException("Creative CMV JPEG has unsupported components.");
        for (var i = 0; i < components; ++i) {
          var sampling = jpeg[at + 9 + 3 * i];
          if ((sampling >> 4) is < 1 or > 4 || (sampling & 15) is < 1 or > 4)
            throw new InvalidDataException("Creative CMV JPEG has invalid sampling factors.");
        }
        found = true;
      }
      at += length;
    }
    throw new InvalidDataException("Creative CMV JPEG has an incomplete marker stream.");
  }
}

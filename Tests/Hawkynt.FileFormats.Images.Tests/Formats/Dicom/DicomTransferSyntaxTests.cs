using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Dicom;

namespace FileFormat.Dicom.Tests;

[TestFixture]
public sealed class DicomTransferSyntaxTests {

  private static DicomFile _Picture(int width, int height, int samples, int bitsAllocated, int bitsStored, int frames = 1, int pixelRepresentation = 0, int seed = 7) {
    var rng = new Random(seed);
    var bytesPerSample = bitsAllocated / 8;
    var data = new byte[width * height * samples * bytesPerSample * frames];
    var mask = (1 << bitsStored) - 1;
    for (var i = 0; i < data.Length / bytesPerSample; ++i) {
      // Smooth content with some noise, so every codec has runs and edges to code.
      var pixel = i / samples;
      var x = pixel % width;
      var y = pixel / width % height;
      var value = ((x * 7 + y * 3 + (i % samples) * 40) * (mask / 64 + 1) + rng.Next(4)) & mask;
      if (bytesPerSample == 1)
        data[i] = (byte)value;
      else
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)value);
    }

    return new DicomFile {
      Width = width,
      Height = height,
      BitsAllocated = bitsAllocated,
      BitsStored = bitsStored,
      SamplesPerPixel = samples,
      PhotometricInterpretation = samples == 3 ? DicomPhotometricInterpretation.Rgb : DicomPhotometricInterpretation.Monochrome2,
      PixelData = data,
      NumberOfFrames = frames,
      PixelRepresentation = pixelRepresentation,
    };
  }

  private static readonly DicomTransferSyntax[] _NativeSyntaxes = [
    DicomTransferSyntax.ExplicitVrLittleEndian,
    DicomTransferSyntax.ImplicitVrLittleEndian,
    DicomTransferSyntax.ExplicitVrBigEndian,
    DicomTransferSyntax.DeflatedExplicitVrLittleEndian,
    DicomTransferSyntax.EncapsulatedUncompressed,
    DicomTransferSyntax.RleLossless,
  ];

  private static readonly DicomTransferSyntax[] _LosslessCodecs = [
    DicomTransferSyntax.RleLossless,
    DicomTransferSyntax.JpegLosslessSv1,
    DicomTransferSyntax.JpegLsLossless,
  ];

  [Test]
  [Category("Unit")]
  public void Uids_RoundTrip() {
    foreach (var syntax in Enum.GetValues<DicomTransferSyntax>())
      Assert.That(DicomTransferSyntaxes.FromUid(DicomTransferSyntaxes.Uid(syntax)), Is.EqualTo(syntax));

    Assert.That(DicomTransferSyntaxes.Uid(DicomTransferSyntax.JpegLosslessSv1), Is.EqualTo("1.2.840.10008.1.2.4.70"));
    Assert.That(DicomTransferSyntaxes.FromUid("1.2.840.10008.1.2.4.100"), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Default_IsExplicitLittleEndian() {
    var bytes = DicomWriter.ToBytes(_Picture(4, 4, 1, 8, 8));
    Assert.That(Encoding.ASCII.GetString(bytes).Contains("1.2.840.10008.1.2.1\0"), Is.True);
    Assert.That(DicomReader.FromBytes(bytes).TransferSyntax, Is.EqualTo(DicomTransferSyntax.ExplicitVrLittleEndian));
  }

  [Test]
  [Category("Integration")]
  public void Native_AllSyntaxes_RoundTrip([ValueSource(nameof(_NativeSyntaxes))] DicomTransferSyntax syntax, [Values(1, 3)] int samples, [Values(8, 16)] int bits) {
    var original = _Picture(9, 5, samples, bits, bits == 16 ? 12 : 8, frames: 3);
    var restored = DicomReader.FromBytes(DicomWriter.ToBytes(original, syntax));

    Assert.Multiple(() => {
      Assert.That(restored.TransferSyntax, Is.EqualTo(syntax));
      Assert.That(restored.NumberOfFrames, Is.EqualTo(3));
      Assert.That(restored.Width, Is.EqualTo(9));
      Assert.That(restored.Height, Is.EqualTo(5));
      Assert.That(restored.PixelData, Is.EqualTo(original.PixelData));
    });
  }

  [Test]
  [Category("Integration")]
  public void LosslessCodecs_RoundTrip([ValueSource(nameof(_LosslessCodecs))] DicomTransferSyntax syntax, [Values(1, 3)] int samples, [Values(8, 12, 16)] int bitsStored) {
    var bits = bitsStored > 8 ? 16 : 8;
    var original = _Picture(17, 11, samples, bits, bitsStored, frames: 2);
    var restored = DicomReader.FromBytes(DicomWriter.ToBytes(original, syntax));

    Assert.Multiple(() => {
      Assert.That(restored.TransferSyntax, Is.EqualTo(syntax));
      Assert.That(restored.NumberOfFrames, Is.EqualTo(2));
      Assert.That(restored.PhotometricInterpretation, Is.EqualTo(original.PhotometricInterpretation));
      Assert.That(restored.PixelData, Is.EqualTo(original.PixelData));
    });
  }

  [Test]
  [Category("Integration")]
  public void Jpeg2000Lossless_RoundTrip([Values(DicomTransferSyntax.Jpeg2000Lossless, DicomTransferSyntax.HtJpeg2000Lossless)] DicomTransferSyntax syntax, [Values(1, 3)] int samples) {
    var original = _Picture(19, 13, samples, 8, 8, frames: 2);
    var restored = DicomReader.FromBytes(DicomWriter.ToBytes(original, syntax));

    Assert.Multiple(() => {
      Assert.That(restored.TransferSyntax, Is.EqualTo(syntax));
      Assert.That(restored.PhotometricInterpretation, Is.EqualTo(original.PhotometricInterpretation));
      Assert.That(restored.PixelData, Is.EqualTo(original.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void SignedSamples_SignExtendFromBitsStored() {
    var file = _Picture(4, 2, 1, 16, 12, pixelRepresentation: 1) with {
      PixelData = [0xFF, 0x0F, 0x00, 0x08, 0xFF, 0x07, 0x00, 0x00, 0xFF, 0xFF, 0x01, 0xF0, 0x00, 0x00, 0x00, 0x00],
    };

    var restored = DicomReader.FromBytes(DicomWriter.ToBytes(file, DicomTransferSyntax.JpegLosslessSv1));
    var samples = DicomFile.GetFrameSamples(restored, 0);

    // The bits above BitsStored are not part of the value, and JPEG drops them.
    Assert.That(samples, Is.EqualTo(new long[] { -1, -2048, 2047, 0, -1, 1, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void Rle_KnownVector_DecodesBytePlanes() {
    // A 4x1 16-bit frame: segment 0 the high bytes as one literal run, segment 1 the low bytes as a replicate run.
    var frame = new byte[64 + 6 + 2];
    BinaryPrimitives.WriteUInt32LittleEndian(frame, 2);
    BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), 64);
    BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), 70);
    frame[64] = 3; // four literals
    frame[65] = 0x01; frame[66] = 0x02; frame[67] = 0x03; frame[68] = 0x04;
    frame[69] = 0; // even-length padding
    frame[70] = unchecked((byte)-3); // the next byte four times
    frame[71] = 0xAB;

    var bytes = _Encapsulated(4, 1, 1, 16, DicomTransferSyntax.RleLossless, [frame], []);
    var file = DicomReader.FromBytes(bytes);

    Assert.That(DicomFile.GetFrameSamples(file, 0), Is.EqualTo(new long[] { 0x01AB, 0x02AB, 0x03AB, 0x04AB }));
  }

  [Test]
  [Category("Unit")]
  public void Encapsulated_FramesWithoutOffsetTable_SplitAtCodestreamStarts() {
    var first = DicomWriter.ToBytes(_Picture(8, 8, 1, 8, 8, seed: 1), DicomTransferSyntax.JpegLosslessSv1);
    var second = DicomWriter.ToBytes(_Picture(8, 8, 1, 8, 8, seed: 2), DicomTransferSyntax.JpegLosslessSv1);
    var a = DicomReader.FromBytes(first);
    var b = DicomReader.FromBytes(second);

    var streamA = _FirstFragment(first);
    var streamB = _FirstFragment(second);

    // Each codestream split over two even-length fragments, no Basic Offset Table.
    var fragments = new[] { streamA[..10], streamA[10..], streamB[..8], streamB[8..] };
    var bytes = _Encapsulated(8, 8, 1, 8, DicomTransferSyntax.JpegLosslessSv1, fragments, [], frames: 2);
    var file = DicomReader.FromBytes(bytes);

    Assert.That(file.PixelData, Is.EqualTo(a.PixelData.Concat(b.PixelData).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void Encapsulated_BasicOffsetTable_GroupsFragments() {
    var original = _Picture(8, 8, 1, 8, 8, frames: 2);
    var single = DicomWriter.ToBytes(original, DicomTransferSyntax.RleLossless);
    var restored = DicomReader.FromBytes(single);
    Assert.That(restored.PixelData, Is.EqualTo(original.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void YbrFull422Native_IsUpsampled() {
    // Two pixels: Y0 Y1 Cb Cr.
    var bytes = _Native(2, 1, 3, 8, "YBR_FULL_422", [100, 200, 128, 128]);
    var file = DicomReader.FromBytes(bytes);

    Assert.Multiple(() => {
      Assert.That(file.PhotometricInterpretation, Is.EqualTo(DicomPhotometricInterpretation.YbrFull));
      Assert.That(file.PixelData, Is.EqualTo(new byte[] { 100, 128, 128, 200, 128, 128 }));
      Assert.That(DicomFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 100, 100, 100, 200, 200, 200 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void PlanarConfiguration1_IsInterleaved() {
    var bytes = _Native(2, 1, 3, 8, "RGB", [1, 2, 3, 4, 5, 6], planar: 1);
    Assert.That(DicomReader.FromBytes(bytes).PixelData, Is.EqualTo(new byte[] { 1, 3, 5, 2, 4, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void Monochrome1_IsInverted() {
    var bytes = _Native(2, 1, 1, 8, "MONOCHROME1", [0, 255]);
    Assert.That(DicomFile.ToRawImage(DicomReader.FromBytes(bytes)).PixelData, Is.EqualTo(new byte[] { 255, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void OneBitPixels_UnpackLeastSignificantBitFirst() {
    var bytes = _Native(8, 1, 1, 1, "MONOCHROME2", [0b0000_0101, 0]);
    var file = DicomReader.FromBytes(bytes);
    Assert.That(DicomFile.GetFrameSamples(file, 0), Is.EqualTo(new long[] { 1, 0, 1, 0, 0, 0, 0, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void Palette_RoundTrip_StaysIndexed() {
    var palette = new byte[] { 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255 };
    var image = new RawImage { Width = 4, Height = 1, Format = PixelFormat.Indexed8, PixelData = [0, 1, 2, 3], Palette = palette, PaletteCount = 4 };
    var restored = DicomReader.FromBytes(DicomWriter.ToBytes(DicomFile.FromRawImage(image)));
    var raw = DicomFile.ToRawImage(restored);

    Assert.Multiple(() => {
      Assert.That(restored.PhotometricInterpretation, Is.EqualTo(DicomPhotometricInterpretation.PaletteColor));
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(raw.Palette, Is.EqualTo(palette));
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0, 1, 2, 3 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void SegmentedPalette_Expands() {
    // Discrete [0, 10], then linear to 50 over 4 entries, then indirect copy of the first segment.
    ushort[] segments = [0, 2, 0, 10, 1, 4, 50, 2, 1, 0, 0];
    var bytes = _Native(1, 1, 1, 8, "PALETTE COLOR", [0, 0], segmented: segments);
    var file = DicomReader.FromBytes(bytes);
    Assert.That(file.RedPalette, Is.EqualTo(new ushort[] { 0, 10, 20, 30, 40, 50, 0, 10 }));
  }

  [Test]
  [Category("Unit")]
  public void Gray16_RawImage_RoundTrip_KeepsByteOrder() {
    var image = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Gray16, PixelData = [0x12, 0x34, 0xAB, 0xCD] };
    var file = DicomFile.FromRawImage(image);
    Assert.That(file.PixelData, Is.EqualTo(new byte[] { 0x34, 0x12, 0xCD, 0xAB }));
    Assert.That(DicomFile.ToRawImage(DicomReader.FromBytes(DicomWriter.ToBytes(file))).PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ImplicitVr_WithUndefinedLengthSequence_IsParsed() {
    var original = _Picture(3, 2, 1, 8, 8);
    var bytes = DicomWriter.ToBytes(original, DicomTransferSyntax.ImplicitVrLittleEndian);

    // Insert an undefined-length sequence with one undefined-length item before (0028,0002).
    var at = _FindTag(bytes, 0x0028, 0x0002, bigEndian: false);
    var sequence = new byte[] {
      0x08, 0x00, 0x15, 0x11, 0xFF, 0xFF, 0xFF, 0xFF, // (0008,1115) SQ, undefined length
      0xFE, 0xFF, 0x00, 0xE0, 0xFF, 0xFF, 0xFF, 0xFF, // item, undefined length
      0x08, 0x00, 0x50, 0x11, 0x02, 0x00, 0x00, 0x00, 0x31, 0x00, // (0008,1150) "1"
      0xFE, 0xFF, 0x0D, 0xE0, 0x00, 0x00, 0x00, 0x00, // item delimiter
      0xFE, 0xFF, 0xDD, 0xE0, 0x00, 0x00, 0x00, 0x00, // sequence delimiter
    };
    var patched = bytes[..at].Concat(sequence).Concat(bytes[at..]).ToArray();

    Assert.That(DicomReader.FromBytes(patched).PixelData, Is.EqualTo(original.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedTransferSyntax_IsRefusedByName() {
    var bytes = _Header("1.2.840.10008.1.2.4.100").Concat(_ImageModule(2, 2, 1, 8, "MONOCHROME2")).ToArray();
    var error = Assert.Throws<NotSupportedException>(() => DicomReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("MPEG"));
  }

  [Test]
  [Category("Unit")]
  public void LossySyntax_IsNotWritten() {
    Assert.Throws<NotSupportedException>(() => DicomWriter.ToBytes(_Picture(2, 2, 1, 8, 8), DicomTransferSyntax.JpegBaseline));
    Assert.That(DicomWriter.CanWrite(DicomTransferSyntax.Jpeg2000), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void HugeFrameCount_IsRefusedBeforeAllocating() {
    var bytes = DicomWriter.ToBytes(_Picture(64, 64, 1, 8, 8), DicomTransferSyntax.RleLossless);
    var patched = _InsertBefore(bytes, 0x0028, 0x0010, _Element(0x0028, 0x0008, "IS", "99999999"));
    Assert.Throws<InvalidDataException>(() => DicomReader.FromBytes(patched));

    var native = DicomWriter.ToBytes(_Picture(64, 64, 1, 8, 8));
    Assert.Throws<InvalidDataException>(() => DicomReader.FromBytes(_InsertBefore(native, 0x0028, 0x0010, _Element(0x0028, 0x0008, "IS", "99999999"))));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPixelData_IsRefused() {
    var bytes = DicomWriter.ToBytes(_Picture(16, 16, 1, 16, 16));
    Assert.Throws<InvalidDataException>(() => DicomReader.FromBytes(bytes[..^40]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedCompressedFrame_IsRefused() {
    var bytes = DicomWriter.ToBytes(_Picture(16, 16, 3, 8, 8), DicomTransferSyntax.RleLossless);
    Assert.Catch(() => DicomReader.FromBytes(bytes[..^120]));
  }

  [Test]
  [Category("Unit")]
  public void MultiFrame_ImageCount_AndFrames() {
    var original = _Picture(5, 4, 1, 8, 8, frames: 3);
    var file = DicomReader.FromBytes(DicomWriter.ToBytes(original, DicomTransferSyntax.RleLossless));
    Assert.That(DicomFile.ImageCount(file), Is.EqualTo(3));
    Assert.That(DicomFile.ToRawImage(file, 2).PixelData, Is.EqualTo(original.PixelData[40..60]));
    Assert.Throws<ArgumentOutOfRangeException>(() => DicomFile.ToRawImage(file, 3));
  }

  // ---- builders --------------------------------------------------------------------------------

  private static byte[] _FirstFragment(byte[] file) {
    var at = _FindTag(file, 0x7FE0, 0x0010, bigEndian: false) + 12;
    var botLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));
    at += 8 + botLength;
    var length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));
    return file.AsSpan(at + 8, length).ToArray();
  }

  private static int _FindTag(byte[] data, ushort group, ushort element, bool bigEndian) {
    for (var i = 132; i + 4 <= data.Length; ++i) {
      var g = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i));
      var e = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 2)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 2));
      if (g == group && e == element)
        return i;
    }

    throw new InvalidOperationException($"Tag ({group:X4},{element:X4}) not found.");
  }

  private static byte[] _InsertBefore(byte[] file, ushort group, ushort element, byte[] insert) {
    var at = _FindTag(file, group, element, bigEndian: false);
    return file[..at].Concat(insert).Concat(file[at..]).ToArray();
  }

  private static byte[] _Element(ushort group, ushort element, string vr, string text) {
    if ((text.Length & 1) != 0)
      text += " ";

    var result = new byte[8 + text.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(result, group);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), element);
    Encoding.ASCII.GetBytes(vr).CopyTo(result, 4);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), (ushort)text.Length);
    Encoding.ASCII.GetBytes(text).CopyTo(result, 8);
    return result;
  }

  private static byte[] _Header(string syntaxUid) {
    using var ms = new MemoryStream();
    ms.Write(new byte[128]);
    ms.Write("DICM"u8);
    var uid = syntaxUid.Length % 2 == 1 ? syntaxUid + "\0" : syntaxUid;
    ms.Write(_Element(0x0002, 0x0010, "UI", uid));
    return ms.ToArray();
  }

  private static byte[] _Us(ushort group, ushort element, params ushort[] values) {
    var result = new byte[8 + values.Length * 2];
    BinaryPrimitives.WriteUInt16LittleEndian(result, group);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), element);
    result[4] = (byte)'U';
    result[5] = (byte)'S';
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), (ushort)(values.Length * 2));
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8 + i * 2), values[i]);

    return result;
  }

  private static byte[] _Long(ushort group, ushort element, string vr, byte[] value) {
    var result = new byte[12 + value.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(result, group);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), element);
    Encoding.ASCII.GetBytes(vr).CopyTo(result, 4);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)value.Length);
    value.CopyTo(result, 12);
    return result;
  }

  private static byte[] _ImageModule(int width, int height, int samples, int bits, string photometric, int planar = 0, int frames = 1) {
    using var ms = new MemoryStream();
    ms.Write(_Us(0x0028, 0x0002, (ushort)samples));
    ms.Write(_Element(0x0028, 0x0004, "CS", photometric));
    if (samples > 1)
      ms.Write(_Us(0x0028, 0x0006, (ushort)planar));
    if (frames > 1)
      ms.Write(_Element(0x0028, 0x0008, "IS", frames.ToString()));
    ms.Write(_Us(0x0028, 0x0010, (ushort)height));
    ms.Write(_Us(0x0028, 0x0011, (ushort)width));
    ms.Write(_Us(0x0028, 0x0100, (ushort)bits));
    ms.Write(_Us(0x0028, 0x0101, (ushort)bits));
    ms.Write(_Us(0x0028, 0x0102, (ushort)(bits - 1)));
    ms.Write(_Us(0x0028, 0x0103, 0));
    return ms.ToArray();
  }

  private static byte[] _Native(int width, int height, int samples, int bits, string photometric, byte[] pixels, int planar = 0, ushort[]? segmented = null) {
    using var ms = new MemoryStream();
    ms.Write(_Header("1.2.840.10008.1.2.1"));
    ms.Write(_ImageModule(width, height, samples, bits, photometric, planar));
    if (segmented != null) {
      for (var c = 0; c < 3; ++c)
        ms.Write(_Us(0x0028, (ushort)(0x1101 + c), 8, 0, 16));

      var words = new byte[segmented.Length * 2];
      for (var i = 0; i < segmented.Length; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(i * 2), segmented[i]);
      for (var c = 0; c < 3; ++c)
        ms.Write(_Long(0x0028, (ushort)(0x1221 + c), "OW", words));
    }

    ms.Write(_Long(0x7FE0, 0x0010, "OB", pixels.Length % 2 == 1 ? [.. pixels, 0] : pixels));
    return ms.ToArray();
  }

  private static byte[] _Encapsulated(int width, int height, int samples, int bits, DicomTransferSyntax syntax, byte[][] fragments, uint[] table, int frames = 1) {
    using var ms = new MemoryStream();
    ms.Write(_Header(DicomTransferSyntaxes.Uid(syntax)));
    ms.Write(_ImageModule(width, height, samples, bits, samples == 3 ? "RGB" : "MONOCHROME2", frames: frames));
    ms.Write(new byte[] { 0xE0, 0x7F, 0x10, 0x00, (byte)'O', (byte)'B', 0, 0, 0xFF, 0xFF, 0xFF, 0xFF });

    void Item(byte[] data) {
      var padded = data.Length % 2 == 1 ? [.. data, 0] : data;
      ms.Write(new byte[] { 0xFE, 0xFF, 0x00, 0xE0 });
      var length = new byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)padded.Length);
      ms.Write(length);
      ms.Write(padded);
    }

    var tableBytes = new byte[table.Length * 4];
    for (var i = 0; i < table.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(tableBytes.AsSpan(i * 4), table[i]);

    Item(tableBytes);
    foreach (var fragment in fragments)
      Item(fragment);

    ms.Write(new byte[] { 0xFE, 0xFF, 0xDD, 0xE0, 0, 0, 0, 0 });
    return ms.ToArray();
  }
}

using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using FileFormat.ScientificVolume;

namespace FileFormat.Gipl;

/// <summary>Writes GIPL volumes, under gzip where the file says so.</summary>
public static class GiplWriter {

  /// <summary>What ITK writes into the text field when it has nothing to say.</summary>
  private static readonly byte[] _noPatient = Encoding.ASCII.GetBytes("No Patient Information");

  public static byte[] ToBytes(GiplFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var sizes = new[] { file.Width, file.Height, file.Depth, file.Frames };
    foreach (var size in sizes)
      if (size is < 1 or > ushort.MaxValue)
        throw new ArgumentException($"GIPL holds 1 to {ushort.MaxValue} voxels along an axis, not {size}.");

    if (!Enum.IsDefined(file.ImageType))
      throw new ArgumentException($"GIPL image type {(int)file.ImageType} cannot be written.");

    var header = new GiplHeader(file.Width, file.Height, file.Depth, file.Frames, file.ImageType);
    if (file.Voxels.Length != header.VoxelBytes)
      throw new ArgumentException($"A volume of {file.Width}x{file.Height}x{file.Depth}x{file.Frames} voxels of type {file.ImageType} takes {header.VoxelBytes} bytes, and {file.Voxels.Length} were given.");

    var data = new byte[GiplHeader.Size + file.Voxels.Length + file.TrailingData.Length];
    var span = data.AsSpan();
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(span[(i * 2)..], (ushort)sizes[i]);

    BinaryPrimitives.WriteUInt16BigEndian(span[8..], (ushort)file.ImageType);
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteSingleBigEndian(span[(10 + i * 4)..], i < file.Spacing.Length ? file.Spacing[i] : 1);

    var text = file.PatientText.Length == 0 ? _noPatient : file.PatientText;
    text.AsSpan(0, Math.Min(80, text.Length)).CopyTo(span[26..]);
    for (var i = 0; i < 20; ++i)
      BinaryPrimitives.WriteSingleBigEndian(span[(106 + i * 4)..], i < file.Matrix.Length ? file.Matrix[i] : 0);

    data[186] = file.Orientation;
    data[187] = file.Flag2;
    BinaryPrimitives.WriteDoubleBigEndian(span[188..], file.Minimum);
    BinaryPrimitives.WriteDoubleBigEndian(span[196..], file.Maximum);
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteDoubleBigEndian(span[(204 + i * 8)..], i < file.Origin.Length ? file.Origin[i] : 0);

    BinaryPrimitives.WriteSingleBigEndian(span[236..], file.PixelValueOffset);
    BinaryPrimitives.WriteSingleBigEndian(span[240..], file.PixelValueCalibration);
    BinaryPrimitives.WriteSingleBigEndian(span[244..], file.InterSliceGap);
    BinaryPrimitives.WriteSingleBigEndian(span[248..], file.UserDefined);
    BinaryPrimitives.WriteUInt32BigEndian(span[GiplHeader.MagicOffset..], file.Magic is GiplHeader.Magic or GiplHeader.Magic2 ? file.Magic : GiplHeader.Magic);
    file.Voxels.CopyTo(span[GiplHeader.Size..]);
    file.TrailingData.CopyTo(span[(GiplHeader.Size + file.Voxels.Length)..]);

    return file.IsCompressed ? VolumeGzip.Pack(data) : data;
  }
}

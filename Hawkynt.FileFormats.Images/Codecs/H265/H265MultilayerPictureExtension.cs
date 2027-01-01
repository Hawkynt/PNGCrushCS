using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.H265;

/// <summary>
/// How a picture of a lower layer lies over the current one — clause F.7.4.3.3.4. Offsets count chroma units.
/// </summary>
/// <param name="Scaled">Left, top, right and bottom of the area the reference region covers in the current picture.</param>
/// <param name="Region">Left, top, right and bottom of the region used of the picture referred to.</param>
/// <param name="Phase">Luma across and down, chroma across and down in sixteenths, or <c>null</c> for the default.</param>
internal readonly record struct H265ReferenceLocation(
  (int Left, int Top, int Right, int Bottom) Scaled,
  (int Left, int Top, int Right, int Bottom) Region,
  (int LumaX, int LumaY, int ChromaX, int ChromaY)? Phase);

/// <summary><c>pps_multilayer_extension()</c> — ITU-T H.265, clauses F.7.3.2.3.4 and F.7.4.3.3.4.</summary>
internal sealed class H265MultilayerPictureExtension {

  private const int _OFFSET_LIMIT = 1 << 14;

  internal static H265MultilayerPictureExtension None { get; } = new();

  private readonly Dictionary<int, H265ReferenceLocation> _locations = [];

  /// <summary><c>poc_reset_info_present_flag</c>: slice headers say whether the order count starts anew.</summary>
  internal bool HasOrderCountResets { get; private init; }

  /// <summary>The layer whose scaling lists the set borrows, or -1.</summary>
  internal int ScalingListLayer { get; private init; } = -1;

  internal H265ColourMapping? ColourMapping { get; private set; }

  /// <summary>Where pictures of a layer lie; over the whole picture unless the set says otherwise.</summary>
  internal H265ReferenceLocation LocationOf(int layerId) => this._locations.GetValueOrDefault(layerId);

  internal static H265MultilayerPictureExtension Parse(ref H265BitReader reader) {
    var result = new H265MultilayerPictureExtension {
      HasOrderCountResets = reader.ReadFlag(),
      ScalingListLayer = reader.ReadFlag() ? reader.ReadBits(6) : -1,
    };

    var count = reader.ReadUnsignedExpGolomb();
    if (count > 62)
      throw new InvalidDataException($"An H.265 picture parameter set places {count} reference layers; 62 is the most there are.");

    for (var i = 0; i < count; ++i) {
      var layerId = reader.ReadBits(6);
      var scaled = reader.ReadFlag() ? _ReadOffsets(ref reader) : default;
      var region = reader.ReadFlag() ? _ReadOffsets(ref reader) : default;
      (int, int, int, int)? phase = null;
      if (reader.ReadFlag()) {
        var lumaX = reader.ReadUnsignedExpGolomb();
        var lumaY = reader.ReadUnsignedExpGolomb();
        var chromaX = reader.ReadUnsignedExpGolomb();
        var chromaY = reader.ReadUnsignedExpGolomb();
        if (lumaX > 31 || lumaY > 31 || chromaX > 63 || chromaY > 63)
          throw new InvalidDataException("An H.265 picture parameter set shifts a reference layer by more than two samples.");

        phase = (lumaX, lumaY, chromaX - 8, chromaY - 8);
      }

      result._locations[layerId] = new(scaled, region, phase);
    }

    if (reader.ReadFlag())
      result.ColourMapping = H265ColourMapping.Parse(ref reader);

    return result;
  }

  private static (int, int, int, int) _ReadOffsets(ref H265BitReader reader) {
    var left = reader.ReadSignedExpGolomb();
    var top = reader.ReadSignedExpGolomb();
    var right = reader.ReadSignedExpGolomb();
    var bottom = reader.ReadSignedExpGolomb();
    foreach (var value in (int[])[left, top, right, bottom])
      if (value is < -_OFFSET_LIMIT or >= _OFFSET_LIMIT)
        throw new InvalidDataException($"An H.265 picture parameter set moves a reference layer by {value}; clause F.7.4.3.3.4 bounds it at 2^14.");

    return (left, top, right, bottom);
  }
}

namespace FileFormat.ClipStudio;

/// <summary>What a layer is made of.</summary>
public enum ClipStudioLayerKind {
  /// <summary>Something that is not known.</summary>
  Other,
  Raster,
  Vector,
  Text,

  /// <summary>One colour everywhere, or a gradient.</summary>
  Gradient,

  /// <summary>Changes the colours of what is below it.</summary>
  Correction,

  /// <summary>The ground of the canvas.</summary>
  Paper,
  Folder,

  /// <summary>A folder with the frames of a comic page.</summary>
  FrameFolder,

  /// <summary>A picture that was put in and stays as it was, however it is stretched or turned.</summary>
  ImageMaterial,

  /// <summary>Models in space.</summary>
  ThreeDimensional,

  /// <summary>Title, author and page number of a book, which are never drawn.</summary>
  StoryInfo,
}

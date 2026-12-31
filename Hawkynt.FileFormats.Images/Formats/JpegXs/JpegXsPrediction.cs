namespace FileFormat.JpegXs;

/// <summary>How a precinct of a temporally coded picture takes the coefficients of a band, as its header numbers them.</summary>
internal enum JpegXsPrediction {
  /// <summary>As they are.</summary>
  None,
  /// <summary>As they are, coded with the weights for refresh.</summary>
  Refreshed,
  /// <summary>All of them as differences to the picture before.</summary>
  Whole,
  /// <summary>As every group of 32 states for itself.</summary>
  PerGroup,
}

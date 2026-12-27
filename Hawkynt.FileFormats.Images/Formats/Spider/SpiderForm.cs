namespace FileFormat.Spider;

/// <summary>What a SPIDER file holds, as its IFORM word says.</summary>
public enum SpiderForm {

  /// <summary>The Fourier transform of a volume of even width.</summary>
  Fourier3DEven = -22,

  /// <summary>The Fourier transform of a volume of odd width.</summary>
  Fourier3DOdd = -21,

  /// <summary>The Fourier transform of an image of even width.</summary>
  Fourier2DEven = -12,

  /// <summary>The Fourier transform of an image of odd width.</summary>
  Fourier2DOdd = -11,

  /// <summary>A 2-D image.</summary>
  Image = 1,

  /// <summary>A 3-D volume.</summary>
  Volume = 3,
}

/// <summary>How the images of a SPIDER file are kept.</summary>
public enum SpiderLayout {

  /// <summary>One image or volume behind one header.</summary>
  Simple,

  /// <summary>An overall header, then images or volumes each behind a header of its own.</summary>
  Stack,

  /// <summary>A stack with index records between the overall header and the first image.</summary>
  IndexedStack,
}

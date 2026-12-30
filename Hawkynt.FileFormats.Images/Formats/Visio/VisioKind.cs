namespace FileFormat.Visio;

/// <summary>The kinds of files Visio drawings come in.</summary>
public enum VisioKind {

  /// <summary>A package of XML files (<c>.vsdx</c>, <c>.vssx</c>, <c>.vstx</c> and those with macros), Visio 2013 on.</summary>
  Package,

  /// <summary>One XML file (<c>.vdx</c>, <c>.vsx</c>, <c>.vtx</c>), Visio 2003 to 2010.</summary>
  Xml,

  /// <summary>A binary file (<c>.vsd</c>, <c>.vss</c>, <c>.vst</c>), up to Visio 2010. These are read only.</summary>
  Binary
}

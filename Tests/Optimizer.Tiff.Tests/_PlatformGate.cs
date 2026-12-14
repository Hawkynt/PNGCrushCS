// Auto-included assembly attributes — the whole test project is Windows-only.
// NUnit's Platform skips it on other systems at run time; SupportedOSPlatform tells the platform
// analyzer the same thing at compile time, so its System.Drawing.Common (Bitmap/GDI+) calls are not
// reported as reachable everywhere.
[assembly: NUnit.Framework.Platform("Win")]
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

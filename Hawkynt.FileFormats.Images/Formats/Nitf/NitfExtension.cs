using System;

namespace FileFormat.Nitf;

/// <summary>A tagged record extension (TRE): data whose layout is agreed upon by its name.</summary>
/// <param name="Name">The name of up to six characters, such as <c>BLOCKA</c> or <c>RPC00B</c>.</param>
/// <param name="Data">What it holds.</param>
public sealed record NitfExtension(string Name, ReadOnlyMemory<byte> Data);

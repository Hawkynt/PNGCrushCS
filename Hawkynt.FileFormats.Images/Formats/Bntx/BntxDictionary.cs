using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace FileFormat.Bntx;

/// <summary>Builds the Patricia trie of an <c>nn::util</c> resource dictionary (<c>_DIC</c>).</summary>
/// <remarks>
/// A key is read as one big number, its last byte lowest, so bit 0 is the lowest bit of the last
/// character. Each node tests one bit; a child whose bit index is not greater than its parent's
/// closes the search. Node 0 is the root with bit index −1. Converted from BntxLibrary's
/// <c>ResDict</c> (MIT), which Switch Toolbox writes its files with.
/// </remarks>
internal static class BntxDictionary {

  /// <summary>One node as stored: the bit tested, the left and right child indices and the key (empty for the root).</summary>
  internal readonly record struct Entry(int Bit, ushort Left, ushort Right, string Key);

  private sealed class Node {
    public readonly Node[] Children = new Node[2];
    public Node Parent;
    public int Bit;
    public BigInteger Data;
    public string Key = string.Empty;

    public Node(BigInteger data, int bit, Node? parent) {
      this.Data = data;
      this.Bit = bit;
      this.Parent = parent ?? this;
      this.Children[0] = this.Children[1] = this;
    }
  }

  private static int _BitOf(BigInteger value, int bit) => bit < 0 ? 0 : (int)((value >> bit) & 1);

  private static int _Mismatch(BigInteger a, BigInteger b) {
    var difference = a ^ b;
    if (difference.IsZero)
      return -1;

    var bit = 0;
    while (((difference >> bit) & 1).IsZero)
      ++bit;

    return bit;
  }

  private static int _FirstSetBit(BigInteger value) => _Mismatch(value, BigInteger.Zero);

  /// <summary>The nodes for <paramref name="keys"/>, the root first, in insertion order.</summary>
  public static Entry[] Build(IReadOnlyList<string> keys) {
    var root = new Node(BigInteger.Zero, -1, null);
    var nodes = new List<Node> { root };
    foreach (var key in keys) {
      var data = new BigInteger(Encoding.UTF8.GetBytes(key), isUnsigned: true, isBigEndian: true);
      var node = _Insert(root, data);
      node.Key = key;
      nodes.Add(node);
    }

    var index = new Dictionary<Node, int>(ReferenceEqualityComparer.Instance);
    for (var i = 0; i < nodes.Count; ++i)
      index[nodes[i]] = i;

    var result = new Entry[nodes.Count];
    for (var i = 0; i < nodes.Count; ++i)
      result[i] = new(nodes[i].Bit, (ushort)index[nodes[i].Children[0]], (ushort)index[nodes[i].Children[1]], nodes[i].Key);

    return result;
  }

  private static Node _Search(Node root, BigInteger data) {
    if (root.Children[0] == root)
      return root;

    var node = root.Children[0];
    while (true) {
      var previous = node;
      node = node.Children[_BitOf(data, node.Bit)];
      if (node.Bit <= previous.Bit)
        return previous;
    }
  }

  private static Node _Insert(Node root, BigInteger data) {
    var current = _Search(root, data);
    var bit = _Mismatch(current.Data, data);
    if (bit < 0)
      throw new ArgumentException("A dictionary cannot hold the same key twice.");

    while (bit < current.Parent.Bit)
      current = current.Parent;

    Node created;
    if (bit < current.Bit) {
      created = new Node(data, bit, current.Parent);
      created.Children[_BitOf(data, bit) ^ 1] = current;
      current.Parent.Children[_BitOf(data, current.Parent.Bit)] = created;
      current.Parent = created;
    } else if (bit > current.Bit) {
      created = new Node(data, bit, current);
      created.Children[_BitOf(data, bit) ^ 1] = _BitOf(current.Data, bit) == (_BitOf(data, bit) ^ 1) ? current : root;
      current.Children[_BitOf(data, current.Bit)] = created;
    } else {
      var next = current.Children[_BitOf(data, bit)];
      var newBit = next != root ? _Mismatch(next.Data, data) : _FirstSetBit(data);
      created = new Node(data, newBit, current);
      created.Children[_BitOf(data, newBit) ^ 1] = next;
      current.Children[_BitOf(data, bit)] = created;
    }

    return created;
  }
}

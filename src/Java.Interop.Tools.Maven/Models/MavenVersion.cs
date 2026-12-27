using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Java.Interop.Tools.Maven.Extensions;

namespace Java.Interop.Tools.Maven.Models;

// https://maven.apache.org/pom.html#version-order-specification
public class MavenVersion : IComparable, IComparable<MavenVersion>, IEquatable<MavenVersion>
{
	readonly ListItem items;

	public string? Major { get; private set; }
	public string? Minor { get; private set; }
	public string? Patch { get; private set; }
	public string RawVersion { get; private set; }
	public bool IsValid { get; private set; } = true;

	MavenVersion (string rawVersion)
	{
		RawVersion = rawVersion;
		items = ParseItems (rawVersion ?? "");
	}

	public static MavenVersion Parse (string version)
	{
		var mv = new MavenVersion (version);

		if (!version.HasValue ()) {
			mv.IsValid = false;
			return mv;
		}

		var parts = version.Split ('.');
		if (parts.Length > 0)
			mv.Major = parts [0];
		if (parts.Length > 1)
			mv.Minor = parts [1];
		if (parts.Length > 2)
			mv.Patch = parts [2];
		foreach (string part in parts) {
			if (!TryParsePart (part, out _, out _)) {
				mv.IsValid = false;
				break;
			}
		}

		return mv;
	}

	public int CompareTo (object obj)
	{
		return CompareTo (obj as MavenVersion);
	}

	public int CompareTo (MavenVersion? other)
	{
		if (other is null)
			return 1;

		return items.CompareTo (other.items);
	}

	public bool Equals (MavenVersion other)
	{
		return CompareTo (other) == 0;
	}

	abstract class Item
	{
		public abstract bool IsNull { get; }
		public abstract int CompareTo (Item? other);
	}

	sealed class NumberItem : Item
	{
		readonly BigInteger value;

		public NumberItem (BigInteger value) => this.value = value;

		public override bool IsNull => value.IsZero;

		public override int CompareTo (Item? other) => other switch {
			null => value.IsZero ? 0 : 1,
			NumberItem number => value.CompareTo (number.value),
			_ => 1,
		};
	}

	sealed class StringItem : Item
	{
		static readonly string [] Qualifiers = ["alpha", "beta", "milestone", "rc", "snapshot", "", "sp"];
		static readonly string ReleaseQualifier = Array.IndexOf (Qualifiers, "").ToString (CultureInfo.InvariantCulture);

		readonly string comparable;

		public StringItem (string value, bool followedByDigit)
		{
			if (followedByDigit && value.Length == 1) {
				value = value [0] switch {
					'a' => "alpha",
					'b' => "beta",
					'm' => "milestone",
					_ => value,
				};
			}
			value = value switch {
				"ga" or "final" or "release" => "",
				"cr" => "rc",
				_ => value,
			};
			int index = Array.IndexOf (Qualifiers, value);
			comparable = index < 0 ?
				$"{Qualifiers.Length.ToString (CultureInfo.InvariantCulture)}-{value}" :
				index.ToString (CultureInfo.InvariantCulture);
		}

		public override bool IsNull => comparable == ReleaseQualifier;

		public override int CompareTo (Item? other) => other switch {
			null => string.CompareOrdinal (comparable, ReleaseQualifier),
			StringItem str => string.CompareOrdinal (comparable, str.comparable),
			_ => -1,
		};
	}

	sealed class ListItem : Item
	{
		public readonly List<Item> Items = [];

		public override bool IsNull => Items.Count == 0;

		public void Normalize ()
		{
			for (int i = Items.Count - 1; i >= 0; i--) {
				if (Items [i].IsNull) {
					Items.RemoveAt (i);
				} else if (Items [i] is not ListItem) {
					break;
				}
			}
		}

		public override int CompareTo (Item? other)
		{
			switch (other) {
			case null:
				foreach (var item in Items) {
					int result = item.CompareTo (null);
					if (result != 0)
						return result;
				}
				return 0;
			case NumberItem:
				return -1;
			case StringItem:
				return 1;
			case ListItem list:
				int count = Math.Max (Items.Count, list.Items.Count);
				for (int i = 0; i < count; i++) {
					Item? left = i < Items.Count ? Items [i] : null;
					Item? right = i < list.Items.Count ? list.Items [i] : null;
					int result = left is null ? (right is null ? 0 : -right.CompareTo (null)) : left.CompareTo (right);
					if (result != 0)
						return result;
				}
				return 0;
			default:
				throw new InvalidOperationException ($"Unexpected version item '{other.GetType ()}'.");
			}
		}
	}

	// Follows Maven 3.9 ComparableVersion parsing, where '-' and digit/letter transitions open nested lists.
	static ListItem ParseItems (string version)
	{
		version = version.ToLowerInvariant ();
		var items = new ListItem ();
		var list = items;
		var lists = new Stack<ListItem> ();
		lists.Push (list);
		bool isDigit = false;
		int start = 0;
		for (int i = 0; i < version.Length; i++) {
			char c = version [i];
			if (c == '.' || c == '-') {
				list.Items.Add (i == start ? new NumberItem (BigInteger.Zero) : ParseItem (isDigit, version.Substring (start, i - start)));
				start = i + 1;
				if (c == '-')
					list = AddList (list, lists);
			} else if (IsDigit (c)) {
				if (!isDigit && i > start) {
					if (list.Items.Count != 0)
						list = AddList (list, lists);
					list.Items.Add (new StringItem (version.Substring (start, i - start), followedByDigit: true));
					start = i;
					list = AddList (list, lists);
				}
				isDigit = true;
			} else {
				if (isDigit && i > start) {
					list.Items.Add (ParseItem (true, version.Substring (start, i - start)));
					start = i;
					list = AddList (list, lists);
				}
				isDigit = false;
			}
		}
		if (version.Length > start) {
			if (!isDigit && list.Items.Count != 0)
				list = AddList (list, lists);
			list.Items.Add (ParseItem (isDigit, version.Substring (start)));
		}
		while (lists.Count != 0)
			lists.Pop ().Normalize ();
		return items;

		static ListItem AddList (ListItem parent, Stack<ListItem> lists)
		{
			var child = new ListItem ();
			parent.Items.Add (child);
			lists.Push (child);
			return child;
		}

		static Item ParseItem (bool isDigit, string value) => isDigit ?
			new NumberItem (BigInteger.Parse (value, NumberStyles.None, CultureInfo.InvariantCulture)) :
			new StringItem (value, followedByDigit: false);

		static bool IsDigit (char c) => c >= '0' && c <= '9';
	}
	static bool TryParsePart (string part, out BigInteger version, out string? qualifier)
	{
		int separator = part.IndexOf ('-');
		string version_string = separator < 0 ? part : part.Substring (0, separator);
		qualifier = separator < 0 ? null : part.Substring (separator + 1);
		if (!BigInteger.TryParse (version_string, NumberStyles.None, CultureInfo.InvariantCulture, out version))
			return false;
		return qualifier is null || !string.IsNullOrWhiteSpace (qualifier);
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Java.Interop.Tools.Maven.Extensions;

namespace Java.Interop.Tools.Maven.Models;

// https://maven.apache.org/pom.html#version-order-specification
public class MavenVersion : IComparable, IComparable<MavenVersion>, IEquatable<MavenVersion>
{
	readonly List<VersionToken> tokens;

	public string? Major { get; private set; }
	public string? Minor { get; private set; }
	public string? Patch { get; private set; }
	public string RawVersion { get; private set; }
	public bool IsValid { get; private set; } = true;

	MavenVersion (string rawVersion)
	{
		RawVersion = rawVersion;
		tokens = Tokenize (rawVersion ?? "");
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

		int count = Math.Max (tokens.Count, other.tokens.Count);
		for (int i = 0; i < count; i++) {
			VersionToken? left = i < tokens.Count ? tokens [i] : null;
			VersionToken? right = i < other.tokens.Count ? other.tokens [i] : null;
			int comparison = CompareTokens (left, right);
			if (comparison != 0)
				return comparison;
		}
		return 0;
	}

	public bool Equals (MavenVersion other)
	{
		return CompareTo (other) == 0;
	}

	readonly struct VersionToken
	{
		public readonly BigInteger Number;
		public readonly string? Qualifier;
		public readonly bool IsHyphenNumber;
		public readonly bool IsHyphenQualifier;

		public VersionToken (BigInteger number, string? qualifier, bool isHyphenNumber, bool isHyphenQualifier = false)
		{
			Number = number;
			Qualifier = qualifier;
			IsHyphenNumber = isHyphenNumber;
			IsHyphenQualifier = isHyphenQualifier;
		}
	}

	static List<VersionToken> Tokenize (string version)
	{
		var result = new List<VersionToken> ();
		bool hyphen = false;
		for (int i = 0; i < version.Length;) {
			char c = version [i];
			if (c == '.' || c == '-') {
				hyphen = c == '-';
				i++;
				continue;
			}
			bool numeric = c >= '0' && c <= '9';
			int end = i + 1;
			while (end < version.Length &&
				(numeric ? version [end] >= '0' && version [end] <= '9' :
					version [end] != '.' && version [end] != '-' && (version [end] < '0' || version [end] > '9')))
				end++;
			string value = version.Substring (i, end - i);
			if (numeric) {
				BigInteger.TryParse (value, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
				result.Add (new VersionToken (number, null, hyphen || i > 0 && char.IsLetter (version [i - 1])));
			} else {
				bool followedByDigit = end < version.Length && (version [end] >= '0' && version [end] <= '9' ||
					version [end] == '-' && end + 1 < version.Length && version [end + 1] >= '0' && version [end + 1] <= '9');
				bool hyphenQualifier = hyphen || i > 0 && version [i - 1] >= '0' && version [i - 1] <= '9';
				result.Add (new VersionToken (0, NormalizeQualifierName (value, followedByDigit), false, hyphenQualifier));
			}
			hyphen = false;
			i = end;
		}

		for (int i = result.Count - 1; i >= 0; i--) {
			var token = result [i];
			bool isNull = token.Qualifier == "" || token.Qualifier is null && token.Number.IsZero;
			bool followedByHyphenToken = i + 1 < result.Count && (result [i + 1].IsHyphenNumber || result [i + 1].Qualifier is not null && result [i + 1].IsHyphenQualifier);
			if (isNull && (i == result.Count - 1 || result [i + 1].Qualifier is not null || followedByHyphenToken))
				result.RemoveAt (i);
		}
		return result;
	}

	static int CompareTokens (VersionToken? left, VersionToken? right)
	{
		int leftRank = GetTokenRank (left);
		int rightRank = GetTokenRank (right);
		if (leftRank != rightRank)
			return leftRank.CompareTo (rightRank);
		if (left?.Qualifier is string leftQualifier && right?.Qualifier is string rightQualifier) {
			int comparison = string.Compare (leftQualifier, rightQualifier, StringComparison.Ordinal);
			return comparison != 0 || leftQualifier.Length == 0 ? comparison :
				left.Value.IsHyphenQualifier.CompareTo (right.Value.IsHyphenQualifier);
		}
		return left?.Number.CompareTo (right?.Number ?? 0) ?? 0;
	}

	static int GetTokenRank (VersionToken? token)
	{
		if (token is null)
			return GetQualifierRank ("");
		if (token.Value.Qualifier is string qualifier)
			return GetQualifierRank (qualifier);
		return token.Value.IsHyphenNumber ? 8 : 9;
	}

	static string NormalizeQualifierName (string qualifier, bool followedByDigit) => qualifier.ToLowerInvariant () switch {
		"a" when followedByDigit => "alpha",
		"b" when followedByDigit => "beta",
		"m" when followedByDigit => "milestone",
		"cr" => "rc",
		"ga" or "final" or "release" => "",
		_ => qualifier.ToLowerInvariant (),
	};

	static int GetQualifierRank (string qualifier) => qualifier switch {
		"alpha" => 0,
		"beta" => 1,
		"milestone" => 2,
		"rc" => 3,
		"snapshot" => 4,
		"" => 5,
		"sp" => 6,
		_ => 7,
	};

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

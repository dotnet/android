using System;
using System.Globalization;
using System.Numerics;
using Java.Interop.Tools.Maven.Extensions;

namespace Java.Interop.Tools.Maven.Models;

// https://docs.oracle.com/middleware/1212/core/MAVEN/maven_version.htm#MAVEN8855
public class MavenVersion : IComparable, IComparable<MavenVersion>, IEquatable<MavenVersion>
{
	public string? Major { get; private set; }
	public string? Minor { get; private set; }
	public string? Patch { get; private set; }
	public string RawVersion { get; private set; }
	public bool IsValid { get; private set; } = true;

	MavenVersion (string rawVersion) => RawVersion = rawVersion;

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

		// If either instance is nonstandard, Maven does a simple string compare
		if (!IsValid || !other.IsValid)
			return string.Compare (RawVersion, other.RawVersion, StringComparison.Ordinal);

		var left_parts = RawVersion.Split ('.');
		var right_parts = other.RawVersion.Split ('.');
		int count = Math.Max (left_parts.Length, right_parts.Length);
		for (int i = 0; i < count; i++) {
			int comparison = ComparePart (
				i < left_parts.Length ? left_parts [i] : "0",
				i < right_parts.Length ? right_parts [i] : "0");
			if (comparison != 0)
				return comparison;
		}
		return 0;
	}

	public bool Equals (MavenVersion other)
	{
		return CompareTo (other) == 0;
	}

	static int ComparePart (string a, string b)
	{
		if (a == b)
			return 0;

		TryParsePart (a, out var a_version, out var a_qualifier);
		TryParsePart (b, out var b_version, out var b_qualifier);
		int version_comparison = a_version.CompareTo (b_version);
		return version_comparison != 0 ? version_comparison : CompareQualifiers (a_qualifier ?? "", b_qualifier ?? "");
	}

	static int CompareQualifiers (string left, string right)
	{
		if (left.Length == 0 || right.Length == 0)
			return GetQualifierRank (GetQualifierName (left)).CompareTo (GetQualifierRank (GetQualifierName (right)));

		int left_index = 0;
		int right_index = 0;
		while (true) {
			while (left_index < left.Length && !char.IsLetterOrDigit (left [left_index]))
				left_index++;
			while (right_index < right.Length && !char.IsLetterOrDigit (right [right_index]))
				right_index++;
			if (left_index == left.Length || right_index == right.Length)
				break;
			bool left_numeric = char.IsDigit (left [left_index]);
			bool right_numeric = char.IsDigit (right [right_index]);
			int left_end = left_index + 1;
			int right_end = right_index + 1;
			while (left_end < left.Length && char.IsLetterOrDigit (left [left_end]) && char.IsDigit (left [left_end]) == left_numeric)
				left_end++;
			while (right_end < right.Length && char.IsLetterOrDigit (right [right_end]) && char.IsDigit (right [right_end]) == right_numeric)
				right_end++;
			string left_token = left.Substring (left_index, left_end - left_index);
			string right_token = right.Substring (right_index, right_end - right_index);
			int comparison;
			if (left_numeric && right_numeric) {
				BigInteger.TryParse (left_token, NumberStyles.None, CultureInfo.InvariantCulture, out var left_number);
				BigInteger.TryParse (right_token, NumberStyles.None, CultureInfo.InvariantCulture, out var right_number);
				comparison = left_number.CompareTo (right_number);
			} else if (left_numeric != right_numeric) {
				comparison = left_numeric ? 1 : -1;
			} else {
				comparison = CompareQualifierNames (left_token, right_token);
			}
			if (comparison != 0)
				return comparison;
			left_index = left_end;
			right_index = right_end;
		}
		bool left_has_tokens = HasRemainingQualifierToken (left, left_index);
		bool right_has_tokens = HasRemainingQualifierToken (right, right_index);
		return left_has_tokens.CompareTo (right_has_tokens);
	}

	static bool HasRemainingQualifierToken (string value, int start)
	{
		for (int i = start; i < value.Length; i++) {
			if (char.IsLetterOrDigit (value [i]))
				return true;
		}
		return false;
	}

	static int CompareQualifierNames (string left, string right)
	{
		left = NormalizeQualifierName (left);
		right = NormalizeQualifierName (right);
		int left_rank = GetQualifierRank (left);
		int right_rank = GetQualifierRank (right);
		return left_rank != right_rank
			? left_rank.CompareTo (right_rank)
			: string.Compare (left, right, StringComparison.OrdinalIgnoreCase);
	}

	static string NormalizeQualifierName (string qualifier) => qualifier.ToLowerInvariant () switch {
		"a" => "alpha",
		"b" => "beta",
		"m" => "milestone",
		"cr" => "rc",
		"ga" or "final" or "release" => "",
		_ => qualifier.ToLowerInvariant (),
	};

	static string GetQualifierName (string qualifier)
	{
		int length = 0;
		while (length < qualifier.Length && char.IsLetter (qualifier [length]))
			length++;
		return length == 0 ? qualifier : qualifier.Substring (0, length);
	}

	static int GetQualifierRank (string qualifier) => NormalizeQualifierName (qualifier) switch {
		"alpha" or "a" => 0,
		"beta" or "b" => 1,
		"milestone" or "m" => 2,
		"rc" or "cr" => 3,
		"snapshot" => 4,
		"" => 6,
		"sp" => 7,
		_ => 5,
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

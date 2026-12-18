using System;
using System.Globalization;
using System.Linq;
using Java.Interop.Tools.Maven.Models;

namespace Java.Interop.Tools.Maven_Tests;

[TestClass]
public class MavenVersionTests
{
	[TestMethod]
	public void ParseTest ()
	{
		TestParse ("", null, null, null, false);
		TestParse ("1", "1", null, null, true);
		TestParse ("1.2", "1", "2", null, true);
		TestParse ("1.2.3", "1", "2", "3", true);

		TestParse ("1-BETA", "1-BETA", null, null, true);
		TestParse ("1-ALPHA.2-BETA", "1-ALPHA", "2-BETA", null, true);
		TestParse ("1-ALPHA.2-BETA.3-GAMMA", "1-ALPHA", "2-BETA", "3-GAMMA", true);

		TestParse ("1-ALPHA-RC3.2.3", "1-ALPHA-RC3", "2", "3", true);

		TestParse ("1.2.3.4", "1", "2", "3", true);

		// Versions must be numeric
		TestParse ("A.B.C", "A", "B", "C", false);
		TestParse ("A-B.2.3", "A-B", "2", "3", false);
	}

	[TestMethod]
	public void SortTest ()
	{
		// Normal versions
		TestSort ("1,2", "1", "2");
		TestSort ("1,2", "2", "1");
		TestSort ("1.1,1.2", "1.2", "1.1");
		TestSort ("1.1.1,1.1.2", "1.1.2", "1.1.1");

		// Qualifiers are always "before" "release" versions when version numbers are equal
		TestSort ("1.2-beta-2,1.2", "1.2", "1.2-beta-2");
		TestSort ("1-beta-2,1", "1", "1-beta-2");
		TestSort ("1.1.1-beta-2,1.1.1", "1.1.1", "1.1.1-beta-2");

		// Qualifiers don't matter if the versions don't match
		TestSort ("1-RC,2", "1-RC", "2");
		TestSort ("1,2-RC", "1", "2-RC");

		// Qualifiers are sorted with simple string sort
		TestSort ("1.2-alpha-6,1.2-beta-2", "1.2-alpha-6", "1.2-beta-2");

		TestSort ("1.0.1.0,1.0.9.3,1.0.10.1,1.0.10.2", "1.0.9.3", "1.0.10.1", "1.0.1.0", "1.0.10.2");
		TestSort ("1.0-beta2,1.0-beta10", "1.0-beta10", "1.0-beta2");
		TestSort ("1.0-beta-SNAPSHOT,1.0-beta,1.0,1.0-sp,1.0-1", "1.0-1", "1.0-sp", "1.0", "1.0-beta", "1.0-beta-SNAPSHOT");
	}

	[TestMethod]
	public void ReleaseQualifierAliasesCompareEqual ()
	{
		var release = MavenVersion.Parse ("1.0");
		var ga = MavenVersion.Parse ("1.0-ga");
		var final = MavenVersion.Parse ("1.0-final");

		Assert.AreEqual (0, release.CompareTo (ga));
		Assert.AreEqual (0, release.CompareTo (final));
		Assert.AreEqual (0, ga.CompareTo (final));
	}

	[TestMethod]
	public void ReleaseAliasNumericSuffixRemainsSignificant ()
	{
		var release = MavenVersion.Parse ("1.0");
		var final = MavenVersion.Parse ("1.0-final");
		var final1 = MavenVersion.Parse ("1.0-final1");
		var numeric = MavenVersion.Parse ("1.0-1");

		Assert.AreEqual (0, release.CompareTo (final));
		Assert.IsLessThan (0, release.CompareTo (final1));
		Assert.IsLessThan (0, final.CompareTo (final1));
		Assert.IsLessThan (0, release.CompareTo (numeric));
	}

	[TestMethod]
	public void MixedQualifiersRemainTransitive ()
	{
		var beta2 = MavenVersion.Parse ("1.0-beta2");
		var beta10 = MavenVersion.Parse ("1.0-beta10");
		var beta11DotFoo = MavenVersion.Parse ("1.0-beta11.foo");

		Assert.IsLessThan (0, beta2.CompareTo (beta10));
		Assert.IsLessThan (0, beta10.CompareTo (beta11DotFoo));
		Assert.IsLessThan (0, beta2.CompareTo (beta11DotFoo));
		Assert.IsGreaterThan (0, beta11DotFoo.CompareTo (beta2));
	}

	[TestMethod]
	public void DotSeparatedQualifiersPreserveNumericOrdering ()
	{
		var older = MavenVersion.Parse ("4.1.99.Final");
		var middle = MavenVersion.Parse ("4.1.100");
		var newer = MavenVersion.Parse ("4.1.118.Final");

		Assert.IsLessThan (0, older.CompareTo (middle));
		Assert.IsLessThan (0, middle.CompareTo (newer));
		Assert.IsLessThan (0, older.CompareTo (newer));
		Assert.AreEqual (0, newer.CompareTo (MavenVersion.Parse ("4.1.118")));
		Assert.IsLessThan (0, MavenVersion.Parse ("4.1.118.Final1").CompareTo (MavenVersion.Parse ("4.1.118.Final2")));
	}

	[TestMethod]
	public void PunctuationIsNotDroppedFromQualifiers ()
	{
		var plus = MavenVersion.Parse ("1.0+1");
		var dot = MavenVersion.Parse ("1.0.1");

		Assert.IsLessThan (0, plus.CompareTo (dot));
		Assert.IsGreaterThan (0, dot.CompareTo (plus));
	}

	// Vectors from Maven 3.9 ComparableVersionTest.
	[TestMethod]
	[DataRow ("1-alpha2snapshot,1-alpha2,1-alpha-123,1-beta-2,1-beta123,1-m2,1-m11,1-rc,1-cr2,1-rc123,1-SNAPSHOT,1,1-sp,1-sp2,1-sp123,1-abc,1-def,1-pom-1,1-1-snapshot,1-1,1-2,1-123")]
	[DataRow ("2.0,2.0.a,2-1,2.0.2,2.0.123,2.1.0,2.1-a,2.1b,2.1-c,2.1-1,2.1.0.1,2.2,2.123,11.a2,11.a11,11.b2,11.b11,11.m2,11.m11,11,11.a,11b,11c,11m")]
	[DataRow ("1.0.0-1,1.0-2,1.0.1")]
	[DataRow ("1.0+1,1.0+.1,1.0.1")]
	[DataRow ("6.1.0rc3,6.1.0,6.1H.5-beta")]
	[DataRow ("1-0.alpha,1-0.beta,1")]
	public void MatchesMavenOrder (string versions)
	{
		var parsed = versions.Split (',').Select (MavenVersion.Parse).ToArray ();
		for (int i = 0; i < parsed.Length; i++) {
			for (int j = i + 1; j < parsed.Length; j++) {
				Assert.IsLessThan (0, parsed [i].CompareTo (parsed [j]), $"{parsed [i].RawVersion} < {parsed [j].RawVersion}");
				Assert.IsGreaterThan (0, parsed [j].CompareTo (parsed [i]), $"{parsed [j].RawVersion} > {parsed [i].RawVersion}");
			}
		}
	}

	[TestMethod]
	[DataRow ("1", "1.0.0")]
	[DataRow ("1", "1.0-0")]
	[DataRow ("1a", "1.0.0-a")]
	[DataRow ("1a1", "1-alpha-1")]
	[DataRow ("1m3", "1MILESTONE3")]
	[DataRow ("1cr", "1rc")]
	[DataRow ("1.0alpha1", "1.0-a1")]
	[DataRow ("1.0.rc2", "1.0-rc2")]
	[DataRow ("1.0.SNAPSHOT", "1.0-SNAPSHOT")]
	[DataRow ("2-abc", "2.0.0.abc")]
	[DataRow ("1..2", "1.0.2")]
	[DataRow ("000000000000000000001", "1")]
	public void MatchesMavenEquality (string left, string right)
	{
		Assert.AreEqual (0, MavenVersion.Parse (left).CompareTo (MavenVersion.Parse (right)));
		Assert.AreEqual (0, MavenVersion.Parse (right).CompareTo (MavenVersion.Parse (left)));
	}

	[TestMethod]
	public void DotNumericComponentsPrecedeHyphenNumericComponents ()
	{
		var dot = MavenVersion.Parse ("1.0.1");
		var hyphen = MavenVersion.Parse ("1.0-1");

		Assert.IsGreaterThan (0, dot.CompareTo (hyphen));
		Assert.IsGreaterThan (0, dot.CompareTo (MavenVersion.Parse ("1.0-2")));
		Assert.IsLessThan (0, hyphen.CompareTo (dot));
	}

	[TestMethod]
	public void TrailingQualifiersAndReleaseAliases ()
	{
		TestSort ("1.0-beta-snapshot,1.0-beta,1.0,1.0-sp,1.0-custom",
			"1.0-custom", "1.0", "1.0-beta", "1.0-sp", "1.0-beta-snapshot");
		Assert.IsGreaterThan (0, MavenVersion.Parse ("1.0-custom").CompareTo (MavenVersion.Parse ("1.0-sp")));
		Assert.AreEqual (0, MavenVersion.Parse ("1.0.0-release").CompareTo (MavenVersion.Parse ("1-ga")));
		Assert.AreEqual (0, MavenVersion.Parse ("1.0-beta2").CompareTo (MavenVersion.Parse ("1.0-beta-2")));
		Assert.IsLessThan (0, MavenVersion.Parse ("1.0-cr1").CompareTo (MavenVersion.Parse ("1.0-snapshot")));
	}

	[TestMethod]
	public void ComparisonIsAntisymmetricAndTransitive ()
	{
		string [] versions = [
			"1", "1.0", "1.0.0-release", "1.0-ga1", "1.0-alpha", "1.0-a1",
			"1.0-beta2", "1.0-beta10", "1.0-beta11.foo", "1.0-beta-snapshot",
			"1.0-rc1", "1.0-snapshot", "1.0-sp", "1.0-custom",
			"1.0-1", "1.0-2", "1.0.1", "1.0.2", "2",
			"4.1.99.Final", "4.1.100", "4.1.118.Final", "4.1.118.Final1",
			"1.0+1", "1.0alpha1", "1.0-a1", "1.0.0-1"
		];
		var parsed = versions.Select (MavenVersion.Parse).ToArray ();
		for (int i = 0; i < parsed.Length; i++) {
			for (int j = 0; j < parsed.Length; j++) {
				int comparison = Math.Sign (parsed [i].CompareTo (parsed [j]));
				Assert.AreEqual (-comparison, Math.Sign (parsed [j].CompareTo (parsed [i])), $"{versions [i]} vs {versions [j]}");
				for (int k = 0; k < parsed.Length; k++) {
					if (comparison <= 0 && parsed [j].CompareTo (parsed [k]) <= 0)
						Assert.IsTrue (parsed [i].CompareTo (parsed [k]) <= 0, $"{versions [i]} <= {versions [j]} <= {versions [k]}");
				}
			}
		}
	}

	[TestMethod]
	public void QualifierComparisonsAreCultureIndependent ()
	{
		var culture = CultureInfo.CurrentCulture;
		try {
			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo ("tr-TR");
			Assert.AreEqual (0, MavenVersion.Parse ("1.0-RC").CompareTo (MavenVersion.Parse ("1.0-rc")));
			Assert.AreEqual (0, MavenVersion.Parse ("1.0.0.1-I").CompareTo (MavenVersion.Parse ("1.0.0.1-i")));
			Assert.IsLessThan (0, MavenVersion.Parse ("1.0-a").CompareTo (MavenVersion.Parse ("1.0-I")));
		} finally {
			CultureInfo.CurrentCulture = culture;
		}
	}

	static void TestParse (string input, string? major, string? minor, string? patch, bool isValid)
	{
		var v = MavenVersion.Parse (input);

		Assert.AreEqual (major, v.Major);
		Assert.AreEqual (minor, v.Minor);
		Assert.AreEqual (patch, v.Patch);
		Assert.AreEqual (isValid, v.IsValid);
	}

	static void TestSort (string expected, params string [] values)
	{
		var sorted = values.Select (v => MavenVersion.Parse (v)).Order ();
		var formatted = string.Join (',', sorted.Select (v => v.RawVersion));

		Assert.AreEqual (expected, formatted);
	}
}

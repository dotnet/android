#nullable enable

using Java.Interop.Tools.Generator;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.Interop.Tools.Generator_Tests;

[TestClass]
public class UtilityExtensionsTests
{
	[TestMethod]
	[DataRow ("abc", "x", "y", "abc")]
	[DataRow ("before Foo after", "foo", "bar", "before bar after")]
	[DataRow ("Foofoo", "foo", "bar", "barbar")]
	[DataRow ("foo foo tail", "foo", "bar", "bar bar tail")]
	[DataRow ("prefix FOO middle foo suffix", "foo", "", "prefix  middle  suffix")]
	public void ReplaceOrdinalIgnoreCase (string source, string oldValue, string newValue, string expected)
	{
		Assert.AreEqual (expected, source.ReplaceOrdinalIgnoreCase (oldValue, newValue));
	}
}

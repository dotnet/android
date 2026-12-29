// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.Tests;

[TestClass]
public class LineWriterTests
{
	[TestMethod]
	public void ReportsLinesAcrossWritesAndCopiesTextUnchanged ()
	{
		var lines = new List<string> ();
		using var copy = new StringWriter ();
		var writer = new LineWriter (lines.Add, copy);

		writer.Write ("one\r\r\ntw");
		writer.Write ("o\r\n\nlast");
		Assert.AreSequenceEqual (new [] { "one", "two", "" }, lines);

		writer.Complete ();
		Assert.AreSequenceEqual (new [] { "one", "two", "", "last" }, lines);
		Assert.AreEqual ("one\r\r\ntwo\r\n\nlast", copy.ToString ());
	}

	[TestMethod]
	public void DropsLinesAfterCancellation ()
	{
		var lines = new List<string> ();
		using var cts = new CancellationTokenSource ();
		var writer = new LineWriter (line => {
			lines.Add (line);
			cts.Cancel ();
		}, cancellationToken: cts.Token);

		writer.Write ("one\ntwo\nthree");
		writer.Complete ();

		Assert.AreSequenceEqual (new [] { "one" }, lines);
	}
}

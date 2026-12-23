// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Xamarin.Android.Tools;

/// <summary>
/// Splits the text written to it into lines and reports each completed line to a callback,
/// optionally copying the text unchanged to another writer. Lines completed after cancellation
/// is requested are not reported. Used to stream process output.
/// </summary>
internal sealed class LineWriter : TextWriter
{
	readonly Action<string> onLine;
	readonly TextWriter? copy;
	readonly CancellationToken cancellationToken;
	readonly StringBuilder line = new StringBuilder ();

	public LineWriter (Action<string> onLine, TextWriter? copy = null, CancellationToken cancellationToken = default)
	{
		this.onLine = onLine;
		this.copy = copy;
		this.cancellationToken = cancellationToken;
	}

	public override Encoding Encoding => Encoding.UTF8;

	public override void Write (char value) => Write (new [] { value }, 0, 1);

	public override void Write (char [] buffer, int index, int count)
	{
		copy?.Write (buffer, index, count);
		for (int i = index; i < index + count; i++) {
			if (buffer [i] == '\n')
				EmitLine ();
			else
				line.Append (buffer [i]);
		}
	}

	/// <summary>Reports the last line when the text does not end with a newline.</summary>
	public void Complete ()
	{
		if (line.Length > 0)
			EmitLine ();
	}

	void EmitLine ()
	{
		// adb on Windows turns each "\n" into "\r\n", so a device that already ends lines with "\r\n" (one without shell
		// protocol v2) arrives as "\r\r\n".
		while (line.Length > 0 && line [line.Length - 1] == '\r')
			line.Length--;
		var text = line.ToString ();
		line.Clear ();
		if (!cancellationToken.IsCancellationRequested)
			onLine (text);
	}
}

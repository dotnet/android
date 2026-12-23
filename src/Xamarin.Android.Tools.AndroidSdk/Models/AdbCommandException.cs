// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;

namespace Xamarin.Android.Tools;

/// <summary>
/// Thrown when an adb command exits with a non-zero exit code.
/// </summary>
/// <remarks>
/// Failing to start adb throws <see cref="System.ComponentModel.Win32Exception"/> and
/// cancelling a command throws <see cref="OperationCanceledException"/>; neither is reported
/// as an <see cref="AdbCommandException"/>.
/// </remarks>
public sealed class AdbCommandException : InvalidOperationException
{
	/// <summary>
	/// Creates an exception describing a failed adb command.
	/// </summary>
	/// <param name="command">
	/// The adb command as the message names it, e.g. <c>adb -s emulator-5554 reverse tcp:5000 tcp:5000</c>. Some commands
	/// are named without all of their arguments.
	/// </param>
	/// <param name="exitCode">The non-zero exit code of the adb process.</param>
	/// <param name="stdOut">The text adb wrote to standard output, if it was captured.</param>
	/// <param name="stdErr">The text adb wrote to standard error, if it was captured.</param>
	public AdbCommandException (string command, int exitCode, string stdOut, string stdErr)
		: base (ProcessUtils.FormatFailureMessage (exitCode, command, stdErr, stdOut))
	{
		Command = command;
		ExitCode = exitCode;
		StdOut = stdOut;
		StdErr = stdErr;
	}

	/// <summary>The adb command that failed, as the message names it. It can leave out some arguments.</summary>
	public string Command { get; }

	/// <summary>The non-zero exit code of the adb process.</summary>
	public int ExitCode { get; }

	/// <summary>The text adb wrote to standard output. Empty when the command did not capture it.</summary>
	public string StdOut { get; }

	/// <summary>The text adb wrote to standard error. Empty when the command did not capture it.</summary>
	public string StdErr { get; }
}

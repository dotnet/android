// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Xamarin.Android.Tools;

/// <summary>
/// Runs a Windows process that has no redirected streams and inherits none of this process's handles.
/// <c>Process.Start</c> lets the child inherit every inheritable handle of this process, so a background process the
/// child starts, such as the adb server, keeps those handles open for as long as it runs.
/// </summary>
static class IsolatedProcess
{
	const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
	const uint CREATE_NO_WINDOW = 0x08000000;

	/// <summary>
	/// Runs the process described by <paramref name="psi"/> (file name, working directory and environment, plus
	/// <paramref name="environmentVariables"/>; its stream settings are ignored) and returns its exit code. The arguments
	/// come from <c>ArgumentList</c> on .NET and from <c>Arguments</c> on .NET Standard, as
	/// <see cref="ProcessUtils.CreateProcessStartInfo"/> sets them. Cancelling kills the process.
	/// </summary>
	public static async Task<int> RunAsync (ProcessStartInfo psi, IDictionary<string, string>? environmentVariables, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested ();

		if (environmentVariables != null) {
			foreach (var pair in environmentVariables)
				psi.EnvironmentVariables [pair.Key] = pair.Value;
		}

		using var process = Start (psi);
		using (cancellationToken.Register (() => _ = TerminateProcess (process.SafeWaitHandle, 1))) {
			await Task.Run (() => process.WaitOne ()).ConfigureAwait (false);
		}
		// Terminating the process ends the wait normally.
		cancellationToken.ThrowIfCancellationRequested ();

		if (!GetExitCodeProcess (process.SafeWaitHandle, out var exitCode))
			throw new Win32Exception (Marshal.GetLastWin32Error ());
		return unchecked ((int) exitCode);
	}

	// A handle that is signaled when the process exits. Disposing it closes the process handle.
	sealed class ProcessWaitHandle : WaitHandle
	{
		public ProcessWaitHandle (IntPtr processHandle)
		{
			SafeWaitHandle = new SafeWaitHandle (processHandle, ownsHandle: true);
		}
	}

	static ProcessWaitHandle Start (ProcessStartInfo psi)
	{
#if NET5_0_OR_GREATER
		var commandLine = ProcessUtils.JoinArguments (new [] { psi.FileName }.Concat (psi.ArgumentList).ToArray ());
#else
		var commandLine = $"{ProcessUtils.JoinArguments (psi.FileName)} {psi.Arguments}";
#endif
		var startupInfo = new StartupInfo { cb = Marshal.SizeOf<StartupInfo> () };
		// SAFETY: The command line is a writable buffer, the environment is a double-NUL-terminated block of UTF-16
		// strings passed with CREATE_UNICODE_ENVIRONMENT, both attribute pointers are null, and the startup info is zero
		// apart from its size.
		if (!unsafe (CreateProcessW (
				null,
				new StringBuilder (commandLine),
				IntPtr.Zero,
				IntPtr.Zero,
				bInheritHandles: false,
				CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW,
				CreateEnvironmentBlock (psi.EnvironmentVariables),
				string.IsNullOrEmpty (psi.WorkingDirectory) ? null : psi.WorkingDirectory,
				ref startupInfo,
				out var processInformation)))
			throw new Win32Exception (Marshal.GetLastWin32Error ());

		// The handle of the primary thread is not needed.
		new SafeWaitHandle (processInformation.hThread, ownsHandle: true).Dispose ();
		return new ProcessWaitHandle (processInformation.hProcess);
	}

	// "name=value" strings sorted by name, each ending in NUL, and a final NUL.
	static string CreateEnvironmentBlock (StringDictionary variables)
	{
		var block = new StringBuilder ();
		foreach (var variable in variables.Cast<DictionaryEntry> ().OrderBy (entry => (string) entry.Key, StringComparer.OrdinalIgnoreCase))
			block.Append ((string) variable.Key).Append ('=').Append ((string?) variable.Value).Append ('\0');
		return block.Append ('\0').ToString ();
	}

	/// <safety>
	/// lpCommandLine must be a writable buffer. lpEnvironment must be null, or a block of UTF-16 strings that ends with two
	/// NUL characters, passed with CREATE_UNICODE_ENVIRONMENT. lpProcessAttributes and lpThreadAttributes must be null or
	/// reference valid SECURITY_ATTRIBUTES. lpStartupInfo.cb must be its size, and its pointer and handle fields must be
	/// zero or valid.
	/// </safety>
	[DllImport ("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	static unsafe extern bool CreateProcessW (
		string? lpApplicationName,
		StringBuilder lpCommandLine,
		IntPtr lpProcessAttributes,
		IntPtr lpThreadAttributes,
		bool bInheritHandles,
		uint dwCreationFlags,
		string? lpEnvironment,
		string? lpCurrentDirectory,
		ref StartupInfo lpStartupInfo,
		out ProcessInformation lpProcessInformation);

	[DllImport ("kernel32.dll", SetLastError = true)]
	static safe extern bool TerminateProcess (SafeWaitHandle hProcess, uint uExitCode);

	[DllImport ("kernel32.dll", SetLastError = true)]
	static safe extern bool GetExitCodeProcess (SafeWaitHandle hProcess, out uint lpExitCode);

	// Most fields are never assigned in managed code: they stay zero, or the native code fills them in.
#pragma warning disable CS0649
	[StructLayout (LayoutKind.Sequential)]
	struct StartupInfo
	{
		public int cb;
		public IntPtr lpReserved;
		public IntPtr lpDesktop;
		public IntPtr lpTitle;
		public int dwX;
		public int dwY;
		public int dwXSize;
		public int dwYSize;
		public int dwXCountChars;
		public int dwYCountChars;
		public int dwFillAttribute;
		public int dwFlags;
		public short wShowWindow;
		public short cbReserved2;
		public IntPtr lpReserved2;
		public IntPtr hStdInput;
		public IntPtr hStdOutput;
		public IntPtr hStdError;
	}

	[StructLayout (LayoutKind.Sequential)]
	struct ProcessInformation
	{
		public IntPtr hProcess;
		public IntPtr hThread;
		public int dwProcessId;
		public int dwThreadId;
	}
#pragma warning restore CS0649
}

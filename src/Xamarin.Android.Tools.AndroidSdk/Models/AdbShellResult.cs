// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Xamarin.Android.Tools;

/// <summary>
/// The outcome of <see cref="AdbRunner.RunShellAsync"/>: the exit code and the complete output text.
/// </summary>
/// <param name="ExitCode">
/// The exit code of the adb process. On Android 7 and later it is the exit code of the device command, but adb also
/// exits with 1 when it cannot reach the device and describes the problem in <paramref name="StdErr"/>.
/// Devices older than Android 7 do not report the exit code of the command, so it is 0 unless adb itself fails.
/// </param>
/// <param name="StdOut">Everything written to standard output, as adb printed it.</param>
/// <param name="StdErr">
/// Everything written to standard error, as adb printed it. Devices older than Android 7 merge the
/// error output of the command into <paramref name="StdOut"/>.
/// </param>
public record AdbShellResult (int ExitCode, string StdOut, string StdErr);

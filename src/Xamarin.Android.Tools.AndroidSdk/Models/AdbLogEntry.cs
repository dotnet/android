// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;

namespace Xamarin.Android.Tools;

/// <summary>
/// One line of <c>adb logcat -v threadtime</c> output.
/// </summary>
/// <param name="Date">
/// The device-local time of the entry, or <c>null</c> when it is not a valid date. The log format has no year, so the
/// latest year that does not put the entry more than two days after the current time on this machine is assumed;
/// the two days allow for a device in another time zone.
/// </param>
/// <param name="Pid">The ID of the process that wrote the entry.</param>
/// <param name="Tid">The ID of the thread that wrote the entry.</param>
/// <param name="Priority">The priority of the entry.</param>
/// <param name="Tag">The tag of the entry, without the padding logcat adds.</param>
/// <param name="Message">The message of the entry.</param>
/// <param name="Raw">The complete line as logcat printed it.</param>
public record AdbLogEntry (DateTime? Date, int Pid, int Tid, AdbLogPriority Priority, string Tag, string Message, string Raw);

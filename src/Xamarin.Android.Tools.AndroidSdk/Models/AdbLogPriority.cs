// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Xamarin.Android.Tools;

/// <summary>
/// The priority of a logcat entry, from least to most severe.
/// </summary>
public enum AdbLogPriority
{
	Verbose,
	Debug,
	Info,
	Warning,
	Error,
	Fatal,
}

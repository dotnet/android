// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;

namespace Xamarin.Android.Tools;

/// <summary>
/// Options for <see cref="AdbRunner.StreamLogcatAsync"/> and <see cref="AdbRunner.GetLogcatAsync"/>.
/// </summary>
public record AdbLogcatOptions
{
	/// <summary>
	/// logcat filter specs such as <c>MyTag:I</c> or <c>*:S</c>. Without any, logcat shows every entry.
	/// </summary>
	public IReadOnlyList<string> FilterSpecs { get; init; } = [];

	/// <summary>
	/// When set, start with only this many of the most recent entries (<c>logcat -T</c>) instead of the whole log buffer.
	/// They are counted before <see cref="FilterSpecs"/> are applied, and the minimum is 1, so there is no way to skip
	/// the existing entries completely.
	/// </summary>
	public int? TailLines { get; init; }
}

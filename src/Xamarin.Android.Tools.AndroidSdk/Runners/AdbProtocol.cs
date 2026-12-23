// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Xamarin.Android.Tools;

/// <summary>
/// Protocol types supported by adb port forwarding and reverse port forwarding.
/// </summary>
public enum AdbProtocol
{
	/// <summary>
	/// TCP socket spec, e.g. "tcp:5000".
	/// </summary>
	Tcp,

	/// <summary>
	/// JDWP socket spec of a debuggable device process, e.g. "jdwp:1234" where <see cref="AdbPortSpec.Port"/> is the
	/// process ID. Only valid as the remote side of <see cref="AdbRunner.ForwardPortAsync"/>.
	/// </summary>
	Jdwp,
}

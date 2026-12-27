#nullable enable

using System;

namespace Xamarin.Android.Tasks;

enum SigningPasswordKind
{
	Literal,
	EnvironmentVariable,
	File,
}

/// <summary>
/// Parses $(AndroidSigningKeyPass) and $(AndroidSigningStorePass) values.
/// Only a leading `env:`, `file:`, or `pass:` prefix has meaning; the rest of the value is not changed.
/// </summary>
static class SigningPassword
{
	public static (SigningPasswordKind Kind, string Value) Parse (string value)
	{
		if (value.StartsWith ("env:", StringComparison.Ordinal))
			return (SigningPasswordKind.EnvironmentVariable, value.Substring ("env:".Length));
		if (value.StartsWith ("file:", StringComparison.Ordinal))
			return (SigningPasswordKind.File, value.Substring ("file:".Length));
		if (value.StartsWith ("pass:", StringComparison.Ordinal))
			return (SigningPasswordKind.Literal, value.Substring ("pass:".Length));
		return (SigningPasswordKind.Literal, value);
	}
}

#nullable enable

#pragma warning disable CS0618 // These tests intentionally exercise the obsolete AndroidMessageHandler.

using System;
using System.Reflection;
using Xamarin.Android.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.NetTests {
	// Important: We expect the Negotiate authentication feature to be enabled in all of these tests because we set $(AndroidUseNegotiateAuthentication)=true
	// in the Mono.Android.NET-Tests.csproj file.
	[TestClass]
	[TestCategory ("NTLM")] // TODO: https://github.com/dotnet/android/issues/10069
	public sealed class AndroidMessageHandlerNegotiateAuthenticationTests
	{
		// Negotiate authentication is available for Android since .NET 7
		public static bool ShouldBeAvailable => Environment.Version.Major >= 7;

		[TestMethod]
		public void NegotiateAuthenticationIsEnabled ()
		{
			const string propertyName = "NegotiateAuthenticationIsEnabled";
			var property = typeof (AndroidMessageHandler).GetProperty (propertyName, BindingFlags.NonPublic | BindingFlags.Static);

			if (!ShouldBeAvailable) {
				Assert.IsNull (property, $"The {nameof (AndroidMessageHandler)}.{propertyName} property exists in the Monodroid build");
				return;
			}

			Assert.IsNotNull (property, $"The {nameof (AndroidMessageHandler)}.{propertyName} property is missing in the .NET build");
			Assert.IsTrue (property!.GetValue (null) as bool? ?? false, "Negotiate authentication is not enabled");
		}
	}
}

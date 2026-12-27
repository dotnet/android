using System;
using System.Net;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Android.App;
using Android.Content;
using Android.Util;
using Android.Views;
using Java.Net;
using Java.Security;
using Javax.Net.Ssl;

namespace Android.Runtime {

	public static partial class AndroidEnvironment {

		public const string AndroidLogAppName = "Mono.Android";

		static IX509TrustManager? sslTrustManager;
		static KeyStore? certStore;
		static readonly Lock lock_ = new ();
		static readonly ConditionalWeakTable<Exception, object> exceptionsRequiringJniPropagation = new ();
		static readonly object exceptionRequiringJniPropagation = new ();

		static void SetupTrustManager ()
		{
			if (sslTrustManager != null)
				return;

			lock (lock_) {
				TrustManagerFactory factory = TrustManagerFactory.GetInstance (TrustManagerFactory.DefaultAlgorithm)!;
				factory.Init ((KeyStore?) null);
				foreach (ITrustManager tm in factory.GetTrustManagers ()!) {
					try {
						sslTrustManager = tm.JavaCast<IX509TrustManager>();
					}
					catch {
						// ignore
					}
					if (sslTrustManager != null)
						break;
				}
			}
		}

		static void SetupCertStore ()
		{
			if (certStore != null)
				return;

			lock (lock_) {
				try {
					certStore = KeyStore.GetInstance ("AndroidCAStore")!;
					certStore.Load (null);
				} catch {
					// ignore
					certStore = null;
				}
			}
		}

		[LibraryImport ("libc")]
		[UnmanagedCallConv (CallConvs = new[] { typeof (CallConvCdecl) })]
		private static safe partial void exit (int status);

		public static void FailFast (string? message)
		{
			Logger.Log (LogLevel.Fatal, AndroidLogAppName, message);
			exit (-1);
		}

		public static event EventHandler<RaiseThrowableEventArgs>? UnhandledExceptionRaiser;

		internal static void MarkExceptionForJniPropagation (Exception exception)
			=> exceptionsRequiringJniPropagation.AddOrUpdate (exception, exceptionRequiringJniPropagation);

		internal static bool RequiresJniPropagation (Exception exception)
			=> exceptionsRequiringJniPropagation.TryGetValue (exception, out _);

		public static void RaiseThrowable (Java.Lang.Throwable throwable)
		{
			unsafe {
				// SAFETY: the managed Throwable owns its live JNI throwable reference and existing KeepAlive retains it through the throw operation.
				ArgumentNullException.ThrowIfNull (throwable);
				JNIEnv.Throw (throwable.Handle);
				GC.KeepAlive (throwable);
			}
		}

		internal static void UnhandledException (Exception e)
		{
			if (TryRaiseUnhandledException (e))
				return;

			RaiseThrowable (Java.Lang.Throwable.FromException (e));
		}

		// Returns true if the exception was handled by a subscriber.
		internal static bool TryRaiseUnhandledException (Exception e)
		{
			var raisers          = UnhandledExceptionRaiser;
			if (raisers != null) {
				foreach (EventHandler<RaiseThrowableEventArgs> handler in raisers.GetInvocationList ()) {
					// A subscriber that throws cannot mark the exception handled.
					var info    = new RaiseThrowableEventArgs (e);
					try {
						handler (null, info);
					} catch (Exception handlerError) {
						Logger.Log (LogLevel.Error, "DOTNET", $"UnhandledExceptionRaiser subscriber threw: {handlerError}");
						continue;
					}
					if (info.Handled)
						return true;
				}
			}
			return false;
		}

		// This is invoked by
		// System.dll!System.AndroidPlatform.TrustEvaluateSsl()
		// DO NOT REMOVE
		//
		// Exception audit:
		//
		//  Verdict
		//     No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//     This method is called by System.AndroidPlatform.TrustEvaluateSsl which is, eventually, called by
		//     System/Mono.Net.Security/SystemCertificateValidator(). All exceptions are caught and handled
		//     by the caller.
		//
		static bool TrustEvaluateSsl (List <byte[]> certsRawData)
		{
			SetupTrustManager ();

			if (sslTrustManager == null) {
				return false;
			}

			var factory     = GetX509CertificateFactory ();
			var nativeCerts = new Java.Security.Cert.X509Certificate [certsRawData.Count];
			for (int i = 0; i < nativeCerts.Length; ++i) {
				// wha? api.xml doesn't contain:  http://developer.android.com/reference/javax/security/cert/X509Certificate.html#getInstance(byte[])
				// nativeCerts [i] = Java.Security.Cert.X509Certificate.GetInstance (certs [i].RawData);
				nativeCerts [i] = ConvertCertificate (factory, certsRawData [i]);
			}
			try {
				sslTrustManager.CheckServerTrusted (nativeCerts, TrustManagerFactory.DefaultAlgorithm);
				return true;
			}
			catch (Exception) {
				// ignore
			}
			try {
				// Trying to use the collection as a chain failed; see https://bugzilla.xamarin.com/show_bug.cgi?id=6501
				// Try just using the leaf certificate
				sslTrustManager.CheckServerTrusted (new[]{ nativeCerts [0] }, TrustManagerFactory.DefaultAlgorithm);
				return true;
			}
			catch (Exception) {
				return false;
			}
		}

		// This is invoked by
		// System.dll!!System.AndroidPlatform.CertStoreLookup()
		// DO NOT REMOVE
		//
		// Exception audit:
		//
		//  Verdict
		//     No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//     This method is called by System.AndroidPlatform.CertStoreLookup which is, eventually, called by
		//     System.Mono.Btls.MonoBtlsX509LookupMono.OnGetBySubject(). All exceptions are caught and handled
		//     by the caller.
		//
		static byte[]? CertStoreLookup (long hash, bool userStore)
		{
			SetupCertStore ();

			if (certStore == null)
				return null;

			var store = userStore ? "user" : "system";
			var alias = FormattableString.Invariant ($"{store}:{hash:x8}.0");
			var certificate = certStore.GetCertificate (alias);
			if (certificate == null)
				return null;

			return certificate.GetEncoded ();
		}

		static Java.Security.Cert.CertificateFactory GetX509CertificateFactory ()
		{
			return Java.Security.Cert.CertificateFactory.GetInstance ("X.509")!;
		}

		static Java.Security.Cert.X509Certificate ConvertCertificate (Java.Security.Cert.CertificateFactory factory, byte[] certificateData)
		{
			return factory.GenerateCertificate (new System.IO.MemoryStream (certificateData))
				.JavaCast<Java.Security.Cert.X509Certificate>()!;
		}

		// This is invoked by
		// System.Net.Http.dll!System.Net.Http.HttpClient.cctor
		// DO NOT REMOVE
		static HttpMessageHandler GetHttpMessageHandler ()
		{
#pragma warning disable CS0618 // Preserve the legacy HttpClient default handler factory for System.Net.Http.
			return new Xamarin.Android.Net.AndroidMessageHandler ();
#pragma warning restore CS0618
		}
	}
}

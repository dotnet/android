using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;

using Android.OS;
using Android.Net.Http;
using Android.Runtime;
using Javax.Net.Ssl;
using Java.Security.Cert;

using JavaCertificateException = Java.Security.Cert.CertificateException;
using JavaX509Certificate = Java.Security.Cert.X509Certificate;

namespace Xamarin.Android.Net
{
	internal sealed class ServerCertificateCustomValidator
	{
		// The custom callback reports hostname mismatches itself; otherwise keep the platform hostname verifier.
		public IHostnameVerifier? HostnameVerifier => Callback is not null ? AlwaysAcceptingHostnameVerifier.Instance : null;

		public Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? Callback { get; set; }

		public bool CheckCertificateRevocationList { get; set; }

		public ITrustManager[] ReplaceX509TrustManager (ITrustManager[]? trustManagers, HttpRequestMessage requestMessage)
			=> ReplaceX509TrustManager (trustManagers, requestMessage, CheckCertificateRevocationList, Callback);

		public static ITrustManager[] ReplaceX509TrustManager (
			ITrustManager[]? trustManagers,
			HttpRequestMessage requestMessage,
			bool checkCertificateRevocationList,
			Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? callback)
		{
			trustManagers ??= [];
			var originalX509TrustManager = FindX509TrustManager(trustManagers, out int originalTrustManagerIndex);
			var trustManagerWithCallback = new TrustManager (originalX509TrustManager, requestMessage, checkCertificateRevocationList, callback);
			return ModifyTrustManagersArray (trustManagers, originalTrustManagerIndex, trustManagerWithCallback);
		}

		private sealed class TrustManager : Java.Lang.Object, IX509TrustManager
		{
			private readonly IX509TrustManager _internalTrustManager;
			private readonly HttpRequestMessage _request;
			private readonly bool _checkCertificateRevocationList;
			private readonly Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? _serverCertificateCustomValidationCallback;

			public TrustManager (
				IX509TrustManager internalTrustManager,
				HttpRequestMessage request,
				bool checkCertificateRevocationList,
				Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? serverCertificateCustomValidationCallback)
			{
				_request = request;
				_internalTrustManager = internalTrustManager;
				_checkCertificateRevocationList = checkCertificateRevocationList;
				_serverCertificateCustomValidationCallback = serverCertificateCustomValidationCallback;
			}

			public void CheckServerTrusted (JavaX509Certificate[]? javaChain, string? authType)
			{
				ArgumentNullException.ThrowIfNull (javaChain);
				ArgumentNullException.ThrowIfNull (authType);
				try {
					Validate (javaChain, authType);
				} catch (Exception ex) {
					// TLS must observe certificate failures even when an UnhandledExceptionRaiser subscriber handles them.
					AndroidEnvironment.MarkExceptionForJniPropagation (ex);
					throw;
				}
			}

			void Validate (JavaX509Certificate[] javaChain, string authType)
			{
				var sslPolicyErrors = SslPolicyErrors.None;

				try {
					X509TrustManagerExtensions trustManagerExtensions;
					try {
						trustManagerExtensions = new X509TrustManagerExtensions (_internalTrustManager);
					} catch (Java.Lang.IllegalArgumentException ex) when (_checkCertificateRevocationList) {
						throw new InvalidOperationException ("The configured trust manager must support Android's hostname-aware checkServerTrusted method when certificate revocation checking is enabled.", ex);
					}

					IList<JavaX509Certificate>? trustedChain;
					using (trustManagerExtensions) {
						trustedChain = trustManagerExtensions.CheckServerTrusted (javaChain, authType, _request.RequestUri?.Host);
					}
					if (_checkCertificateRevocationList) {
						CheckRevocation (trustedChain ?? throw new JavaCertificateException ("The verified certificate chain was not available."));
					}
				} catch (JavaCertificateException) when (_serverCertificateCustomValidationCallback is not null) {
					sslPolicyErrors |= SslPolicyErrors.RemoteCertificateChainErrors;
				}

				if (_serverCertificateCustomValidationCallback is null) {
					return;
				}

				var certificates = Convert (javaChain);
				X509Certificate2? certificate = null;

				if (certificates.Length > 0) {
					certificate = certificates [0];
				} else {
					sslPolicyErrors |= SslPolicyErrors.RemoteCertificateNotAvailable;
				}

				if (!VerifyHostname (javaChain)) {
					sslPolicyErrors |= SslPolicyErrors.RemoteCertificateNameMismatch;
				}

				if (!_serverCertificateCustomValidationCallback (_request, certificate, CreateChain (certificates), sslPolicyErrors)) {
					throw new JavaCertificateException ("The remote certificate was rejected by the provided RemoteCertificateValidationCallback.");
				}
			}

			private static void CheckRevocation (IList<JavaX509Certificate> trustedChain)
			{
				if (trustedChain.Count == 0) {
					throw new JavaCertificateException ("The verified certificate chain was empty.");
				}
				if (trustedChain.Count == 1) {
					// A directly trusted certificate is the trust anchor, which is excluded from revocation checking.
					return;
				}

				using var validator = CertPathValidator.GetInstance ("PKIX")
					?? throw new PlatformNotSupportedException ("The PKIX certificate path validator is not available.");
				using var checker = validator.RevocationChecker?.JavaCast<PKIXRevocationChecker> ()
					?? throw new PlatformNotSupportedException ("The PKIX revocation checker is not available.");
				using var anchor = new TrustAnchor (trustedChain [trustedChain.Count - 1], null);
				using var parameters = new PKIXParameters (new [] { anchor }) {
					RevocationEnabled = false,
				};
				// An explicit checker runs even with RevocationEnabled=false, avoiding a second implicit checker.
				parameters.AddCertPathChecker (checker);

				var certificates = new List<Java.Security.Cert.Certificate> (trustedChain.Count - 1);
				for (int i = 0; i < trustedChain.Count - 1; i++) {
					certificates.Add (trustedChain [i]);
				}

				using var factory = CertificateFactory.GetInstance ("X.509")
					?? throw new InvalidOperationException ("The X.509 certificate factory is not available.");
				using var path = factory.GenerateCertPath (certificates)
					?? throw new JavaCertificateException ("The certificate path was not available.");
				try {
					using var result = validator.Validate (path, parameters);
				} catch (CertPathValidatorException ex) {
					throw new JavaCertificateException ("Certificate revocation validation failed.", ex);
				}
			}

			public void CheckClientTrusted (JavaX509Certificate[]? chain, string? authType)
			{
				ArgumentNullException.ThrowIfNull (chain);
				ArgumentNullException.ThrowIfNull (authType);
				_internalTrustManager.CheckClientTrusted (chain, authType);
			}

			public JavaX509Certificate[] GetAcceptedIssuers ()
				=> _internalTrustManager.GetAcceptedIssuers () ?? Array.Empty<JavaX509Certificate> ();

			private bool VerifyHostname (JavaX509Certificate[] javaChain)
			{
				var sslSession = new FakeSSLSession (javaChain);
				var hostnameVerifier = HttpsURLConnection.DefaultHostnameVerifier;
				if (hostnameVerifier is null) {
					return false;
				}
				
				return hostnameVerifier.Verify(_request.RequestUri?.Host, sslSession);
			}

			private static X509Chain CreateChain (X509Certificate2[] certificates)
			{
				// the chain initialization is based on dotnet/runtime implementation in System.Net.Security.SecureChannel
				var chain = new X509Chain ();

				chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
				chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;

				chain.ChainPolicy.ExtraStore.AddRange (certificates);

				return chain;
			}

			private static X509Certificate2[] Convert (JavaX509Certificate[] certificates)
			{
				var convertedCertificates = new X509Certificate2 [certificates.Length];
				for (int i = 0; i < certificates.Length; i++) {
					var data = certificates [i].GetEncoded () ?? throw new InvalidOperationException ("The remote certificate was not available.");
					convertedCertificates [i] = X509CertificateLoader.LoadCertificate (data);
				}

				return convertedCertificates;
			}

			// We rely on the fact that the OkHostnameVerifier class that implements the default hostname
			// verifier on Android uses the SSLSession object only to get the peer certificates (as of 2022).
			// This could change in future Android versions and we would have to implement more methods
			// and properties of this interface.
			// ISSLSession requires getPeerCertificateChain(), which newer JDKs mark for removal.
			[Java.Lang.SuppressWarnings (Value = new [] { "removal" })]
			private sealed class FakeSSLSession : Java.Lang.Object, ISSLSession
			{
				private readonly JavaX509Certificate[] _certificates;

				public FakeSSLSession (JavaX509Certificate[] certificates)
				{
					_certificates = certificates;
				}

				public Java.Security.Cert.Certificate[] GetPeerCertificates () => _certificates;

				public int ApplicationBufferSize => throw new InvalidOperationException ();
				public string CipherSuite => throw new InvalidOperationException ();
				public long CreationTime => throw new InvalidOperationException ();
				public bool IsValid => throw new InvalidOperationException ();
				public long LastAccessedTime => throw new InvalidOperationException ();
				public Java.Security.IPrincipal LocalPrincipal => throw new InvalidOperationException ();
				public int PacketBufferSize => throw new InvalidOperationException ();
				public string PeerHost => throw new InvalidOperationException ();
				public int PeerPort => throw new InvalidOperationException ();
				public Java.Security.IPrincipal PeerPrincipal => throw new InvalidOperationException ();
				public string Protocol => throw new InvalidOperationException ();
				public ISSLSessionContext SessionContext => throw new InvalidOperationException ();

				public byte[] GetId () => throw new InvalidOperationException ();
				public Java.Security.Cert.Certificate[] GetLocalCertificates () => throw new InvalidOperationException ();
				public Javax.Security.Cert.X509Certificate[] GetPeerCertificateChain () => throw new InvalidOperationException ();
				public Java.Lang.Object GetValue(string? name) => throw new InvalidOperationException ();
				public string[] GetValueNames () => throw new InvalidOperationException ();
				public void Invalidate () => throw new InvalidOperationException ();
				public void PutValue(string? name, Java.Lang.Object? value) => throw new InvalidOperationException ();
				public void RemoveValue(string? name) => throw new InvalidOperationException ();
			}
		}

		// When the hostname verifier is reached, the trust manager has already invoked the
		// custom validation callback and approved the remote certificate (including hostname
		// mismatch) so at this point there's no verification left to.
		private sealed class AlwaysAcceptingHostnameVerifier : Java.Lang.Object, IHostnameVerifier
		{
			private readonly static Lazy<AlwaysAcceptingHostnameVerifier> s_instance = new Lazy<AlwaysAcceptingHostnameVerifier> (() => new AlwaysAcceptingHostnameVerifier ());

			public static AlwaysAcceptingHostnameVerifier Instance => s_instance.Value;

			public bool Verify (string? hostname, ISSLSession? session) => true;
		}

		[DynamicDependency(nameof(IX509TrustManager.CheckServerTrusted), typeof(IX509TrustManagerInvoker))]
		[DynamicDependency(nameof(IX509TrustManager.CheckServerTrusted), typeof(X509ExtendedTrustManagerInvoker))]
		private static IX509TrustManager FindX509TrustManager(ITrustManager[] trustManagers, out int index)
		{
			for (int i = 0; i < trustManagers.Length; i++) {
				var trustManager = trustManagers [i];
				if (trustManager is IX509TrustManager x509TrustManager) {
					index = i;
					return x509TrustManager;
				}
			}

			throw new InvalidOperationException($"Could not find {nameof(IX509TrustManager)} in {nameof(ITrustManager)} array.");
		}

		private static ITrustManager[] ModifyTrustManagersArray (ITrustManager[] trustManagers, int originalTrustManagerIndex, IX509TrustManager replacement)
		{
			var modifiedTrustManagersArray = new ITrustManager [trustManagers.Length];

			for (int i = 0; i < trustManagers.Length; i++) {
				if (i == originalTrustManagerIndex) {
					modifiedTrustManagersArray [i] = replacement;
				} else {
					modifiedTrustManagersArray [i] = trustManagers [i];
				}
			}

			return modifiedTrustManagersArray;
		}
	}
}

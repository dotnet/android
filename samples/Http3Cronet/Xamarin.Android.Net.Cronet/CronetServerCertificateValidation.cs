using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Android.Net.Http;
using Android.Runtime;
using Java.Interop;
using Java.Security;
using Java.Security.Cert;
using Javax.Net.Ssl;
using JavaX509Certificate = Java.Security.Cert.X509Certificate;

namespace Xamarin.Android.Net;

/// <summary>Information passed to <see cref="CronetServerCertificateValidation"/> callbacks.</summary>
public sealed class CronetServerCertificateValidationContext
{
	internal CronetServerCertificateValidationContext (string host, string authType, X509Certificate2 certificate, X509Chain chain, SslPolicyErrors errors, string? platformError)
	{
		Host = host;
		AuthType = authType;
		Certificate = certificate;
		Chain = chain;
		SslPolicyErrors = errors;
		PlatformError = platformError;
	}

	public string Host { get; }
	public string AuthType { get; }
	public X509Certificate2 Certificate { get; }
	public X509Chain Chain { get; }

	/// <summary>
	/// <see cref="SslPolicyErrors.RemoteCertificateChainErrors"/> when the platform trust manager (including
	/// Network Security Config) rejected the chain. <see cref="SslPolicyErrors.RemoteCertificateNameMismatch"/>
	/// is informational only: Chromium checks host names natively after this callback and cannot be overridden.
	/// </summary>
	public SslPolicyErrors SslPolicyErrors { get; }
	public string? PlatformError { get; }
}

/// <summary>
/// EXPERIMENT: process-wide server certificate validation callback for in-process Cronet engines.
///
/// Chromium's Java <c>X509Util</c> obtains its trust manager from <c>TrustManagerFactory.getInstance("PKIX")</c>
/// and calls it through <see cref="X509TrustManagerExtensions"/>, which reflects on a public
/// <c>List checkServerTrusted(X509Certificate[], String, String)</c> method. This installs a highest-priority
/// JCA provider whose PKIX trust manager delegates to the platform trust manager and then asks the callback.
///
/// Limitations: it must be installed before any Cronet engine verifies its first certificate (X509Util caches
/// its trust manager); it is global to the process, not per handler or per request; Chromium caches verification
/// results, so the callback is not invoked for every request; host-name mismatches cannot be overridden;
/// and the callback runs on Cronet's network thread, so it must not block.
/// </summary>
public static class CronetServerCertificateValidation
{
	internal const string ProviderName = "XamarinAndroidCronetTrust";

	static readonly object installLock = new ();
	static volatile Func<CronetServerCertificateValidationContext, bool>? callback;
	static Java.Security.Provider? platformProvider;
	static int invocationCount;

	/// <summary>Number of times the host-aware trust check has been invoked since installation.</summary>
	public static int InvocationCount => Volatile.Read (ref invocationCount);

	public static bool IsInstalled => Security.GetProvider (ProviderName) is not null;

	/// <summary>
	/// Installs (once) the trust provider and sets the callback. Passing <c>null</c> keeps the provider installed
	/// but restores the platform decision.
	/// </summary>
	public static void Install (Func<CronetServerCertificateValidationContext, bool>? validationCallback)
	{
		lock (installLock) {
			callback = validationCallback;
			if (platformProvider is not null)
				return;
			using var platformFactory = TrustManagerFactory.GetInstance (TrustManagerFactory.DefaultAlgorithm ?? "PKIX") ??
				throw new InvalidOperationException ("No platform TrustManagerFactory is available.");
			platformProvider = platformFactory.Provider ?? throw new InvalidOperationException ("The platform TrustManagerFactory has no provider.");
			Security.InsertProviderAt (new TrustProvider (), 1);
		}
	}

	internal static IX509TrustManager[] CreatePlatformTrustManagers (KeyStore? keyStore)
	{
		var provider = platformProvider ?? throw new InvalidOperationException ("The platform provider was not captured.");
		using var factory = TrustManagerFactory.GetInstance (TrustManagerFactory.DefaultAlgorithm ?? "PKIX", provider) ??
			throw new InvalidOperationException ("The platform TrustManagerFactory is unavailable.");
		factory.Init (keyStore);
		var result = new List<IX509TrustManager> ();
		foreach (var manager in factory.GetTrustManagers () ?? []) {
			var x509 = JavaObjectExtensions.JavaCast<IX509TrustManager> (manager);
			if (x509 is not null)
				result.Add (x509);
		}
		return result.ToArray ();
	}

	internal static IList<JavaX509Certificate> CheckServerTrusted (X509TrustManagerExtensions platform, JavaX509Certificate[] chain, string authType, string host)
	{
		Interlocked.Increment (ref invocationCount);
		string? platformError = null;
		IList<JavaX509Certificate>? verified = null;
		try {
			var platformChain = platform.CheckServerTrusted (chain, authType, host);
			verified = platformChain;
		} catch (CertificateException e) {
			platformError = e.Message ?? e.GetType ().Name;
		}

		var validate = callback;
		if (validate is null) {
			if (platformError is not null)
				throw new CertificateException (platformError);
			return verified ?? [];
		}

		var certificates = ToManaged (chain);
		var leaf = certificates [0];
		using var managedChain = new X509Chain ();
		managedChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
		for (int i = 1; i < certificates.Count; i++)
			managedChain.ChainPolicy.ExtraStore.Add (certificates [i]);
		managedChain.Build (leaf);

		var errors = SslPolicyErrors.None;
		if (platformError is not null)
			errors |= SslPolicyErrors.RemoteCertificateChainErrors;
		if (!leaf.MatchesHostname (host))
			errors |= SslPolicyErrors.RemoteCertificateNameMismatch;

		bool accepted;
		try {
			accepted = validate (new CronetServerCertificateValidationContext (host, authType, leaf, managedChain, errors, platformError));
		} catch (Exception e) {
			throw new CertificateException ($"The server certificate validation callback threw: {e.Message}");
		}
		if (!accepted)
			throw new CertificateException ($"The server certificate validation callback rejected the certificate for '{host}'.");
		return verified ?? chain;
	}

	static X509Certificate2Collection ToManaged (JavaX509Certificate[] chain)
	{
		var collection = new X509Certificate2Collection ();
		foreach (var certificate in chain) {
			var encoded = certificate.GetEncoded () ?? throw new CertificateException ("A certificate has no encoding.");
			collection.Add (X509CertificateLoader.LoadCertificate (encoded));
		}
		return collection;
	}
}

// JCA instantiates the SPI reflectively by class name, so the Java names must be stable.
[Register ("xamarin/android/net/cronet/TrustProvider")]
sealed class TrustProvider : Java.Security.Provider
{
#pragma warning disable CS0618 // Provider(String, double, String) is the only constructor below API 34.
	public TrustProvider ()
		: base (CronetServerCertificateValidation.ProviderName, 1.0, "Managed server certificate validation for Cronet")
#pragma warning restore CS0618
	{
		Put ("TrustManagerFactory.PKIX", "xamarin.android.net.cronet.TrustManagerFactorySpi");
		Put ("Alg.Alias.TrustManagerFactory.X509", "PKIX");
		Put ("Alg.Alias.TrustManagerFactory.X.509", "PKIX");
	}

	void Put (string key, string value)
	{
		using var k = new Java.Lang.String (key);
		using var v = new Java.Lang.String (value);
		Put (k, v);
	}
}

[Register ("xamarin/android/net/cronet/TrustManagerFactorySpi")]
sealed class ManagedTrustManagerFactorySpi : TrustManagerFactorySpi
{
	ITrustManager[] managers = [];

	public ManagedTrustManagerFactorySpi ()
	{
	}

	protected override void EngineInit (KeyStore? keyStore)
	{
		var platform = CronetServerCertificateValidation.CreatePlatformTrustManagers (keyStore);
		// Only wrap the default (system + Network Security Config) trust; explicit key stores are left alone.
		managers = keyStore is null
			? Array.ConvertAll (platform, m => (ITrustManager) new ManagedX509TrustManager (m))
			: Array.ConvertAll (platform, m => (ITrustManager) m);
	}

	protected override void EngineInit (IManagerFactoryParameters? spec) =>
		throw new InvalidAlgorithmParameterException ("ManagerFactoryParameters are not supported.");

	protected override ITrustManager[]? EngineGetTrustManagers () => managers;
}

/// <summary>
/// Forwards every standard overload to the platform trust manager unchanged (so Conscrypt users keep their
/// Network Security Config behavior) and adds the host-aware overload that X509TrustManagerExtensions requires.
/// Only that overload consults the managed callback.
/// </summary>
[Register ("xamarin/android/net/cronet/ManagedX509TrustManager")]
sealed class ManagedX509TrustManager : Cronet.HostAwareX509TrustManager
{
	readonly IX509TrustManager platform;
	readonly X509ExtendedTrustManager? extended;
	readonly X509TrustManagerExtensions extensions;

	public ManagedX509TrustManager (IX509TrustManager platform)
	{
		this.platform = platform;
		extended = platform as X509ExtendedTrustManager ?? (platform is Java.Lang.Object o && o.Class.Name?.Length > 0 && Java.Lang.Class.FromType (typeof (X509ExtendedTrustManager)).IsInstance (o) ? JavaObjectExtensions.JavaCast<X509ExtendedTrustManager> (o) : null);
		extensions = new X509TrustManagerExtensions (platform);
	}

	// Overrides the generated binding of the Java base class. Unlike legacy [Export] callbacks, the binding
	// connector translates a managed exception into a pending Java exception, which Chromium treats as an
	// untrusted chain.
	public override IList<JavaX509Certificate>? CheckServerTrusted (JavaX509Certificate[]? chain, string? authType, string? host)
	{
		if (chain is null || chain.Length == 0 || authType is null || host is null)
			throw new CertificateException ("checkServerTrusted was called with missing arguments.");
		return CronetServerCertificateValidation.CheckServerTrusted (extensions, chain, authType, host);
	}

	public override void CheckClientTrusted (JavaX509Certificate[]? chain, string? authType) => platform.CheckClientTrusted (chain, authType);
	public override void CheckServerTrusted (JavaX509Certificate[]? chain, string? authType) => platform.CheckServerTrusted (chain, authType);
	public override JavaX509Certificate[]? GetAcceptedIssuers () => platform.GetAcceptedIssuers ();

	public override void CheckClientTrusted (JavaX509Certificate[]? chain, string? authType, Java.Net.Socket? socket)
	{
		if (extended is not null)
			extended.CheckClientTrusted (chain, authType, socket);
		else
			platform.CheckClientTrusted (chain, authType);
	}

	public override void CheckClientTrusted (JavaX509Certificate[]? chain, string? authType, SSLEngine? engine)
	{
		if (extended is not null)
			extended.CheckClientTrusted (chain, authType, engine);
		else
			platform.CheckClientTrusted (chain, authType);
	}

	public override void CheckServerTrusted (JavaX509Certificate[]? chain, string? authType, Java.Net.Socket? socket)
	{
		if (extended is not null)
			extended.CheckServerTrusted (chain, authType, socket);
		else
			platform.CheckServerTrusted (chain, authType);
	}

	public override void CheckServerTrusted (JavaX509Certificate[]? chain, string? authType, SSLEngine? engine)
	{
		if (extended is not null)
			extended.CheckServerTrusted (chain, authType, engine);
		else
			platform.CheckServerTrusted (chain, authType);
	}
}

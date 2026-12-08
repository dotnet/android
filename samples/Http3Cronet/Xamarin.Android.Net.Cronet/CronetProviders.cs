using Android.Content;
using Xamarin.Chromium.CroNet;

namespace Xamarin.Android.Net;

public enum CronetProviderKind
{
	Unknown,
	AppPackaged,
	PlayServices,
	HttpEngineNative,
	Fallback,
}

public sealed record CronetProviderInfo (string Name, string? Version, bool IsEnabled, CronetProviderKind Kind)
{
	// The fallback provider wraps HttpURLConnection and never speaks QUIC.
	public bool CanNegotiateHttp3 => IsEnabled && Kind != CronetProviderKind.Fallback;
}

/// <summary>
/// Cheap, synchronous discovery of the Cronet providers visible to the app.
/// A listed, enabled provider means an engine builder can be created; it does not
/// mean that building the engine succeeds, nor that a given origin will use HTTP/3.
/// </summary>
public static class CronetProviders
{
	public const string PlayServicesProviderName = "Google-Play-Services-Cronet-Provider";

	public static IReadOnlyList<CronetProviderInfo> GetProviders (Context? context = null)
	{
		var result = new List<CronetProviderInfo> ();
		foreach (var provider in GetJavaProviders (context)) {
			using (provider)
				result.Add (ToInfo (provider));
		}
		return result;
	}

	internal static IList<CronetProvider> GetJavaProviders (Context? context)
	{
		context ??= global::Android.App.Application.Context;
		return CronetProvider.GetAllProviders (context) ?? [];
	}

	internal static CronetProviderInfo ToInfo (CronetProvider provider)
	{
		var name = provider.Name ?? "";
		return new CronetProviderInfo (name, provider.Version, provider.IsEnabled, GetKind (name, provider));
	}

	static CronetProviderKind GetKind (string name, CronetProvider provider)
	{
		if (name == CronetProvider.ProviderNameAppPackaged)
			return CronetProviderKind.AppPackaged;
		if (name == CronetProvider.ProviderNameFallback)
			return CronetProviderKind.Fallback;
		if (name == PlayServicesProviderName)
			return CronetProviderKind.PlayServices;
		var javaClass = provider.Class.Name ?? "";
		if (name.Contains ("HttpEngine", StringComparison.OrdinalIgnoreCase) || javaClass.Contains ("HttpEngine", StringComparison.OrdinalIgnoreCase))
			return CronetProviderKind.HttpEngineNative;
		return CronetProviderKind.Unknown;
	}
}

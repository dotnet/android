using Xamarin.Chromium.CroNet;

namespace Xamarin.Android.Net;

static class CronetErrors
{
	public static HttpRequestException ToHttpRequestException (CronetException? error)
	{
		if (error is null)
			return new HttpRequestException (HttpRequestError.Unknown, "The Cronet request failed without an exception.");
		var kind = error is NetworkException network ? Map (network.ErrorCode, network.CronetInternalErrorCode) : HttpRequestError.Unknown;
		return new HttpRequestException (kind, error.Message, error);
	}

	// Chromium net error ranges: -100..-199 connection, -200..-299 certificate, -300..-399 HTTP.
	// https://source.chromium.org/chromium/chromium/src/+/main:net/base/net_error_list.h
	static HttpRequestError Map (int errorCode, int internalErrorCode)
	{
		switch (internalErrorCode) {
		case -107: // SSL_PROTOCOL_ERROR
		case -110: // SSL_CLIENT_AUTH_CERT_NEEDED
		case -113: // SSL_VERSION_OR_CIPHER_MISMATCH
		case -117: // BAD_SSL_CLIENT_AUTH_CERT
		case -150: // SSL_PINNED_KEY_NOT_IN_CERT_CHAIN
			return HttpRequestError.SecureConnectionError;
		case -111: // TUNNEL_CONNECTION_FAILED
		case -130: // PROXY_CONNECTION_FAILED
			return HttpRequestError.ProxyTunnelError;
		}
		if (internalErrorCode <= -200 && internalErrorCode > -300)
			return HttpRequestError.SecureConnectionError;
		if (internalErrorCode <= -300 && internalErrorCode > -400)
			return HttpRequestError.HttpProtocolError;

		return errorCode switch {
			NetworkException.ErrorHostnameNotResolved => HttpRequestError.NameResolutionError,
			NetworkException.ErrorInternetDisconnected or
			NetworkException.ErrorNetworkChanged or
			NetworkException.ErrorTimedOut or
			NetworkException.ErrorConnectionClosed or
			NetworkException.ErrorConnectionTimedOut or
			NetworkException.ErrorConnectionRefused or
			NetworkException.ErrorConnectionReset or
			NetworkException.ErrorAddressUnreachable => HttpRequestError.ConnectionError,
			NetworkException.ErrorQuicProtocolFailed => HttpRequestError.HttpProtocolError,
			_ => HttpRequestError.Unknown,
		};
	}
}

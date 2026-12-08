package xamarin.android.net.cronet;

import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.List;
import javax.net.ssl.X509ExtendedTrustManager;

/**
 * Declares the host-aware overload that android.net.http.X509TrustManagerExtensions finds by reflection
 * (and which Chromium's certificate verifier calls), so a managed subclass can override it through the
 * normal binding connector instead of [Export].
 */
public abstract class HostAwareX509TrustManager extends X509ExtendedTrustManager {
	public abstract List<X509Certificate> checkServerTrusted (X509Certificate[] chain, String authType, String host)
		throws CertificateException;
}

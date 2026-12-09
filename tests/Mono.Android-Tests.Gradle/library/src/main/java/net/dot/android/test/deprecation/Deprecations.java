package net.dot.android.test.deprecation;

public final class Deprecations {

	private Deprecations () {
	}

	@Deprecated (forRemoval = true, since = "2.0")
	public static int removedSum (int a, int b) {
		return a + b;
	}

	@Deprecated
	public static int deprecatedSum (int a, int b) {
		return a + b;
	}
}

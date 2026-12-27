package net.dot.android.test.optin;

public final class JavaOptIn {
	@ExperimentalJavaApi
	public static final int EXPERIMENTAL_CONSTANT = 42;

	@ExperimentalJavaApi
	public final int value;

	@ExperimentalJavaApi
	public JavaOptIn(int value) {
		this.value = value;
	}

	@ExperimentalJavaApi
	public static int experimentalSum(int a, int b) {
		return a + b;
	}
}

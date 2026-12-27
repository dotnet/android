package com.xamarin.optin;

public class JavaOptIn {
	@ExperimentalJavaApi
	public static final int EXPERIMENTAL_CONSTANT = 1;

	@ExperimentalJavaApi
	public static String experimentalField;

	public JavaOptIn () {
	}

	@ExperimentalJavaApi
	public JavaOptIn (int value) {
	}

	@ExperimentalJavaApi
	public static int experimentalMethod () {
		return 42;
	}

	public static int stableMethod () {
		return 1;
	}

	@ExperimentalJavaApi
	public static class ExperimentalNested {
	}
}

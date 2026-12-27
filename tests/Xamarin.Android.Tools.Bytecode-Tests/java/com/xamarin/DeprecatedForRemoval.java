package com.xamarin;

@Deprecated (forRemoval = true)
public class DeprecatedForRemoval {

	@Deprecated (forRemoval = true, since = "2.0")
	public static int removedField;

	@Deprecated
	public void plain () {
	}

	@Deprecated (since = "2.0")
	public void since () {
	}

	@Deprecated (forRemoval = false)
	public void notForRemoval () {
	}

	@Deprecated (forRemoval = true)
	public void forRemoval () {
	}

	@Deprecated (forRemoval = true, since = "2.0")
	public void forRemovalSince () {
	}
}

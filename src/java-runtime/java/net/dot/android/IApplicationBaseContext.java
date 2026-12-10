package net.dot.android;

/**
 * Provides the framework context needed to initialize the runtime without calling a managed
 * {@code getBaseContext()} override before JNI is initialized.
 */
public interface IApplicationBaseContext {
	/** Returns the framework base context used during runtime initialization. */
	android.content.Context getStartupBaseContext ();
}

package net.dot.android;

// The build uses this Application when the app has no custom Application and
// a component runs in an isolated process. See ApplicationRegistration.
public class IsolatedProcessApplication
	extends android.app.Application
{
	@Override
	protected void attachBaseContext (android.content.Context base)
	{
		ApplicationRegistration.initializeIsolatedProcess (this, base);
		super.attachBaseContext (base);
	}
}

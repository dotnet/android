package net.dot.android;

import java.io.File;
import android.content.Context;
import android.content.ContextWrapper;
import android.content.pm.ApplicationInfo;

// Resolves the context and directories the runtime is initialized with.
//
// The runtime isn't initialized yet, so virtual Context calls on a .NET Application subclass would
// reach managed overrides; IApplicationBaseContext.getStartupBaseContext() returns the framework
// base context without doing so.
//
// AppComponentFactory.instantiateApplication() runs before Android attaches the Application to its
// base Context, so Context.getFilesDir()/getCacheDir() can't be called yet. ContextImpl computes
// them as new File(ApplicationInfo.dataDir, "files"/"cache"), and ApplicationInfo.dataDir already
// points to device-protected storage for defaultToDeviceProtectedStorage apps, so we do the same
// and also create the directories, as the Context methods do.
public class RuntimeDirectories {

	// Returns null while an Application isn't attached to its base Context yet.
	public static Context getStartupContext (Context context)
	{
		if (context instanceof mono.android.IApplicationBaseContext) {
			return ((mono.android.IApplicationBaseContext) context).getStartupBaseContext ();
		}
		if (context instanceof ContextWrapper && ((ContextWrapper) context).getBaseContext () == null) {
			return null;
		}
		return context;
	}

	public static String getFilesDir (ApplicationInfo applicationInfo, Context context)
	{
		Context startupContext = getStartupContext (context);
		if (startupContext != null) {
			return startupContext.getFilesDir ().getAbsolutePath ();
		}
		return ensureDirExists (applicationInfo, "files");
	}

	public static String getCacheDir (ApplicationInfo applicationInfo, Context context)
	{
		Context startupContext = getStartupContext (context);
		if (startupContext != null) {
			return startupContext.getCacheDir ().getAbsolutePath ();
		}
		return ensureDirExists (applicationInfo, "cache");
	}

	static String ensureDirExists (ApplicationInfo applicationInfo, String name)
	{
		File dir = new File (applicationInfo.dataDir, name);
		dir.mkdirs ();
		return dir.getAbsolutePath ();
	}
}

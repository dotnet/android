package net.dot.android;

import android.app.Activity;
import android.app.AppComponentFactory;
import android.app.Application;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.ContentProvider;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ApplicationInfo;

// Initializes .NET before Android creates the Application. Unlike the runtime ContentProvider,
// this also runs in restricted backup processes, where Android skips all providers.
//
// Only effective on API 29+: instantiateClassLoader(), the sole hook that provides the ApplicationInfo
// before the Application exists, was added in API 29. On API 28 the factory is instantiated but does
// nothing, and the runtime ContentProvider initializes .NET, as it does on API < 28.
//
// The manifest declares this factory in place of one the app or a library declared (for example AndroidX's
// CoreComponentFactory). That factory is created by the generated AppComponentFactoryDelegate, and every
// call is forwarded to it so that it keeps its behavior.
public abstract class RuntimeAppComponentFactory extends AppComponentFactory {
	private final AppComponentFactory inner = AppComponentFactoryDelegate.create ();
	private ApplicationInfo applicationInfo;

	@Override
	public ClassLoader instantiateClassLoader (ClassLoader cl, ApplicationInfo aInfo)
	{
		applicationInfo = aInfo;
		return inner != null ? inner.instantiateClassLoader (cl, aInfo) : super.instantiateClassLoader (cl, aInfo);
	}

	@Override
	public Application instantiateApplication (ClassLoader cl, String className)
		throws InstantiationException, IllegalAccessException, ClassNotFoundException
	{
		Application application = inner != null ? inner.instantiateApplication (cl, className) : super.instantiateApplication (cl, className);
		// null on API 28: instantiateClassLoader() is API 29+, so it never ran. Don't throw; the runtime
		// ContentProvider initializes .NET instead.
		if (applicationInfo != null) {
			initializeRuntime (applicationInfo, cl, application);
		}
		return application;
	}

	@Override
	public Activity instantiateActivity (ClassLoader cl, String className, Intent intent)
		throws InstantiationException, IllegalAccessException, ClassNotFoundException
	{
		return inner != null ? inner.instantiateActivity (cl, className, intent) : super.instantiateActivity (cl, className, intent);
	}

	@Override
	public BroadcastReceiver instantiateReceiver (ClassLoader cl, String className, Intent intent)
		throws InstantiationException, IllegalAccessException, ClassNotFoundException
	{
		return inner != null ? inner.instantiateReceiver (cl, className, intent) : super.instantiateReceiver (cl, className, intent);
	}

	@Override
	public Service instantiateService (ClassLoader cl, String className, Intent intent)
		throws InstantiationException, IllegalAccessException, ClassNotFoundException
	{
		return inner != null ? inner.instantiateService (cl, className, intent) : super.instantiateService (cl, className, intent);
	}

	@Override
	public ContentProvider instantiateProvider (ClassLoader cl, String className)
		throws InstantiationException, IllegalAccessException, ClassNotFoundException
	{
		return inner != null ? inner.instantiateProvider (cl, className) : super.instantiateProvider (cl, className);
	}

	protected abstract void initializeRuntime (ApplicationInfo applicationInfo, ClassLoader loader, Context context);
}

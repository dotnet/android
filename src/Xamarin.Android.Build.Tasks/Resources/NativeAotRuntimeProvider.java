package net.dot.jni.nativeaot;

import java.time.OffsetDateTime;
import java.util.Calendar;
import java.util.Locale;
import android.util.Log;
import net.dot.android.ApplicationRegistration;

public class NativeAotRuntimeProvider
    extends android.content.ContentProvider
{
    private static final String TAG = "NativeAotRuntimeProvider";

    public NativeAotRuntimeProvider() {
        Log.d(TAG, "NativeAotRuntimeProvider()");
    }

    @Override
    public boolean onCreate() {
        Log.d(TAG, "NativeAotRuntimeProvider.onCreate()");
        return true;
    }

    @Override
    public void attachInfo(android.content.Context context, android.content.pm.ProviderInfo info) {
        Log.d(TAG, "NativeAotRuntimeProvider.attachInfo(): calling JavaInteropRuntime.init()…");
        if (context instanceof android.app.Application) {
            ApplicationRegistration.Context = context;
        }

        // The runtime is not initialized yet, so overrides in a .NET Application subclass cannot run.
        // Call the base Context instead. See https://github.com/dotnet/android/issues/9334
        android.content.Context baseContext = context instanceof android.app.Application
            ? ((android.app.Application) context).getBaseContext()
            : context;
        ClassLoader loader = baseContext.getClassLoader ();
        Locale locale = Locale.getDefault ();
        String language = locale.getLanguage () + "-" + locale.getCountry ();
        String filesDir = baseContext.getFilesDir().getAbsolutePath();
        String cacheDir = baseContext.getCacheDir().getAbsolutePath();
        int localDateTimeOffset;
        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.O) {
            localDateTimeOffset = OffsetDateTime.now().getOffset().getTotalSeconds();
        } else {
            Calendar calendar = Calendar.getInstance();
            localDateTimeOffset = (calendar.get(Calendar.ZONE_OFFSET) + calendar.get(Calendar.DST_OFFSET)) / 1000;
        }

        // Initialize .NET runtime
        JavaInteropRuntime.loadLibrary(baseContext);
        JavaInteropRuntime.init(loader, language, filesDir, cacheDir, localDateTimeOffset);
        // NOTE: only required for custom applications
        ApplicationRegistration.registerApplications();
        super.attachInfo (context, info);
    }

    @Override
    public android.database.Cursor query(android.net.Uri uri, String[] projection, String selection, String[] selectionArgs, String sortOrder) {
        throw new RuntimeException ("This operation is not supported.");
    }

    @Override
    public String getType(android.net.Uri uri) {
        throw new RuntimeException ("This operation is not supported.");
    }

    @Override
    public android.net.Uri insert(android.net.Uri uri, android.content.ContentValues initialValues) {
        throw new RuntimeException ("This operation is not supported.");
    }

    @Override
    public int delete(android.net.Uri uri, String where, String[] whereArgs) {
        throw new RuntimeException ("This operation is not supported.");
    }

    @Override
    public int update(android.net.Uri uri, android.content.ContentValues values, String where, String[] whereArgs) {
        throw new RuntimeException ("This operation is not supported.");
    }
}

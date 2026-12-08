using Android.App;
using Android.Content.PM;
using Android.OS;

namespace Http3Probe;

[Activity (Name = "net.dot.android.http3cronet.MainActivity", Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true,
	ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize)]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate (Bundle? savedInstanceState)
	{
		base.OnCreate (savedInstanceState);
		ProbeOptions.FromIntent (Intent);
	}
}

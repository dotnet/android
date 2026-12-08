namespace Http3Probe;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp ()
	{
		var builder = MauiApp.CreateBuilder ();
		builder.UseMauiApp<App> ();
		return builder.Build ();
	}
}

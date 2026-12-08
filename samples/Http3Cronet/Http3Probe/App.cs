namespace Http3Probe;

public class App : Application
{
	protected override Window CreateWindow (IActivationState? activationState) => new Window (new MainPage ());
}

public class MainPage : ContentPage
{
	readonly Label output = new () { FontFamily = "monospace", FontSize = 11 };

	public MainPage ()
	{
		Content = new ScrollView { Content = output, Padding = 8 };
		Loaded += async (_, _) => {
			var log = new ProbeLog (line => MainThread.BeginInvokeOnMainThread (() => output.Text += line + "\n"));
			await Probes.RunAsync (log);
		};
	}
}

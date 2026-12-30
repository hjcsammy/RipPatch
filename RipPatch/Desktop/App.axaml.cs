using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace RipPatch.Desktop;

public partial class App : Application
{
	public override void Initialize() => AvaloniaXamlLoader.Load(this);

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			DesktopServices.Start();
			desktop.MainWindow = new MainWindow();
			desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
			desktop.Exit += (_, _) => DesktopServices.Stop();
		}
		base.OnFrameworkInitializationCompleted();
	}

	/// <summary>Entry point called by Program after the Harmony patches are registered.</summary>
	public static int Run(string[] args)
	{
		return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
	}

	public static AppBuilder BuildAvaloniaApp()
		=> AppBuilder.Configure<App>()
			.UsePlatformDetect()
			.WithInterFont()
			.LogToTrace();
}

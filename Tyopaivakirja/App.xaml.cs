using Microsoft.Extensions.DependencyInjection;

namespace Tyopaivakirja;

public partial class App : Application
{
	readonly IServiceProvider _services;

	public App(IServiceProvider services)
	{
		_services = services;
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		return new Window(new AppShell(_services.GetRequiredService<MainPage>()));
	}
}

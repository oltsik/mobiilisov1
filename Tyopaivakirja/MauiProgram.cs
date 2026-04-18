using Microsoft.Extensions.Logging;
using Plugin.Maui.Audio;

namespace Tyopaivakirja;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			})
			.AddAudio();

		builder.Services.AddHttpClient<Services.OpenAiDiaryService>();
		builder.Services.AddSingleton<Services.DiaryRepository>();
		builder.Services.AddTransient<MainPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}

using AssetRipper.Import.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace RipPatch.Api;

/// <summary>
/// In-process loopback API server hosted by the Avalonia desktop shell.
/// </summary>
internal static class ApiServer
{
	internal static WebApplication StartBackend(out string address)
	{
		LogService.Instance.Attach();
		OperationService.Instance.Attach();

		WebApplication app = BuildApplication();
		app.Start();

		address = app.Services.GetRequiredService<IServer>()
			.Features.Get<IServerAddressesFeature>()!
			.Addresses.First();
		Logger.Info(LogCategory.General, $"API listening on {address}");
		return app;
	}

	private static WebApplication BuildApplication()
	{
		WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
		builder.Logging.ClearProviders();
		// 0 = any free port. The API only binds to loopback.
		builder.WebHost.UseUrls($"http://127.0.0.1:{AppState.UiPort}");
		builder.Services.ConfigureHttpJsonOptions(options =>
		{
			options.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default);
			options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
		});

		WebApplication app = builder.Build();
		ApiEndpoints.Map(app);
		return app;
	}
}

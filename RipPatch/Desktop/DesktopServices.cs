using Microsoft.AspNetCore.Builder;
using RipPatch.Api;

namespace RipPatch.Desktop;

/// <summary>
/// Owns the in-process loopback backend used by the Avalonia shell. Keeping the
/// HTTP boundary means previews, export and settings stay in one place.
/// </summary>
internal static class DesktopServices
{
	private static WebApplication? _backend;
	public static ApiClient Api { get; private set; } = null!;
	public static string Address { get; private set; } = string.Empty;

	public static void Start()
	{
		if (_backend is not null)
		{
			return;
		}
		_backend = ApiServer.StartBackend(out string address);
		Address = address;
		Api = new ApiClient(address);
		Console.WriteLine($"DESKTOP_BACKEND={address}");
	}

	public static void Stop()
	{
		WebApplication? backend = Interlocked.Exchange(ref _backend, null);
		if (backend is null)
		{
			return;
		}
		try
		{
			using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
			backend.StopAsync(timeout.Token).GetAwaiter().GetResult();
		}
		catch (Exception)
		{
			// Shutdown during process exit should never fail the exit code.
		}
	}
}

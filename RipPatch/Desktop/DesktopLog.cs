namespace RipPatch.Desktop;

/// <summary>Small diagnostic sink for the desktop controls. Output goes to the console and the headless log if present.</summary>
internal static class DesktopLog
{
	private static readonly object Gate = new();

	public static void Write(string message)
	{
		try
		{
			lock (Gate)
			{
				Console.WriteLine("[desktop] " + message);
			}
		}
		catch
		{
			// Logging must never crash the UI.
		}
	}
}

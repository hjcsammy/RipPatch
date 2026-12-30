using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace RipPatch.Desktop;

internal static class DesktopDialogs
{
	public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string ok = "确定", string cancel = "取消")
	{
		Window dialog = new()
		{
			Title = title,
			Width = 480,
			Height = 210,
			CanResize = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			ShowInTaskbar = false,
		};
		Button cancelButton = new() { Content = cancel, MinWidth = 80 };
		Button okButton = new() { Content = ok, MinWidth = 80 };
		okButton.Classes.Add("primary");
		cancelButton.Click += (_, _) => dialog.Close(false);
		okButton.Click += (_, _) => dialog.Close(true);
		StackPanel buttons = new()
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8,
			HorizontalAlignment = HorizontalAlignment.Right,
		};
		buttons.Children.Add(cancelButton);
		buttons.Children.Add(okButton);
		Grid.SetRow(buttons, 1);
		Grid body = new()
		{
			RowDefinitions = new RowDefinitions("*,Auto"),
			Margin = new Thickness(22),
		};
		body.Children.Add(new ScrollViewer
		{
			Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 },
		});
		body.Children.Add(buttons);
		dialog.Content = body;
		return await dialog.ShowDialog<bool>(owner);
	}

	public static async Task ShowTextAsync(Window owner, string title, string text, string? subtitle = null)
	{
		Window dialog = new()
		{
			Title = title,
			Width = 980,
			Height = 740,
			MinWidth = 560,
			MinHeight = 420,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
		};
		TextBox viewer = new()
		{
			Text = text,
			IsReadOnly = true,
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"),
			FontSize = 12,
			VerticalContentAlignment = VerticalAlignment.Top,
		};
		Button copyButton = new() { Content = UiTextState.T("textViewer.copy", "复制全文") };
		Button closeButton = new() { Content = UiTextState.T("common.close", "关闭") };
		closeButton.Classes.Add("primary");
		TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
		status.Classes.Add("muted");
		copyButton.Click += async (_, _) =>
		{
			status.Text = await CopyTextAsync(dialog, text) ? "已复制到剪贴板" : "复制失败";
		};
		closeButton.Click += (_, _) => dialog.Close();
		Grid grid = new()
		{
			RowDefinitions = new RowDefinitions("Auto,*,Auto"),
			Margin = new Thickness(18),
			RowSpacing = 10,
		};
		StackPanel heading = new() { Spacing = 2 };
		heading.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
		if (!string.IsNullOrWhiteSpace(subtitle))
		{
			TextBlock sub = new() { Text = subtitle, FontSize = 12 };
			sub.Classes.Add("muted");
			heading.Children.Add(sub);
		}
		grid.Children.Add(heading);
		Grid.SetRow(viewer, 1);
		grid.Children.Add(viewer);
		StackPanel footer = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		footer.Children.Add(status);
		footer.Children.Add(copyButton);
		footer.Children.Add(closeButton);
		Grid.SetRow(footer, 2);
		grid.Children.Add(footer);
		dialog.Content = grid;
		await dialog.ShowDialog(owner);
	}

	public static async Task<bool> CopyTextAsync(TopLevel? top, string text)
	{
		try
		{
			if (top?.Clipboard is null)
			{
				return false;
			}
			DataTransfer transfer = new();
			transfer.Add(DataTransferItem.CreateText(text));
			await top.Clipboard.SetDataAsync(transfer);
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}
}

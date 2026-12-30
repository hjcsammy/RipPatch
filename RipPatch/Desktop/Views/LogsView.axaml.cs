using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RipPatch.Api;

namespace RipPatch.Desktop.Views;

public partial class LogsView : UserControl
{
	private readonly MainWindow _owner;
	private readonly List<LogEntryDto> _entries = new();
	private readonly DispatcherTimer _filterTimer;
	private long _lastSeq;
	private bool _loaded;
	private bool _polling;

	public LogsView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		_filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
		_filterTimer.Tick += (_, _) =>
		{
			_filterTimer.Stop();
			Render();
		};
		FilterBox.TextChanged += (_, _) =>
		{
			_filterTimer.Stop();
			_filterTimer.Start();
		};
		ClearButton.Click += (_, _) =>
		{
			_entries.Clear();
			Render();
		};
		CopyButton.Click += async (_, _) =>
		{
			bool ok = await DesktopDialogs.CopyTextAsync(TopLevel.GetTopLevel(this), RenderText());
			_owner.Notify(ok ? UiTextState.T("context.copySucceeded", "已复制") : UiTextState.T("context.copyFailed", "复制失败"), !ok);
		};
	}

	public Task ActivateAsync()
	{
		Render();
		return Task.CompletedTask;
	}

	/// <summary>Called by the window timer even when the Logs page is not visible.</summary>
	public async Task PollAsync()
	{
		if (_polling)
		{
			return;
		}
		_polling = true;
		try
		{
			IReadOnlyList<LogEntryDto> incoming;
			if (!_loaded)
			{
				incoming = await DesktopServices.Api.GetLogTailAsync(400);
				_loaded = true;
			}
			else
			{
				incoming = await DesktopServices.Api.GetLogSinceAsync(_lastSeq, 800);
			}
			if (incoming.Count > 0)
			{
				HashSet<long> known = _entries.Select(x => x.Seq).ToHashSet();
				foreach (LogEntryDto entry in incoming)
				{
					if (entry.Seq > _lastSeq)
					{
						_lastSeq = entry.Seq;
					}
					if (known.Add(entry.Seq))
					{
						_entries.Add(entry);
					}
				}
				_entries.Sort((a, b) => a.Seq.CompareTo(b.Seq));
				if (_entries.Count > 5000)
				{
					_entries.RemoveRange(0, _entries.Count - 5000);
				}
				Render();
			}
			else if (!_entries.Any())
			{
				Render();
			}
		}
		catch (Exception ex)
		{
			CountText.Text = "读取日志失败：" + ex.Message;
		}
		finally
		{
			_polling = false;
		}
	}

	private List<LogEntryDto> GetFiltered()
	{
		string filter = FilterBox.Text?.Trim() ?? "";
		if (filter.Length == 0)
		{
			return _entries;
		}
		return _entries.Where(e =>
			e.Message.Contains(filter, StringComparison.OrdinalIgnoreCase)
			|| e.Category.Contains(filter, StringComparison.OrdinalIgnoreCase)
			|| e.Level.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
	}

	private string RenderText()
	{
		List<LogEntryDto> rows = GetFiltered();
		if (rows.Count == 0)
		{
			return UiTextState.T("log.empty", "暂无日志。导入或导出时这里会实时输出。");
		}
		return string.Join(Environment.NewLine, rows.Select(x => $"{x.Time} [{x.Level.ToUpperInvariant()}] [{x.Category}] {x.Message}"));
	}

	private void Render()
	{
		List<LogEntryDto> filtered = GetFiltered();
		LogText.Text = RenderText();
		CountText.Text = $"{filtered.Count} / {_entries.Count} 条记录 · 每 0.9 秒自动刷新";
		if (AutoScrollCheck.IsChecked == true)
		{
			Dispatcher.UIThread.Post(() =>
			{
				LogScroll.Offset = new Vector(LogScroll.Offset.X, Math.Max(0, LogScroll.Extent.Height - LogScroll.Viewport.Height));
			}, DispatcherPriority.Background);
		}
	}
}

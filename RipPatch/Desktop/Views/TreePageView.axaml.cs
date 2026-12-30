using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RipPatch.Api;

namespace RipPatch.Desktop.Views;

public partial class TreePageView : UserControl
{
	private readonly MainWindow _owner;
	private IReadOnlyList<TreeNodeDto> _roots = [];
	private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
	private List<TreeRowData> _visibleRows = new();
	private bool _building;

	public TreePageView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		FileTree.SelectionChanged += async (_, _) => await JumpAsync();
	}

	public async Task ActivateAsync()
	{
		try
		{
			StatusDto status = await DesktopServices.Api.GetStatusAsync();
			if (!status.Loaded)
			{
				_building = true;
				_roots = [];
				_expanded.Clear();
				FileTree.ItemsSource = null;
				_building = false;
				EmptyText.Text = "尚未导入游戏。请先到「导入游戏」载入资源。";
				EmptyText.IsVisible = true;
				CountText.Text = "";
				return;
			}
			_building = true;
			IReadOnlyList<TreeNodeDto> roots = await DesktopServices.Api.GetTreeAsync();
			_roots = roots;
			_expanded.Clear();
			foreach (TreeNodeDto root in roots)
			{
				if (root.Children is { Count: > 0 })
				{
					_expanded.Add(root.Id);
				}
			}
			RebuildVisibleRows();
			_building = false;
			EmptyText.Text = "这个游戏没有可浏览的 bundle 或集合。";
			EmptyText.IsVisible = roots.Count == 0;
			CountText.Text = $"顶层 {roots.Count:N0} 项";
		}
		catch (Exception ex)
		{
			_building = false;
			EmptyText.Text = "读取资源树失败：" + ex.Message;
			EmptyText.IsVisible = true;
		}
	}

	private void RebuildVisibleRows()
	{
		List<TreeRowData> rows = new();
		AddVisibleRows(_roots, 0, rows);
		_visibleRows = rows;
		FileTree.ItemsSource = rows;
	}

	private void AddVisibleRows(IReadOnlyList<TreeNodeDto> nodes, int depth, List<TreeRowData> rows)
	{
		foreach (TreeNodeDto node in nodes)
		{
			bool expanded = _expanded.Contains(node.Id);
			rows.Add(new TreeRowData(node, depth, expanded));
			if (expanded && node.Children is { Count: > 0 })
			{
				AddVisibleRows(node.Children, depth + 1, rows);
			}
		}
	}

	private void OnExpandClick(object? sender, RoutedEventArgs e)
	{
		if (sender is not Button { DataContext: TreeRowData row } || !row.HasChildren)
		{
			return;
		}

		if (!_expanded.Add(row.Node.Id))
		{
			_expanded.Remove(row.Node.Id);
		}

		bool wasBuilding = _building;
		_building = true;
		try
		{
			RebuildVisibleRows();
			TreeRowData? replacement = _visibleRows.FirstOrDefault(candidate => ReferenceEquals(candidate.Node, row.Node));
			if (replacement is not null)
			{
				FileTree.SelectedItem = replacement;
				FileTree.ScrollIntoView(replacement);
			}
		}
		finally
		{
			_building = wasBuilding;
		}
	}

	private async Task JumpAsync()
	{
		if (_building || FileTree.SelectedItem is not TreeRowData row)
		{
			return;
		}
		if (row.Node.Kind.Equals("bundle", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		await _owner.ShowBrowseAsync(row.Node.Name);
	}
}

/// <summary>One visible row in the flattened tree; containers are created only on demand by ListBox virtualization.</summary>
public sealed class TreeRowData
{
	public TreeRowData(TreeNodeDto node, int depth, bool expanded)
	{
		Node = node;
		Depth = depth;
		IsExpanded = expanded;
	}

	public TreeNodeDto Node { get; }
	public int Depth { get; }
	public bool IsExpanded { get; }
	public string Name => Node.Name;
	public bool HasChildren => Node.Children is { Count: > 0 };
	public bool HasCount => Node.Count.HasValue;
	public string CountText => Node.Count?.ToString("N0") ?? "";
	public string Glyph => !HasChildren ? "" : IsExpanded ? "▾" : "▸";
	public Thickness Indent => new(Depth * 16, 0, 0, 0);

	public override string ToString() => CountText.Length > 0 ? $"{Name} ({CountText})" : Name;
}

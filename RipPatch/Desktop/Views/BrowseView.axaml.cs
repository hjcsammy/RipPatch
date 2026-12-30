using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using RipPatch.Api;
using RipPatch.Desktop.Controls;

namespace RipPatch.Desktop.Views;

public partial class BrowseView : UserControl
{
	private const int PageSize = 200;
	private readonly MainWindow _owner;
	private readonly ObservableCollection<AssetRowItem> _rows = new();
	private readonly List<ClassOption> _allClasses = new();
	private readonly Dictionary<string, Button> _viewerButtons = new();
	private readonly Dictionary<string, Bitmap> _thumbnailCache = new(StringComparer.Ordinal);
	private readonly HashSet<string> _thumbnailLoading = new(StringComparer.Ordinal);
	private readonly SemaphoreSlim _thumbnailGate = new(4, 4);
	private readonly DispatcherTimer _searchDebounce;
	private readonly DispatcherTimer _audioTimer;
	private readonly DispatcherTimer _modelTimer;
	private readonly DispatcherTimer _refsTimer;
	private readonly GlMeshView _glView;
	private ScrollViewer? _listScroll;

	private int _total;
	private int _searchSeq;
	private int _detailSeq;
	private int _viewerSeq;
	private bool _dataLoaded;
	private bool _loadingClasses;
	private bool _suppressClassAutoSearch;
	private bool _suppressClassFilter;
	private bool _suppressSearch;
	private bool _suppressSelection;
	private bool _hasPendingSearch;
	private bool _loadingMore;
	private bool _searchLoading;
	private int _contentSearchSeq;
	private int _textViewerSeq;
	private string _contentSearchQuery = "";
	private string _textViewerRaw = "";
	private bool _gridMode;
	private string _gridSize = "m";
	private bool _sortDesc;
	private bool _localizingSort;
	private bool _isExportingSelection;
	private bool _closing;
	private string _pendingSearchText = "";
	private string? _pendingClassName;
	private string? _currentClassName;
	private string _currentQuery = "";
	private string _sort = "class";
	private string _viewerMode = "";
	private string _viewerFullText = "";
	private AssetRowDto? _currentRow;
	private AssetDetailDto? _currentDetail;
	private Bitmap? _imageBitmap;
	private LibVLC? _libVlc;
	private MediaPlayer? _audioPlayer;
	private MediaPlayer? _videoPlayer;
	private VideoView? _videoView;
	private string? _audioPath;
	private string? _videoPath;
	private string? _vlcError;
	private bool _vlcTried;
	private string _modelStats = "";

	public BrowseView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		_glView = new GlMeshView();
		ModelHost.Content = _glView;
		AssetList.ItemsSource = _rows;
		_gridMode = _owner.Prefs.ViewMode == "grid";
		_gridSize = _owner.Prefs.GridSize is "s" or "m" or "l" ? _owner.Prefs.GridSize : "m";

		SortCombo.ItemsSource = new[]
		{
			new SortOption("class", "按类型"),
			new SortOption("name", "按名称"),
			new SortOption("pathId", "按 PathID"),
			new SortOption("collection", "按集合"),
			new SortOption("size", "按文件大小"),
			new SortOption("dimensions", "按尺寸"),
		};
		SortCombo.SelectedIndex = 0;
		SortCombo.SelectionChanged += OnSortChanged;
		BatchOpenCheck.IsChecked = _owner.Prefs.BatchOpenAfter;
		BatchOpenCheck.IsCheckedChanged += (_, _) =>
		{
			_owner.Prefs.BatchOpenAfter = BatchOpenCheck.IsChecked == true;
			PreferencesStore.Save();
		};
		BatchSubfolderCheck.IsChecked = _owner.Prefs.BatchSubfolder;
		BatchSubfolderCheck.IsCheckedChanged += (_, _) =>
		{
			_owner.Prefs.BatchSubfolder = BatchSubfolderCheck.IsChecked == true;
			PreferencesStore.Save();
		};
		BuildViewerButtons();
		ApplyViewMode();

		SearchButton.Click += async (_, _) => await RunSearchAsync();
		SearchBox.KeyDown += OnSearchKeyDown;
		SearchBox.TextChanged += OnSearchTextChanged;
		ClassList.SelectionChanged += OnClassSelectionChanged;
		ClassFilterBox.TextChanged += (_, _) => OnClassFilterChanged();
		ResetFilterButton.Click += async (_, _) => await ResetFilterAsync();
		SortDirectionButton.Click += async (_, _) => await ToggleSortDirectionAsync();
		ViewToggleButton.Click += (_, _) => ToggleViewMode();
		GridSizeButton.Click += (_, _) => CycleGridSize();
		LoadMoreButton.Click += async (_, _) => await LoadMoreAsync();
		AssetList.SelectionChanged += OnAssetSelected;
		AssetList.ContextRequested += OnAssetContextRequested;
		SelectAllLoadedButton.Click += (_, _) => SelectAllLoaded();
		InvertSelectionButton.Click += (_, _) => InvertSelection();
		ClearSelectionButton.Click += (_, _) => ClearSelection();
		SelectionFolderButton.Click += async (_, _) => await PickBatchFolderAsync();
		ExportSelectedButton.Click += async (_, _) => await ExportSelectedAsync();
		FullTextSearchButton.Click += (_, _) => OpenContentSearch();
		RefreshButton.Click += async (_, _) => await RefreshAsync();
		ContentSearchInput.KeyDown += async (_, e) =>
		{
			if (e.Key == Key.Enter)
			{
				e.Handled = true;
				await RunContentSearchAsync();
			}
		};
		RunContentSearchButton.Click += async (_, _) => await RunContentSearchAsync();
		CloseContentSearchButton.Click += (_, _) => CloseContentSearch();
		CopyTextViewerButton.Click += async (_, _) => await CopyTextAsync(_textViewerRaw);
		CloseTextViewerButton.Click += (_, _) => CloseTextViewerPanel();
		ExportFileButton.Click += async (_, _) => await ExportCurrentAsync();
		CopyNameButton.Click += async (_, _) => await CopyTextAsync(NameText.Text ?? "");
		CopyPathButton.Click += async (_, _) => await CopyTextAsync(_currentRow?.OriginalPath ?? "");
		CopyPropertiesButton.Click += async (_, _) => await CopyTextAsync(PropertiesText.Text ?? "");
		CopyViewerButton.Click += async (_, _) => await CopyTextAsync(ViewerTextBox.Text ?? "");
		FullViewerButton.Click += async (_, _) => await ShowViewerInWindowAsync();
		FieldFilterBox.TextChanged += (_, _) => ApplyFieldsFilter();

		AudioPlayButton.Click += (_, _) => ToggleAudio();
		AudioStopButton.Click += (_, _) => StopAudio();
		VideoPlayButton.Click += (_, _) => ToggleVideo();
		VideoStopButton.Click += (_, _) => StopVideo();
		RotateLeftButton.Click += (_, _) => _glView?.RotateByDegrees(-15);
		RotateRightButton.Click += (_, _) => _glView?.RotateByDegrees(15);
		Reset3DButton.Click += (_, _) => _glView?.ResetCamera();
		WireCheck.IsCheckedChanged += (_, _) => _glView?.SetWireframe(WireCheck.IsChecked == true);
		DownloadModelButton.Click += async (_, _) => await DownloadAssetFileAsync("model", "glb", "保存 GLB 模型");
		DownloadFontButton.Click += async (_, _) => await DownloadAssetFileAsync("font",
			string.IsNullOrWhiteSpace(_currentRow?.Extension) ? "ttf" : _currentRow!.Extension.TrimStart('.'), "保存字体文件");

		_searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
		_searchDebounce.Tick += async (_, _) =>
		{
			_searchDebounce.Stop();
			if (_dataLoaded && !_closing)
			{
				await StartNewSearchAsync();
			}
		};
		_audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
		_audioTimer.Tick += (_, _) => UpdateAudioUi();
		_modelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
		_modelTimer.Tick += (_, _) => UpdateModelUi();
		_refsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
		_refsTimer.Tick += async (_, _) =>
		{
			if (_viewerMode != "refs" || _currentRow is null)
			{
				_refsTimer.Stop();
				return;
			}
			await SelectViewerModeAsync("refs", _detailSeq, fromPoll: true);
		};
		_audioTimer.Start();
		_modelTimer.Start();
		DetachedFromVisualTree += (_, _) =>
		{
			_audioTimer.Stop();
			_modelTimer.Stop();
			_refsTimer.Stop();
		};
		AttachedToVisualTree += (_, _) =>
		{
			if (!_closing)
			{
				_audioTimer.Start();
				_modelTimer.Start();
			}
			Dispatcher.UIThread.Post(AttachListScroll, DispatcherPriority.Loaded);
		};
		UpdateSelectionInfo();
		SetInteractive(false);
		LoadDetailWidth();
	}

	/// <summary>Marks the catalog as stale after an import or reset.</summary>
	public void Invalidate()
	{
		_dataLoaded = false;
	}

	public async Task ActivateAsync()
	{
		LoadDetailWidth();
		ApplyViewMode();
		try
		{
			StatusDto status = await DesktopServices.Api.GetStatusAsync();
			if (!status.Loaded)
			{
				SetUnloadedUi();
				return;
			}
			if (_dataLoaded && !_hasPendingSearch)
			{
				SetInteractive(true);
				return;
			}
			SetInteractive(true);
			if (_hasPendingSearch)
			{
				_currentClassName = _pendingClassName;
				_suppressSearch = true;
				SearchBox.Text = _pendingSearchText ?? "";
				_suppressSearch = false;
				_suppressClassFilter = true;
				ClassFilterBox.Text = "";
				_suppressClassFilter = false;
				_hasPendingSearch = false;
				ResetSortToDefault();
			}
			await LoadClassesAsync(_currentClassName);
			_dataLoaded = true;
			await StartNewSearchAsync();
		}
		catch (Exception ex)
		{
			_dataLoaded = false;
			CountText.Text = "加载失败：" + ex.Message;
			ResultHintText.Text = "加载失败。";
		}
	}

	/// <summary>Called by the welcome page to jump directly into a filtered catalog.</summary>
	public void RequestSearch(string search, string? className = null)
	{
		_pendingSearchText = search ?? "";
		_pendingClassName = className;
		_hasPendingSearch = true;
	}

	public void Shutdown()
	{
		_closing = true;
		try
		{
			if (ResultsGrid.ColumnDefinitions[4].Width.Value >= 320)
			{
				_owner.Prefs.DetailWidth = ResultsGrid.ColumnDefinitions[4].Width.Value;
			}
			_owner.Prefs.ViewMode = _gridMode ? "grid" : "list";
			PreferencesStore.Save();
		}
		catch (Exception)
		{
			// Preferences must never block shutdown.
		}
		_searchDebounce.Stop();
		_audioTimer.Stop();
		_modelTimer.Stop();
		_refsTimer.Stop();
		StopAudio();
		StopVideo();
		DisposeVlc();
		_imageBitmap?.Dispose();
		_imageBitmap = null;
		_thumbnailCache.Clear();
	}

	public bool HandleEscape()
	{
		if (TextViewerPanel.IsVisible)
		{
			CloseTextViewerPanel();
			return true;
		}
		if (ContentSearchPanel.IsVisible)
		{
			CloseContentSearch();
			return true;
		}
		if (GetSelectedRows().Count > 0)
		{
			ClearSelection();
			return true;
		}
		return false;
	}

	public void SelectAllLoaded()
	{
		if (!_dataLoaded || _rows.Count == 0)
		{
			return;
		}
		foreach (AssetRowItem item in _rows)
		{
			item.IsChecked = true;
		}
		UpdateSelectionInfo();
	}


	private async Task LoadClassesAsync(string? selectedName)
	{
		try
		{
			IReadOnlyList<ClassCountDto> classes = await DesktopServices.Api.GetClassesAsync();
			_allClasses.Clear();
			_allClasses.Add(new ClassOption(null, "全部类型"));
			_allClasses.AddRange(classes.Select(c => new ClassOption(c.Name, $"{c.Name} ({c.Count:N0})")));
			ApplyClassFilter(selectedName);
		}
		catch (Exception ex)
		{
			CountText.Text = "读取类型列表失败：" + ex.Message;
		}
	}

	private void ApplyClassFilter(string? selectedName)
	{
		string filter = (ClassFilterBox.Text ?? "").Trim();
		List<ClassOption> filtered = _allClasses.Where(o =>
			o.Name is null || filter.Length == 0
			|| o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
			|| o.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
		if (filtered.Count == 0)
		{
			filtered.Add(new ClassOption(null, "全部类型"));
		}
		_loadingClasses = true;
		_suppressClassAutoSearch = true;
		try
		{
			ClassList.ItemsSource = filtered;
			ClassList.SelectedItem = filtered.FirstOrDefault(o => o.Name == selectedName)
				?? filtered.FirstOrDefault(o => o.Name is null)
				?? filtered[0];
			_currentClassName = (ClassList.SelectedItem as ClassOption)?.Name;
		}
		finally
		{
			_suppressClassAutoSearch = false;
			_loadingClasses = false;
		}
	}

	private void OnClassFilterChanged()
	{
		if (_suppressClassFilter || _loadingClasses)
		{
			return;
		}
		ApplyClassFilter(_currentClassName);
	}

	private async void OnClassSelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (_loadingClasses || _suppressClassAutoSearch)
		{
			return;
		}
		ClassOption? selected = ClassList.SelectedItem as ClassOption;
		_currentClassName = selected?.Name;
		if (!_dataLoaded)
		{
			return;
		}
		await StartNewSearchAsync();
	}

	private async void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
	{
		if (_suppressSearch || !_dataLoaded || _closing)
		{
			return;
		}
		_searchDebounce.Stop();
		_searchDebounce.Start();
	}

	private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter)
		{
			e.Handled = true;
			await RunSearchAsync();
		}
	}

	private async Task RunSearchAsync()
	{
		if (!_dataLoaded)
		{
			return;
		}
		_searchDebounce.Stop();
		await StartNewSearchAsync();
	}

	private async Task ResetFilterAsync()
	{
		if (!_dataLoaded)
		{
			return;
		}
		_searchDebounce.Stop();
		_suppressSearch = true;
		SearchBox.Text = "";
		_suppressSearch = false;
		_suppressClassFilter = true;
		ClassFilterBox.Text = "";
		_suppressClassFilter = false;
		_currentClassName = null;
		ResetSortToDefault();
		ApplyClassFilter(null);
		await StartNewSearchAsync();
	}

	private void ResetSortToDefault()
	{
		if (SortCombo.SelectedIndex != 0)
		{
			SortCombo.SelectedIndex = 0;
		}
		_sort = "class";
		_sortDesc = false;
		UpdateSortDirectionLabel();
	}

	private async void OnSortChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (_localizingSort)
		{
			return;
		}
		_sort = (SortCombo.SelectedItem as SortOption)?.Key ?? "class";
		_sortDesc = false;
		UpdateSortDirectionLabel();
		if (_dataLoaded)
		{
			await StartNewSearchAsync();
		}
	}

	/// <summary>Refreshes option labels that are not in the visual tree when ComboBox items are replaced.</summary>
	public void ApplyLanguage()
	{
		int index = SortCombo.SelectedIndex;
		_localizingSort = true;
		SortCombo.ItemsSource = new[]
		{
			new SortOption("class", DesktopLocalizer.TranslateText("按类型")),
			new SortOption("name", DesktopLocalizer.TranslateText("按名称")),
			new SortOption("pathId", DesktopLocalizer.TranslateText("按 PathID")),
			new SortOption("collection", DesktopLocalizer.TranslateText("按集合")),
			new SortOption("size", DesktopLocalizer.TranslateText("按文件大小")),
			new SortOption("dimensions", DesktopLocalizer.TranslateText("按尺寸")),
		};
		SortCombo.SelectedIndex = index < 0 ? 0 : index;
		_localizingSort = false;
	}

	private async Task ToggleSortDirectionAsync()
	{
		_sortDesc = !_sortDesc;
		UpdateSortDirectionLabel();
		if (_dataLoaded)
		{
			await StartNewSearchAsync();
		}
	}

	private void UpdateSortDirectionLabel()
	{
		SortDirectionButton.Content = _sortDesc ? "↓ 降序" : "↑ 升序";
	}

	private async Task StartNewSearchAsync()
	{
		if (!_dataLoaded)
		{
			return;
		}
		int seq = ++_searchSeq;
		_loadingMore = false;
		_searchLoading = true;
		_currentQuery = (SearchBox.Text ?? "").Trim();
		_suppressSelection = true;
		try
		{
			AssetList.SelectedItems?.Clear();
			_rows.Clear();
		}
		finally
		{
			_suppressSelection = false;
		}
		ResetPreview();
		_currentRow = null;
		_currentDetail = null;
		DetailContent.IsVisible = false;
		DetailPlaceholder.IsVisible = true;
		DetailPlaceholder.Text = "正在搜索…";
		ResultHintText.Text = "正在搜索…";
		LoadMoreButton.IsVisible = false;
		UpdateSelectionInfo();
		try
		{
			PageDto<AssetRowDto> page = await DesktopServices.Api.GetAssetsAsync(
				_currentQuery, _currentClassName, 0, PageSize,
				sort: _sort, desc: _sortDesc);
			if (seq != _searchSeq)
			{
				return;
			}
			_searchLoading = false;
			_suppressSelection = true;
			try
			{
			foreach (AssetRowDto row in page.Items)
			{
				_rows.Add(CreateRowItem(row));
			}
			}
			finally
			{
				_suppressSelection = false;
			}
			_total = page.Total;
			UpdateCountText();
			UpdateLoadMoreUi();
			UpdateSelectionInfo();
			if (_rows.Count == 0)
			{
				_currentRow = null;
				DetailContent.IsVisible = false;
				DetailPlaceholder.IsVisible = true;
				DetailPlaceholder.Text = "没有匹配的资源。换一个关键词，或把类型改回「全部类型」。";
			}
			else
			{
				_suppressSelection = true;
				AssetList.SelectedIndex = 0;
				_suppressSelection = false;
				await ShowDetailAsync(_rows[0].Row);
			}
		}
		catch (Exception ex)
		{
			if (seq == _searchSeq)
			{
				_searchLoading = false;
				CountText.Text = "搜索失败：" + ex.Message;
				ResultHintText.Text = "搜索失败。";
				DetailPlaceholder.IsVisible = true;
				DetailPlaceholder.Text = "搜索失败：" + ex.Message;
			}
		}
	}

	private async Task LoadMoreAsync()
	{
		if (!_dataLoaded || _searchLoading || _loadingMore || _rows.Count >= _total)
		{
			return;
		}
		int seq = _searchSeq;
		_loadingMore = true;
		UpdateLoadMoreUi();
		try
		{
			PageDto<AssetRowDto> page = await DesktopServices.Api.GetAssetsAsync(
				_currentQuery, _currentClassName, _rows.Count, PageSize,
				sort: _sort, desc: _sortDesc);
			if (seq != _searchSeq)
			{
				return;
			}
			HashSet<string> seen = _rows.Select(r => r.Row.CollectionPath + "\n" + r.Row.PathId).ToHashSet(StringComparer.Ordinal);
			_suppressSelection = true;
			try
			{
				foreach (AssetRowDto row in page.Items)
				{
					if (seen.Add(row.CollectionPath + "\n" + row.PathId))
					{
						_rows.Add(CreateRowItem(row));
					}
				}
			}
			finally
			{
				_suppressSelection = false;
			}
			_total = page.Items.Count == 0 ? Math.Min(page.Total, _rows.Count) : page.Total;
			UpdateCountText();
			UpdateSelectionInfo();
		}
		catch (Exception ex)
		{
			if (seq == _searchSeq)
			{
				ResultHintText.Text = "加载更多失败：" + ex.Message;
			}
		}
		finally
		{
			if (seq == _searchSeq)
			{
				_loadingMore = false;
				UpdateLoadMoreUi();
			}
		}
	}

	private void UpdateCountText()
	{
		CountText.Text = $"共 {_total:N0} 条 · 已加载 {_rows.Count:N0} 条";
	}

	private void UpdateLoadMoreUi()
	{
		LoadMoreButton.IsVisible = _rows.Count < _total;
		LoadMoreButton.IsEnabled = !_loadingMore && _rows.Count < _total;
		LoadMoreButton.Content = _loadingMore ? "加载中…" : "加载更多";
		if (_rows.Count == 0)
		{
			ResultHintText.Text = "没有匹配结果。";
		}
		else if (_rows.Count < _total)
		{
			ResultHintText.Text = $"已显示 {_rows.Count:N0} / {_total:N0} 条";
		}
		else
		{
			ResultHintText.Text = $"已显示全部 {_total:N0} 条";
		}
		if (_rows.Count > 0 && _rows.Count < _total)
		{
			Dispatcher.UIThread.Post(CheckAutoLoadMore, DispatcherPriority.Background);
		}
	}

	private void OnRowCheckClick(object? sender, RoutedEventArgs e)
	{
		UpdateSelectionInfo();
	}

	private AssetRowItem CreateRowItem(AssetRowDto row)
	{
		AssetRowItem item = new(row);
		item.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == nameof(AssetRowItem.IsChecked))
			{
				UpdateSelectionInfo();
			}
		};
		return item;
	}

	private async void OnAssetSelected(object? sender, SelectionChangedEventArgs e)
	{
		if (_suppressSelection)
		{
			return;
		}
		UpdateSelectionInfo();
		AssetRowItem? item = e.AddedItems.OfType<AssetRowItem>().LastOrDefault();
		if (item is not null)
		{
			await ShowDetailAsync(item.Row);
		}
	}

	private List<AssetRowDto> GetSelectedRows()
	{
		return _rows.Where(r => r.IsChecked).Select(r => r.Row).ToList();
	}

	private void UpdateSelectionInfo()
	{
		List<AssetRowDto> selected = GetSelectedRows();
		long bytes = selected.Sum(r => (long)(r.SizeBytes ?? 0));
		string text = $"已选 {selected.Count:N0} 个";
		if (selected.Count > 0)
		{
			text += $" · {FormatSize(bytes)}";
			if (_owner.Prefs.PerItemMs > 0)
			{
				text += $" · 预计 {FormatDuration(_owner.Prefs.PerItemMs * selected.Count)}";
			}
		}
		SelectionText.Text = text;
		bool idle = !_isExportingSelection;
		SelectAllLoadedButton.IsEnabled = idle && _dataLoaded && _rows.Count > 0;
		InvertSelectionButton.IsEnabled = idle && _dataLoaded && _rows.Count > 0;
		ClearSelectionButton.IsEnabled = idle && selected.Count > 0;
		SelectionFolderButton.IsEnabled = idle;
		ExportSelectedButton.IsEnabled = idle && selected.Count > 0 && _dataLoaded;
		BatchOpenCheck.IsEnabled = idle;
		int selectedClasses = selected.Select(r => r.ClassName).Distinct(StringComparer.Ordinal).Count();
		BatchSubfolderCheck.IsVisible = idle && selectedClasses > 1;
		BatchSubfolderCheck.IsEnabled = idle;
		string folder = _owner.Prefs.BatchFolder ?? "";
		BatchFolderText.Text = folder.Length == 0 ? "未设置批处理目录" : folder;
	}

	private void ClearSelection()
	{
		foreach (AssetRowItem item in _rows)
		{
			item.IsChecked = false;
		}
		UpdateSelectionInfo();
	}

	private void InvertSelection()
	{
		if (_rows.Count == 0)
		{
			return;
		}
		foreach (AssetRowItem item in _rows)
		{
			item.IsChecked = !item.IsChecked;
		}
		UpdateSelectionInfo();
	}

	private async Task PickBatchFolderAsync()
	{
		string? picked = await PickFolderAsync("选择批量导出目录", _owner.Prefs.BatchFolder);
		if (picked is null)
		{
			return;
		}
		_owner.Prefs.BatchFolder = picked;
		PreferencesStore.Save();
		UpdateSelectionInfo();
	}

	private async Task ExportSelectedAsync()
	{
		if (_isExportingSelection)
		{
			return;
		}
		List<AssetRowDto> rows = GetSelectedRows();
		if (rows.Count == 0)
		{
			_owner.Notify("请先勾选要导出的资源。");
			return;
		}
		string folder = _owner.Prefs.BatchFolder ?? "";
		if (folder.Length == 0)
		{
			string? picked = await PickFolderAsync("选择批量导出目录", "");
			if (picked is null)
			{
				return;
			}
			folder = picked;
			_owner.Prefs.BatchFolder = folder;
			PreferencesStore.Save();
		}
		_isExportingSelection = true;
		UpdateSelectionInfo();
		Stopwatch watch = Stopwatch.StartNew();
		int ok = 0;
		int failed = 0;
		List<string> errors = new();
		List<AssetRowDto> failedRows = new();
		bool splitByType = BatchSubfolderCheck.IsChecked == true;
		try
		{
			for (int i = 0; i < rows.Count; i++)
			{
				AssetRowDto row = rows[i];
				try
				{
					if (!long.TryParse(row.PathId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long pathId))
					{
						throw new InvalidOperationException("PathID 无效：" + row.PathId);
					}
					await DesktopServices.Api.ExportSingleAsync(new ExportSingleRequest(
						row.CollectionPath, pathId, folder, OriginalSize: false,
						Subfolder: splitByType ? row.ClassName : null));
					ok++;
				}
				catch (Exception ex)
				{
					failed++;
					failedRows.Add(row);
					if (errors.Count < 12)
					{
						errors.Add($"· {row.Name}：{ex.Message}");
					}
				}
				string eta = "";
				if (i >= 2 && i + 1 < rows.Count)
				{
					double perItem = watch.Elapsed.TotalMilliseconds / (i + 1);
					eta = " · 剩余约 " + FormatDuration(perItem * (rows.Count - i - 1));
				}
				SelectionText.Text = $"正在导出 {i + 1}/{rows.Count} · 成功 {ok} · 失败 {failed}{eta}";
			}
			watch.Stop();
			double avg = watch.Elapsed.TotalMilliseconds / Math.Max(1, rows.Count);
			_owner.Prefs.PerItemMs = _owner.Prefs.PerItemMs <= 0
				? avg
				: _owner.Prefs.PerItemMs * 0.6 + avg * 0.4;
			PreferencesStore.Save();
			if (ok > 0 && BatchOpenCheck.IsChecked == true)
			{
				try
				{
					await DesktopServices.Api.OpenFolderAsync(folder);
				}
				catch (Exception)
				{
					// Opening a folder is a convenience; the export itself succeeded.
				}
			}
			string summary = $"导出完成：成功 {ok} 个，失败 {failed} 个，用时 {FormatDuration(watch.Elapsed.TotalMilliseconds)}。\n输出目录：{folder}";
			if (errors.Count > 0)
			{
				if (failed > errors.Count)
				{
					errors.Add($"……以及另外 {failed - errors.Count} 个失败项");
				}
				await DesktopDialogs.ShowTextAsync(_owner, "批量导出结果", summary + "\n\n" + string.Join("\n", errors));
				_owner.Notify(summary.Split('\n')[0], failed > 0 && ok == 0);
			}
			else
			{
				_owner.Notify(summary.Split('\n')[0]);
			}
		}
		finally
		{
			_isExportingSelection = false;
			if (failedRows.Count == 0)
			{
				ClearSelection();
			}
			else
			{
				foreach (AssetRowItem item in _rows)
				{
					item.IsChecked = failedRows.Any(f => SameAsset(f, item.Row));
				}
			}
			UpdateSelectionInfo();
		}
	}

	private async Task ExportCurrentAsync()
	{
		if (_currentRow is null)
		{
			return;
		}
		await ExportRowAsync(_currentRow, originalSize: false, askFolder: true, openAfter: true);
	}

	private async Task ExportRowAsync(AssetRowDto row, bool originalSize, bool askFolder, bool openAfter = false)
	{
		try
		{
			string folder = _owner.Prefs.BatchFolder ?? "";
			if (askFolder || string.IsNullOrWhiteSpace(folder))
			{
				folder = await PickFolderAsync("选择导出目录", folder) ?? "";
			}
			if (string.IsNullOrWhiteSpace(folder))
			{
				return;
			}
			_owner.Prefs.BatchFolder = folder;
			PreferencesStore.Save();
			UpdateSelectionInfo();
			if (!long.TryParse(row.PathId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long pathId))
			{
				throw new InvalidOperationException("PathID 无效：" + row.PathId);
			}
			ExportSingleResult result = await DesktopServices.Api.ExportSingleAsync(new ExportSingleRequest(
				row.CollectionPath, pathId, folder, OriginalSize: originalSize));
			_owner.Notify("已导出：" + result.FilePath);
			if (openAfter)
			{
				try
				{
					await DesktopServices.Api.OpenFolderAsync(folder);
				}
				catch (Exception)
				{
					// Opening the destination is a convenience; the export already succeeded.
				}
			}
		}
		catch (Exception ex)
		{
			_owner.Notify("导出失败：" + ex.Message, true);
		}
	}

	private void OnAssetContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		AssetRowItem? item = (e.Source as StyledElement)?.DataContext as AssetRowItem
			?? AssetList.SelectedItem as AssetRowItem;
		AssetRowDto? row = item?.Row;
		if (row is null)
		{
			return;
		}
		e.Handled = true;
		ShowRowContextMenu(row);
	}

	private void ShowRowContextMenu(AssetRowDto row)
	{
		ContextMenu menu = new();
		List<AssetRowDto> selected = GetSelectedRows();
		bool rowSelected = selected.Any(r => SameAsset(r, row));
		if (rowSelected && selected.Count > 1)
		{
			AddMenuItem(menu, $"导出选中的 {selected.Count} 项", () => ExportSelectedAsync());
			menu.Items.Add(new Separator());
		}
		AddMenuItem(menu, "导出这个文件", () => ExportRowAsync(row, originalSize: false, askFolder: true));
		if (string.Equals(row.Preview, "image", StringComparison.OrdinalIgnoreCase))
		{
			AddMenuItem(menu, "导出原尺寸 / 原格式", () => ExportRowAsync(row, originalSize: true, askFolder: true));
		}
		menu.Items.Add(new Separator());
		AddMenuItem(menu, "复制名称", () => CopyTextAsync(string.IsNullOrWhiteSpace(row.Name) ? "#" + row.PathId : row.Name));
		AddMenuItem(menu, "复制路径", () => CopyTextAsync($"{row.CollectionPath} : {row.PathId}"));
		AddMenuItem(menu, "复制属性", () => CopyRowPropertiesAsync(row));
		if (string.Equals(row.Preview, "image", StringComparison.OrdinalIgnoreCase))
		{
			menu.Items.Add(new Separator());
			AddMenuItem(menu, "导出预览图（PNG）", () => ExportPreviewImageAsync(row));
		}
		menu.Placement = PlacementMode.Pointer;
		AssetList.ContextMenu = menu;
		menu.Open(AssetList);
	}

	private static void AddMenuItem(ContextMenu menu, string header, Func<Task> action)
	{
		MenuItem item = new() { Header = header };
		item.Click += async (_, _) => await action();
		menu.Items.Add(item);
	}

	private static bool SameAsset(AssetRowDto a, AssetRowDto b)
		=> a.PathId == b.PathId && a.CollectionPath == b.CollectionPath;

	private async Task CopyRowPropertiesAsync(AssetRowDto row)
	{
		try
		{
			AssetDetailDto detail = await DesktopServices.Api.GetDetailAsync(row);
			string text = string.Join(Environment.NewLine, detail.Properties.Select(p => $"{p.Name}: {p.Value}"));
			await CopyTextAsync(text);
		}
		catch (Exception ex)
		{
			_owner.Notify("读取属性失败：" + ex.Message, true);
		}
	}

	private async Task ExportPreviewImageAsync(AssetRowDto row)
	{
		try
		{
			string folder = _owner.Prefs.BatchFolder ?? "";
			if (string.IsNullOrWhiteSpace(folder))
			{
				folder = await PickFolderAsync("选择预览图保存目录", "") ?? "";
			}
			if (string.IsNullOrWhiteSpace(folder))
			{
				return;
			}
			_owner.Prefs.BatchFolder = folder;
			PreferencesStore.Save();
			byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, "image", "ext=png");
			string name = string.IsNullOrWhiteSpace(row.Name) ? "asset_" + row.PathId : row.Name;
			foreach (char bad in Path.GetInvalidFileNameChars())
			{
				name = name.Replace(bad, '_');
			}
			string path = Path.Combine(folder, name + ".png");
			for (int i = 2; File.Exists(path); i++)
			{
				path = Path.Combine(folder, $"{name}_{i}.png");
			}
			await File.WriteAllBytesAsync(path, bytes);
			_owner.Notify("已保存预览图：" + path);
		}
		catch (Exception ex)
		{
			_owner.Notify("导出预览图失败：" + ex.Message, true);
		}
	}

	private async Task<string?> PickFolderAsync(string title, string? initial)
	{
		TopLevel? top = TopLevel.GetTopLevel(this);
		if (top?.StorageProvider is null)
		{
			_owner.Notify("当前环境无法打开文件夹选择器，请先在设置里填写批处理目录。", true);
			return null;
		}
		IStorageFolder? start = null;
		try
		{
			if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
			{
				start = await top.StorageProvider.TryGetFolderFromPathAsync(initial);
			}
		}
		catch (Exception)
		{
			// Fall back to the system's default start location.
		}
		IReadOnlyList<IStorageFolder> picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
		{
			Title = title,
			AllowMultiple = false,
			SuggestedStartLocation = start,
		});
		return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
	}

	private static IBrush MutedBrush => Application.Current?.FindResource("RpMuted") as IBrush ?? new SolidColorBrush(Color.Parse("#93A2B5"));
	private static IBrush MatchBackground => Application.Current?.FindResource("RpAccentSoft") as IBrush ?? new SolidColorBrush(Color.Parse("#66FFB547"));
	private static readonly FontFamily MonoFont = new("Cascadia Mono,Consolas,monospace");

	private async Task RefreshAsync()
	{
		if (!_dataLoaded)
		{
			return;
		}
		await LoadClassesAsync(_currentClassName);
		await StartNewSearchAsync();
	}

	private void OpenContentSearch()
	{
		TextViewerPanel.IsVisible = false;
		ContentSearchPanel.IsVisible = true;
		ContentSearchInput.Focus();
		if (string.IsNullOrEmpty(ContentSearchSummaryText.Text))
		{
			ContentSearchSummaryText.Text = "输入关键词后按回车或点「搜索」。";
		}
	}

	private void CloseContentSearch()
	{
		_contentSearchSeq++;
		ContentSearchPanel.IsVisible = false;
		RunContentSearchButton.IsEnabled = true;
		RunContentSearchButton.Content = "搜索";
	}

	private async Task RunContentSearchAsync()
	{
		string query = (ContentSearchInput.Text ?? "").Trim();
		if (query.Length == 0)
		{
			ContentSearchSummaryText.Text = "请输入要搜索的关键词。";
			return;
		}
		int seq = ++_contentSearchSeq;
		ContentSearchResults.Children.Clear();
		ContentSearchSummaryText.Text = "正在搜索文本资源…";
		RunContentSearchButton.IsEnabled = false;
		RunContentSearchButton.Content = "搜索中…";
		try
		{
			// Content search is intentionally global: the old Web UI searched all text
			// resources, independent of the class filter in the browse pane.
			TextSearchResultDto result = await DesktopServices.Api.SearchTextAsync(query);
			if (seq != _contentSearchSeq)
			{
				return;
			}
			_contentSearchQuery = query;
			RenderContentSearchResult(result, query);
		}
		catch (Exception ex)
		{
			if (seq == _contentSearchSeq)
			{
				ContentSearchSummaryText.Text = "全文搜索失败：" + ex.Message;
			}
		}
		finally
		{
			if (seq == _contentSearchSeq)
			{
				RunContentSearchButton.IsEnabled = true;
				RunContentSearchButton.Content = "搜索";
			}
		}
	}

	private void RenderContentSearchResult(TextSearchResultDto result, string query)
	{
		if (result.Matched == 0)
		{
			ContentSearchSummaryText.Text = "没有找到匹配的文本资源。试试更短的关键词，或换一个词。";
			return;
		}
		string summary = $"扫描 {result.Scanned:N0} 个文本资源 · 命中 {result.Matched:N0} 个资源 · 共 {result.TotalMatches:N0} 处";
		if (result.Truncated)
		{
			summary += $"（结果已截断，还有 {result.Skipped:N0} 个资源未扫描）";
		}
		ContentSearchSummaryText.Text = summary;
		string[] terms = SplitTerms(query);
		ContentSearchResults.Children.Clear();
		foreach (TextSearchHitDto hit in result.Hits)
		{
			ContentSearchResults.Children.Add(BuildContentHitCard(hit, terms));
		}
	}

	private Control BuildContentHitCard(TextSearchHitDto hit, string[] terms)
	{
		Border card = new()
		{
			Padding = new Thickness(12),
			Background = Application.Current?.FindResource("RpPanel") as IBrush ?? new SolidColorBrush(Color.Parse("#121B27")),
			BorderBrush = Application.Current?.FindResource("RpStroke") as IBrush ?? new SolidColorBrush(Color.Parse("#263549")),
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(8),
		};
		StackPanel root = new() { Spacing = 6 };
		card.Child = root;

		Grid top = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
		Button open = new()
		{
			HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
			HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
			Padding = new Thickness(4, 2),
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
		};
		StackPanel title = new() { Spacing = 2 };
		StackPanel nameRow = new() { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
		nameRow.Children.Add(new TextBlock
		{
			Text = string.IsNullOrWhiteSpace(hit.Name) ? "#" + hit.PathId : hit.Name,
			FontWeight = FontWeight.SemiBold,
		});
		nameRow.Children.Add(new TextBlock
		{
			Text = $"{hit.MatchCount:N0} ×",
			Foreground = MutedBrush,
			FontSize = 12,
			VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
		});
		title.Children.Add(nameRow);
		string ext = string.IsNullOrWhiteSpace(hit.Extension) ? "" : " · ." + hit.Extension.TrimStart('.');
		title.Children.Add(new TextBlock
		{
			Text = $"{hit.ClassName}{ext} · {hit.Collection}",
			Foreground = MutedBrush,
			FontSize = 11,
			TextTrimming = TextTrimming.CharacterEllipsis,
		});
		open.Content = title;
		open.Click += async (_, _) => await OpenHitInBrowserAsync(hit);
		Grid.SetColumn(open, 0);
		top.Children.Add(open);
		Button view = new() { Content = "看全文", Margin = new Thickness(10, 0, 0, 0) };
		view.Classes.Add("ghost");
		view.Classes.Add("small");
		view.Click += async (_, _) => await OpenTextViewerAsync(hit, _contentSearchQuery);
		Grid.SetColumn(view, 1);
		top.Children.Add(view);
		root.Children.Add(top);

		foreach (TextSnippetDto snippet in hit.Snippets)
		{
			root.Children.Add(BuildSnippetBlock(snippet, terms));
		}
		return card;
	}

	private static Control BuildSnippetBlock(TextSnippetDto snippet, string[] terms)
	{
		Grid line = new()
		{
			ColumnDefinitions = new ColumnDefinitions("48,*"),
			Margin = new Thickness(4, 1, 4, 1),
		};
		line.Children.Add(new TextBlock
		{
			Text = snippet.Line.ToString(CultureInfo.InvariantCulture),
			Foreground = MutedBrush,
			FontSize = 11,
			FontFamily = MonoFont,
			VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
		});
		TextBlock body = new()
		{
			TextWrapping = TextWrapping.Wrap,
			FontSize = 12,
			FontFamily = MonoFont,
		};
		AppendHighlighted(body.Inlines!, snippet.Before + snippet.Match + snippet.After, terms);
		Grid.SetColumn(body, 1);
		line.Children.Add(body);
		return line;
	}

	private static string[] SplitTerms(string query)
	{
		return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	}

	private static void AppendHighlighted(InlineCollection inlines, string text, string[] terms)
	{
		if (text.Length == 0)
		{
			return;
		}
		if (terms.Length == 0)
		{
			inlines.Add(new Run(text));
			return;
		}
		string lower = text.ToLowerInvariant();
		List<(int Start, int End)> ranges = new();
		foreach (string term in terms)
		{
			string needle = term.ToLowerInvariant();
			if (needle.Length == 0)
			{
				continue;
			}
			int from = 0;
			while (from < lower.Length)
			{
				int at = lower.IndexOf(needle, from, StringComparison.Ordinal);
				if (at < 0)
				{
					break;
				}
				ranges.Add((at, at + needle.Length));
				from = at + needle.Length;
			}
		}
		ranges.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
		int cursor = 0;
		foreach ((int start, int end) in ranges)
		{
			if (start < cursor)
			{
				continue;
			}
			if (start > cursor)
			{
				inlines.Add(new Run(text[cursor..start]));
			}
			inlines.Add(new Run(text[start..end])
			{
				FontWeight = FontWeight.Bold,
				Background = MatchBackground,
			});
			cursor = end;
		}
		if (cursor < text.Length)
		{
			inlines.Add(new Run(text[cursor..]));
		}
	}

	private static AssetRowDto RowFromHit(TextSearchHitDto hit)
	{
		return new AssetRowDto(
			hit.PathId, 0, hit.ClassName, hit.Name, hit.Collection, hit.CollectionPath,
			null, hit.Extension, null, null, null, null, null, null, null, null);
	}

	private async Task OpenHitInBrowserAsync(TextSearchHitDto hit)
	{
		CloseTextViewerPanel();
		CloseContentSearch();
		if (!_dataLoaded)
		{
			return;
		}
		try
		{
			_suppressSearch = true;
			SearchBox.Text = string.IsNullOrWhiteSpace(hit.Name) ? hit.PathId : hit.Name;
			_suppressSearch = false;
			_currentClassName = null;
			ApplyClassFilter(null);
			await StartNewSearchAsync();
			AssetRowDto? row = _rows.FirstOrDefault(r =>
				r.Row.PathId == hit.PathId &&
				(string.IsNullOrEmpty(r.Row.CollectionPath) || r.Row.CollectionPath == hit.CollectionPath))?.Row;
			row ??= await DesktopServices.Api.FindAssetAsync(hit.CollectionPath, hit.PathId);
			row ??= RowFromHit(hit);
			_suppressSelection = true;
			try
			{
				AssetList.SelectedItems?.Clear();
				AssetRowItem? listItem = _rows.FirstOrDefault(r => SameAsset(r.Row, row));
				if (listItem is not null)
				{
					AssetList.SelectedItem = listItem;
				}
			}
			finally
			{
				_suppressSelection = false;
			}
			UpdateSelectionInfo();
			await ShowDetailAsync(row);
			await SelectViewerModeAsync("text", _detailSeq);
		}
		catch (Exception ex)
		{
			_owner.Notify("打开资源失败：" + ex.Message, true);
		}
	}

	private async Task OpenTextViewerAsync(TextSearchHitDto hit, string query)
	{
		int seq = ++_textViewerSeq;
		TextViewerPanel.IsVisible = true;
		TextViewerTitle.Text = string.IsNullOrWhiteSpace(hit.Name) ? "#" + hit.PathId : hit.Name;
		TextViewerMeta.Text = "正在读取全文…";
		TextViewerLines.Children.Clear();
		TextViewerLines.IsVisible = true;
		TextViewerPlainBox.IsVisible = false;
		TextViewerPlainBox.Text = "";
		_textViewerRaw = "";
		try
		{
			string text = await DesktopServices.Api.GetAssetTextAsync(RowFromHit(hit), "text");
			if (seq != _textViewerSeq)
			{
				return;
			}
			_textViewerRaw = text;
			RenderTextViewer(hit, text, query);
		}
		catch (Exception ex)
		{
			if (seq == _textViewerSeq)
			{
				TextViewerMeta.Text = "读取失败：" + ex.Message;
			}
		}
	}

	private void RenderTextViewer(TextSearchHitDto hit, string text, string query)
	{
		string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		string ext = string.IsNullOrWhiteSpace(hit.Extension) ? "" : " · ." + hit.Extension.TrimStart('.');
		TextViewerMeta.Text = $"{hit.ClassName}{ext} · {lines.Length:N0} 行 · {hit.MatchCount:N0} 处命中";
		string[] terms = SplitTerms(query);
		TextViewerLines.Children.Clear();
		if (lines.Length > 20000)
		{
			// Extremely large files stay readable without creating tens of thousands of controls.
			TextViewerPlainBox.Text = text;
			TextViewerPlainBox.IsVisible = true;
			TextViewerLines.IsVisible = false;
			return;
		}
		TextViewerPlainBox.IsVisible = false;
		TextViewerLines.IsVisible = true;
		for (int i = 0; i < lines.Length; i++)
		{
			Grid row = new()
			{
				ColumnDefinitions = new ColumnDefinitions("52,*"),
			};
			row.Children.Add(new TextBlock
			{
				Text = (i + 1).ToString(CultureInfo.InvariantCulture),
				Foreground = MutedBrush,
				FontSize = 11,
				FontFamily = MonoFont,
			});
			TextBlock code = new()
			{
				FontFamily = MonoFont,
				FontSize = 12,
				TextWrapping = TextWrapping.NoWrap,
			};
			AppendHighlighted(code.Inlines!, lines[i], terms);
			Grid.SetColumn(code, 1);
			row.Children.Add(code);
			TextViewerLines.Children.Add(row);
		}
	}

	private void CloseTextViewerPanel()
	{
		_textViewerSeq++;
		TextViewerPanel.IsVisible = false;
		_textViewerRaw = "";
		TextViewerLines.Children.Clear();
		TextViewerPlainBox.Text = "";
		TextViewerPlainBox.IsVisible = false;
	}

	private async Task ShowDetailAsync(AssetRowDto row)
	{
		int seq = ++_detailSeq;
		_viewerSeq++;
		_currentRow = row;
		_currentDetail = null;
		ResetPreview();
		DetailPlaceholder.IsVisible = false;
		DetailContent.IsVisible = true;
		NameText.Text = string.IsNullOrWhiteSpace(row.Name) ? "（未命名资源）" : row.Name;
		string size = row.SizeBytes is int bytes ? FormatSize(bytes) : "";
		string dimensions = row.Width is int w && row.Height is int h ? $"{w} × {h}" : "";
		MetaText.Text = $"{row.ClassName} · {row.Collection}"
			+ (size.Length > 0 ? " · " + size : "")
			+ (dimensions.Length > 0 ? " · " + dimensions : "")
			+ (row.OriginalPath is { Length: > 0 } original ? Environment.NewLine + original : "");
		PropertiesText.Text = "读取详情中…";
		ViewerTextBox.Text = "";
		ClearActiveViewerButton();
		try
		{
			AssetDetailDto detail = await DesktopServices.Api.GetDetailAsync(row);
			if (seq != _detailSeq)
			{
				return;
			}
			_currentDetail = detail;
			PropertiesText.Text = string.Join(Environment.NewLine, detail.Properties.Select(p => $"{p.Name}: {p.Value}"));
			HashSet<string> previews = new(detail.Previews, StringComparer.OrdinalIgnoreCase);
			UpdateViewerButtons(detail);
			string defaultViewer = previews.Contains("text") ? "text"
				: previews.Contains("json") ? "json"
				: previews.Contains("yaml") ? "yaml"
				: detail.ClassName == "MonoBehaviour" ? "fields"
				: (detail.ClassName == "GameObject" || IsComponentClass(detail.ClassName)) ? "tree"
				: "refs";
			_ = SelectViewerModeAsync(defaultViewer, seq);

			if (previews.Contains("image"))
			{
				await ShowImageAsync(row, seq);
			}
			else if (previews.Contains("audio"))
			{
				await ShowAudioAsync(row, seq);
			}
			else if (previews.Contains("video"))
			{
				await ShowVideoAsync(row, seq);
			}
			else if (previews.Contains("model"))
			{
				await ShowModelAsync(row, seq);
			}
			else if (previews.Contains("font"))
			{
				FontPanel.IsVisible = true;
				ShowNote("该资源是字体，可在下方下载字体文件，或在右侧查看数据。");
			}
			else if (!previews.Contains("text"))
			{
				ShowNote("该资源没有内置预览。属性表已在下方列出。");
			}
		}
		catch (Exception ex)
		{
			if (seq == _detailSeq)
			{
				PropertiesText.Text = "读取详情失败：" + ex.Message;
				DetailPlaceholder.IsVisible = false;
				DetailContent.IsVisible = true;
			}
		}
	}

	private void ResetPreview()
	{
		ImagePanel.IsVisible = false;
		AudioPanel.IsVisible = false;
		VideoPanel.IsVisible = false;
		ModelPanel.IsVisible = false;
		FontPanel.IsVisible = false;
		PreviewNoteText.IsVisible = false;
		PreviewNoteText.Text = "";
		ClearViewerLinks();
		_viewerFullText = "";
		FieldFilterBox.IsVisible = false;
		ViewerTextBox.Text = "";
		_refsTimer.Stop();
		PreviewImage.Source = null;
		_imageBitmap?.Dispose();
		_imageBitmap = null;
		StopAudio();
		StopVideo();
		AudioTitleText.Text = "";
		AudioProgress.Value = 0;
		AudioInfoText.Text = "";
		AudioTimeText.Text = "00:00 / 00:00";
		VideoProgress.Value = 0;
		VideoInfoText.Text = "";
		VideoTimeText.Text = "00:00 / 00:00";
		ModelInfoText.Text = "";
		_modelStats = "";
	}

	private async Task DownloadAssetFileAsync(string kind, string extension, string title)
	{
		AssetRowDto? row = _currentRow;
		TopLevel? top = TopLevel.GetTopLevel(this);
		if (row is null || top?.StorageProvider is null)
		{
			return;
		}
		try
		{
			string safeName = MakeSafeFileName(string.IsNullOrWhiteSpace(row.Name) ? row.PathId : row.Name);
			IStorageFile? file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
			{
				Title = title,
				SuggestedFileName = safeName + "." + extension,
				DefaultExtension = extension,
				ShowOverwritePrompt = true,
			});
			string? path = file?.TryGetLocalPath();
			if (string.IsNullOrWhiteSpace(path))
			{
				return;
			}
			byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, kind);
			await File.WriteAllBytesAsync(path, bytes);
			_owner.Notify("已保存：" + path);
		}
		catch (Exception ex)
		{
			_owner.Notify("保存文件失败：" + ex.Message, true);
		}
	}

	private static string MakeSafeFileName(string name)
	{
		char[] invalid = Path.GetInvalidFileNameChars();
		StringBuilder sb = new(name.Length);
		foreach (char c in name)
		{
			sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
		}
		return sb.ToString().Trim();
	}

	private void ShowNote(string text)
	{
		PreviewNoteText.Text = text;
		PreviewNoteText.IsVisible = true;
	}

	private async Task ShowImageAsync(AssetRowDto row, int seq)
	{
		byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, "image");
		if (seq != _detailSeq)
		{
			return;
		}
		try
		{
			using MemoryStream stream = new(bytes);
			Bitmap bitmap = new(stream);
			if (seq != _detailSeq)
			{
				bitmap.Dispose();
				return;
			}
			PreviewImage.Source = bitmap;
			_imageBitmap?.Dispose();
			_imageBitmap = bitmap;
			ImageInfoText.Text = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height} 像素 · {FormatSize(bytes.Length)}";
			ImagePanel.IsVisible = true;
		}
		catch (Exception ex)
		{
			ShowNote("图片解码失败：" + ex.Message);
		}
	}

	private async Task ShowAudioAsync(AssetRowDto row, int seq)
	{
		byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, "audio");
		if (seq != _detailSeq)
		{
			return;
		}
		try
		{
			string extension = DetectAudioExtension(bytes, row.Extension);
			string path = Path.Combine(GetTempDir(), $"audio_{SafeId(row.PathId)}.{extension}");
			await File.WriteAllBytesAsync(path, bytes);
			if (seq != _detailSeq)
			{
				return;
			}
			_audioPath = path;
			AudioTitleText.Text = string.IsNullOrWhiteSpace(row.Name) ? "未命名音频" : row.Name;
			AudioInfoText.Text = "正在初始化音频预览…";
			AudioTimeText.Text = "00:00 / 00:00";
			AudioProgress.Value = 0;
			AudioPanel.IsVisible = true;
			EnsureVlc();
			if (_audioPlayer is null)
			{
				AudioInfoText.Text = "音频预览不可用：" + (_vlcError ?? "LibVLC 未初始化");
				return;
			}
			PlayAudio();
		}
		catch (Exception ex)
		{
			AudioInfoText.Text = "音频加载失败：" + ex.Message;
			AudioPanel.IsVisible = true;
		}
	}

	private async Task ShowVideoAsync(AssetRowDto row, int seq)
	{
		byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, "video");
		if (seq != _detailSeq)
		{
			return;
		}
		try
		{
			string extension = DetectVideoExtension(row.Extension);
			string path = Path.Combine(GetTempDir(), $"video_{SafeId(row.PathId)}.{extension}");
			await File.WriteAllBytesAsync(path, bytes);
			if (seq != _detailSeq)
			{
				return;
			}
			_videoPath = path;
			VideoInfoText.Text = "正在初始化视频预览…";
			VideoTimeText.Text = "00:00 / 00:00";
			VideoProgress.Value = 0;
			VideoPanel.IsVisible = true;
			EnsureVlc();
			if (_videoPlayer is null || _videoView is null)
			{
				VideoInfoText.Text = "视频预览不可用：" + (_vlcError ?? "LibVLC 未初始化");
				return;
			}
			VideoHost.Content = _videoView;
			PlayVideo();
		}
		catch (Exception ex)
		{
			VideoInfoText.Text = "视频加载失败：" + ex.Message;
			VideoPanel.IsVisible = true;
		}
	}

	private void EnsureVlc()
	{
		if (_vlcTried)
		{
			return;
		}
		_vlcTried = true;
		try
		{
			Core.Initialize();
			_libVlc = new LibVLC();
			_audioPlayer = new MediaPlayer(_libVlc) { Volume = 70 };
			_videoPlayer = new MediaPlayer(_libVlc);
			_videoView = new VideoView { MediaPlayer = _videoPlayer };
		}
		catch (Exception ex)
		{
			_vlcError = $"{ex.GetType().Name}: {ex.Message}";
			_videoView = null;
			_videoPlayer = null;
			_audioPlayer = null;
		}
	}

	private void DisposeVlc()
	{
		VideoHost.Content = null;
		_videoView = null;
		try { _videoPlayer?.Dispose(); } catch (Exception) { }
		_videoPlayer = null;
		try { _audioPlayer?.Dispose(); } catch (Exception) { }
		_audioPlayer = null;
		try { _libVlc?.Dispose(); } catch (Exception) { }
		_libVlc = null;
	}

	private void PlayAudio()
	{
		if (_audioPlayer is null || _libVlc is null || string.IsNullOrEmpty(_audioPath))
		{
			return;
		}
		try
		{
			using Media media = new(_libVlc, _audioPath, FromType.FromPath);
			AudioInfoText.Text = _audioPlayer.Play(media)
				? $"LibVLC {_libVlc.Version} · 正在播放"
				: "LibVLC 未能开始播放。";
		}
		catch (Exception ex)
		{
			AudioInfoText.Text = "播放失败：" + ex.Message;
		}
	}

	private void ToggleAudio()
	{
		if (_audioPlayer is null)
		{
			return;
		}
		try
		{
			if (_audioPlayer.IsPlaying)
			{
				_audioPlayer.Pause();
			}
			else if (_audioPlayer.State == VLCState.Paused)
			{
				_audioPlayer.Play();
			}
			else
			{
				PlayAudio();
			}
		}
		catch (Exception ex)
		{
			AudioInfoText.Text = "播放控制失败：" + ex.Message;
		}
	}

	private void StopAudio()
	{
		try
		{
			_audioPlayer?.Stop();
		}
		catch (Exception)
		{
			// The player may already have been disposed during shutdown.
		}
		AudioProgress.Value = 0;
		AudioTimeText.Text = "00:00 / 00:00";
		AudioPlayButton.Content = "播放";
	}

	private void UpdateAudioUi()
	{
		if (_audioPlayer is null || !AudioPanel.IsVisible)
		{
			return;
		}
		try
		{
			long length = Math.Max(0, _audioPlayer.Length);
			long time = Math.Clamp(_audioPlayer.Time, 0, Math.Max(0, length));
			AudioProgress.Maximum = Math.Max(1, length);
			AudioProgress.Value = time;
			AudioTimeText.Text = $"{FormatTime(time)} / {FormatTime(length)}";
			AudioPlayButton.Content = _audioPlayer.IsPlaying ? "暂停" : (_audioPlayer.State == VLCState.Paused ? "继续" : "播放");
			if (_audioPlayer.State == VLCState.Ended)
			{
				AudioInfoText.Text = "播放完成。";
			}
		}
		catch (Exception)
		{
			// Ignore transient state changes while VLC is shutting down a media object.
		}
	}

	private void PlayVideo()
	{
		if (_videoPlayer is null || _libVlc is null || string.IsNullOrEmpty(_videoPath))
		{
			return;
		}
		try
		{
			using Media media = new(_libVlc, _videoPath, FromType.FromPath);
			VideoInfoText.Text = _videoPlayer.Play(media)
				? $"LibVLC {_libVlc.Version} · 正在播放"
				: "LibVLC 未能开始播放。";
		}
		catch (Exception ex)
		{
			VideoInfoText.Text = "播放失败：" + ex.Message;
		}
	}

	private void ToggleVideo()
	{
		if (_videoPlayer is null)
		{
			return;
		}
		try
		{
			if (_videoPlayer.IsPlaying)
			{
				_videoPlayer.Pause();
			}
			else if (_videoPlayer.State == VLCState.Paused)
			{
				_videoPlayer.Play();
			}
			else
			{
				PlayVideo();
			}
		}
		catch (Exception ex)
		{
			VideoInfoText.Text = "播放控制失败：" + ex.Message;
		}
	}

	private void StopVideo()
	{
		try
		{
			_videoPlayer?.Stop();
		}
		catch (Exception)
		{
			// The player may already have been disposed during shutdown.
		}
		VideoProgress.Value = 0;
		VideoTimeText.Text = "00:00 / 00:00";
		VideoPlayButton.Content = "播放";
	}

	private void UpdateVideoUi()
	{
		if (_videoPlayer is null || !VideoPanel.IsVisible)
		{
			return;
		}
		try
		{
			long length = Math.Max(0, _videoPlayer.Length);
			long time = Math.Clamp(_videoPlayer.Time, 0, Math.Max(0, length));
			VideoProgress.Maximum = Math.Max(1, length);
			VideoProgress.Value = time;
			VideoTimeText.Text = $"{FormatTime(time)} / {FormatTime(length)}";
			VideoPlayButton.Content = _videoPlayer.IsPlaying ? "暂停" : (_videoPlayer.State == VLCState.Paused ? "继续" : "播放");
			if (_videoPlayer.State == VLCState.Ended)
			{
				VideoInfoText.Text = "播放完成。";
			}
		}
		catch (Exception)
		{
			// Ignore transient state changes while VLC is shutting down a media object.
		}
	}

	private static string DetectVideoExtension(string? fallback)
	{
		string ext = (fallback ?? "").TrimStart('.').ToLowerInvariant();
		return ext.Length is > 0 and <= 5 && ext.All(char.IsLetterOrDigit) ? ext : "mp4";
	}

	private async Task ShowModelAsync(AssetRowDto row, int seq)
	{
		byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, "model");
		if (seq != _detailSeq)
		{
			return;
		}
		try
		{
			string path = Path.Combine(GetTempDir(), $"model_{SafeId(row.PathId)}.glb");
			await File.WriteAllBytesAsync(path, bytes);
			if (seq != _detailSeq)
			{
				return;
			}
			GlbMesh mesh = GlbMesh.Load(path);
			_modelStats = $"{mesh.VertexCount:N0} 个顶点 · {mesh.TriangleCount:N0} 个三角形 · {FormatSize(bytes.Length)}";
			_glView.SetMesh(mesh);
			ModelInfoText.Text = _modelStats + " · 正在初始化 OpenGL…";
			ModelPanel.IsVisible = true;
		}
		catch (Exception ex)
		{
			ShowNote("3D 模型加载失败：" + ex.Message);
		}
	}

	private void UpdateModelUi()
	{
		if (!ModelPanel.IsVisible)
		{
			return;
		}
		if (!string.IsNullOrEmpty(_glView.ErrorInfo))
		{
			ModelInfoText.Text = "3D 渲染出错：" + _glView.ErrorInfo;
			return;
		}
		if (_glView.RenderedFrames > 0)
		{
			ModelInfoText.Text = $"{_modelStats} · {_glView.BackendInfo} · 已渲染 {_glView.RenderedFrames} 帧";
		}
	}

	private void BuildViewerButtons()
	{
		(string Key, string Label)[] modes =
		{
			("text", "原文"), ("json", "JSON"), ("yaml", "YAML"),
			("fields", "脚本字段"), ("tree", "组件树"), ("refs", "反向引用"),
		};
		foreach ((string key, string label) in modes)
		{
			string mode = key;
			Button button = new() { Content = label, Margin = new Thickness(0, 0, 5, 5) };
			button.Classes.Add("viewerTab");
			button.Click += async (_, _) => await SelectViewerModeAsync(mode, _detailSeq);
			_viewerButtons[mode] = button;
			ViewerModesPanel.Children.Add(button);
		}
	}

	private void ClearActiveViewerButton()
	{
		_viewerMode = "";
		foreach (Button button in _viewerButtons.Values)
		{
			button.Classes.Remove("selectedTab");
		}
		ViewerCaptionText.Text = "文本 / 数据";
		FieldFilterBox.IsVisible = false;
	}

	private void ApplyFieldsFilter()
	{
		if (_viewerMode != "fields")
		{
			FieldFilterBox.IsVisible = false;
			ViewerTextBox.Text = _viewerFullText;
			return;
		}
		FieldFilterBox.IsVisible = true;
		string filter = (FieldFilterBox.Text ?? "").Trim();
		if (filter.Length == 0)
		{
			ViewerTextBox.Text = _viewerFullText;
			return;
		}
		string[] lines = _viewerFullText.Replace("\r", "").Split('\n');
		string[] matches = lines.Where(line => line.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
		ViewerTextBox.Text = matches.Length == 0
			? $"筛选「{filter}」：没有匹配的字段。"
			: $"筛选「{filter}」：匹配 {matches.Length} 行\n\n" + string.Join("\n", matches);
	}

	private static readonly string[] ComponentSuffixes =
	{
		"Transform", "Renderer", "Collider", "Behaviour", "Canvas", "Animator", "Graphic", "Image",
		"Text", "Button", "Slider", "Toggle", "Scrollbar", "LayoutGroup", "Mask", "Filter", "Effects",
		"RectTransform",
	};

	private static bool IsComponentClass(string? className)
	{
		if (string.IsNullOrEmpty(className))
		{
			return false;
		}
		return ComponentSuffixes.Any(suffix => className.EndsWith(suffix, StringComparison.Ordinal))
			|| className == "MonoBehaviour";
	}

	private void UpdateViewerButtons(AssetDetailDto detail)
	{
		HashSet<string> previews = new(detail.Previews, StringComparer.OrdinalIgnoreCase);
		bool hasTree = detail.ClassName == "GameObject" || IsComponentClass(detail.ClassName);
		foreach ((string mode, Button button) in _viewerButtons)
		{
			button.IsVisible = mode switch
			{
				"text" => previews.Contains("text"),
				"json" => previews.Contains("json"),
				"yaml" => previews.Contains("yaml"),
				"fields" => detail.ClassName == "MonoBehaviour",
				"tree" => hasTree,
				"refs" => true,
				_ => false,
			};
		}
	}

	private async Task SelectViewerModeAsync(string mode, int detailSeq, bool fromPoll = false)
	{
		if (_currentRow is null || detailSeq != _detailSeq)
		{
			return;
		}
		AssetRowDto row = _currentRow;
		int seq = ++_viewerSeq;
		_viewerMode = mode;
		foreach ((string key, Button button) in _viewerButtons)
		{
			if (key == mode)
			{
				button.Classes.Add("selectedTab");
			}
			else
			{
				button.Classes.Remove("selectedTab");
			}
		}
		ViewerCaptionText.Text = "文本 / 数据 · " + (mode switch
		{
			"text" => "原文",
			"json" => "JSON",
			"yaml" => "YAML",
			"fields" => "脚本字段",
			"tree" => "组件树",
			"refs" => "反向引用",
			_ => mode,
		});
		_refsTimer.Stop();
		ClearViewerLinks();
		if (!fromPoll)
		{
			ViewerTextBox.Text = "读取中…";
		}
		try
		{
			string text;
			switch (mode)
			{
				case "text":
					text = await DesktopServices.Api.GetAssetTextAsync(row, "text");
					if (string.IsNullOrEmpty(text))
					{
						text = "（没有文本内容）";
					}
					break;
				case "json":
					text = await DesktopServices.Api.GetAssetTextAsync(row, "json");
					if (string.IsNullOrEmpty(text))
					{
						text = "（没有 JSON 数据）";
					}
					break;
				case "yaml":
					text = await DesktopServices.Api.GetAssetTextAsync(row, "yaml");
					if (string.IsNullOrEmpty(text))
					{
						text = "（没有 YAML 数据）";
					}
					break;
				case "fields":
					MonoFieldsDto fields = await DesktopServices.Api.GetFieldsAsync(row);
					text = FormatFields(fields);
					AddFieldLinks(fields.Root);
					break;
				case "tree":
					ComponentTreeDto? tree = await DesktopServices.Api.GetComponentTreeAsync(row);
					text = tree is null
						? "这个资源没有组件树（它不是 GameObject 或组件）。"
						: FormatComponentTree(tree);
					if (tree is not null)
					{
						AddComponentTreeLinks(tree);
					}
					break;
				case "refs":
					AssetReferrersDto refs = await DesktopServices.Api.GetReferrersAsync(row, 200);
					text = FormatReferrers(refs);
					AddReferrerLinks(refs);
					if (refs.State is "idle" or "building")
					{
						_refsTimer.Start();
					}
					break;
				default:
					text = "不支持的查看模式。";
					break;
			}
			if (seq != _viewerSeq || detailSeq != _detailSeq)
			{
				return;
			}
			_viewerFullText = text;
			ApplyFieldsFilter();
		}
		catch (Exception ex)
		{
			if (seq == _viewerSeq && detailSeq == _detailSeq)
			{
				ViewerTextBox.Text = "读取失败：" + ex.Message;
			}
		}
	}

	private static string FormatFields(MonoFieldsDto dto)
	{
		if (!dto.IsAvailable)
		{
			return string.IsNullOrWhiteSpace(dto.Message) ? "无法读取脚本字段。" : dto.Message;
		}
		if (dto.Root is null)
		{
			return $"字段数：{dto.FieldCount}。没有可显示的字段。";
		}
		StringBuilder text = new();
		text.AppendLine($"字段数：{dto.FieldCount}");
		text.AppendLine();
		AppendField(text, dto.Root, 0);
		return text.ToString();
	}

	private static void AppendField(StringBuilder text, MonoFieldDto field, int depth)
	{
		string indent = new(' ', depth * 2);
		text.Append(indent).Append(field.Name).Append(" : ").Append(field.Type).Append(" = ").AppendLine(field.Value);
		if (field.IsReference && !string.IsNullOrWhiteSpace(field.RefPathId))
		{
			text.Append(indent).Append("  → PathID ").AppendLine(field.RefPathId);
		}
		if (field.Children is { Count: > 0 })
		{
			foreach (MonoFieldDto child in field.Children)
			{
				AppendField(text, child, depth + 1);
			}
		}
	}

	private static string FormatComponentTree(ComponentTreeDto root)
	{
		StringBuilder text = new();
		text.AppendLine("组件树：");
		AppendTreeNode(text, root, 0);
		return text.ToString();
	}

	private static void AppendTreeNode(StringBuilder text, ComponentTreeDto node, int depth)
	{
		string indent = new(' ', depth * 2);
		text.Append(indent).Append(node.Name);
		if (!string.IsNullOrWhiteSpace(node.ClassName))
		{
			text.Append(" [").Append(node.ClassName).Append(']');
		}
		text.Append(" · PathID=").Append(node.PathId);
		if (!string.IsNullOrWhiteSpace(node.CollectionPath))
		{
			text.Append(" · ").Append(node.CollectionPath);
		}
		text.AppendLine();
		foreach (ComponentTreeDto child in node.Children)
		{
			AppendTreeNode(text, child, depth + 1);
		}
	}

	private static string FormatReferrers(AssetReferrersDto dto)
	{
		if (dto.State == "failed")
		{
			return "反向引用索引建立失败：" + (dto.Error ?? "未知错误");
		}
		if (dto.State is not "ready")
		{
			return $"正在建立反向引用索引…\n已扫描 {dto.Indexed:N0} / {dto.TotalAssets:N0} 个资源。";
		}
		StringBuilder text = new();
		text.AppendLine($"索引就绪 · 已扫描 {dto.Indexed:N0} / {dto.TotalAssets:N0} 个资源");
		text.AppendLine($"引用方 {dto.TotalReferrers:N0} 个 · 引用字段 {dto.TotalReferences:N0} 处" + (dto.Truncated ? " · 结果已截断" : ""));
		text.AppendLine();
		if (dto.Items.Count == 0)
		{
			text.AppendLine("没有资源引用当前资源。");
			return text.ToString();
		}
		foreach (AssetReferrerDto item in dto.Items)
		{
			text.AppendLine($"[{item.ClassName}] {item.Name} · {item.Collection} · PathID={item.PathId} · 引用 {item.ReferenceCount} 处");
			if (item.Fields.Count > 0)
			{
				text.AppendLine("    字段：" + string.Join(", ", item.Fields));
			}
		}
		return text.ToString();
	}

	private void ClearViewerLinks()
	{
		ViewerLinksPanel.Children.Clear();
		ViewerLinksPanel.IsVisible = false;
	}

	private void AddViewerLink(string label, int indent, string? collectionPath, string pathId)
	{
		if (string.IsNullOrWhiteSpace(pathId) || ViewerLinksPanel.Children.Count >= 200)
		{
			return;
		}
		Button button = new()
		{
			Content = label,
			HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
			Margin = new Thickness(Math.Min(indent, 8) * 14, 0, 0, 0),
		};
		button.Classes.Add("ghost");
		button.Classes.Add("small");
		button.Click += async (_, _) => await OpenLinkedAssetAsync(collectionPath, pathId);
		ViewerLinksPanel.Children.Add(button);
		ViewerLinksPanel.IsVisible = true;
	}

	private void AddFieldLinks(MonoFieldDto? field)
	{
		if (field is null)
		{
			return;
		}
		if (field.IsReference && !string.IsNullOrWhiteSpace(field.RefPathId))
		{
			AddViewerLink($"↳ {field.Name} → PathID {field.RefPathId}", 0, _currentRow?.CollectionPath, field.RefPathId);
		}
		if (field.Children is { Count: > 0 })
		{
			foreach (MonoFieldDto child in field.Children)
			{
				AddFieldLinks(child);
			}
		}
	}

	private void AddComponentTreeLinks(ComponentTreeDto node, int depth = 0)
	{
		string label = "↳ " + (string.IsNullOrWhiteSpace(node.Name) ? node.ClassName : node.Name);
		if (!string.IsNullOrWhiteSpace(node.ClassName))
		{
			label += " [" + node.ClassName + "]";
		}
		AddViewerLink(label, depth, node.CollectionPath ?? _currentRow?.CollectionPath, node.PathId);
		foreach (ComponentTreeDto child in node.Children)
		{
			AddComponentTreeLinks(child, depth + 1);
		}
	}

	private void AddReferrerLinks(AssetReferrersDto dto)
	{
		if (dto.State != "ready")
		{
			return;
		}
		foreach (AssetReferrerDto item in dto.Items)
		{
			AddViewerLink($"[{item.ClassName}] {item.Name} · 引用 {item.ReferenceCount} 处", 0, item.CollectionPath, item.PathId);
		}
	}

	private async Task OpenLinkedAssetAsync(string? collectionPath, string pathId)
	{
		try
		{
			AssetRowDto? row = await DesktopServices.Api.FindAssetAsync(collectionPath ?? "", pathId);
			if (row is null)
			{
				row = await DesktopServices.Api.FindAssetAsync("", pathId);
			}
			if (row is null)
			{
				_owner.Notify("找不到链接的资源（PathID " + pathId + "）。", true);
				return;
			}
			AssetRowItem? item = _rows.FirstOrDefault(r => SameAsset(r.Row, row));
			if (item is not null)
			{
				_suppressSelection = true;
				try
				{
					AssetList.SelectedItem = item;
				}
				finally
				{
					_suppressSelection = false;
				}
			}
			await ShowDetailAsync(row);
		}
		catch (Exception ex)
		{
			_owner.Notify("打开链接资源失败：" + ex.Message, true);
		}
	}

	private async Task CopyTextAsync(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			_owner.Notify("没有可复制的内容。");
			return;
		}
		bool copied = await DesktopDialogs.CopyTextAsync(TopLevel.GetTopLevel(this), text);
		_owner.Notify(copied ? "已复制到剪贴板。" : "复制到剪贴板失败。", !copied);
	}

	private async Task ShowViewerInWindowAsync()
	{
		string text = ViewerTextBox.Text ?? "";
		if (text.Length == 0)
		{
			_owner.Notify("当前查看器没有内容。");
			return;
		}
		await DesktopDialogs.ShowTextAsync(_owner, (NameText.Text ?? "资源") + " · " + ViewerCaptionText.Text, text);
	}

	private void ToggleViewMode()
	{
		_gridMode = !_gridMode;
		_owner.Prefs.ViewMode = _gridMode ? "grid" : "list";
		PreferencesStore.Save();
		ApplyViewMode();
	}

	private void ApplyViewMode()
	{
		_gridMode = _owner.Prefs.ViewMode == "grid";
		if (this.Resources.TryGetValue(_gridMode ? "TileTemplate" : "RowTemplate", out object? template)
			&& template is IDataTemplate dataTemplate)
		{
			AssetList.ItemTemplate = dataTemplate;
		}
		if (this.Resources.TryGetValue(_gridMode ? "TilesPanel" : "RowsPanel", out object? panel)
			&& panel is ITemplate<Panel?> panelTemplate)
		{
			AssetList.ItemsPanel = panelTemplate;
		}
		ViewToggleButton.Content = _gridMode ? "列表视图" : "网格视图";
		ApplyGridSize();
	}

	private void CycleGridSize()
	{
		string[] order = { "s", "m", "l" };
		int index = Array.IndexOf(order, _gridSize);
		_gridSize = order[(Math.Max(index, 0) + 1) % order.Length];
		_owner.Prefs.GridSize = _gridSize;
		PreferencesStore.Save();
		ApplyGridSize();
	}

	private void ApplyGridSize()
	{
		(string id, double width, double height) = _gridSize switch
		{
			"s" => ("s", 108d, 104d),
			"l" => ("l", 208d, 182d),
			_ => ("m", 152d, 142d),
		};
		Resources["TileWidth"] = width;
		Resources["TileHeight"] = height;
		GridSizeButton.Content = id.ToUpperInvariant();
		ToolTip.SetTip(GridSizeButton, $"网格尺寸：{id.ToUpperInvariant()}（点击切换 S / M / L）");
	}

	private void AttachListScroll()
	{
		if (_listScroll is not null || _closing)
		{
			return;
		}
		_listScroll = AssetList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
		if (_listScroll is not null)
		{
			_listScroll.ScrollChanged += OnListScrollChanged;
		}
	}

	private void OnListScrollChanged(object? sender, ScrollChangedEventArgs e)
	{
		if (sender is ScrollViewer scroll
			&& scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height < 800)
		{
			_ = LoadMoreAsync();
		}
	}

	private void CheckAutoLoadMore()
	{
		if (!_dataLoaded || _loadingMore || _rows.Count == 0 || _rows.Count >= _total)
		{
			return;
		}
		AttachListScroll();
		if (_listScroll is { } scroll
			&& scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height < 800)
		{
			_ = LoadMoreAsync();
		}
	}

	private void LoadDetailWidth()
	{
		double width = Math.Clamp(_owner.Prefs.DetailWidth, 320, 760);
		ResultsGrid.ColumnDefinitions[4].Width = new GridLength(width);
	}

	private void OnTileImageLoaded(object? sender, RoutedEventArgs e)
	{
		if (sender is Image image)
		{
			_ = LoadThumbnailAsync(image);
		}
	}

	private void OnTileImageDataContextChanged(object? sender, EventArgs e)
	{
		if (sender is Image image)
		{
			_ = LoadThumbnailAsync(image);
		}
	}

	private async Task LoadThumbnailAsync(Image image)
	{
		if (image.DataContext is not AssetRowItem item)
		{
			return;
		}
		AssetRowDto row = item.Row;
		string key = row.CollectionPath + "\n" + row.PathId;
		if (_thumbnailCache.TryGetValue(key, out Bitmap? cached))
		{
			if (image.DataContext is AssetRowItem current && ThumbKey(current.Row) == key)
			{
				image.Source = cached;
			}
			return;
		}
		if (!string.Equals(row.Preview, "image", StringComparison.OrdinalIgnoreCase))
		{
			image.Source = null;
			return;
		}
		if (!_thumbnailLoading.Add(key))
		{
			return;
		}
		try
		{
			await _thumbnailGate.WaitAsync();
			try
			{
				if (!_thumbnailCache.TryGetValue(key, out cached))
				{
					byte[] bytes = await DesktopServices.Api.GetAssetBytesAsync(row, "image");
					using MemoryStream stream = new(bytes);
					cached = Bitmap.DecodeToWidth(stream, 232);
					if (_thumbnailCache.Count >= 800)
					{
						_thumbnailCache.Clear();
					}
					_thumbnailCache[key] = cached;
				}
			}
			finally
			{
				_thumbnailGate.Release();
			}
			if (_closing)
			{
				return;
			}
			if (image.DataContext is AssetRowItem current && ThumbKey(current.Row) == key)
			{
				image.Source = cached;
			}
		}
		catch (Exception)
		{
			// A broken thumbnail must never break the list. Keep the placeholder empty.
		}
		finally
		{
			_thumbnailLoading.Remove(key);
		}
	}

	private static string ThumbKey(AssetRowDto row) => row.CollectionPath + "\n" + row.PathId;

	private void SetInteractive(bool enabled)
	{
		SearchBox.IsEnabled = enabled;
		SearchButton.IsEnabled = enabled;
		SortCombo.IsEnabled = enabled;
		SortDirectionButton.IsEnabled = enabled;
		ResetFilterButton.IsEnabled = enabled;
		ClassList.IsEnabled = enabled;
		ClassFilterBox.IsEnabled = enabled;
		FullTextSearchButton.IsEnabled = enabled;
		RefreshButton.IsEnabled = enabled;
		ViewToggleButton.IsEnabled = true;
		if (!enabled)
		{
			LoadMoreButton.IsVisible = false;
		}
	}

	private void SetUnloadedUi()
	{
		_dataLoaded = false;
		_searchDebounce.Stop();
		_searchSeq++;
		_detailSeq++;
		_viewerSeq++;
		_suppressSelection = true;
		try
		{
			AssetList.SelectedItems?.Clear();
			_rows.Clear();
		}
		finally
		{
			_suppressSelection = false;
		}
		ResetPreview();
		_currentRow = null;
		_currentDetail = null;
		DetailContent.IsVisible = false;
		DetailPlaceholder.IsVisible = true;
		DetailPlaceholder.Text = "尚未导入游戏。请先到「导入游戏」载入资源。";
		CountText.Text = "尚未导入游戏";
		ResultHintText.Text = "";
		LoadMoreButton.IsVisible = false;
		_total = 0;
		_allClasses.Clear();
		ClassList.ItemsSource = null;
		SetInteractive(false);
		UpdateSelectionInfo();
	}

	private static string DetectAudioExtension(byte[] bytes, string? fallback)
	{
		if (bytes.Length >= 4 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F') return "wav";
		if (bytes.Length >= 4 && bytes[0] == (byte)'O' && bytes[1] == (byte)'g' && bytes[2] == (byte)'g' && bytes[3] == (byte)'S') return "ogg";
		if (bytes.Length >= 3 && bytes[0] == (byte)'I' && bytes[1] == (byte)'D' && bytes[2] == (byte)'3') return "mp3";
		if (bytes.Length >= 2 && bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0) return "mp3";
		if (bytes.Length >= 4 && bytes[0] == (byte)'f' && bytes[1] == (byte)'L' && bytes[2] == (byte)'a' && bytes[3] == (byte)'C') return "flac";
		string ext = (fallback ?? "").TrimStart('.').ToLowerInvariant();
		return ext.Length is > 0 and <= 5 && ext.All(char.IsLetterOrDigit) ? ext : "bin";
	}

	private static string SafeId(string id) => new(id.Where(char.IsLetterOrDigit).ToArray());

	private static string GetTempDir()
	{
		string dir = Path.Combine(Path.GetTempPath(), "RipPatch", "DesktopPreview");
		Directory.CreateDirectory(dir);
		return dir;
	}

	private static string FormatSize(long bytes)
	{
		if (bytes < 1024) return bytes + " B";
		if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.#") + " KB";
		if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576d).ToString("0.##") + " MB";
		return (bytes / 1073741824d).ToString("0.##") + " GB";
	}

	private static string FormatTime(long ms)
	{
		TimeSpan t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
		return t.TotalHours >= 1 ? t.ToString(@"hh\:mm\:ss") : t.ToString(@"mm\:ss");
	}

	private static string FormatDuration(double ms)
	{
		if (ms < 1000)
		{
			return $"{ms:0} ms";
		}
		TimeSpan t = TimeSpan.FromMilliseconds(ms);
		return t.TotalMinutes >= 1 ? $"{t.Minutes} 分 {t.Seconds} 秒" : $"{t.TotalSeconds:0.#} 秒";
	}

	private sealed class SortOption
	{
		public SortOption(string key, string label)
		{
			Key = key;
			Label = label;
		}
		public string Key { get; }
		public string Label { get; }
		public override string ToString() => Label;
	}

	private sealed class ClassOption
	{
		public ClassOption(string? name, string label)
		{
			Name = name;
			Label = label;
		}
		public string? Name { get; }
		public string Label { get; }
		public override string ToString() => Label;
	}
}

public sealed class AssetRowItem : INotifyPropertyChanged
{
	private bool _isChecked;

	public AssetRowItem(AssetRowDto row)
	{
		Row = row;
	}

	public AssetRowDto Row { get; }
	public string PathId => Row.PathId;
	public string ClassName => Row.ClassName;
	public string Name => Row.Name;
	public string Collection => Row.Collection;
	public string CollectionPath => Row.CollectionPath;
	public string SizeText => Row.SizeBytes is int bytes ? FormatBytes(bytes) : "";
	public string DimensionsText => Row.Width is int width && Row.Height is int height ? $"{width} × {height}" : "";

	public bool IsChecked
	{
		get => _isChecked;
		set
		{
			if (_isChecked == value)
			{
				return;
			}
			_isChecked = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public override string ToString() => $"{Name} ({ClassName})";

	private static string FormatBytes(long bytes)
	{
		if (bytes < 1024) return bytes + " B";
		if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.#") + " KB";
		if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576d).ToString("0.##") + " MB";
		return (bytes / 1073741824d).ToString("0.##") + " GB";
	}
}

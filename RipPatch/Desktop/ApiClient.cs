using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using RipPatch.Api;

namespace RipPatch.Desktop;

/// <summary>
/// HTTP client for the existing loopback API. Keeping the desktop UI on the same
/// endpoints as the browser UI means both shells share one implementation of
/// import, export, preview and settings logic.
/// </summary>
internal sealed class ApiClient
{
	private readonly HttpClient _http;
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		PropertyNameCaseInsensitive = true,
	};

	private sealed record LogResponse(IReadOnlyList<LogEntryDto> Items, long LastSeq);

	public ApiClient(string address)
	{
		_http = new HttpClient { BaseAddress = new Uri(address.TrimEnd('/') + "/") };
	}

	private async Task<T> GetJsonAsync<T>(string relative)
	{
		using HttpResponseMessage response = await _http.GetAsync(relative);
		await EnsureSuccessAsync(response);
		T? value = await response.Content.ReadFromJsonAsync<T>(JsonOptions);
		return value ?? throw new InvalidOperationException("后端返回了空响应。");
	}

	private async Task<T> PostJsonAsync<T>(string relative, object body)
	{
		using HttpResponseMessage response = await _http.PostAsJsonAsync(relative, body, JsonOptions);
		await EnsureSuccessAsync(response);
		T? value = await response.Content.ReadFromJsonAsync<T>(JsonOptions);
		return value ?? throw new InvalidOperationException("后端返回了空响应。");
	}

	private async Task PostAsync(string relative, object? body = null)
	{
		using HttpResponseMessage response = body is null
			? await _http.PostAsync(relative, null)
			: await _http.PostAsJsonAsync(relative, body, JsonOptions);
		await EnsureSuccessAsync(response);
	}

	private static async Task EnsureSuccessAsync(HttpResponseMessage response)
	{
		if (response.IsSuccessStatusCode)
		{
			return;
		}
		string raw = await response.Content.ReadAsStringAsync();
		string message = raw;
		try
		{
			using JsonDocument document = JsonDocument.Parse(raw);
			if (document.RootElement.TryGetProperty("error", out JsonElement error))
			{
				message = error.GetString() ?? raw;
			}
		}
		catch (JsonException)
		{
			// Plain-text or HTML error body.
		}
		throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
			? $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}"
			: message);
	}

	private static string AssetQuery(string endpoint, AssetRowDto row, string? extra = null)
	{
		string query = $"api/assets/{endpoint}?path={Uri.EscapeDataString(row.CollectionPath)}&pathId={Uri.EscapeDataString(row.PathId)}";
		return extra is null ? query : query + "&" + extra;
	}

	private async Task<string> GetTextAsync(string relative)
	{
		using HttpResponseMessage response = await _http.GetAsync(relative);
		if (response.StatusCode == HttpStatusCode.NoContent)
		{
			return "";
		}
		await EnsureSuccessAsync(response);
		return await response.Content.ReadAsStringAsync();
	}

	public async Task<StatusDto> GetStatusAsync() => await GetJsonAsync<StatusDto>("api/status");
	public async Task<StatsDto> GetStatsAsync() => await GetJsonAsync<StatsDto>("api/stats");
	public async Task<AboutDto> GetAboutAsync() => await GetJsonAsync<AboutDto>("api/about");
	public async Task<SettingsDto> GetSettingsAsync() => await GetJsonAsync<SettingsDto>("api/settings");
	public async Task<IReadOnlyList<ClassCountDto>> GetClassesAsync() => await GetJsonAsync<ClassCountDto[]>("api/classes");
	public async Task<IReadOnlyList<PresetDto>> GetPresetsAsync() => await GetJsonAsync<PresetDto[]>("api/presets");
	public async Task<IReadOnlyList<TreeNodeDto>> GetTreeAsync() => await GetJsonAsync<TreeNodeDto[]>("api/tree");
	public async Task<UiTextDto> GetUiTextAsync() => await GetJsonAsync<UiTextDto>("api/text");
	public async Task<UiTextDto> SetLanguageAsync(string? language)
		=> await PostJsonAsync<UiTextDto>("api/language", new LanguageRequest(language));
	public async Task<UpdateCheckDto> CheckUpdateAsync() => await GetJsonAsync<UpdateCheckDto>("api/update/check");
	public async Task<HealthReportDto> GetHealthAsync(bool shaders = false)
		=> await GetJsonAsync<HealthReportDto>(shaders ? "api/health?shaders=true" : "api/health");

	public async Task<PageDto<AssetRowDto>> GetAssetsAsync(
		string? search, string? className, int offset, int limit = 200,
		string? collection = null, string? sort = null, bool desc = false,
		string? path = null, string? pathId = null)
	{
		StringBuilder query = new("api/assets?");
		query.Append("offset=").Append(offset).Append("&limit=").Append(limit);
		if (!string.IsNullOrWhiteSpace(search))
		{
			query.Append("&q=").Append(Uri.EscapeDataString(search.Trim()));
		}
		if (!string.IsNullOrWhiteSpace(className))
		{
			query.Append("&class=").Append(Uri.EscapeDataString(className));
		}
		if (!string.IsNullOrWhiteSpace(collection))
		{
			query.Append("&collection=").Append(Uri.EscapeDataString(collection));
		}
		if (!string.IsNullOrWhiteSpace(sort))
		{
			query.Append("&sort=").Append(Uri.EscapeDataString(sort));
			if (desc)
			{
				query.Append("&desc=true");
			}
		}
		if (!string.IsNullOrWhiteSpace(pathId))
		{
			query.Append("&pathId=").Append(Uri.EscapeDataString(pathId));
			if (!string.IsNullOrWhiteSpace(path))
			{
				query.Append("&path=").Append(Uri.EscapeDataString(path));
			}
		}
		else if (!string.IsNullOrWhiteSpace(path))
		{
			query.Append("&path=").Append(Uri.EscapeDataString(path));
		}
		return await GetJsonAsync<PageDto<AssetRowDto>>(query.ToString());
	}

	/// <summary>Resolve one asset by its stable key (used by tree/referrer jumps).</summary>
	public async Task<AssetRowDto?> FindAssetAsync(string collectionPath, string pathId)
	{
		if (string.IsNullOrWhiteSpace(pathId))
		{
			return null;
		}
		PageDto<AssetRowDto> page = await GetJsonAsync<PageDto<AssetRowDto>>(
			$"api/assets?path={Uri.EscapeDataString(collectionPath)}&pathId={Uri.EscapeDataString(pathId)}&limit=1");
		return page.Items.FirstOrDefault();
	}

	public Task<AssetDetailDto> GetDetailAsync(AssetRowDto row)
		=> GetJsonAsync<AssetDetailDto>(AssetQuery("detail", row));

	public Task<string> GetAssetTextAsync(AssetRowDto row, string kind)
		=> GetTextAsync(AssetQuery(kind, row));

	public async Task<byte[]> GetAssetBytesAsync(AssetRowDto row, string kind, string? extra = null)
	{
		using HttpResponseMessage response = await _http.GetAsync(AssetQuery(kind, row, extra));
		await EnsureSuccessAsync(response);
		return await response.Content.ReadAsByteArrayAsync();
	}

	public Task<MonoFieldsDto> GetFieldsAsync(AssetRowDto row)
		=> GetJsonAsync<MonoFieldsDto>(AssetQuery("fields", row));

	public async Task<ComponentTreeDto?> GetComponentTreeAsync(AssetRowDto row)
	{
		using HttpResponseMessage response = await _http.GetAsync(AssetQuery("tree", row));
		if (response.StatusCode == HttpStatusCode.NoContent)
		{
			return null;
		}
		await EnsureSuccessAsync(response);
		return await response.Content.ReadFromJsonAsync<ComponentTreeDto>(JsonOptions);
	}

	public Task<AssetReferrersDto> GetReferrersAsync(AssetRowDto row, int limit = 200)
		=> GetJsonAsync<AssetReferrersDto>(AssetQuery("referrers", row, "limit=" + limit));

	public Task<TextSearchResultDto> SearchTextAsync(string query, string? className = null)
	{
		StringBuilder url = new("api/search/text?q=");
		url.Append(Uri.EscapeDataString(query));
		if (!string.IsNullOrWhiteSpace(className))
		{
			url.Append("&class=").Append(Uri.EscapeDataString(className));
		}
		return GetJsonAsync<TextSearchResultDto>(url.ToString());
	}

	public async Task<OperationDto?> GetOperationAsync()
	{
		using HttpResponseMessage response = await _http.GetAsync("api/operation");
		await EnsureSuccessAsync(response);
		// Holds result is null before the first operation. Read the body directly so
		// a JSON null does not trip ReadFromJsonAsync<T> nullability handling.
		string raw = await response.Content.ReadAsStringAsync();
		return JsonSerializer.Deserialize<OperationDto>(raw, JsonOptions);
	}

	public async Task<OperationDto> StartLoadAsync(IReadOnlyList<string> paths, string? dummyDirectory)
		=> await PostJsonAsync<OperationDto>("api/load", new LoadRequest(paths.ToArray(), string.IsNullOrWhiteSpace(dummyDirectory) ? null : dummyDirectory.Trim()));

	public async Task<OperationDto> StartExportAsync(ExportRequest request)
		=> await PostJsonAsync<OperationDto>("api/export", request);

	public async Task<ExportSingleResult> ExportSingleAsync(ExportSingleRequest request)
		=> await PostJsonAsync<ExportSingleResult>("api/assets/export", request);

	public async Task<ExportSummaryDto> GetExportSummaryAsync()
		=> await GetJsonAsync<ExportSummaryDto>("api/export/summary");

	public async Task ResetAsync() => await PostAsync("api/reset");
	public async Task<SettingsDto> UpdateSettingsAsync(Dictionary<string, string?> values)
		=> await PostJsonAsync<SettingsDto>("api/settings", new SettingsUpdateRequest(values));
	public async Task<OpenFolderResultDto> OpenFolderAsync(string? path)
		=> await PostJsonAsync<OpenFolderResultDto>("api/shell/open-folder", new OpenFolderRequest(path));
	public async Task<OpenUrlResult> OpenUrlAsync(string url)
		=> await PostJsonAsync<OpenUrlResult>("api/shell/open-url", new OpenUrlRequest(url));

	public async Task<IReadOnlyList<LogEntryDto>> GetLogTailAsync(int tail = 500)
	{
		LogResponse response = await GetJsonAsync<LogResponse>($"api/log?tail={tail}");
		return response.Items;
	}

	public async Task<IReadOnlyList<LogEntryDto>> GetLogSinceAsync(long since, int limit = 800)
	{
		LogResponse response = await GetJsonAsync<LogResponse>($"api/log?since={since}&limit={limit}");
		return response.Items;
	}
}

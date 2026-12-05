using AssetRipper.Import.Logging;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace RipPatch.Api;

/// <summary>
/// 检查 GitHub 上有没有新版本。
///
/// <para><b>只查不改。</b>这里不会下载或替换任何文件：更新本身交给浏览器里的
/// Release 页面。自动替换正在运行的 exe 要处理签名、文件占用、重启和杀软误报，
/// 投入产出比远不如「提示 + 引导下载」。</para>
///
/// <para><b>为什么放在后端。</b>前端直接 fetch api.github.com 要依赖对方的 CORS、
/// 也没法统一控制超时和日志；走本地接口还能顺手做 5 分钟缓存，挡住用户连点。</para>
/// </summary>
internal static class UpdateService
{
	private static readonly HttpClient Http = CreateHttpClient();

	/// <summary>成功结果缓存多久。失败不缓存 —— 用户马上再点一次应该真的再试。</summary>
	private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);

	private static readonly object CacheLock = new();

	private static UpdateCheckDto? _cached;

	private static DateTime _cachedAtUtc;

	public static async Task<UpdateCheckDto> CheckAsync(CancellationToken cancellationToken)
	{
		string current = AppInfo.Version;

		lock (CacheLock)
		{
			if (_cached is not null && DateTime.UtcNow - _cachedAtUtc < CacheLifetime)
			{
				return _cached;
			}
		}

		UpdateCheckDto result = await FetchAsync(current, cancellationToken).ConfigureAwait(false);

		if (result.Status is "update" or "current" or "noRelease")
		{
			lock (CacheLock)
			{
				_cached = result;
				_cachedAtUtc = DateTime.UtcNow;
			}
		}

		return result;
	}

	private static async Task<UpdateCheckDto> FetchAsync(string current, CancellationToken cancellationToken)
	{
		try
		{
			using HttpResponseMessage response = await Http
				.GetAsync(AppInfo.LatestReleaseApiUrl, cancellationToken)
				.ConfigureAwait(false);

			if (response.StatusCode == HttpStatusCode.NotFound)
			{
				// 仓库一个正式版都没发过（或没有一个被标成 latest）。
				Logger.Info(LogCategory.General, "Update check: no published release");
				return new UpdateCheckDto("noRelease", current, null, AppInfo.ReleasesUrl, null, null);
			}

			if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
			{
				// 未登录 60 次/小时的限额用光了，或者被中间设备拦了。
				Logger.Warning(LogCategory.General, $"Update check: rate limited ({response.StatusCode})");
				return new UpdateCheckDto("rateLimited", current, null, AppInfo.ReleasesUrl, null, null);
			}

			if (!response.IsSuccessStatusCode)
			{
				Logger.Warning(LogCategory.General, $"Update check: HTTP {(int)response.StatusCode}");
				return new UpdateCheckDto("failed", current, null, AppInfo.ReleasesUrl, null, null);
			}

			await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			using JsonDocument document = await JsonDocument
				.ParseAsync(stream, cancellationToken: cancellationToken)
				.ConfigureAwait(false);

			JsonElement root = document.RootElement;
			string? tag = ReadString(root, "tag_name");
			string? url = ReadString(root, "html_url");
			string? publishedAt = ReadString(root, "published_at");
			string? notes = ReadString(root, "body");

			Version? latest = ParseTag(tag);
			Version? local = ParseTag(current);
			if (latest is null || local is null)
			{
				Logger.Warning(LogCategory.General, $"Update check: unparseable version (tag='{tag}', current='{current}')");
				return new UpdateCheckDto("failed", current, tag, url ?? AppInfo.ReleasesUrl, publishedAt, null);
			}

			bool hasUpdate = latest > local;
			Logger.Info(LogCategory.General, $"Update check: current {local}, latest {latest}, update={hasUpdate}");

			return new UpdateCheckDto(
				Status: hasUpdate ? "update" : "current",
				Current: current,
				Latest: tag,
				Url: string.IsNullOrWhiteSpace(url) ? AppInfo.ReleasesUrl : url,
				PublishedAt: publishedAt,
				// 说明文字是 markdown，前端按纯文本显示，太长的截断，够用户判断「值不值得更新」就行。
				Notes: Truncate(notes, 1600));
		}
		catch (OperationCanceledException)
		{
			// 超时，或者用户关掉弹窗导致浏览器那边断了请求。都按「连不上」处理，
			// 反正界面已经不需要这次结果了。
			Logger.Warning(LogCategory.General, "Update check: canceled or timed out");
			return new UpdateCheckDto("offline", current, null, AppInfo.ReleasesUrl, null, null);
		}
		catch (HttpRequestException exception)
		{
			// 没联网、DNS 失败、被墙、代理拒绝，都走这里。
			Logger.Warning(LogCategory.General, $"Update check: network error: {exception.Message}");
			return new UpdateCheckDto("offline", current, null, AppInfo.ReleasesUrl, null, null);
		}
		catch (JsonException exception)
		{
			// 被中间设备塞了 HTML 错误页之类。
			Logger.Warning(LogCategory.General, $"Update check: bad JSON: {exception.Message}");
			return new UpdateCheckDto("failed", current, null, AppInfo.ReleasesUrl, null, null);
		}
		catch (Exception exception)
		{
			Logger.Warning(LogCategory.General, $"Update check failed: {exception.GetType().Name}: {exception.Message}");
			return new UpdateCheckDto("failed", current, null, AppInfo.ReleasesUrl, null, null);
		}
	}

	private static HttpClient CreateHttpClient()
	{
		HttpClient client = new()
		{
			// GitHub API 对没有 User-Agent 的请求直接 403，这条不是客套。
			Timeout = TimeSpan.FromSeconds(6),
		};
		client.DefaultRequestHeaders.UserAgent.ParseAdd($"RipPatch/{AppInfo.Version}");
		client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
		return client;
	}

	private static string? ReadString(JsonElement root, string name)
		=> root.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String
			? element.GetString()
			: null;

	/// <summary>
	/// "v1.2.0" → 1.2.0；预发布后缀（-beta.1）不参与比较；
	/// 解析不出来返回 null（由调用方当成「检查失败」，而不是「已最新」）。
	/// </summary>
	private static Version? ParseTag(string? tag)
	{
		if (string.IsNullOrWhiteSpace(tag))
		{
			return null;
		}

		string text = tag.Trim();
		if (text.StartsWith('v') || text.StartsWith('V'))
		{
			text = text[1..];
		}

		int dash = text.IndexOf('-');
		if (dash >= 0)
		{
			text = text[..dash];
		}

		return Version.TryParse(text, out Version? parsed) ? parsed : null;
	}

	private static string? Truncate(string? text, int limit)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		string trimmed = text.Trim();
		return trimmed.Length <= limit ? trimmed : trimmed[..limit] + "…";
	}
}

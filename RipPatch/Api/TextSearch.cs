using System.Text;
using AssetRipper.Assets;
using AssetRipper.GUI.Web;
using AssetRipper.GUI.Web.Paths;
using AssetRipper.Import.Logging;
using AssetRipper.SourceGenerated.Classes.ClassID_49;
using AssetRipper.SourceGenerated.Extensions;

namespace RipPatch.Api;

/// <summary>
/// 在文本资源（TextAsset）里按关键词搜索，并给出命中处的前后文。
///
/// <para><b>为什么需要它。</b>策划最常见的任务不是「打开某个配置表」，
/// 而是「这个道具 ID 出现在哪些表里」「这句台词的主键叫什么」。
/// 原来只能一个表一个表点开、在「文本」标签里 Ctrl+F，十几张表就要 Ctrl+F 十几次。
/// 浏览页的搜索框只匹配<b>资源名</b>，搜不到表里的内容。</para>
///
/// <para><b>只搜 TextAsset。</b>TextAsset 覆盖了 Unity 工程里绝大多数策划数据：
/// .json / .csv / .txt / .xml / .lua / .bytes（纯文本）都在这一类。
/// MonoBehaviour 的字段已经是结构化的，走「字段」标签更直接，这里不重复扫。</para>
///
/// <para><b>为什么不做成常驻索引。</b>文本总量可能有几百 MB，常驻内存不划算；
/// 按需扫描 1~2 秒可以接受，而且用户只会在真的想找东西时点一次。</para>
/// </summary>
internal static class TextSearch
{
    /// <summary>单次搜索扫描的文本资源上限。超出时结果里会如实标注「还有没扫的」。</summary>
    private const int MaxScan = 20000;

    /// <summary>单个资源最多给出几条命中片段：够看出上下文就行，别把结果列表撑爆。</summary>
    private const int MaxSnippetsPerAsset = 3;

    /// <summary>片段窗口：命中词前后各保留多少个字符。</summary>
    private const int SnippetRadius = 60;

    /// <summary>一次搜索最多返回多少条资源结果。UI 侧靠这个分页。</summary>
    private const int MaxResults = 500;

    /// <summary>
    /// 执行搜索。
    /// </summary>
    /// <param name="query">
    /// 关键词。空格分隔多个词，<b>全部命中</b>才算一条结果（与浏览页搜索框的语义一致）。
    /// 大小写不敏感。
    /// </param>
    /// <param name="className">
    /// 可选的类名过滤。为空 = 只搜 TextAsset；给了就按它筛（支持 <c>*</c> 通配，
    /// 想连 MonoBehaviour 的原始 YAML 一起搜时可以用它）。
    /// </param>
    public static TextSearchResultDto Search(string query, string? className)
    {
        string[] terms = (query ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return new TextSearchResultDto(0, 0, 0, false, 0, []);
        }

        string[] lower = terms.Select(static t => t.ToLowerInvariant()).ToArray();
        bool allTextAssets = string.IsNullOrWhiteSpace(className);

        List<IUnityObjectBase> candidates;
        try
        {
            // 只取「可能有文本」的资源参与扫描：TextAsset 一定算；
            // 指定了类名时按类名筛，让高级用户能搜到别的类型。
            candidates = AssetProbe.EnumerateAssets()
                .Where(asset => allTextAssets
                    ? asset is ITextAsset
                    : MatchesClass(asset.ClassName, className!))
                .Take(MaxScan + 1)
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.Warning(LogCategory.General, $"Text search failed to enumerate assets: {ex.Message}");
            return new TextSearchResultDto(0, 0, 0, false, 0, []);
        }

        bool truncated = candidates.Count > MaxScan;
        int scanned = 0;
        int totalMatches = 0;
        List<TextSearchHitDto> hits = new();

        foreach (IUnityObjectBase asset in candidates.Take(MaxScan))
        {
            scanned++;
            if (hits.Count >= MaxResults)
            {
                truncated = true;
                break;
            }

            string? text = GetSearchableText(asset);
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            (int matchCount, List<TextSnippetDto> snippets) = FindInText(text, lower);
            if (matchCount == 0)
            {
                continue;
            }

            totalMatches += matchCount;
            hits.Add(new TextSearchHitDto(
                PathId: asset.PathID.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ClassName: asset.ClassName,
                Name: SafeName(asset),
                Collection: asset.Collection.Name,
                CollectionPath: asset.Collection.GetPath().ToJson(),
                Extension: asset.GetBestExtension(),
                MatchCount: matchCount,
                Snippets: snippets));
        }

        return new TextSearchResultDto(
            Scanned: scanned,
            Matched: hits.Count,
            TotalMatches: totalMatches,
            Truncated: truncated,
            Skipped: truncated && candidates.Count > scanned ? candidates.Count - scanned : 0,
            Hits: hits);
    }

    /// <summary>取一个资源里可搜索的文本。拿不到（二进制、解码失败）就返回 null。</summary>
    private static string? GetSearchableText(IUnityObjectBase asset)
    {
        try
        {
            if (asset is ITextAsset textAsset)
            {
                string script = textAsset.Script_C49;
                // 纯二进制（.byte / .bytes 里的程序集之类）不去糟蹋内存。
                return LooksBinary(script) ? null : script;
            }

            // 指定类名的高级用法：退回 /api/assets/text 那条路径（shader、脚本骨架）。
            return AssetProbe.GetText(asset);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>粗略判断是不是二进制：前 4096 个字节里有 NUL 就当二进制。</summary>
    private static bool LooksBinary(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        int limit = Math.Min(text.Length, 4096);
        for (int i = 0; i < limit; i++)
        {
            if (text[i] == '\0')
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 在文本里找所有词，返回命中次数与前几条上下文片段。
    ///
    /// <para>命中次数只数<b>第一个词</b>：多词搜索时逐个词累计会让「命中 370 次」这种数字
    /// 难以解释（同一段文字里两个词都出现算 2 次？），按主词计数更符合直觉。</para>
    /// </summary>
    public static (int MatchCount, List<TextSnippetDto> Snippets) FindInText(string text, IReadOnlyList<string> lowerTerms)
    {
        if (string.IsNullOrEmpty(text) || lowerTerms.Count == 0)
        {
            return (0, []);
        }

        string haystack = text.ToLowerInvariant();

        // 多词：先确认全部命中，任一缺失就直接放弃这个资源。
        if (!lowerTerms.All(term => haystack.Contains(term, StringComparison.Ordinal)))
        {
            return (0, []);
        }

        string primary = lowerTerms[0];
        int count = 0;
        List<TextSnippetDto> snippets = new();
        int index = 0;
        while (index < haystack.Length)
        {
            int found = haystack.IndexOf(primary, index, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }
            count++;

            if (snippets.Count < MaxSnippetsPerAsset)
            {
                snippets.Add(BuildSnippet(text, haystack, found, primary.Length, lowerTerms));
            }

            // 从一个字符之后继续，避免同一个词被重复计入（"aaa" 里搜 "aa"）。
            index = found + 1;
        }

        return (count, snippets);
    }

    private static TextSnippetDto BuildSnippet(
        string original,
        string haystack,
        int matchIndex,
        int matchLength,
        IReadOnlyList<string> lowerTerms)
    {
        int start = Math.Max(0, matchIndex - SnippetRadius);
        int end = Math.Min(original.Length, matchIndex + matchLength + SnippetRadius);

        // 上下文片段要按字符而不是按行切：配置表常常是 JSON 一整行。
        // 但换行会把片段渲染成多行，所以把换行压成 ⏎ 便于在结果里一行读完。
        string before = original[start..matchIndex];
        string hit = original.Substring(matchIndex, Math.Min(matchLength, original.Length - matchIndex));
        string after = original[(matchIndex + matchLength)..end];

        static string Clean(string value) => value
            .Replace("\r\n", "⏎")
            .Replace('\n', '⏎')
            .Replace('\r', '⏎')
            .Replace('\t', ' ');

        // 行号按命中位置在原文里的换行数计算（1 开始），方便回原文件定位。
        int line = 1;
        for (int i = 0; i < matchIndex && i < original.Length; i++)
        {
            if (original[i] == '\n')
            {
                line++;
            }
        }

        // 其它词也标出来：用户在「按钮 冷却」的搜索结果里一眼看到两个词的位置。
        List<int> extraHits = new();
        for (int t = 1; t < lowerTerms.Count; t++)
        {
            int from = 0;
            while (from < haystack.Length)
            {
                int at = haystack.IndexOf(lowerTerms[t], from, StringComparison.Ordinal);
                if (at < 0)
                {
                    break;
                }
                if (at >= start && at + lowerTerms[t].Length <= end)
                {
                    extraHits.Add(at - start);
                    extraHits.Add(Math.Min(lowerTerms[t].Length, end - at));
                }
                from = at + 1;
            }
        }

        return new TextSnippetDto(
            Line: line,
            Before: (start > 0 ? "…" : string.Empty) + Clean(before),
            Match: Clean(hit),
            After: Clean(after) + (end < original.Length ? "…" : string.Empty),
            ExtraHits: extraHits);
    }

    private static bool MatchesClass(string name, string pattern)
    {
        if (pattern.IndexOf('*') < 0)
        {
            return string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase);
        }
        string[] parts = pattern.Split('*');
        int index = 0;
        foreach (string part in parts)
        {
            if (part.Length == 0)
            {
                continue;
            }
            int found = name.IndexOf(part, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return false;
            }
            index = found + part.Length;
        }
        return true;
    }

    private static string SafeName(IUnityObjectBase asset)
    {
        try
        {
            return asset.GetBestName();
        }
        catch
        {
            return asset.ClassName;
        }
    }
}

/// <summary>
/// 文本搜索结果。
/// </summary>
/// <param name="Scanned">实际扫过的资源数。</param>
/// <param name="Matched">命中的资源数（= <see cref="Hits"/> 的长度）。</param>
/// <param name="TotalMatches">所有命中资源里的命中次数之和，用来显示「共 37 处」。</param>
/// <param name="Truncated">是否因为数量上限提前结束（结果可能不全）。</param>
/// <param name="Skipped">因为上限而没有扫描的资源数。只有 <paramref name="Truncated"/> 时才有意义。</param>
public sealed record TextSearchResultDto(
    int Scanned,
    int Matched,
    int TotalMatches,
    bool Truncated,
    int Skipped,
    IReadOnlyList<TextSearchHitDto> Hits);

/// <summary>一条命中：哪个资源、命中几次、几段上下文。</summary>
public sealed record TextSearchHitDto(
    string PathId,
    string ClassName,
    string Name,
    string Collection,
    string CollectionPath,
    string? Extension,
    int MatchCount,
    IReadOnlyList<TextSnippetDto> Snippets);

/// <summary>
/// 一段命中上下文。拆成三段而不是带 HTML 标记的一整串：
/// 前端用 textContent 分段拼接，天然没有注入问题，也不需要在这里做转义。
/// </summary>
/// <param name="Line">命中所在的 1 起始行号。</param>
/// <param name="ExtraHits">其它关键词在本片段内的位置与长度，两两一组（偏移, 长度）。</param>
public sealed record TextSnippetDto(
    int Line,
    string Before,
    string Match,
    string After,
    IReadOnlyList<int> ExtraHits);

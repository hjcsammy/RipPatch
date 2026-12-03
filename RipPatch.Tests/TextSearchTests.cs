using RipPatch.Api;
using NUnit.Framework;

namespace RipPatch.Tests;

/// <summary>
/// 文本内容搜索的匹配与上下文片段。
///
/// <para>这块的目标是策划的「这个 ID 出现在哪些表里」。它一旦错，表现是
/// 「明明有却搜不到」（多词语义写反了）或「点开发现高亮错位」（片段偏移算错），
/// 两种都比报错更让人不信任。所以语义和偏移都要锁住。</para>
/// </summary>
public class TextSearchTests
{
    private static string[] Terms(string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => t.ToLowerInvariant()).ToArray();

    [Test]
    public void Single_term_matches_case_insensitively()
    {
        (int count, var _) = TextSearch.FindInText("ItemId: 1001\nName: Sword", Terms("itemID"));
        Assert.That(count, Is.EqualTo(1));
    }

    /// <summary>多词必须<b>全部</b>命中才算一条结果（与浏览页搜索框语义一致）。</summary>
    [Test]
    public void Multiple_terms_require_all_of_them()
    {
        string text = "cooldown 3\nbutton 2";

        Assert.That(TextSearch.FindInText(text, Terms("cooldown button")).MatchCount, Is.EqualTo(1),
            "两个词都出现时应该命中");
        Assert.That(TextSearch.FindInText(text, Terms("cooldown damage")).MatchCount, Is.EqualTo(0),
            "缺一个词就不该命中");
    }

    /// <summary>
    /// 命中次数按第一个词计。这里 "aa" 在 "aaa" 里出现 2 次（位置 0 和 1），
    /// 不是 3 次，也不是 1 次——搜索框给出的数字要能解释。
    /// </summary>
    [Test]
    public void Match_count_follows_the_first_term_and_allows_overlaps()
    {
        (int count, var _) = TextSearch.FindInText("aaa", Terms("aa"));
        Assert.That(count, Is.EqualTo(2));
    }

    [Test]
    public void Snippets_are_capped_but_count_keeps_growing()
    {
        string text = string.Concat(Enumerable.Repeat("id ", 20));
        (int count, List<TextSnippetDto> snippets) = TextSearch.FindInText(text, Terms("id"));

        Assert.That(count, Is.EqualTo(20));
        Assert.That(snippets, Has.Count.LessThanOrEqualTo(3), "上下文片段要限流，否则结果列表会被撑爆");
    }

    /// <summary>
    /// 片段三段拼起来应该正好还原原文里的那一段：前端就是照 before + match + after 渲染的。
    /// </summary>
    [Test]
    public void Snippet_reassembles_the_original_slice()
    {
        string text = "prefix-ItemId-suffix";
        (int _, List<TextSnippetDto> snippets) = TextSearch.FindInText(text, Terms("itemid"));

        TextSnippetDto snippet = snippets.Single();
        Assert.That(snippet.Match, Is.EqualTo("ItemId"), "高亮的部分要保留原文大小写");
        Assert.That(snippet.Before, Is.EqualTo("prefix-"));
        Assert.That(snippet.After, Is.EqualTo("-suffix"));
        Assert.That(snippet.Before + snippet.Match + snippet.After, Is.EqualTo(text));
    }

    /// <summary>长文本：片段前后都要省略号，且不能切在命中词中间。</summary>
    [Test]
    public void Long_lines_are_windowed_around_the_hit()
    {
        string text = new string('x', 500) + "Needle" + new string('y', 500);
        (int _, List<TextSnippetDto> snippets) = TextSearch.FindInText(text, Terms("needle"));

        TextSnippetDto snippet = snippets.Single();
        Assert.That(snippet.Match, Is.EqualTo("Needle"));
        Assert.That(snippet.Before.StartsWith('…'), Is.True);
        Assert.That(snippet.After.EndsWith('…'), Is.True);
        Assert.That(snippet.Before.Length + snippet.Match.Length + snippet.After.Length, Is.LessThan(260));
    }

    /// <summary>行号按命中位置在原文里的换行数算，用户要能回原文件定位。</summary>
    [Test]
    public void Line_number_points_at_the_match_line()
    {
        string text = "line1\nline2\nTarget here\nline4";
        (int _, List<TextSnippetDto> snippets) = TextSearch.FindInText(text, Terms("target"));

        Assert.That(snippets.Single().Line, Is.EqualTo(3));
    }

    /// <summary>上下文里的换行要压成一个符号，否则一段 JSON 会把结果撑成好几行。</summary>
    [Test]
    public void Newlines_inside_a_snippet_are_flattened()
    {
        string text = "{\n  \"id\": 7,\n  \"name\": \"x\"\n}";
        (int _, List<TextSnippetDto> snippets) = TextSearch.FindInText(text, Terms("name"));

        TextSnippetDto snippet = snippets.Single();
        Assert.That(snippet.Before, Does.Not.Contain("\n"));
        Assert.That(snippet.After, Does.Not.Contain("\n"));
        Assert.That(snippet.Before, Does.Contain("⏎"));
    }

    /// <summary>第二个及以后的关键词要给出「片段内偏移」，前端据此二次高亮。</summary>
    [Test]
    public void Secondary_terms_report_offsets_inside_the_snippet()
    {
        string text = "button damage +3";
        (int _, List<TextSnippetDto> snippets) = TextSearch.FindInText(text, Terms("button damage"));

        TextSnippetDto snippet = snippets.Single();
        Assert.That(snippet.ExtraHits, Has.Count.EqualTo(2), "偏移与长度两两一组");

        int offset = snippet.ExtraHits[0];
        int length = snippet.ExtraHits[1];
        string whole = snippet.Before + snippet.Match + snippet.After;
        Assert.That(whole.Substring(offset, length), Is.EqualTo("damage").IgnoreCase,
            "偏移应该能在片段里切出第二个关键词");
    }

    [Test]
    public void Empty_query_matches_nothing()
    {
        (int count, var snippets) = TextSearch.FindInText("anything", []);
        Assert.That(count, Is.EqualTo(0));
        Assert.That(snippets, Is.Empty);
    }

    [Test]
    public void Empty_text_matches_nothing()
    {
        (int count, var _) = TextSearch.FindInText(string.Empty, Terms("id"));
        Assert.That(count, Is.EqualTo(0));
    }

    /// <summary>没有加载游戏时搜索接口要返回空结果而不是 500。</summary>
    [Test]
    public void Search_without_a_loaded_game_returns_an_empty_result()
    {
        TextSearchResultDto result = TextSearch.Search("item", null);

        Assert.That(result.Matched, Is.EqualTo(0));
        Assert.That(result.Hits, Is.Empty);
    }

    [Test]
    public void Blank_query_short_circuits()
    {
        Assert.That(TextSearch.Search("   ", null).Scanned, Is.EqualTo(0));
        Assert.That(TextSearch.Search(string.Empty, null).Scanned, Is.EqualTo(0));
    }
}

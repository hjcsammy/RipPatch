namespace RipPatch.Api;

/// <summary>
/// 按岗位划分的导出预设。
///
/// <para><b>为什么要有它。</b>导出页原有的「导出内容筛选」是给懂 AssetRipper 的人用的：
/// 得知道 <c>Texture2D</c> 和 <c>Sprite</c> 的区别、知道 <c>*</c> 通配、知道「依赖会自动带上」。
/// 美术和策划通常不关心这些——他们要的是「我只想要图片」「我只想要全部文案」。
/// 这里把几组经过验证的类名筛选固化成按钮，点一下直接落到导出筛选里。</para>
///
/// <para><b>为什么是预设而不是写死。</b>预设只是往输入框里填一段文本，
/// 用户点完仍然能看到、能改、能加删。这样「一键」和「可解释」不冲突：
/// 点完如果好奇，看输入框就知道它到底筛了什么。</para>
///
/// <para><b>非严格模式（默认）下依赖会一起导出</b>，所以预设不需要自己列出依赖：
/// 比如只筛 <c>Sprite</c>，它引用的 Texture2D 会自动带上。</para>
/// </summary>
internal static class ArtPresets
{
    /// <summary>一个预设。</summary>
    /// <param name="Id">稳定标识，前端用作 DOM key 与埋点。</param>
    /// <param name="Only">要填进「导出内容筛选」的类名列表（逗号分隔，与 <c>--only</c> 同语法）。</param>
    /// <param name="Strict">是否建议勾选「不跟依赖」。目前都是 false：断引用对美术/策划没有价值。</param>
    public sealed record Preset(string Id, string Only, bool Strict);

    public static IReadOnlyList<Preset> All { get; } =
    [
        // 美术：图。Texture2D 收的是没有 Spec 信息的贴图，Sprite 是 UI / 2D 里切出来的小块。
        // 两者不重叠，所以并列给。
        new("art.image", "Sprite,Texture2D", Strict: false),

        // 美术：模型与材质。Mesh 在导出时由 GLB 转换器产出 glb，
        // Material 会把它引用的 Shader / Texture 一并带出来（依赖展开）。
        new("art.model", "Mesh,Material", Strict: false),

        // 动效 / 动画：动画片段与控制器。
        new("art.animation", "AnimationClip,AnimatorController,Animation", Strict: false),

        // 策划：所有文案。TextAsset 是 .txt/.json/.csv 这类直接塞进工程的文本，
        // 游戏里的配置表、对话、本地化表基本都在这。
        new("plan.text", "TextAsset", Strict: false),
    ];
}

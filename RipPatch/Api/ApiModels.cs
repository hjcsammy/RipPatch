using System.Text.Json.Serialization;

namespace RipPatch.Api;

// JSON 传输对象。全部用 record + 明确的 JSON 属性名，前端不需要猜字段。
// 这些类型只描述「给 UI 看什么」，不映射 AssetRipper 的内部模型，所以不需要
// 跟着子模块的命名走。
//
// 注意：ApiJsonContext 在文件末尾，新增 DTO 一定要在那边补一行 [JsonSerializable]，
// 否则源生成器不产出元数据，接口运行时才会在序列化处炸。

/// <summary>应用与运行环境信息。</summary>
/// <param name="LastExportPath">
/// 最近一次导出实际写出的目录（没导出过就是 null）。「打开输出目录」按钮在
/// 前端内存里的路径丢失后（刷新、状态重建）仍能靠它找回目标。
/// </param>
public sealed record StatusDto(
	string App,
	string Version,
	string? UnityVersion,
	bool Loaded,
	bool Exporting,
	string? WebView2,
	string? Shell,
	string? SettingsPath,
	string? LastExportPath);

/// <summary>一次导入的顶层统计。</summary>
public sealed record StatsDto(
	int Collections,
	int Assets,
	int Bundles,
	int Resources,
	int FailedFiles,
	int Scenes);

/// <summary>资源树里的一级节点（bundle 或 collection）。</summary>
public sealed record TreeNodeDto(
	string Id,
	string Kind,
	string Name,
	int? Count,
	IReadOnlyList<TreeNodeDto>? Children);

/// <summary>资源列表中的一行。字段刻意保持精简：列表可能上万行。</summary>
/// <remarks>
/// <b>PathId 用 string 而不是 long。</b>Unity 的 pathId 是 64 位有符号整数，
/// 实际值经常超过 2^53（例如 2945135793888757533），而 JavaScript 的 Number
/// 是 IEEE 754 双精度，只能精确表示到 2^53。用数字传过去会被截断成
/// 2945135793888758000，前端再拿它请求详情就会「找不到资源」。
/// 这类 bug 只在部分资源上出现，特别难查，所以统一按字符串传。
/// </remarks>
public sealed record AssetRowDto(
	string PathId,
	int ClassId,
	string ClassName,
	string Name,
	string Collection,
	string CollectionPath,
	string? OriginalPath,
	string? Extension,
	int? SizeBytes,
	int? Width,
	int? Height,
	string? Preview,
	string? Audio,
	string? Model,
	string? Font,
	string? Video);

/// <summary>分页结果。</summary>
public sealed record PageDto<T>(
	IReadOnlyList<T> Items,
	int Total,
	int Offset,
	int Limit);

/// <summary>资源详情：属性表 + 可用预览。</summary>
/// <summary>资源详情面板用的数据。</summary>
/// <remarks>PathId 必须是 string：这是前端拿去请求其它接口的主键，
/// 用数字会因 JS 精度问题被截断，导致后续请求全部 404。</remarks>
public sealed record AssetDetailDto(
	string PathId,
	int ClassId,
	string ClassName,
	string Name,
	string Collection,
	string CollectionPath,
	string? OriginalPath,
	IReadOnlyList<PropertyDto> Properties,
	IReadOnlyList<string> Previews);

public sealed record PropertyDto(string Name, string Value);

/// <summary>
/// MonoBehaviour 字段解码结果。
/// IsAvailable = false 时 Message 说明原因（不是 MonoBehaviour、元数据加密等）。
/// </summary>
public sealed record MonoFieldsDto(
	bool IsAvailable,
	string? Message,
	int FieldCount,
	MonoFieldDto? Root);

/// <summary>一个脚本字段。Children 非空表示可展开。</summary>
public sealed record MonoFieldDto(
	string Name,
	string Type,
	string Value,
	bool IsReference,
	string RefPathId,
	IReadOnlyList<MonoFieldDto>? Children);

/// <summary>Prefab 组件树的一个节点。</summary>
/// <summary>Prefab 组件树的一个节点。PathId 用 string，理由同 AssetRowDto。</summary>
public sealed record ComponentTreeDto(
	string Name,
	string ClassName,
	string PathId,
	string? CollectionPath,
	IReadOnlyList<ComponentTreeDto> Children);

/// <summary>反向引用：某个资源被另一个资源直接引用（不递归）。</summary>
/// <param name="ReferenceCount">这个引用方有多少个 PPtr 指向目标资源。</param>
public sealed record AssetReferrerDto(
	string PathId,
	int ClassId,
	string ClassName,
	string Name,
	string Collection,
	string CollectionPath,
	string? OriginalPath,
	int ReferenceCount,
	IReadOnlyList<string> Fields);

/// <summary>
/// 反向引用查询结果。索引在导入后后台建立，界面用 State 判断继续轮询还是展示列表。
/// State: idle / building / ready / failed。
/// </summary>
public sealed record AssetReferrersDto(
	string SourcePathId,
	string State,
	int Indexed,
	int TotalAssets,
	int TotalReferrers,
	int TotalReferences,
	bool Truncated,
	string? Error,
	IReadOnlyList<AssetReferrerDto> Items);

/// <summary>工程健康检查报告。</summary>
public sealed record HealthReportDto(
	int TotalAssets,
	int MonoBehaviourCount,
	int ScriptsResolved,
	int ScriptsMissing,
	int PrefabCount,
	int GameObjectsWithoutComponents,
	int BrokenReferences,
	int MaterialCount,
	int MaterialsMissingShader,
	int MaterialsDegradedShader,
	int ShaderCount,
	int ShadersDegraded,
	bool Sampled,
	bool ShaderChecked,
	IReadOnlyList<HealthIssueDto> Issues);

public sealed record HealthIssueDto(string Severity, string Title, string Detail, int Count);

/// <summary>导出后摘要里的 Shader 反编译计数。</summary>
public sealed record ShaderExportSummaryDto(
	int Calls,
	int FullDecompiled,
	int GlslFallback,
	int DisassemblyFallback,
	int NullModel,
	int Threw);

/// <summary>容错读取统计；Recovered 对 TypeTree 是恢复成功，对 MonoBehaviour 是挽救成功。</summary>
public sealed record LenientReadSummaryDto(int Attempts, int Recovered, int Failed);

/// <summary>导出完成后的精简诊断，供导出页直接展示，不替代详细日志。</summary>
public sealed record ExportSummaryDto(
	string State,
	string? OutputPath,
	string? Error,
	DateTimeOffset? FinishedAt,
	ShaderExportSummaryDto Shader,
	int FallbackMaterials,
	int ScriptStubsTotal,
	int ScriptStubsWithFields,
	int PackagedDllsRemoved,
	int PackagedDllsKept,
	IReadOnlyList<string> PackagedDependencies,
	LenientReadSummaryDto MonoRead,
	LenientReadSummaryDto TypeTreeRead,
	int DedupGroups,
	int DedupRemoved,
	int FailedFiles,
	HealthReportDto Health);

/// <summary>设置项的一个枚举选项，带显示名和说明。</summary>
public sealed record SettingOptionDto(
	string Value,
	string Label,
	string? Description);

/// <summary>设置项。type 决定前端渲染成什么控件。</summary>
public sealed record SettingDto(
	string Key,
	string Label,
	string? Description,
	string Type,
	string? Value,
	IReadOnlyList<SettingOptionDto>? Options);

public sealed record SettingsDto(
	bool ReadOnly,
	IReadOnlyList<SettingGroupDto> Groups);

public sealed record SettingGroupDto(string Id, IReadOnlyList<SettingDto> Items);

/// <summary>界面文案包：前端启动时拉一次，之后所有标签都从这儿取。</summary>
public sealed record UiTextDto(
	string Language,
	IReadOnlyList<LanguageOptionDto> Languages,
	Dictionary<string, string> Strings);

/// <param name="Code">IANA 语言代码，等于语言文件名（zh-Hans / en / ja…）。</param>
/// <param name="Name">完整显示名，用于 tooltip。</param>
/// <param name="Short">按钮上的短名（EN / 中文）。取自语言文件的 <c>@short</c>，缺省用代码。</param>
public sealed record LanguageOptionDto(string Code, string Name, string Short);

/// <summary>一条日志。</summary>
public sealed record LogEntryDto(long Seq, string Time, string Level, string Category, string Message);

/// <summary>类名直方图的一项（左侧「资源类型」面板）。</summary>
public sealed record ClassCountDto(string Name, int Count);

/// <summary>前端 → 原生窗口的 IPC 报文。</summary>
public sealed record IpcRequest(string? Id, string? Action, string[]? Args);

/// <summary>原生窗口 → 前端的 IPC 回执。</summary>
public sealed record IpcResponse(string Id, bool Unsupported, bool Canceled, IReadOnlyList<string> Paths);

/// <summary>导出/导入进度。前端轮询或 SSE 读取。</summary>
/// <summary>
/// 一个正在跑的操作（导入 / 导出）的快照。
/// </summary>
/// <param name="Stage">
/// 稳定的阶段标识，给界面翻成本地化文案用（导入的原始 Message 是上游的英文日志行，
/// 直接当标题给用户看不合适）：
/// <c>starting</c> / <c>scan</c> / <c>assemblies</c> / <c>files</c> /
/// <c>processing</c> / <c>exporting</c> / <c>done</c>。
/// </param>
public sealed record OperationDto(
	string Id,
	string Kind,
	string State,
	double Percent,
	string? Message,
	string? OutputPath,
	string? Error,
	string StartedAt,
	string? FinishedAt,
	string? Stage = null);

/// <summary>目录/文件对话框的返回值。</summary>
/// <param name="Unsupported">当前平台/环境不支持原生对话框，前端应退回手输路径。</param>
/// <param name="Canceled">用户取消。</param>
public sealed record DialogResultDto(
	bool Unsupported,
	bool Canceled,
	IReadOnlyList<string> Paths);

/// <summary>「打开目录」请求。Path 可以是还不存在的目录，后端会上溯到最近存在的父目录。</summary>
public sealed record OpenFolderRequest(string? Path);

/// <summary>
/// 「打开目录」结果。失败时 <paramref name="Error"/> 是能直接给用户看的原因，
/// 前端据此决定是提示成功还是报错——之前这个按钮失败时界面上什么都看不到。
/// </summary>
public sealed record OpenFolderResultDto(
	bool Opened,
	string? Path,
	string? Error);

// ---- 请求体 ----

/// <param name="DummyAssemblyDirectory">
/// 可选：用户提供的脚本程序集目录（通常来自 Il2CppDumper 的 dummy DLL）。
/// </param>
public sealed record LoadRequest(string[] Paths, string? DummyAssemblyDirectory = null);
/// <summary>
/// 整包导出请求。
/// </summary>
/// <param name="OutputPath">输出目录。</param>
/// <param name="CreateSubfolder">true = 在 OutputPath 下再建一个带时间戳的子目录。</param>
/// <param name="Only">
/// 只导出这些类名（逗号分隔，支持 <c>*</c> 通配），例如 <c>Sprite,Texture2D</c>。
/// 为空表示导出全部。与命令行的 <c>--only</c> 等价，依赖默认会一起导出。
/// </param>
/// <param name="Strict">配合 <paramref name="Only"/>：只保留匹配的类型，不跟依赖（引用会断）。</param>
/// <param name="RawContent">
/// true = 只导出资源文件（png / glb / wav / cs / txt…），不生成 Unity 工程。
/// 输出目录里没有 Assets、ProjectSettings、Packages 这些结构，也没有 .meta，
/// Unity 打不开，但可以直接拿去用。
/// </param>
public sealed record ExportRequest(
	string OutputPath,
	bool CreateSubfolder,
	string? Only = null,
	bool Strict = false,
	bool RawContent = false);

/// <summary>
/// 单资源导出请求（右键菜单 / 批量导出）：把资源写成一个文件放进 OutputPath 目录。
/// 不会删除目录里的任何东西。
/// </summary>
/// <param name="Path">资源的 collectionPath（与其它资源端点同一个标识）。</param>
/// <param name="PathId">资源在集合内的 PathID。</param>
/// <param name="OutputPath">输出目录；为空时后端弹系统选择框，浏览器模式下返回错误。</param>
/// <param name="Format">
/// 图片输出格式（png / jpeg / bmp / tga / exr / hdr），不区分大小写。为空 = PNG。
/// 非图片资源忽略这个字段。
/// </param>
/// <param name="OriginalSize">
/// true = 按资源自己记录的扩展名输出（「导出原尺寸」菜单项），而不是统一转成 PNG。
/// </param>
/// <param name="Scale">
/// 放大/缩小倍数（<c>0.5</c>、<c>50%</c> 都认）。为空或 1 = 原尺寸。
/// 目前只对 Sprite 生效（Texture 的像素格式太杂，见 <see cref="SingleAssetExporter"/>）。
/// </param>
/// <param name="Subfolder">
/// 在 OutputPath 下再套一层目录，例如按类型分好的 <c>Sprite</c>。已存在的原样使用。
/// </param>
public sealed record ExportSingleRequest(
	string Path,
	long PathId,
	string? OutputPath,
	string? Format = null,
	bool OriginalSize = false,
	string? Scale = null,
	string? Subfolder = null);

/// <summary>
/// 单资源导出结果：写出来的那个文件的完整路径。
/// </summary>
public sealed record ExportSingleResult(string FilePath, string Name, string ClassName, string Extension);

/// <summary>
/// 一个按岗位的导出预设（导出页的快捷按钮）。
/// </summary>
/// <param name="Id">稳定标识：<c>art.image</c> / <c>plan.text</c> …</param>
/// <param name="Only">要填进「导出内容筛选」的类名列表，语法与 <c>--only</c> 一致。</param>
/// <param name="Strict">是否建议勾选「不跟依赖」。</param>
public sealed record PresetDto(string Id, string Only, bool Strict);

public sealed record SettingsUpdateRequest(Dictionary<string, string?> Values);
public sealed record LanguageRequest(string? Language);

/// <summary>关于弹窗要显示的应用信息。</summary>
/// <param name="IsDebug">调试构建：版本号来自源码，可能领先线上。</param>
/// <param name="LicensesDir">许可文件目录（exe 旁边的 licenses\），找不到为 null。</param>
public sealed record AboutDto(
	string App,
	string Version,
	bool IsDebug,
	string Author,
	string AuthorUrl,
	string RepoUrl,
	string ReleasesUrl,
	string IssuesUrl,
	string License,
	string? LicensesDir,
	string? Os,
	string? Arch,
	string? Runtime,
	string? WebView2);

/// <summary>
/// 检查更新的结果。
/// <para>Status 取值：<c>update</c> 有新版本 / <c>current</c> 已最新 /
/// <c>noRelease</c> 线上还没发过正式版 / <c>rateLimited</c> 请求限额用光 /
/// <c>offline</c> 连不上 / <c>failed</c> 其它失败。</para>
/// </summary>
public sealed record UpdateCheckDto(
	string Status,
	string Current,
	string? Latest,
	string? Url,
	string? PublishedAt,
	string? Notes);

public sealed record OpenUrlRequest(string? Url);

public sealed record OpenUrlResult(bool Opened, string? Url, string? Error);

[JsonSerializable(typeof(StatusDto))]
[JsonSerializable(typeof(StatsDto))]
[JsonSerializable(typeof(TreeNodeDto))]
[JsonSerializable(typeof(AssetRowDto))]
[JsonSerializable(typeof(PageDto<AssetRowDto>))]
[JsonSerializable(typeof(AssetDetailDto))]
[JsonSerializable(typeof(PropertyDto))]
[JsonSerializable(typeof(AssetReferrerDto))]
[JsonSerializable(typeof(AssetReferrersDto))]
[JsonSerializable(typeof(HealthReportDto))]
[JsonSerializable(typeof(HealthIssueDto))]
[JsonSerializable(typeof(ShaderExportSummaryDto))]
[JsonSerializable(typeof(LenientReadSummaryDto))]
[JsonSerializable(typeof(ExportSummaryDto))]
[JsonSerializable(typeof(SettingsDto))]
[JsonSerializable(typeof(SettingDto))]
[JsonSerializable(typeof(SettingOptionDto))]
[JsonSerializable(typeof(SettingGroupDto))]
[JsonSerializable(typeof(UiTextDto))]
[JsonSerializable(typeof(LanguageOptionDto))]
[JsonSerializable(typeof(LogEntryDto))]
[JsonSerializable(typeof(OperationDto))]
[JsonSerializable(typeof(ClassCountDto))]
[JsonSerializable(typeof(DialogResultDto))]
[JsonSerializable(typeof(OpenFolderRequest))]
[JsonSerializable(typeof(OpenFolderResultDto))]
[JsonSerializable(typeof(IpcRequest))]
[JsonSerializable(typeof(IpcResponse))]
[JsonSerializable(typeof(LoadRequest))]
[JsonSerializable(typeof(ExportRequest))]
[JsonSerializable(typeof(ExportSingleRequest))]
[JsonSerializable(typeof(ExportSingleResult))]
[JsonSerializable(typeof(PresetDto))]
[JsonSerializable(typeof(PresetDto[]))]
[JsonSerializable(typeof(TextSearchResultDto))]
[JsonSerializable(typeof(TextSearchHitDto))]
[JsonSerializable(typeof(TextSnippetDto))]
[JsonSerializable(typeof(TextSearchHitDto[]))]
[JsonSerializable(typeof(TextSnippetDto[]))]
[JsonSerializable(typeof(SettingsUpdateRequest))]
[JsonSerializable(typeof(LanguageRequest))]
[JsonSerializable(typeof(AboutDto))]
[JsonSerializable(typeof(UpdateCheckDto))]
[JsonSerializable(typeof(OpenUrlRequest))]
[JsonSerializable(typeof(OpenUrlResult))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(object))]
internal sealed partial class ApiJsonContext : JsonSerializerContext
{
}

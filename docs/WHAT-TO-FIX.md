# RipPatch 值得改的地方（基于实测盘点）

> 上一轮是照着「高级版有什么」推的，这一轮换成扫自己的代码并真跑了一次导出。
> 结论：**最值得改的一项不是新功能，是一个只会多占磁盘、不会报错的死选项。**
>
> 素材：某个 IL2CPP 手机游戏包 解出的 `assets/bin/Data`（Unity 6000.3，IL2CPP），
> 用 Debug 版跑完整导出，约 12 秒。

---

## 1. 「资源去重」实际上从不合并任何东西（P0）

### 证据

打开 `EnableAssetDeduplication` 后，在 `Deduplicate()` 里插桩跑了一遍：

```
[DIAG] entered=5519
[DIAG] dedup setting=True
[DIAG] candidates=140
[DIAG] fingerprinted=140
[DIAG] END removed=0 groups=280
```

- 名单里有 140 条候选（纹理 / 网格 / 音频 / 着色器等），指纹全部算出来了；
- 建了 **280 个「规范组」**，**合并数始终是 0**；
- 导出的 shader 数量：开去重 25 个，关去重 25 个，逐字节一致。

也就是说：**没有任何两条资源被判定为重复，这个选项开与关的产物完全相同。**

### 为什么一定是 0（不用插桩也能推出来）

[AssetFingerprint.cs:107-111](RipPatch\Patches\AssetFingerprint.cs#L107-L111)：

```csharp
public override void VisitPPtr<TAsset>(PPtr<TAsset> pptr)
{
    WriteTag(12);
    References.Add((pptr.FileID, pptr.PathID));   // ← 只累加计数，不进哈希
}
```

而 [AssetDeduplicationPatch.cs:120](RipPatch\Patches\AssetDeduplicationPatch.cs#L120)：

```csharp
fingerprints[index] = $"{asset.ClassName}:{referenceCount}:{fingerprint}";
```

引用目标的 PathID 被有意排除在哈希外（注释解释了原因：同一个资源换个文件 PathID 就变），
于是**每一条资源都自己成一个规范组**——`280 组 / 140 条` 说明连不同的资源都各不相同，
组数只会往上涨，`canonicalByFingerprint.TryGetValue` 永远命中不了。

### 还有两个连带问题

| 位置 | 问题 |
|---|---|
| [AssetDeduplicationPatch.cs:36-42](RipPatch\Patches\AssetDeduplicationPatch.cs#L36-L42) | 白名单里有 `Texture2D`，没排除「带 Sprite 的纹理」。官方文档明确去重只处理 *Textures without sprites*。一旦去重真的生效，像素相同但 `textureRect` 不同的 Sprite 会被合并，引用指向同一张图 |
| [AssetDeduplicationPatch.cs:47](RipPatch\Patches\AssetDeduplicationPatch.cs#L47) `ReportStats()` | 它是公开的、专门为「汇总一次」写的，但**没有任何调用方**——另外三个补丁都挂在 [Program.cs:118-121](RipPatch\Program.cs#L118-L121) 上报，只有去重漏了 |

### 修法（两个方向，建议先做「诚实化」）

**A. 先把选项做成诚实的样子（半天）**

既然当前实现合并不了任何东西，继续给人一个「开不起来也不报错」的开关比没有更糟：

1. 在 `Program.cs` 和 UI 设置页标注「实验性，当前版本不产生合并」；或者干脆让它不可用；
2. 补上 `AssetDeduplicationPatch.ReportStats()` 到 `Program.cs` 的汇总段，至少让「0 合并」可见；
3. 白名单去掉 `Texture2D`（或加「带 Sprite 则跳过」判断）。

**B. 真要它工作（2–3 天，有正确性风险）**

需要让「引用目标也参与等价判断」，关键是**不能把 PathID 塞进哈希**（会因跨文件编号不同而永不相等），
常见做法是先对引用图做「等价类收敛」：

1. 第一轮：引用只记计数，得到粗分组；
2. 组内再用「引用目标落在哪个粗分组」递归细化，直到分组稳定；
3. 收敛后，同组即等价，保留一条做规范，其余 `RedirectExportCollection` 指过去。

难点在**引用成环**（材质 ↔ 纹理互相引用很常见），收敛算法要能处理；
建议先用小样本（同一张图在两个 bundle 里各一份）写单测，再上真实包。

> ⚠️ 这条路线一旦生效，「合并错了」比「不合并」严重得多（Missing / 显示错乱），
> 上线前务必有「合并前后引用完整性」的校验。

---

## 2. 反编译失败的原因在日志里看不到（P1，顺手就能修）

[ShaderExportPatch.cs:40-43](RipPatch\Patches\ShaderExportPatch.cs#L40-L43)：

```csharp
catch (Exception e)
{
    Console.WriteLine($"[ShaderRipper] export failed, falling back to GLSL: {e.Message}");
}
```

只打印 `e.Message`，**没有类型、没有堆栈**。而仓库里其他 40 多处补丁都走 `Logger` 带异常输出。
实际影响：用户拿着「failing back」这一行来问「为什么我的 shader 是 GLSL」，你无从判断是
不支持的后端、blob 解不开、还是 ShaderLab 语法被拒。

改法：换成 `Logger.Warning(LogCategory.Export, $"...: {e}")`，或至少带上 `e.GetType().Name`。

---

## 3. 版本锁定与文档不一致（P1）

`dotnet test RipPatch.slnx` 在本机直接失败：

```
RipPatch.slnx(1,1): error MSB4068: 无法识别元素 <Solution>
```

因为系统 PATH 上的 SDK 是 .NET 8 / 7，而 `RipPatch.slnx` 是 .NET 9+ 才认识的格式。
仓库里真正的 SDK 是 `%USERPROFILE%\.dotnet`（10.0.404），只有 `tools\arp.ps1` 知道它。

`tools\arp.ps1` 会检查 dotnet-sdk，README 却建议直接 `dotnet test`；全局 SDK 不对时很费解。
建议：
- 加一个 `global.json` 固定 SDK 版本（或 `rollForward: latestMajor`）；
- README 的 `dotnet test` 改成 `.\tools\arp.ps1 test` 或注明必须用 .NET 10 SDK。

顺带：README 写「155 个测试」，实际是 **170 个**（`170 passed, 0 failed`，14 秒）。

---

## 4. 日志噪声盖住了真问题（P2）

同一份包，非严格模式下：

```
[MonoBehaviourRead] lenient retry: attempts=3910 recovered=0 failed=3910 fieldsSkipped=0
```

**3910 次尝试，0 恢复**。这个包是 Unity 6000.3 的 IL2CPP 工程，脚本类本来就对不上，
容错重读纯属空转，却让每次导出都付一次全量扫描的代价。
建议：失败率 100% 时提前熔断（例如连读 N 次全失败就本轮放弃），并把这行降为 Warning 且带样本。

---

## 5. 不建议动的

| 项 | 原因 |
|---|---|
| 路径覆盖（上一轮我说最该做的） | 你判断得对：功能一天能写，**填表要几天且重导一次就白填**，没有回报 |
| 网格分离 / Prefab 大纲 / IL2CPP 反编译 | 见 [PREMIUM-FEATURE-ASSESSMENT.md](PREMIUM-FEATURE-ASSESSMENT.md)，成本远超收益 |
| Shader 反编译重写 | 实测 25/25 全部成功（`calls=25 ok=25 fallback=0`），现有路线是好的，只差日志可见性 |

---

## 建议顺序

1. **第 1 项方向 A**（半天）：让「去重」不再是个静默的空开关 + 白名单修对
2. **第 2 项**（半小时）：shader 失败日志带异常
3. **第 3 项**（半小时）：`global.json` + README 数字
4. 等你真有「同图多份」的包时，再评估第 1 项方向 B

> 本次盘点未修改任何代码；临时导出目录与插桩副本均已删除，`git status` 只剩原有的 `.gitignore`、`tools/arp.ps1` 改动。

using System.Reflection;
using System.Text;
using AsmResolver.DotNet;
using AssetRipper.Assets;
using AssetRipper.Assets.Traversal;
using AssetRipper.Import.AssetCreation;
using AssetRipper.Import.Logging;
using AssetRipper.Import.Structure.Assembly;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.IO.Endian;
using AssetRipper.SerializationLogic;
using AssetRipper.SourceGenerated.Classes.ClassID_114;
using AssetRipper.SourceGenerated.Classes.ClassID_115;
using RipPatch.Patching;

namespace RipPatch.Patches;

/// <summary>
/// MonoBehaviour 读取补丁：标准读取失败后用容错模式重试（缺失字段给默认值），
/// 容错也失败时写诊断文件，并对读取失败日志按脚本类型限流。
///
/// <para><b>容错之后还要修一次。</b>容错重读的结果通常是「读歪的」：嵌套结构读到一半
/// 才越界，这一层已经按错误的布局读过一遍，二进制里还剩下对不上的字节。上游导出时
/// 遇到这种结构直接抛 <c>NotImplementedException</c>（<c>SerializableValue.WalkEditor</c>
/// 的 ArrayDepth=2 分支只是空壳），<b>整个工程就此作废</b>——实测某个资源
/// 就能让一个数万条资源的工程在中途整体失败。</para>
///
/// <para>所以这里在两侧各补一道：读取侧（<see cref="CompletePartiallyReadStructure"/>）
/// 把容错读歪的结构修成「字段可遍历」；导出侧（<see cref="WalkEditor_Resilient"/> +
/// <see cref="WalkEditor_ArrayDepth2"/>）保证任何一个字段走不下去时只跳过它，
/// 不连累整个导出。</para>
/// </summary>
internal static class MonoBehaviourReadPatch
{
    /// <summary>
    /// MonoBehaviour 加载失败诊断文件路径（写入到程序运行目录）。
    /// </summary>
    private static readonly string DiagnosticFilePath = System.IO.Path.Combine(AppContext.BaseDirectory, $"MonoBehaviourDiagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
    private static readonly object DiagnosticFileLock = new();

    /// <summary>
    /// 容错读取开关：开启时 <see cref="SerializableStructure.TryRead"/> 不再因数据不匹配而失败
    /// （缺失字段保持默认值），并跳过原方法的位置校验。
    ///
    /// <para><b>为什么是 ThreadStatic。</b>
    /// 这是「当前这一次容错重读」的临时状态，不是进程级配置。上游目前是串行读取，
    /// 但一旦把读取挪进并行（<c>Parallel.For</c> / <c>Task</c>），共享的静态 bool 会让
    /// 一个线程开启容错后、另一个线程的 <c>TryRead</c> 也跟着跳过位置校验——
    /// 那是静默的数据损坏，比读取失败更糟。用 ThreadStatic 把作用域钉在调用线程上，
    /// 顺带保证「谁开的谁关」，不会再出现跨线程泄漏。</para>
    /// </summary>
    [ThreadStatic]
    private static bool t_lenientReadMode;

    /// <summary>
    /// 这一次容错重读里抛过异常的结构，<b>由内向外</b>排列（最内层在最前）。
    ///
    /// <para>越界总是先发生在最内层：外层自己读得很顺，是「嵌套字段读到一半失败」。
    /// 修尾巴要从最内层开始，每层各自交代掉剩余字段，所以整个栈都要留下。</para>
    /// </summary>
    [ThreadStatic]
    private static List<SerializableStructure>? t_failedStructures;

    /// <summary>防重入：容错重读自身也会走 <c>LoadStructure</c> 的 Postfix / Finalizer。</summary>
    [ThreadStatic]
    private static bool t_lenientRetryInProgress;

    /// <summary>容错读取的累计统计（供导出结束时的诊断输出）。</summary>
    private static int s_lenientAttempts;
    private static int s_lenientSucceeded;
    private static int s_lenientFailed;

    /// <summary>导出时被跳过的字段数（不报一句就没人知道究竟丢了多少）。</summary>
    private static int s_skippedFields;

    private static readonly HashSet<string> LoggedFailures = new();
    private static readonly object LoggedFailuresLock = new();

    /// <summary>容错读取的累计结果。导出结束时打印，避免「救回来多少条」完全不可见。</summary>
    public static (int Attempts, int Succeeded, int Failed) LenientStats =>
        (Volatile.Read(ref s_lenientAttempts), Volatile.Read(ref s_lenientSucceeded), Volatile.Read(ref s_lenientFailed));

    public static void ResetLenientStats()
    {
        Interlocked.Exchange(ref s_lenientAttempts, 0);
        Interlocked.Exchange(ref s_lenientSucceeded, 0);
        Interlocked.Exchange(ref s_lenientFailed, 0);
        Interlocked.Exchange(ref s_skippedFields, 0);
    }

    /// <summary>把容错读取的统计写进日志（无论有没有失败都打印一行）。</summary>
    public static void ReportLenientStats()
    {
        (int attempts, int succeeded, int failed) = LenientStats;
        int skipped = Volatile.Read(ref s_skippedFields);
        if (attempts == 0 && skipped == 0)
        {
            return;
        }
        Console.WriteLine(
            $"[MonoBehaviourRead] lenient retry: attempts={attempts} " +
            $"recovered={succeeded} failed={failed} fieldsSkipped={skipped}");
    }

    // ------------------------------------------------------------------
    // 读取侧
    // ------------------------------------------------------------------

    /// <summary>
    /// Harmony Prefix: 容错模式下，SerializableStructure.TryRead 直接调用 Read 并捕获异常
    /// （接受部分读取，缺失字段保持默认值），并跳过原方法的位置检查。
    /// 2.0.0 起 Read/TryRead 多了一个必填的 <c>ITypeResolver</c> 参数，
    /// 由 Harmony 按名匹配透传进来，再原样传给 Read。
    /// </summary>
    [PatchMethod(typeof(SerializableStructure), "TryRead", PatchType = PatchType.Prefix)]
    public static bool TryRead_LenientPrefix(SerializableStructure __instance, ref EndianSpanReader reader,
        IMonoBehaviour monoBehaviour, ITypeResolver resolver, ref bool __result)
    {
        if (!t_lenientReadMode)
        {
            return true; // 正常模式，走原方法
        }
        try
        {
            __instance.Read(ref reader, monoBehaviour.Collection.Version, monoBehaviour.Collection.Flags, resolver);
        }
        catch (Exception ex)
        {
            // 记下失败点，交给 Finalizer 逐字段修尾巴。
            (t_failedStructures ??= new()).Add(__instance);
            // 部分读取：缺失字段保持默认值。异常必须可见——静默吞掉会让
            // 「容错到底救回来的是什么」永远无从判断。
            Console.WriteLine(
                $"[MonoBehaviourRead] lenient read partially failed for " +
                $"'{monoBehaviour.ScriptP?.GetFullName() ?? "?"}': {ex.GetType().Name}: {ex.Message}");
        }
        __result = true; // 容错：不检查 Position != Length
        return false;    // 跳过原方法
    }

    /// <summary>
    /// Harmony Postfix: 标准读取失败后，用容错模式重新读取（尽量读，缺失字段给默认值）。
    /// </summary>
    [PatchMethod(typeof(UnloadedStructure), nameof(UnloadedStructure.LoadStructure), PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.HigherThanNormal)]
    public static void LenientRetryPostfix(UnloadedStructure __instance, ref SerializableStructure? __result)
    {
        if (__result is not null || t_lenientRetryInProgress)
        {
            return;
        }
        t_lenientRetryInProgress = true;
        bool hadLayoutFailure;
        try
        {
            Interlocked.Increment(ref s_lenientAttempts);            // 只看这一次重读的失败点：上一次（若有）的残留会让复读张冠李戴。
            t_failedStructures = null;
            t_lenientReadMode = true;
            try
            {
                __result = TryLenientRead(__instance);
            }
            finally
            {
                t_lenientReadMode = false;
            }
            hadLayoutFailure = t_failedStructures is { Count: > 0 };

            if (__result is not null)
            {
                _ = Interlocked.Increment(ref s_lenientSucceeded);
            }
        }
        finally
        {
            t_lenientRetryInProgress = false;
        }

        // 布局不匹配、但读到一半的：留给 Finalizer 收尾。真正的失败只在这里判定。
        if (__result is null && !hadLayoutFailure)
        {
            Interlocked.Increment(ref s_lenientFailed);
            // 容错也没读出任何字段：此时才写诊断文件（避免诊断文件刷屏）
            DiagnoseMonoBehaviourLoadFailure(__instance, ref __result);
        }
    }

    private static SerializableStructure? TryLenientRead(UnloadedStructure instance)
    {
        try
        {
            IMonoBehaviour mb = instance.MonoBehaviour;
            IMonoScript? script = mb.ScriptP;
            if (script is null)
            {
                return null;
            }
            string? failureReason = null;
            SerializableStructure? structure = script.GetBehaviourType(instance.AssemblyManager, out failureReason)?.CreateSerializableStructure();
            if (structure is null)
            {
                return null;
            }

            EndianSpanReader reader = new EndianSpanReader(instance.StructureData, mb.Collection.EndianType);
            // 与上游 UnloadedStructure.LoadStructure 相同：IAssemblyManager
            // 实现 ITypeResolver，用它解析脚本类型。
            if (structure.TryRead(ref reader, mb, instance.AssemblyManager))
            {
                mb.Structure = structure;
                return structure;
            }
            return null;
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"[MonoBehaviourRead] lenient retry threw for " +
                $"'{instance.MonoBehaviour.ScriptP?.GetFullName() ?? "?"}': {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 容错重读之后的收尾：把读歪的结构修成「字段可以遍历」。
    ///
    /// <para><b>为什么必须在读取阶段修。</b>结构一旦带着「读不完的嵌套字段」交给导出，
    /// YAML 遍历会在那里抛 <c>NotImplementedException</c>，整包导出失败。而「哪里读歪了」
    /// 只有本补丁的容错流程知道，别处无从判断。</para>
    ///
    /// <para><b>怎么修。</b>从最内层向外逐层把剩余字段读掉：能读的保留，读不动的跳过并
    /// 前移一字节。内层读完后，外层接着读的就是紧随其后的字节；走到最后剩下的是对不上
    /// 的旧数据时，这层字段其实已经读完了，直接丢掉那截尾巴。最外层的字段一个都没读出来
    /// 就交回上游——修不好就老实失败，而不是假装成功。</para>
    /// </summary>
    [PatchMethod(typeof(UnloadedStructure), nameof(UnloadedStructure.LoadStructure), PatchType = PatchType.Finalizer,
        OverrideIndex = 0, Priority = HarmonyLib.Priority.HigherThanNormal)]
    public static Exception? CompletePartiallyReadStructure(Exception? __exception, UnloadedStructure __instance,
        ref SerializableStructure? __result)
    {
        List<SerializableStructure>? failed = t_failedStructures;
        if (__exception is not null || __result is not null || failed is not { Count: > 0 })
        {
            return __exception;
        }

        try
        {
            IMonoBehaviour mb = __instance.MonoBehaviour;
            // 与上游 LoadStructure 同一套参数：版本 / 平台标志 / 类型解析器（IAssemblyManager 即 ITypeResolver）。
            EndianSpanReader reader = new EndianSpanReader(__instance.StructureData, mb.Collection.EndianType);
            int limit = reader.Length;
            SerializableStructure root = failed[^1];

            int read = 0;
            int skipped = 0;
            bool outermostDone = false;
            for (int i = 0; i < failed.Count; i++)
            {
                int before = reader.Position;
                (int fieldRead, int fieldSkipped) = TypeTreeReadPatch.ReadFieldsLeniently(
                    failed[i], ref reader, mb.Collection.Version, mb.Collection.Flags,
                    __instance.AssemblyManager, limit);
                read += fieldRead;
                skipped += fieldSkipped;

                if (i == failed.Count - 1)
                {
                    if (fieldRead == 0)
                    {
                        return __exception; // 最外层一无所获：维持原来的失败
                    }
                    reader.Position = limit;
                    outermostDone = true;
                }
                else if (reader.Position == before)
                {
                    break; // 这一层没前进：后面的层次序对不上，放弃收尾
                }
            }

            if (!outermostDone)
            {
                return __exception;
            }

            mb.Structure = root;
            __result = root;
            _ = Interlocked.Increment(ref s_lenientSucceeded);
            Logger.Info(LogCategory.Import,
                $"Recovered partially readable structure for `{mb.ScriptP?.GetFullName() ?? "?"}` " +
                $"({read} field(s) readable, {skipped} skipped)");
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"[MonoBehaviourRead] lenient completion threw for " +
                $"'{__instance.MonoBehaviour.ScriptP?.GetFullName() ?? "?"}': {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            t_failedStructures = null;
        }
        return __exception;
    }

    // ------------------------------------------------------------------
    // 导出侧
    // ------------------------------------------------------------------

    /// <summary>正在逐字段遍历的结构（非 null 表示这次遍历由本补丁接管）。</summary>
    [ThreadStatic]
    private static SerializableStructure? t_walking;

    /// <summary>
    /// 导出时（YAML 遍历）的结构遍历：某个字段走不下去就跳过它。
    ///
    /// <para><b>为什么替换而不是修补。</b>上游 <see cref="SerializableStructure.WalkEditor"/>
    /// 是「一个字段抛异常就整条失败」，而 YAML 遍历对进入/分隔/退出三件事的配对极其敏感，
    /// 没法在中间插入「跳过」。这里按上游同样的顺序重新走一遍，只是每个字段单独兜住异常：
    /// 字段之间照常 <c>DivideAsset</c>，进入过的字段一定退出，保证写出来的文档结构不坏。</para>
    ///
    /// <para>嵌套调用（理论上不会发生）直接交给原方法。</para>
    /// </summary>
    [PatchMethod(typeof(SerializableStructure), nameof(SerializableStructure.WalkEditor), OverrideIndex = 1,
        PatchType = PatchType.Prefix, Priority = HarmonyLib.Priority.HigherThanNormal)]
    public static bool WalkEditor_Resilient(SerializableStructure __instance, AssetWalker walker)
    {
        if (t_walking is not null || !walker.EnterAsset(__instance))
        {
            if (t_walking is not null)
            {
                return true;
            }
            return false;
        }

        bool emittedField = false;
        for (int i = 0; i < __instance.Fields.Length; i++)
        {
            SerializableType.Field etalon = __instance.Type.Fields[i];
            if (!IsFieldAvailable(__instance, etalon))
            {
                continue;
            }

            if (!walker.EnterField(__instance, etalon.Name))
            {
                continue;
            }

            try
            {
                if (emittedField)
                {
                    walker.DivideAsset(__instance);
                }
                emittedField = true;

                t_walking = __instance;
                try
                {
                    __instance.Fields[i].WalkEditor(walker, etalon);
                }
                finally
                {
                    t_walking = null;
                }
            }
            catch (Exception ex)
            {
                // 只跳过这个字段：其余字段照常写进 YAML。
                Interlocked.Increment(ref s_skippedFields);
                LogOnce($"walk:{__instance.Type.FullName}:{etalon.Name}",
                    $"[MonoBehaviourRead] skipped field '{etalon.Name}' of '{__instance.Type.FullName}' " +
                    $"while exporting ({ex.GetType().Name}: {ex.Message})");
            }
            finally
            {
                t_walking = null;
                walker.ExitField(__instance, etalon.Name);
            }
        }

        walker.ExitAsset(__instance);
        return false;
    }

    /// <summary>
    /// 导出时逐字段调用；这是上游唯一会「抛 NotImplementedException」的分支，兜住它。
    ///
    /// <para><b>目标重载。</b><see cref="SerializableValue.WalkEditor"/> 有两个重载：
    /// 无参的（<see cref="SerializablePair"/> 用）与带 <c>in SerializableType.Field</c> 的
    /// （结构字段用）。后者按确定性排序是 <c>[0]</c>：第一个参数 <c>AssetWalker</c>
    /// 排在 <c>SerializableType.Field</c> 之前。</para>
    ///
    /// <para><b>能救就救，救不了就当空节点。</b>ArrayDepth=2 的字段值是 <c>IUnityAssetBase[][]</c>，
    /// 如果它是结构（不是链表），逐个元素走一遍就与上游本该有的行为一致；
    /// 否则写一个空节点占位（等价于空数组），让这个字段存在、后面的字段不错位。</para>
    /// </summary>
    [PatchMethod(typeof(SerializableValue), nameof(SerializableValue.WalkEditor), OverrideIndex = 0,
        PatchType = PatchType.Prefix, Priority = HarmonyLib.Priority.HigherThanNormal)]
    public static bool WalkEditor_ArrayDepth2(SerializableValue __instance, AssetWalker walker,
        in SerializableType.Field etalon)
    {
        if (etalon.ArrayDepth != 2)
        {
            return true; // 其余深度上游都支持，不干扰
        }

        try
        {
            IUnityAssetBase[][] rows = __instance.AsAssetArrayArray;
            if (walker.EnterList(rows))
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    if (i > 0)
                    {
                        walker.DivideList(rows);
                    }
                    IUnityAssetBase[] row = rows[i];
                    if (walker.EnterList(row))
                    {
                        for (int j = 0; j < row.Length; j++)
                        {
                            if (j > 0)
                            {
                                walker.DivideList(row);
                            }
                            row[j].WalkEditor(walker);
                        }
                        walker.ExitList(row);
                    }
                }
                walker.ExitList(rows);
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref s_skippedFields);
            LogOnce($"depth2:{etalon.Name}", 
                $"[MonoBehaviourRead] skipped array-depth-2 field '{etalon.Name}' while exporting " +
                $"({ex.GetType().Name}: {ex.Message})");
        }
        return false;
    }

    // ------------------------------------------------------------------
    // 日志限流
    // ------------------------------------------------------------------

    /// <summary>
    /// 与上游 <c>SerializableStructure.IsAvailable</c> 同一判据：超过序列化深度上限时，
    /// 只有「不是数组」且「引擎结构体」的字段还参与遍历。
    ///
    /// <para>上游这套判断依赖私有字段 <c>Version</c>，这里用等价的版本推导：
    /// 深度上限只分 7 层（2020.2.0a21 之前）与 10 层两档。为了避免「猜错版本」把字段
    /// 漏写进 YAML，这里只在深度已经超过 10 层（两档上限都过了）时才裁字段——
    /// 比上游宽松一点，只会多写字段，不会少写。</para>
    /// </summary>
    private static bool IsFieldAvailable(SerializableStructure structure, in SerializableType.Field field)
    {
        const int MaxDepthAnyVersion = 10;
        if (structure.Depth <= MaxDepthAnyVersion)
        {
            return true;
        }
        if (field.ArrayDepth > 0)
        {
            return false;
        }
        if (field.Type.Type == PrimitiveType.Complex)
        {
            return MonoUtils.IsEngineStruct(field.Type.Namespace, field.Type.Name);
        }
        return true;
    }

    /// <summary>
    /// 限流：相同 key 只打印一次日志。
    /// </summary>
    private static bool ShouldLog(string key)
    {
        lock (LoggedFailuresLock)
        {
            return LoggedFailures.Add(key);
        }
    }

    private static void LogOnce(string key, string message)
    {
        if (ShouldLog(key))
        {
            Console.WriteLine(message);
        }
    }

    [PatchMethod(typeof(SerializableStructure), "LogMonoBehaviourMismatch", PatchType = PatchType.Prefix)]
    public static bool LimitMismatchLog(SerializableStructure structure) => ShouldLog("mm:" + structure);

    [PatchMethod(typeof(SerializableStructure), "LogMonoBehaviorReadException", PatchType = PatchType.Prefix)]
    public static bool LimitReadExceptionLog(SerializableStructure structure) => ShouldLog("re:" + structure);

    [PatchMethod(typeof(GameAssetFactory), "LogMonoBehaviorReadException", PatchType = PatchType.Prefix)]
    public static bool LimitReadExceptionLog2(IMonoBehaviour monoBehaviour) => ShouldLog("re2:" + (monoBehaviour.ScriptP?.GetFullName() ?? "?"));

    /// <summary>
    /// Harmony Prefix: 对 Logger 里的 MonoBehaviour 读取失败信息按脚本名限流（每类型只打印一次）。
    /// Logger.Log 有 (LogType,LogCategory,string) 与 (LogType,LogCategory,string[]) 两个重载，
    /// 参数个数相同；确定性排序下 string[] 版本是 index 0，string 版本是 index 1。
    /// </summary>
    [PatchMethod(typeof(Logger), "Log", OverrideIndex = 1, PatchType = PatchType.Prefix)]
    public static bool LimitLog(LogType type, LogCategory category, string message)
    {
        if (message.StartsWith("Could not read MonoBehaviour structure", StringComparison.Ordinal)
            || message.StartsWith("Unable to read MonoBehaviour Structure", StringComparison.Ordinal))
        {
            string key = ExtractScriptKey(message) ?? message;
            return ShouldLog("log:" + key);
        }
        return true;
    }

    private static string? ExtractScriptKey(string message)
    {
        int backtickStart = message.IndexOf('`');
        if (backtickStart >= 0)
        {
            int backtickEnd = message.IndexOf('`', backtickStart + 1);
            if (backtickEnd > backtickStart)
            {
                return message.Substring(backtickStart + 1, backtickEnd - backtickStart - 1);
            }
        }
        int scriptIdx = message.IndexOf("script ", StringComparison.Ordinal);
        if (scriptIdx >= 0)
        {
            int layoutIdx = message.IndexOf(" layout", scriptIdx, StringComparison.Ordinal);
            if (layoutIdx > scriptIdx)
            {
                return message.Substring(scriptIdx + 7, layoutIdx - scriptIdx - 7);
            }
        }
        return null;
    }

    /// <summary>
    /// Harmony Postfix: UnloadedStructure.LoadStructure 失败（返回 null）时，
    /// 把 MonoBehaviour 加载失败的详细信息写入独立诊断文件，便于分析根因。
    /// 诊断文件：{DiagnosticFilePath}
    /// </summary>
    public static void DiagnoseMonoBehaviourLoadFailure(UnloadedStructure __instance, ref SerializableStructure? __result)
    {
        if (__result is not null)
        {
            return; // 成功加载，不诊断
        }

        // 接口/抽象/静态类等（Script ID invalid）没有可序列化数据，跳过诊断以减少刷屏
        IMonoScript? preScript = __instance.MonoBehaviour.ScriptP;
        if (preScript is not null)
        {
            ScriptIdentifier preId = __instance.AssemblyManager.GetScriptID(
                preScript.GetAssemblyNameFixed(), preScript.Namespace.String, preScript.ClassName_R.String);
            if (!__instance.AssemblyManager.IsValid(preId))
            {
                return; // 类型无效（接口/抽象/静态类），无数据可诊断
            }
        }

        StringBuilder sb = new StringBuilder();
        try
        {
            IMonoBehaviour monoBehaviour = __instance.MonoBehaviour;
            IAssemblyManager manager = __instance.AssemblyManager;
            sb.AppendLine("===================== MonoBehaviour Load Failure =====================");

            IMonoScript? script = monoBehaviour.ScriptP;
            if (script is null)
            {
                sb.AppendLine("  m_Script: <null>");
            }
            else
            {
                string assembly = script.GetAssemblyNameFixed();
                string ns = script.Namespace.String;
                string cls = script.ClassName_R.String;
                sb.AppendLine($"  Script: {assembly} / {ns} / {cls}");

                ScriptIdentifier id = manager.GetScriptID(assembly, ns, cls);
                sb.AppendLine($"  AssemblyPresent : {manager.IsPresent(id)}");
                sb.AppendLine($"  ScriptIDValid   : {manager.IsValid(id)}");

                if (manager.TryGetSerializableType(id, monoBehaviour.Collection.Version, out SerializableType? scriptType, out string? failureReason))
                {
                    sb.AppendLine($"  SerializableType: ok (fields: {scriptType!.Fields.Count})");
                    foreach (SerializableType.Field f in scriptType.Fields)
                    {
                        sb.AppendLine($"      {f.Name} : {f.Type.FullName} (ArrayDepth={f.ArrayDepth})");
                    }
                }
                else
                {
                    sb.AppendLine($"  SerializableType: FAILED  Reason: {failureReason ?? "-"}");
                }

                AppendTypeDefinitionDiagnostics(manager, id, sb);
            }

            sb.AppendLine($"  StructureDataLength: {__instance.StructureData.Count} bytes");
            sb.AppendLine("======================================================================");
            sb.AppendLine();
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  [Diagnostic error] {ex}");
        }
        finally
        {
            lock (DiagnosticFileLock)
            {
                System.IO.File.AppendAllText(DiagnosticFilePath, sb.ToString());
            }
        }
    }

    private static void AppendTypeDefinitionDiagnostics(IAssemblyManager manager, ScriptIdentifier id, StringBuilder sb)
    {
        try
        {
            TypeDefinition type = manager.GetTypeDefinition(id);
            sb.AppendLine($"  TypeDefinition: {type.FullName}");
            sb.AppendLine($"    BaseType   : {type.BaseType?.FullName ?? "<null>"}");
            sb.AppendLine($"    IsAbstract : {type.IsAbstract}  IsInterface: {type.IsInterface}  IsSealed: {type.IsSealed}");
            sb.AppendLine($"    Fields ({type.Fields.Count}):");
            foreach (FieldDefinition field in type.Fields)
            {
                sb.AppendLine($"      {field.Name} : {field.Signature?.FieldType?.FullName ?? "<unknown>"} " +
                    $"[public={field.IsPublic}, static={field.IsStatic}, initOnly={field.IsInitOnly}, " +
                    $"notSerialized={HasAttribute(field, "NonSerializedAttribute")}, serializeField={HasAttribute(field, "SerializeField")}]");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  TypeDefinition diagnostic failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool HasAttribute(FieldDefinition field, string simpleName)
    {
        foreach (CustomAttribute attr in field.CustomAttributes)
        {
            if (attr.Constructor?.DeclaringType?.FullName?.Contains(simpleName, StringComparison.Ordinal) == true)
            {
                return true;
            }
        }
        return false;
    }
}

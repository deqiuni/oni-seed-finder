using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace OniProbe
{
    /// <summary>
    /// 把 Unity 托管程序集里的 [InternalCall] / P-Invoke 方法体替换成托管桩，
    /// 让 Assembly-CSharp 的纯逻辑(worldgen)可以在没有 Unity 原生运行时的 .NET 8 上跑。
    /// Mathf/Vector2/Vector3/Rect 等数学实现本来就在托管侧，复用真货。
    /// </summary>
    internal static class OniPatcher
    {
        public const string GameData = @"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded\OxygenNotIncluded_Data";
        public static string ManagedDir => Path.Combine(GameData, "Managed");
        public static string OutputRoot => Path.Combine(Path.GetTempPath(), "oni_patch");
        public static string PersistDir => Path.Combine(Path.GetTempPath(), "oni_persist");

        private const string PatchVersion = "v11";

        private enum OverrideKind
        {
            ReturnFalse,
            ReturnTrue,
            /// <summary>只有原版(空 dlcId)算已订阅/已激活。</summary>
            VanillaOnly,
            /// <summary>跳过 DLC 的世界混合逻辑：直接返回 new MutatedClusterLayout(layout)。</summary>
            PassthroughLayout,
            /// <summary>空实现。</summary>
            NoOp,
            /// <summary>返回 new T()（T = 返回类型）。</summary>
            ReturnNewInstance,
            /// <summary>返回 default(T)（值类型零值）。</summary>
            ReturnDefault,
        }

        private static readonly string[] PatchPrefixes = { "UnityEngine" };

        /// <summary>Assembly-CSharp 里需要强制改写的方法(类型名.方法名 -> 规则)。</summary>
        private static readonly Dictionary<string, OverrideKind> ForcedOverrides = new Dictionary<string, OverrideKind>
        {
            // DLC 全开：离线宿主没有 Steam 订阅状态，直接视为全部内容已订阅/已激活
            { "DlcManager.IsContentSubscribed", OverrideKind.ReturnTrue },
            { "DlcManager.IsContentActive", OverrideKind.ReturnTrue },
            { "DlcManager.IsExpansion1Active", OverrideKind.ReturnTrue },
            { "DlcManager.CheckPlatformSubscription", OverrideKind.ReturnTrue },
            { "DlcManager.IsDlcInstalled", OverrideKind.ReturnTrue },
            { "DlcManager.IsContentInstalled", OverrideKind.ReturnTrue },
            { "DlcManager.IsContentOwned", OverrideKind.ReturnTrue },
            // 世界/子世界混合依赖 CustomGameSettings / GenericGameSettings 单例，离线宿主里是 null。
            // 没有混合设置时该方法本来就不做任何替换，所以直接跳过等价于"无混合"，对 Spaced Out 集群无影响。
            { "WorldgenMixing.DoWorldMixing", OverrideKind.PassthroughLayout },
            { "WorldgenMixing.DoSubworldMixing", OverrideKind.NoOp },
            // 离线宿主没有 Db 单例；GenerateConfigs 只需要它取疾病索引
            { "Db.Get", OverrideKind.ReturnNewInstance },
            { "Diseases.GetIndex", OverrideKind.ReturnDefault },
            // 离线宿主没有 Unity 的 SubstanceTable 资源；元素数值从 YAML 读，只跳过 Substance 绑定
            { "ElementLoader.ManifestSubstanceForElement", OverrideKind.ReturnTrue },
        };

        public static void EnsurePatched()
        {
            Directory.CreateDirectory(OutputRoot);
            var stamp = Path.Combine(OutputRoot, "version.txt");
            if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == PatchVersion)
            {
                return;
            }

            foreach (var file in Directory.GetFiles(ManagedDir, "*.dll"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                bool unityModule = PatchPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));
                bool gameAssembly = name == "Assembly-CSharp" || name == "Assembly-CSharp-firstpass";
                if (!unityModule && !gameAssembly)
                {
                    continue;
                }
                var dst = Path.Combine(OutputRoot, Path.GetFileName(file));
                try
                {
                    PatchAssembly(file, dst, forcedOnly: !unityModule);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"[patch] {name}: {e.GetType().Name} {e.Message}");
                }
            }
            File.WriteAllText(stamp, PatchVersion);
        }

        private static void PatchAssembly(string src, string dst, bool forcedOnly)
        {
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(ManagedDir);
            using var module = ModuleDefinition.ReadModule(src, new ReaderParameters
            {
                AssemblyResolver = resolver,
                ReadSymbols = false,
                InMemory = true,
            });

            var logLine = module.ImportReference(
                typeof(OniPatcher).GetMethod(nameof(UnityLog), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static));

            int patched = 0;
            foreach (var type in module.GetTypes())
            {
                foreach (var method in type.Methods)
                {
                    var key = type.Name + "." + method.Name;
                    if (forcedOnly)
                    {
                        if (!ForcedOverrides.TryGetValue(key, out var kind))
                        {
                            continue;
                        }
                        try
                        {
                            EmitForced(method, kind, module);
                            patched++;
                        }
                        catch (Exception e)
                        {
                            Console.Error.WriteLine($"[patch] {type.FullName}::{method.Name}: {e.Message}");
                        }
                        continue;
                    }

                    var forced = ForcedValue(key);
                    bool isInternalCall = (method.ImplAttributes & MethodImplAttributes.InternalCall) != 0 || method.HasPInvokeInfo;
                    if (!forced.HasValue && !isInternalCall)
                    {
                        continue;
                    }
                    try
                    {
                        if (IsDebugLog(type, method) && logLine != null)
                        {
                            EmitLogCall(method, logLine);
                        }
                        else
                        {
                            Stub(method, key, forced);
                        }
                        patched++;
                    }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine($"[patch] {type.FullName}::{method.Name}: {e.Message}");
                    }
                }
            }

            module.Write(dst);
            Console.Error.WriteLine($"[patch] {Path.GetFileName(src)} -> patched {patched}");
        }

        private static void EmitForced(MethodDefinition method, OverrideKind kind, ModuleDefinition module)
        {
            MakeWritable(method);
            var body = new MethodBody(method) { InitLocals = true };
            method.Body = body;
            var il = body.GetILProcessor();

            switch (kind)
            {
                case OverrideKind.ReturnFalse:
                    EmitReturnBool(il, false);
                    return;

                case OverrideKind.ReturnTrue:
                    EmitReturnBool(il, true);
                    return;

                case OverrideKind.VanillaOnly:
                    var isNullOrEmpty = module.ImportReference(typeof(string).GetMethod(
                        nameof(string.IsNullOrEmpty), new[] { typeof(string) }));
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, isNullOrEmpty);
                    il.Emit(OpCodes.Ret);
                    return;

                case OverrideKind.NoOp:
                    il.Emit(OpCodes.Ret);
                    return;

                case OverrideKind.ReturnNewInstance:
                    var retType = method.ReturnType;
                    var newCtor = new MethodReference(".ctor", module.TypeSystem.Void, retType) { HasThis = true };
                    il.Emit(OpCodes.Newobj, newCtor);
                    il.Emit(OpCodes.Ret);
                    return;

                case OverrideKind.ReturnDefault:
                    EmitDefaultReturn(method, il);
                    return;

                case OverrideKind.PassthroughLayout:
                    var layoutType = method.Parameters[0].ParameterType;
                    var mutated = FindTypeRef(module, "MutatedClusterLayout");
                    if (mutated == null)
                    {
                        throw new InvalidOperationException("MutatedClusterLayout type ref not found");
                    }
                    var ctor = new MethodReference(".ctor", module.TypeSystem.Void, mutated) { HasThis = true };
                    ctor.Parameters.Add(new ParameterDefinition(layoutType));
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Newobj, ctor);
                    il.Emit(OpCodes.Ret);
                    return;

                default:
                    throw new InvalidOperationException("unknown override kind " + kind);
            }
        }

        private static TypeReference FindTypeRef(ModuleDefinition module, string name)
        {
            foreach (var t in module.GetTypes())
            {
                if (t.Name == name)
                {
                    return t;
                }
            }
            foreach (var t in module.GetTypeReferences())
            {
                if (t.Name == name)
                {
                    return t;
                }
            }
            return null;
        }

        /// <summary>静态注入的日志出口，Unity 的 Debug.Log 会转发到这里。</summary>
        public static void UnityLog(object msg)
        {
            Console.Error.WriteLine("[unity] " + msg);
        }

        private static bool IsDebugLog(TypeDefinition type, MethodDefinition method)
        {
            if (type.Name != "Debug" && type.Name != "DebugLogHandler")
            {
                return false;
            }
            if (method.Name != "Log" && method.Name != "LogWarning" && method.Name != "LogError")
            {
                return false;
            }
            return method.Parameters.Count == 1 && method.Parameters[0].ParameterType.MetadataType == MetadataType.Object;
        }

        private static void EmitLogCall(MethodDefinition method, MethodReference logLine)
        {
            MakeWritable(method);
            var body = new MethodBody(method) { InitLocals = true };
            method.Body = body;
            var il = body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, logLine);
            EmitDefaultReturn(method, il);
        }

        private static void Stub(MethodDefinition method, string key, bool? forced)
        {
            MakeWritable(method);
            var body = new MethodBody(method) { InitLocals = true };
            method.Body = body;
            var il = body.GetILProcessor();

            switch (key)
            {
                case "Application.get_dataPath":
                    EmitReturnString(il, GameData);
                    return;
                case "Application.get_streamingAssetsPath":
                    EmitReturnString(il, Path.Combine(GameData, "StreamingAssets"));
                    return;
                case "Application.get_persistentDataPath":
                case "Application.get_temporaryCachePath":
                    EmitReturnString(il, PersistDir);
                    return;
                case "Application.get_isEditor":
                    EmitReturnBool(il, false);
                    return;
                case "Application.get_isPlaying":
                case "Application.get_isFocused":
                case "Application.get_isBatchMode":
                case "Debug.get_isDebugBuild":
                    EmitReturnBool(il, false);
                    return;
                case "Application.get_version":
                    EmitReturnString(il, "1.0");
                    return;
                case "Application.get_unityVersion":
                    EmitReturnString(il, "2021.3.0f1");
                    return;
                case "Time.get_realtimeSinceStartup":
                case "Time.get_time":
                case "Time.get_timeSinceLevelLoad":
                case "Time.get_unscaledTime":
                    EmitReturnSingle(il, 1.0f);
                    return;
                case "Time.get_deltaTime":
                case "Time.get_unscaledDeltaTime":
                case "Time.get_fixedDeltaTime":
                    EmitReturnSingle(il, 0.02f);
                    return;
            }

            if (forced.HasValue && method.ReturnType.MetadataType == MetadataType.Boolean)
            {
                EmitReturnBool(il, forced.Value);
                return;
            }

            if (method.ReturnType.MetadataType == MetadataType.Void)
            {
                il.Emit(OpCodes.Ret);
                return;
            }
            if (method.ReturnType.MetadataType == MetadataType.Boolean)
            {
                // 默认 true，避免 `obj != null` 这类检查被误判
                EmitReturnBool(il, key.EndsWith("IsNativeObjectAlive", StringComparison.Ordinal));
                return;
            }
            EmitDefaultReturn(method, il);
        }

        private static bool? ForcedValue(string key)
        {
            switch (key)
            {
                case "Application.get_dataPath":
                case "Application.get_streamingAssetsPath":
                case "Application.get_persistentDataPath":
                case "Application.get_temporaryCachePath":
                case "Application.get_isEditor":
                case "Application.get_isPlaying":
                case "Application.get_isFocused":
                case "Application.get_isBatchMode":
                case "Debug.get_isDebugBuild":
                case "Application.get_version":
                case "Application.get_unityVersion":
                case "Time.get_realtimeSinceStartup":
                case "Time.get_time":
                case "Time.get_timeSinceLevelLoad":
                case "Time.get_unscaledTime":
                case "Time.get_deltaTime":
                case "Time.get_unscaledDeltaTime":
                case "Time.get_fixedDeltaTime":
                    return true;
                default:
                    return null;
            }
        }

        private static void MakeWritable(MethodDefinition method)
        {
            method.ImplAttributes &= ~MethodImplAttributes.InternalCall;
            method.ImplAttributes &= ~MethodImplAttributes.Unmanaged;
            method.ImplAttributes |= MethodImplAttributes.IL | MethodImplAttributes.Managed;
            if (method.HasPInvokeInfo)
            {
                method.PInvokeInfo = null;
                method.IsPInvokeImpl = false;
            }
            method.IsAbstract = false;
        }

        private static void EmitReturnString(ILProcessor il, string value)
        {
            il.Emit(OpCodes.Ldstr, value);
            il.Emit(OpCodes.Ret);
        }

        private static void EmitReturnBool(ILProcessor il, bool value)
        {
            il.Emit(value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        }

        private static void EmitReturnSingle(ILProcessor il, float value)
        {
            il.Emit(OpCodes.Ldc_R4, value);
            il.Emit(OpCodes.Ret);
        }

        private static void EmitDefaultReturn(MethodDefinition method, ILProcessor il)
        {
            var rt = method.ReturnType;
            if (!rt.IsValueType)
            {
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
                return;
            }
            var local = new VariableDefinition(rt);
            method.Body.Variables.Add(local);
            il.Emit(OpCodes.Ldloca_S, local);
            il.Emit(OpCodes.Initobj, rt);
            il.Emit(OpCodes.Ldloc_0);
            il.Emit(OpCodes.Ret);
        }
    }
}

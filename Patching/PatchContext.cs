using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public sealed class PatchContext
{
    public ModuleDefinition Module { get; }
    public DefaultAssemblyResolver Resolver { get; }
    public PatchOptions Options { get; }

    private AssemblyDefinition? _coreModule;
    private AssemblyDefinition? _mscorlib;
    private AssemblyDefinition? _heathen;
    private AssemblyDefinition? _steamworksNet;

    public AssemblyDefinition CoreModule => _coreModule ??=
        Resolver.Resolve(new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0, 0, 0)));

    public AssemblyDefinition Mscorlib => _mscorlib ??=
        Resolver.Resolve(new AssemblyNameReference("mscorlib", new Version(4, 0, 0, 0)));

    public AssemblyDefinition Heathen => _heathen ??=
        Resolver.Resolve(new AssemblyNameReference("Heathen.Steamworks", new Version(0, 0, 0, 0)));

    public AssemblyDefinition SteamworksNet => _steamworksNet ??=
        Resolver.Resolve(new AssemblyNameReference("com.rlabrecque.steamworks.net", new Version(0, 0, 0, 0)));

    private MethodReference? _opImplicitRef;
    private MethodReference? _isActiveAndEnabledRef;
    private TypeReference? _monoBehaviourRef;
    private MethodReference? _isFocusedRef;
    private MethodReference? _realtimeSinceStartupRef;
    private TypeReference? _exceptionRef;
    private TypeDefinition? _openListType;
    private TypeDefinition? _openDictType;

    public MethodReference OpImplicitRef => _opImplicitRef ??= Module.ImportReference(
        CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Object")
            .Methods.First(m => m.Name == "op_Implicit" && m.Parameters.Count == 1));

    public MethodReference IsActiveAndEnabledRef => _isActiveAndEnabledRef ??= Module.ImportReference(
        CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Behaviour")
            .Methods.First(m => m.Name == "get_isActiveAndEnabled" && m.Parameters.Count == 0));

    public TypeReference MonoBehaviourRef => _monoBehaviourRef ??= Module.ImportReference(
        CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.MonoBehaviour"));

    public MethodReference IsFocusedRef => _isFocusedRef ??= Module.ImportReference(
        CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Application")
            .Methods.First(m => m.Name == "get_isFocused" && m.Parameters.Count == 0));

    public MethodReference RealtimeSinceStartupRef => _realtimeSinceStartupRef ??= Module.ImportReference(
        CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Time")
            .Methods.First(m => m.Name == "get_realtimeSinceStartup" && m.Parameters.Count == 0));

    public TypeReference ExceptionRef => _exceptionRef ??= Module.ImportReference(
        Mscorlib.MainModule.Types.First(t => t.FullName == "System.Exception"));

    public TypeDefinition OpenListType => _openListType ??=
        Mscorlib.MainModule.Types.First(t => t.FullName == "System.Collections.Generic.List`1");

    public TypeDefinition OpenDictType => _openDictType ??=
        Mscorlib.MainModule.Types.First(t => t.FullName == "System.Collections.Generic.Dictionary`2");

    public PatchContext(ModuleDefinition module, DefaultAssemblyResolver resolver, PatchOptions? options = null)
    {
        Module = module;
        Resolver = resolver;
        Options = options ?? new PatchOptions();
    }

    public TypeDefinition? FindType(string fullName) =>
        Module.Types.FirstOrDefault(t => t.FullName == fullName);

    public static void EnsurePublic(TypeDefinition? type)
    {
        if (type == null) return;
        if (type.IsNested)
        {
            EnsurePublic(type.DeclaringType);
            type.IsNestedPublic = true;
        }
        else
        {
            type.IsPublic = true;
        }
    }

    public static void EnsurePublic(FieldDefinition? field)
    {
        if (field == null) return;
        EnsurePublic(field.DeclaringType);
        if (field.IsPublic) return;
        if (!field.IsStatic)
        {
            throw new InvalidOperationException(
                $"Запрещено делать публичным нестатическое приватное поле {field.FullName}: это нарушит бинарную сериализацию сцен Unity (level0). Используйте EnsureFieldGetter.");
        }
        field.IsPublic = true;
    }

    public static void EnsurePublic(MethodDefinition? method)
    {
        if (method == null) return;
        EnsurePublic(method.DeclaringType);
        method.IsPublic = true;
    }

    public static MethodDefinition EnsureFieldGetter(TypeDefinition declaringType, FieldDefinition field, string getterName)
    {
        EnsurePublic(declaringType);
        var existing = declaringType.Methods.FirstOrDefault(m => m.Name == getterName && m.Parameters.Count == 0);
        if (existing != null) return existing;

        var getter = new MethodDefinition(
            getterName,
            MethodAttributes.Public | MethodAttributes.HideBySig,
            field.FieldType);
        var il = getter.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        declaringType.Methods.Add(getter);
        return getter;
    }

    public static FieldDefinition EnsureStaticField(TypeDefinition declaringType, string name, TypeReference fieldType)
    {
        var existing = declaringType.Fields.FirstOrDefault(f => f.Name == name);
        if (existing != null) return existing;

        var created = new FieldDefinition(name, FieldAttributes.Public | FieldAttributes.Static, fieldType);
        declaringType.Fields.Add(created);
        return created;
    }

    public static void PatchReturnBool(MethodDefinition method, bool returnValue)
    {
        method.Body.Instructions.Clear();
        method.Body.Variables.Clear();
        method.Body.ExceptionHandlers.Clear();

        var il = method.Body.GetILProcessor();
        il.Emit(returnValue ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
    }

    public MethodReference MakeHostInstanceGeneric(MethodDefinition openMethodDef, params TypeReference[] typeArgs)
    {
        var openTypeRef = Module.ImportReference(openMethodDef.DeclaringType);
        var git = new GenericInstanceType(openTypeRef);
        foreach (var arg in typeArgs)
        {
            git.GenericArguments.Add(arg);
        }

        TypeReference MapType(TypeReference t) => t switch
        {
            GenericParameter gp when gp.Type == GenericParameterType.Type => openTypeRef.GenericParameters[gp.Position],
            ByReferenceType br => new ByReferenceType(MapType(br.ElementType)),
            ArrayType arr => new ArrayType(MapType(arr.ElementType), arr.Rank),
            _ => Module.ImportReference(t)
        };

        var methodRef = new MethodReference(openMethodDef.Name, MapType(openMethodDef.ReturnType), git)
        {
            HasThis = openMethodDef.HasThis,
            ExplicitThis = openMethodDef.ExplicitThis,
            CallingConvention = openMethodDef.CallingConvention
        };

        foreach (var p in openMethodDef.Parameters)
        {
            methodRef.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, MapType(p.ParameterType)));
        }

        return methodRef;
    }

    public MethodDefinition? EnsureSafeCoroutineRunner(TypeDefinition targetType, string runnerMethodName)
    {
        var existing = targetType.Methods.FirstOrDefault(m => m.Name == runnerMethodName);
        if (existing != null) return existing;

        var shopType = FindType("BongoCat.Shop");
        var normalShopField = shopType?.Fields.FirstOrDefault(f => f.Name == "NormalShop" && f.IsStatic);
        if (normalShopField == null) return null;

        EnsurePublic(normalShopField);
        EnsurePublic(targetType);

        var runner = new MethodDefinition(
            runnerMethodName,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            MonoBehaviourRef);
        runner.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, targetType));

        var il = runner.Body.GetILProcessor();
        var lblCheckShop = il.Create(OpCodes.Ldsfld, normalShopField);
        var lblRetDup = il.Create(OpCodes.Ret);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse_S, lblCheckShop);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, IsActiveAndEnabledRef);
        il.Emit(OpCodes.Brfalse_S, lblCheckShop);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);

        il.Append(lblCheckShop);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Call, OpImplicitRef);
        il.Emit(OpCodes.Brtrue_S, lblRetDup);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);

        il.Append(lblRetDup);
        runner.Body.OptimizeMacros();
        targetType.Methods.Add(runner);
        return runner;
    }

    public MethodDefinition? EnsureBackgroundScheduler()
    {
        var shopType = FindType("BongoCat.Shop");
        var isEmoteShopField = shopType?.Fields.FirstOrDefault(f => f.Name == "_isEmoteShop");
        if (shopType == null || isEmoteShopField == null) return null;

        EnsurePublic(shopType);

        var dispatcher = shopType.Methods.FirstOrDefault(m => m.Name == "RunBackgroundAutomations");
        if (dispatcher == null)
        {
            dispatcher = new MethodDefinition(
                "RunBackgroundAutomations",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                Module.TypeSystem.Void);

            var il = dispatcher.Body.GetILProcessor();
            var finalRet = il.Create(OpCodes.Ret);
            var earlyRet = il.Create(OpCodes.Ret);

            // Выполняем раз в секунду строго на главном экземпляре Shop.NormalShop (!_isEmoteShop)
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Brfalse, finalRet);
            il.Append(earlyRet);
            il.Append(finalRet);

            dispatcher.Body.OptimizeMacros();
            shopType.Methods.Add(dispatcher);
        }

        var timerStateMachine = shopType.NestedTypes.FirstOrDefault(nt => nt.Name.StartsWith("<TimerUpdate>d__"));
        var moveNext = timerStateMachine?.Methods.FirstOrDefault(m => m.Name == "MoveNext");
        var stateThisField = timerStateMachine?.Fields.FirstOrDefault(f => f.Name == "<>4__this");

        if (moveNext is { HasBody: true } && stateThisField != null &&
            !moveNext.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("RunBackgroundAutomations") == true))
        {
            var yieldTrueLoad = moveNext.Body.Instructions.LastOrDefault(i =>
                i.OpCode == OpCodes.Ldc_I4_1 && i.Next?.OpCode == OpCodes.Ret);
            if (yieldTrueLoad != null)
            {
                moveNext.Body.SimplifyMacros();
                var ilTimer = moveNext.Body.GetILProcessor();
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Ldarg_0));
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Ldfld, stateThisField));
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Callvirt, dispatcher));
                moveNext.Body.OptimizeMacros();
            }
        }

        return dispatcher;
    }

    public static void RegisterScheduledCall(MethodDefinition dispatcher, MethodDefinition staticTarget)
    {
        if (dispatcher.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == staticTarget.Name))
            return;

        dispatcher.Body.SimplifyMacros();
        var il = dispatcher.Body.GetILProcessor();
        var finalRet = dispatcher.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret);
        var callInst = il.Create(OpCodes.Call, staticTarget);

        foreach (var inst in dispatcher.Body.Instructions)
        {
            if (inst.Operand == finalRet && inst.OpCode == OpCodes.Brfalse)
            {
                inst.Operand = callInst;
            }
        }

        il.InsertBefore(finalRet, callInst);
        dispatcher.Body.OptimizeMacros();
    }
}

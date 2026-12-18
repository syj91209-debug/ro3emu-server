using Mono.Cecil;
using Mono.Cecil.Cil;
using Ro3Emu.ClientPatching;

namespace Ro3Emu.Setup.Tests;

/// <summary>
/// The text sinks (<see cref="TextSink"/>) on synthetic assemblies: a TextMeshPro with TMP_Text's setters and the two
/// Awake methods, a HUD with HUDTextHelper.SetWordCell(kName), a HappyEngine.Resource with LauncherLanguage.Get, and a
/// Ro3Emu.Loc with the Ro3Loc methods. A translated client maps through Map*; one that keeps its own Chinese
/// (--lang zh-CN) goes through Ro3Loc.Plain alone, without TextFit.
/// </summary>
public sealed class TextSinkTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "ro3emu-textsink-" + Guid.NewGuid().ToString("N"));

    public TextSinkTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static AssemblyDefinition Assembly(string name) =>
        AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, new Version(0, 0)), name, ModuleKind.Dll);

    static MethodDefinition Method(ModuleDefinition module, string name, TypeReference returns, MethodAttributes attributes, params (string Name, TypeReference Type)[] parameters)
    {
        var method = new MethodDefinition(name, attributes | MethodAttributes.Public | MethodAttributes.HideBySig, returns);
        foreach (var (parameter, type) in parameters) method.Parameters.Add(new ParameterDefinition(parameter, ParameterAttributes.None, type));
        var il = method.Body.GetILProcessor();
        if (returns == module.TypeSystem.String) il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
        return method;
    }

    static TypeDefinition Type(ModuleDefinition module, string ns, string name)
    {
        var type = new TypeDefinition(ns, name, TypeAttributes.Public, module.TypeSystem.Object);
        module.Types.Add(type);
        return type;
    }

    /// <summary>A Ro3Emu.Loc.dll with Ro3Loc.Map, MapAwake, MapHud and Plain(string), each returning its argument.</summary>
    string LocDll()
    {
        using var assembly = Assembly("Ro3Emu.Loc");
        var module = assembly.MainModule;
        var loc = Type(module, "Ro3Emu.Loc", "Ro3Loc");
        foreach (var name in new[] { "Map", "MapAwake", "MapHud", TextSink.Plain })
            loc.Methods.Add(Method(module, name, module.TypeSystem.String, MethodAttributes.Static, ("text", module.TypeSystem.String)));
        var path = Path.Combine(_dir, "Ro3Emu.Loc.dll");
        assembly.Write(path);
        return path;
    }

    /// <summary>A Ro3Emu.ClientHooks.dll with TextFit.Touch(object).</summary>
    string HooksDll()
    {
        using var assembly = Assembly("Ro3Emu.ClientHooks");
        var module = assembly.MainModule;
        Type(module, "Ro3Emu.ClientHooks", "TextFit").Methods.Add(Method(module, "Touch", module.TypeSystem.Void, MethodAttributes.Static, ("label", module.TypeSystem.Object)));
        var path = Path.Combine(_dir, "Ro3Emu.ClientHooks.dll");
        assembly.Write(path);
        return path;
    }

    static AssemblyDefinition TextMeshPro()
    {
        var assembly = Assembly("Unity.TextMeshPro");
        var module = assembly.MainModule;
        var text = Type(module, "TMPro", "TMP_Text");
        text.Fields.Add(new FieldDefinition("m_text", FieldAttributes.Family, module.TypeSystem.String));
        text.Methods.Add(Method(module, "set_text", module.TypeSystem.Void, MethodAttributes.SpecialName, ("value", module.TypeSystem.String)));
        text.Methods.Add(Method(module, "SetText", module.TypeSystem.Void, 0, ("sourceText", module.TypeSystem.String)));
        text.Methods.Add(Method(module, "SetText", module.TypeSystem.Void, 0, ("sourceText", module.TypeSystem.String), ("arg0", module.TypeSystem.Single)));
        foreach (var name in new[] { "TextMeshProUGUI", "TextMeshPro" })
            Type(module, "TMPro", name).Methods.Add(Method(module, "Awake", module.TypeSystem.Void, 0));
        return assembly;
    }

    static List<string> Calls(TypeDefinition type) =>
        [.. type.Methods.SelectMany(m => m.Body.Instructions).Where(i => i.OpCode == OpCodes.Call).Select(i => ((MethodReference)i.Operand).Name)];

    [Fact]
    public void ATranslatedClientMapsTheTmpTextsAndFitsTheLabels()
    {
        using var tmp = TextMeshPro();
        Assert.Equal("text sink: TMP_Text 3 setters + 2 Awake -> Ro3Loc, TextFit", TextSink.PatchTmp(tmp.MainModule, LocDll(), HooksDll()));
        Assert.Equal(["Touch", "Map", "Touch", "Map", "Touch", "Map"], Calls(tmp.MainModule.GetType("TMPro.TMP_Text")));
        Assert.Equal(["Touch", "MapAwake"], Calls(tmp.MainModule.GetType("TMPro.TextMeshPro")));
    }

    [Fact]
    public void AClientInItsOwnChineseOnlyTakesTheNoteOutOfTheTmpTexts()
    {
        using var tmp = TextMeshPro();
        // The hooks DLL is not read: no label changes its size.
        string missingHooks = Path.Combine(_dir, "no-hooks.dll");
        Assert.Equal("text sink: TMP_Text 3 setters + 2 Awake -> Ro3Loc.Plain", TextSink.PatchTmp(tmp.MainModule, LocDll(), missingHooks, translate: false));
        Assert.Equal([TextSink.Plain, TextSink.Plain, TextSink.Plain], Calls(tmp.MainModule.GetType("TMPro.TMP_Text")));
        Assert.Equal([TextSink.Plain], Calls(tmp.MainModule.GetType("TMPro.TextMeshProUGUI")));
        Assert.Equal([TextSink.Plain], Calls(tmp.MainModule.GetType("TMPro.TextMeshPro")));
    }

    [Fact]
    public void AClientInItsOwnChineseOnlyTakesTheNoteOutOfTheHudNames()
    {
        using var hud = Assembly("HUD");
        var module = hud.MainModule;
        var helper = Type(module, "", "HUDTextHelper");
        helper.Methods.Add(Method(module, "SetWordCell", module.TypeSystem.Void, 0, ("kName", module.TypeSystem.String)));
        Assert.Equal("text sink: HUDTextHelper.SetWordCell x1 -> Ro3Loc.Plain", TextSink.PatchHud(module, LocDll(), translate: false));
        Assert.Equal([TextSink.Plain], Calls(helper));
    }

    [Fact]
    public void AClientInItsOwnChineseOnlyTakesTheNoteOutOfTheLauncherTexts()
    {
        using var resource = Assembly("HappyEngine.Resource");
        var module = resource.MainModule;
        var language = Type(module, "HappyEngine.Runtime.NewRuntimeSystem", "LauncherLanguage");
        language.Methods.Add(Method(module, "Get", module.TypeSystem.String, MethodAttributes.Static, ("key", module.TypeSystem.String)));
        Assert.Equal("text sink: LauncherLanguage.Get x1 -> Ro3Loc.Plain", TextSink.PatchLauncher(module, LocDll(), translate: false));
        Assert.Equal([TextSink.Plain], Calls(language));
    }
}

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Windows;

namespace Ro3Emu.LauncherShell;

/// <summary>
/// Starts the launcher's program: app\ beside this exe when it is whole, else the built-in copy, which then downloads
/// what is damaged (Ro3EmuController.UpdateFromServerAsync). This exe stays the same from release to release, so what it
/// agrees on with the program must too: the names below, Ro3EmuLauncher.dll and version.json.
/// </summary>
static class Program
{
    const string ProgramAssembly = "Ro3EmuLauncher.dll";
    /// <summary>Start the built-in copy: app\ is whole but failed to start. The program waits for the exe that says so to close.</summary>
    const string FallbackArgument = "--fallback";
    /// <summary>AppContext data for the program: "true" when it is the built-in copy.</summary>
    const string FallbackData = "Ro3Emu.Launcher.Fallback";
    /// <summary>AppContext data for the program: the folder it runs from.</summary>
    const string FolderData = "Ro3Emu.Launcher.Folder";
    /// <summary>AppContext data the program sets to "true" once its page is up: from then on a failure is its own.</summary>
    const string StartedData = "Ro3Emu.Launcher.Started";

    [STAThread]
    static int Main(string[] args)
    {
        string exe = Environment.ProcessPath!;
        var installed = args.Contains(FallbackArgument) ? null : ProgramFolder.Open(Path.Combine(Path.GetDirectoryName(exe)!, "app"));
        var program = installed ?? BuiltIn();
        if (program == null) return Fail("app\\");
        AppContext.SetData(FallbackData, installed == null ? "true" : "false");
        AppContext.SetData(FolderData, program.Folder);
        try
        {
            return Run(program);
        }
        catch (Exception e) when (AppContext.GetData(StartedData) is not "true")
        {
            if (installed == null) return Fail(e.Message);
            Process.Start(new ProcessStartInfo(exe, FallbackArgument) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
            return 1;
        }
    }

    static ProgramFolder? BuiltIn()
    {
        using var zip = typeof(Program).Assembly.GetManifestResourceStream("program.zip");
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RO3Emu", "launcher-program");
        return zip == null ? null : ProgramFolder.Unpack(zip, cache);
    }

    /// <summary>Runs the program in this process: its assemblies and native DLLs come from its folder, .NET and WPF from this exe.</summary>
    static int Run(ProgramFolder program)
    {
        var context = AssemblyLoadContext.Default;
        context.Resolving += (loader, name) => program.Find(name.Name + ".dll") is { } path ? loader.LoadFromAssemblyPath(path) : null;
        context.ResolvingUnmanagedDll += (_, name) =>
            (program.Find(name) ?? program.Find(name + ".dll")) is { } path && NativeLibrary.TryLoad(path, out nint library) ? library : 0;
        string main = program.Find(ProgramAssembly) ?? throw new FileNotFoundException(ProgramAssembly);
        var entry = context.LoadFromAssemblyPath(main).EntryPoint ?? throw new MissingMethodException(ProgramAssembly, "Main");
        return entry.Invoke(null, BindingFlags.DoNotWrapExceptions, null, entry.GetParameters().Length == 0 ? [] : [Array.Empty<string>()], null) as int? ?? 0;
    }

    static int Fail(string detail)
    {
        MessageBox.Show(
            "启动器的文件不完整，可能被杀毒软件删除了。请重新下载完整的启动器压缩包，解压覆盖到原来的文件夹。\n\n"
            + "The launcher's files are incomplete; an antivirus program may have removed them. Download the full launcher zip again and extract it over the old folder.\n\n"
            + detail, "Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
        return 1;
    }
}

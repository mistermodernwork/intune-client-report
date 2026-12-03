using System.Runtime.InteropServices;
using IntuneTools.Shared;

namespace IntunePolicyCompare;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Options (--a, --b, --folder, ...) = command line mode with exit codes; no options = GUI.
        // Plain file/folder arguments (e.g. files dropped on the EXE) open in the GUI.
        if (args.Any(a => a.StartsWith("--", StringComparison.Ordinal) || a is "-h" or "/?" or "-?"))
            return CompareCli.Run(args, Console.Out, Console.Error);

        ReleaseOwnConsole();
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(args));
        return 0;
    }

    /// <summary>Started from Explorer, the console window belongs to this process only: release it.</summary>
    private static void ReleaseOwnConsole()
    {
        var list = new uint[2];
        if (NativeMethods.GetConsoleProcessList(list, (uint)list.Length) == 1) NativeMethods.FreeConsole();
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool FreeConsole();
    }
}

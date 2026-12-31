using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AuraIslandLauncher;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [STAThread]
    private static int Main(string[] args)
    {
        string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string root = baseDir;
        // 如果被放在 versions\<ver>\ 里误启动，自动回到安装根目录
        var parent = Directory.GetParent(baseDir);
        if (parent != null && parent.Name.Equals("versions", StringComparison.OrdinalIgnoreCase) && parent.Parent != null)
            root = parent.Parent.FullName;

        string exe = ResolveTarget(root);
        if (string.IsNullOrEmpty(exe))
        {
            MessageBoxW(IntPtr.Zero,
                "没有找到浮光岛的主程序。\n\n请确认 versions 文件夹完整（包含对应版本的 AuraIsland.exe），或重新解压安装包。",
                "浮光岛", 0x10);
            return 1;
        }

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe) ?? root,
                UseShellExecute = false
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBoxW(IntPtr.Zero, "启动浮光岛失败：\n" + ex.Message, "浮光岛", 0x10);
            return 1;
        }
    }

    private static string ResolveTarget(string root)
    {
        try
        {
            string curFile = Path.Combine(root, "current.txt");
            string ver = File.Exists(curFile) ? File.ReadAllText(curFile).Trim() : "";
            if (!string.IsNullOrEmpty(ver))
            {
                var exe = Path.Combine(root, "versions", ver, "AuraIsland.exe");
                if (File.Exists(exe)) return exe;
            }
            var vdir = Path.Combine(root, "versions");
            if (Directory.Exists(vdir))
            {
                foreach (var d in Directory.GetDirectories(vdir)
                             .OrderByDescending(x => ParseVersion(Path.GetFileName(x)))
                             .ThenByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var exe = Path.Combine(d, "AuraIsland.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        catch { }
        return "";
    }

    private static Version ParseVersion(string v)
    {
        var clean = new string(v.Where(c => char.IsDigit(c) || c == '.').ToArray());
        return Version.TryParse(clean, out var ver) ? ver : new Version(0, 0);
    }
}
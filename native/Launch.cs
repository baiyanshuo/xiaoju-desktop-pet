using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

static class Launch
{
    [STAThread]
    static void Main()
    {
        try
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string code = Path.GetFullPath(Path.Combine(dir, "..", "Code.exe"));
            if (!File.Exists(code)) throw new FileNotFoundException("找不到小橘使用的 VS Code。");
            string temp = Path.Combine(dir, "show.tmp");
            File.WriteAllText(temp, "show");
            string signal = Path.Combine(dir, "show.request");
            if (File.Exists(signal)) File.Replace(temp, signal, null);
            else File.Move(temp, signal);
            Process.Start(new ProcessStartInfo(code, "--reuse-window") { WorkingDirectory = Path.GetDirectoryName(code) });
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "无法启动小橘", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}

using System.Windows.Forms;

namespace UpdateAgent.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 잘못된 인자나 헤드리스 세션에서는 사용자에게 창을 띄우지 않고 조용히 종료한다.
        if (!TrayArguments.TryParse(args, out var mode, out _))
        {
            return;
        }

        if (!TrayEnvironment.CanShowTray)
        {
            return;
        }

        using var mutex = new Mutex(false, TrayEnvironment.MutexName(mode));
        try
        {
            if (!mutex.WaitOne(0, false)) return;
        }
        catch (AbandonedMutexException)
        {
            // 이전 트레이가 비정상 종료된 경우 새 인스턴스가 뮤텍스를 이어받는다.
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApplication(mode));
    }
}

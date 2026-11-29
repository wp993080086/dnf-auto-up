namespace DnfAutoUp;

internal static class Program
{
    private const string SingleInstanceName = "DnfAutoUp_SingleInstance";

    [STAThread]
    private static void Main()
    {
        Logger.Hook();
        ApplicationConfiguration.Initialize();

        using var mutex = new Mutex(true, SingleInstanceName, out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("程序已经在运行了。", "DNF 自动增幅",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.Run(new MainForm());
    }
}

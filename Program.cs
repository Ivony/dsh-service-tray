namespace dsh_service_tray;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();

        try
        {
            using var context = new TrayApplicationContext();
            Application.Run(context);
        }
        catch (InvalidOperationException)
        {
            MessageBox.Show(
                "Dsh Service Tray is already running in the notification area.",
                "Dsh Service Tray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }
}

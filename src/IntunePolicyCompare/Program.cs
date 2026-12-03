namespace IntunePolicyCompare;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var form = new Form { Text = "Intune Policy Compare", Width = 1200, Height = 800 };
        Application.Run(form);
        return 0;
    }
}

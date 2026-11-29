namespace NestKidGate;

/// <summary>
/// The login gate's screen, started by NestKidService on the signed-in user's desktop:
///   --gate       full-screen "Ноутбук закрыт" over every monitor until the service says it's open
///   --warn N     a small "N минут осталось" banner
///   --preview    the gate in a normal, closable window, no keyboard blocking — for looking at it
///                on a development machine without locking anything
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var mode = args.FirstOrDefault() ?? "--preview";

        if (mode == "--warn")
        {
            var minutes = args.Length > 1 && int.TryParse(args[1], out var m) ? m : 5;
            Application.Run(new WarnForm(minutes));
            return;
        }

        var preview = mode != "--gate";
        // One gate per session — the service may start it again while a previous one is closing.
        using var mutex = new Mutex(true, preview ? @"Local\NestKidGatePreview" : @"Local\NestKidGate", out var isNew);
        if (!isNew) return;

        using var blocker = preview ? null : new KeyboardBlocker();
        var main = new GateForm(Screen.PrimaryScreen ?? Screen.AllScreens[0], primary: true, preview);
        if (!preview)
        {
            foreach (var screen in Screen.AllScreens.Where(s => !s.Primary))
            {
                new GateForm(screen, primary: false, preview).Show();
            }
        }
        Application.Run(main);
    }
}

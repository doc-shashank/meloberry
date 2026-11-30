using Meloberry.Gui.Hosting;

namespace Meloberry.Gui;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => GuiApplicationHost.Run(args);
}

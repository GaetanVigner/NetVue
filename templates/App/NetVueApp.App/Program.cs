using NetVue.Host;

namespace NetVueApp.App;
//NOTE: To hide the console window, go to the project properties and change the Output Type to Windows Application.
// Or edit the .csproj file and change the <OutputType> tag from "WinExe" to "Exe".
internal class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        NetVueHost.Run(new NetVueHostOptions
        {
            Args = args,
            // Flip to true and run `npm run dev` in NetVueApp.Client for hot reload during development.
            // IsDebugMode = true,
            // Window.config (next to this .exe) sets title/size/fullscreen/etc. —
            // ConfigureWindow overrides it in code for anything Window.config
            // can't express (conditional logic, values known only at runtime):
            // ConfigureWindow = window => window.Fullscreen = ShouldRunKiosk(),
        });
    }
}

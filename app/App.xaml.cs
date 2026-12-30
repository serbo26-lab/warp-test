using System.Windows;
using System.IO;
using Tester;
namespace OriginalNetworkTester;
public partial class App : Application
{
    Mutex? single;
    protected override void OnStartup(StartupEventArgs e)
    {
        if(e.Args is ["--verify-package"]){
            try{
                string assets=AppContext.BaseDirectory;
                string[] required=["START.txt","licenses/LICENSE","licenses/NOTICE.md","licenses/BouncyCastle.md",
                    "licenses/Runtime.txt","licenses/Desktop.txt","licenses/Runtime-Notices.txt","licenses/DataProtection-Notices.txt"];
                if(required.Any(f=>!File.Exists(Path.Combine(assets,f))) ||
                    Path.TrimEndingDirectorySeparator(assets).Equals(Study.ProgramFolder,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                Runner.VerifyCore(Path.Combine(assets,"engine","mihomo.exe"),default).GetAwaiter().GetResult();
                Shutdown(0);
            }catch{Shutdown(1);}
            return;
        }
        single=new Mutex(true,@"Local\OriginalNetworkTester.v1",out var first);
        if(!first){Shutdown();return;}
        base.OnStartup(e);
    }
}

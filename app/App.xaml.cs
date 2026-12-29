using System.Windows;
namespace OriginalNetworkTester;
public partial class App : Application
{
    Mutex? single;
    protected override void OnStartup(StartupEventArgs e)
    {
        single=new Mutex(true,@"Local\OriginalNetworkTester.v1",out var first);
        if(!first){Shutdown();return;}
        base.OnStartup(e);
    }
}

using System.Net;
using System.Net.Sockets;

namespace Tester;

// Only the tested process sees this local UDP relay. No system adapter changes.
internal sealed class Relay : IDisposable
{
    readonly UdpClient local=new(new IPEndPoint(IPAddress.Loopback,0));
    readonly IPEndPoint remote;
    volatile UdpClient upstream;
    volatile IPEndPoint? sender;
    public int Port=>((IPEndPoint)local.Client.LocalEndPoint!).Port;
    public volatile bool Paused;
    public int Outgoing,Incoming,Dropped;
    readonly CancellationTokenSource stop=new();

    public Relay(IPEndPoint target)
    {
        remote=target;
        upstream=Open();
        _=Forward(stop.Token);
    }
    UdpClient Open()
    {
        var next=new UdpClient(0);
        next.Connect(remote);
        _=Receive(next,stop.Token);
        return next;
    }
    public void ChangePort(){
        var old=upstream;upstream=Open();old.Dispose();
    }
    async Task Forward(CancellationToken ct){
        while(!ct.IsCancellationRequested)try{
            var data=await local.ReceiveAsync(ct);
            if(Paused){Interlocked.Increment(ref Dropped);continue;}
            sender=data.RemoteEndPoint;
            await upstream.SendAsync(data.Buffer,ct);Interlocked.Increment(ref Outgoing);
        }catch(OperationCanceledException){return;}catch(ObjectDisposedException){return;}catch(SocketException){await Task.Delay(50);}
    }
    async Task Receive(UdpClient client,CancellationToken ct){
        while(!ct.IsCancellationRequested)try{
            var data=await client.ReceiveAsync(ct);
            if(Paused||sender==null||client!=upstream)continue;
            await local.SendAsync(data.Buffer,sender,ct);Interlocked.Increment(ref Incoming);
        }catch(OperationCanceledException){return;}catch(ObjectDisposedException){return;}catch(SocketException){await Task.Delay(50);}
    }
    public void Dispose(){stop.Cancel();local.Dispose();upstream.Dispose();stop.Dispose();}
}

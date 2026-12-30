using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Tester;

internal static class ChildJob
{
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr unused,IntPtr name);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle h,int type,byte[] buffer,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle h,IntPtr process);

    // This application ships for win-x64. Close the job when the parent exits.
    public static SafeFileHandle Bind(Process child)
    {
        if(!Environment.Is64BitProcess)throw new PlatformNotSupportedException();
        var job=CreateJobObjectW(0,0);
        var limits=new byte[144];
        BitConverter.GetBytes(0x2000u).CopyTo(limits,16);
        if(job.IsInvalid||!SetInformationJobObject(job,9,limits,(uint)limits.Length)||!AssignProcessToJobObject(job,child.Handle)){
            job.Dispose();
            throw new InvalidOperationException("Не удалось изолировать процесс.");
        }
        return job;
    }
}

public record Sample(string Stage,DateTimeOffset Start,int ElapsedMs,int Status,bool Success,string Reason,int Bytes=0);
public record Measurement(int Number,Trial Test,DateTimeOffset Started,int? GapMs,int? PeriodMs,
    Sample[] Samples,int Sent,int Accepted,int Cookie,int DnsErrors,int UdpSent,int UdpReceived,int Dropped)
{
    public bool Ok=>Samples.FirstOrDefault()?.Success==true;
    public int? TimeMs=>Samples.FirstOrDefault()?.ElapsedMs;
}

public sealed class Runner
{
    public const string CoreVersion="1.19.35";
    const string Expected="C9FD94DDD922BBF0151D046F3B3DB4F4BE02DA9F8BFC32CF288ACDE0CD507F27";
    readonly string file;
    readonly Identity profile;
    readonly IPAddress address;
    readonly int timeout;
    DateTimeOffset? previousStart,previousEnd;

    public static async Task VerifyCore(string path,CancellationToken cancel)
    {
        using var stream=File.OpenRead(path);
        if(Convert.ToHexString(await SHA256.HashDataAsync(stream,cancel).ConfigureAwait(false))!=Expected)throw new InvalidDataException("Проверка ядра не пройдена.");
    }

    public static async Task<Runner> Create(string path,Identity id,int seconds,CancellationToken cancel)
    {
        if(!id.Valid()||seconds is <1 or >30)throw new InvalidDataException();
        await VerifyCore(path,cancel);
        var servers=await Dns.GetHostAddressesAsync(id.Server,AddressFamily.InterNetwork,cancel);
        if(servers.Length==0)throw new SocketException();
        return new(path,id,servers[0],seconds);
    }

    Runner(string path,Identity id,IPAddress ip,int seconds)
    {
        file=Path.GetFullPath(path);profile=id;address=ip;timeout=seconds;
    }

    string Config(Trial trial,int port,string auth,Relay? relay)
    {
        Settings p=trial.Profile;
        var options=p.Options();
        if(p.Version==3&&p.HeaderProtection){
            if(!Identity.Key(profile.HeaderKey))throw new InvalidDataException();
            options["header-protection-key"]=profile.HeaderKey;
        }
        var proxy=new Dictionary<string,object>{
          {"type","wireguard"},{"name","Probe"},{"udp",true},{"mtu",p.Mtu},
          {"server",relay==null?address.ToString():"127.0.0.1"},{"port",relay?.Port??profile.Port},
          {"private-key",profile.PrivateKey},{"public-key",profile.PeerKey},{"ip",profile.IPv4},
          {"allowed-ips",profile.IPv6==""?new[]{"0.0.0.0/0"}:new[]{"0.0.0.0/0","::/0"}},
          {"reserved",profile.Reserved},{"remote-dns-resolve",true},{"dns",new[]{"8.8.8.8","8.8.4.4"}},
          {"persistent-keepalive",p.Keepalive},{"amnezia-wg-option",options}};
        if(profile.IPv6!="")proxy["ipv6"]=profile.IPv6;
        return JsonSerializer.Serialize(new Dictionary<string,object>{
          {"port",port},{"bind-address","127.0.0.1"},{"allow-lan",false},{"authentication",new[]{"local:"+auth}},
          {"mode","rule"},{"log-level","debug"},{"ipv6",false},{"tun",new{enable=false}},
          {"profile",new Dictionary<string,bool>{{"store-selected",false}}},
          {"proxies",new[]{proxy}},{"rules",new[]{"IP-CIDR,1.1.1.1/32,Probe,no-resolve","DOMAIN,www.youtube.com,Probe","DOMAIN,speed.cloudflare.com,Probe","MATCH,REJECT"}}
        });
    }

    public async Task<Measurement> Measure(int number,Trial trial,CancellationToken ct)
    {
        if(trial.Profile.Error()!=null){
            var invalid=DateTimeOffset.UtcNow;
            return new(number,trial,invalid,null,null,[new("connect",invalid,0,0,false,"invalid-settings")],0,0,0,0,0,0,0);
        }
        var target=previousEnd?.AddSeconds(trial.Pause)??DateTimeOffset.MinValue;
        var delay=target-DateTimeOffset.UtcNow;
        if(delay.TotalSeconds>2)await Task.Delay(delay-TimeSpan.FromSeconds(1.5),ct);
        ct.ThrowIfCancellationRequested();
        using var mutexStream=File.OpenRead(file);
        if(Convert.ToHexString(await SHA256.HashDataAsync(mutexStream,ct))!=Expected)throw new InvalidDataException();
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        string auth=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var home=Directory.CreateTempSubdirectory("ont-test-");
        using var proc=new Process{StartInfo=new(file){
            ArgumentList={"-d",home.FullName,"-f","-"},WorkingDirectory=home.FullName,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false)
        }};
        foreach(var k in proc.StartInfo.Environment.Keys.Where(k=>k.StartsWith("CLASH_",StringComparison.OrdinalIgnoreCase)||k.StartsWith("MIHOMO_",StringComparison.OrdinalIgnoreCase)).ToArray())proc.StartInfo.Environment.Remove(k);
        int sent=0,hs=0,cookie=0,dns=0;
        void Observe(object sender,DataReceivedEventArgs e){
            var s=e.Data;
            if(s==null)return;
            if(s.Contains("Sending handshake initiation",StringComparison.OrdinalIgnoreCase))Interlocked.Increment(ref sent);
            if(s.Contains("Received handshake response",StringComparison.OrdinalIgnoreCase))Interlocked.Increment(ref hs);
            if(s.Contains("Receiving cookie response",StringComparison.OrdinalIgnoreCase))Interlocked.Increment(ref cookie);
            if(s.Contains("resolve failed",StringComparison.OrdinalIgnoreCase))Interlocked.Increment(ref dns);
        }
        proc.OutputDataReceived+=Observe;proc.ErrorDataReceived+=Observe;
        SafeFileHandle? job=null;bool running=false;
        Relay? relay=null;
        try {
            if(trial.Recovery)relay=new Relay(new(address,profile.Port));
            string config=Config(trial,port,auth,relay);
            listener.Stop();
            running=proc.Start();job=ChildJob.Bind(proc);
            proc.BeginOutputReadLine();proc.BeginErrorReadLine();
            await proc.StandardInput.WriteAsync(config.AsMemory(),ct);
            proc.StandardInput.Close();
            var startup=Stopwatch.StartNew();
            while(true){
                ct.ThrowIfCancellationRequested();
                if(proc.HasExited||startup.Elapsed.TotalSeconds>8)throw new InvalidOperationException("Локальное ядро не запустилось.");
                using var ready=new TcpClient();
                try{await ready.ConnectAsync(IPAddress.Loopback,port,ct);break;}
                catch(SocketException){await Task.Delay(80,ct);}
            }
            delay=target-DateTimeOffset.UtcNow;
            if(delay.TotalMilliseconds>0)await Task.Delay(delay,ct);
            var samples=new List<Sample>();
            async Task<bool> Probe(string stage,string url="https://1.1.1.1/cdn-cgi/trace",int limit=0)
            {
                ct.ThrowIfCancellationRequested();
                using var handler=new HttpClientHandler{UseProxy=true,Proxy=new WebProxy("http://127.0.0.1:"+port)
                    {Credentials=new NetworkCredential("local",auth)},AllowAutoRedirect=false,UseCookies=false};
                using var http=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(limit>0?limit:timeout),MaxResponseContentBufferSize=2_000_000};
                var now=DateTimeOffset.UtcNow;var timer=Stopwatch.StartNew();
                int status=0,bytes=0;string reason="ok";bool ok=false;
                try {
                    using var res=await http.GetAsync(url,ct);
                    status=(int)res.StatusCode;
                    var body=await res.Content.ReadAsByteArrayAsync(ct);bytes=body.Length;
                    ok=stage switch {
                        "youtube204"=>status==204,
                        "download"=>status==200&&bytes==1000000,
                        _=>status==200&&Encoding.ASCII.GetString(body).Split('\n').Any(s=>s.Trim()=="warp=on")};
                    if(!ok)reason=status is >=200 and <300?"unexpected-response":"http-error";
                }catch(OperationCanceledException)when(!ct.IsCancellationRequested){reason="timeout";}
                catch(HttpRequestException e){reason=e.HttpRequestError.ToString();}
                ct.ThrowIfCancellationRequested();
                if(proc.HasExited)throw new InvalidOperationException("Локальное ядро завершилось.");
                samples.Add(new(stage,now,(int)timer.ElapsedMilliseconds,status,ok,reason,bytes));
                return ok;
            }
            bool connected=await Probe("connect");
            if(connected&&trial.Media){
                await Probe("youtube204","https://www.youtube.com/generate_204");
                await Probe("download","https://speed.cloudflare.com/__down?bytes=1000000",15);
            }
            if(relay!=null&&connected){
                async Task<bool> Retry(string stage){
                    var clock=Stopwatch.StartNew();
                    while(clock.Elapsed.TotalSeconds<60){
                        if(await Probe(stage))return true;
                        await Task.Delay(1000,ct);
                    }
                    return false;
                }
                await Task.Delay(145000,ct);
                if(await Retry("after-idle")){
                    relay.Paused=true;
                    await Task.Delay(45000,ct);
                    relay.ChangePort();
                    relay.Paused=false;
                    if(await Retry("after-rebind")){
                        await Task.Delay(10000,ct);await Probe("confirm");
                    }
                }
            }
            var started=samples[0].Start;
            int? gap=previousEnd is null?null:(int)(started-previousEnd.Value).TotalMilliseconds;
            int? period=previousStart is null?null:(int)(started-previousStart.Value).TotalMilliseconds;
            previousStart=started; previousEnd=DateTimeOffset.UtcNow;
            await Task.Delay(50,ct);
            return new(number,trial,started,gap,period,samples.ToArray(),sent,hs,cookie,dns,
                relay?.Outgoing??0,relay?.Incoming??0,relay?.Dropped??0);
        } finally{
            job?.Dispose();
            if(running){
                if(!proc.HasExited)try{proc.Kill(true);}catch(InvalidOperationException){}
                await proc.WaitForExitAsync();
            }
            relay?.Dispose();
            for(int i=0;i<5;i++){
                try{home.Delete(true);break;}
                catch(IOException)when(i<4){await Task.Delay(120);}
            }
        }
    }
}

using System.IO.Compression;
using System.Text.Json;
using Tester;

static void Require(bool ok,string detail)
{
    if(!ok)throw new InvalidOperationException(detail);
}
static Measurement Fake(int n, Trial t, int ms, bool ok)=>
    new(n,t,DateTimeOffset.UtcNow,null,null,[new("connect",DateTimeOffset.UtcNow,ms,ok?200:0,ok,ok?"ok":"timeout")],1,ok?1:0,0,0,0,0,0);

var quick=Plans.Create(0,12);
var normal=Plans.Create(1,12);
var full=Plans.Create(2,12);
Console.WriteLine($"Runs: {quick.Count} / {normal.Count} / {full.Count}");
Require(quick.Count==48&&normal.Count==276&&full.Count==571,"mode sizes");
for(int i=1;i<=4;i++){
    var isolated=normal.First(t=>t.Group=="positions"&&t.Code=="I"+(i+1));
    Require(isolated.Profile.I.Count(x=>x!="")==2 && isolated.Profile.I[i]!="","single I field");
}
Require(Plans.Create(3,3,Plans.B,5,true,true).All(t=>t.Profile==Plans.B&&t.Pause==5&&t.Recovery&&t.Media),"custom");
Require(Plans.A.I[0].Length==2506&&Plans.A.Error()==null&&Plans.B.Error()==null,"fixture");
Require(Plans.B.I.Skip(1).Distinct().Count()==4 && Plans.B.I.Skip(1).All(s=>s.Length==22),"fixed packets");
foreach(var label in "ABCD"){
    var attempts=quick.Select((v,i)=>(v,i)).Where(x=>x.v.Code==label.ToString()).ToArray();
    Require(attempts.Length==12,"trial count");
    for(int p=0;p<4;p++)Require(attempts.Count(x=>x.i%4==p)==3,"rotation");
}
Require(full.Count(t=>t.Profile.Error()!=null)==10&&full.Where(t=>t.Profile.Error()!=null).All(t=>t.Group.StartsWith("h")),"overlaps");
foreach(int n in new[]{0,5,10,20,30})Require(full.Count(t=>t.Group=="interval"&&t.Pause==n)==10,"gaps");
Require(full.Count(t=>t.Recovery)==4,"recovery");
Require(full.Where(t=>t.Group=="combos").Select(t=>t.Code).Distinct().Count()==28,"J");
Require((Plans.A with{H=["1-2","2","3","4"]}).Error()!=null,"header validation");
Require((Plans.A with{I=["<r 999999>","","","",""]}).Error()!=null,"bounded packet");
Require((Plans.A with{Jmin=500,Jmax=100}).Error()!=null,"size range");
var legacy=(Plans.A with{Version=1,J=["<r 8>","",""],Itime=15}).Options();
Require(legacy.ContainsKey("j1")&&legacy.ContainsKey("itime")&&!legacy.ContainsKey("rekey-timeout")&&!legacy.ContainsKey("disable-cookies"),"version 1");
Require(!(Plans.A with{Version=2}).Options().ContainsKey("random-trailers"),"version 2");
Require(!Plans.A.Options().ContainsKey("header-protection-key"),"no private key in diagnostic options");
Require(!Identity.Key("dummy"),"key");
try{await Registration.Prepare(false,default);throw new Exception("consent");}catch(InvalidOperationException){}
var sample=new Study{Participant=new("ISP <script>","City","Home"),Mode=0,Timeout=5,UdpPort=2408,Plan=quick};
sample.LocalMarker=new Identity().Marker(sample.Id);
Require(new Identity{Port=500}.Marker(sample.Id)!=sample.LocalMarker,"marker");
sample.Results.AddRange([Fake(1,quick[0],250,true),Fake(2,quick[1],5000,false),Fake(3,quick[2],800,true),Fake(4,quick[3],500,true)]);
Require(sample.Scores().First().Code=="A","winner");
var temp=Directory.CreateTempSubdirectory("ont-qa-");
var path=Path.Combine(Study.Storage,sample.Id.ToString("N")+".json.gz");
try{
    sample.Save();
    var saved=Study.Read(path);
    Require(saved.Results.Count==4&&!saved.Complete&&saved.Plan.Count==48&&saved.LocalMarker==sample.LocalMarker,"resume");
    var earlier=new Study{Participant=sample.Participant,Version="0.1.0",Plan=quick,Results=saved.Results};
    var oldFile=Path.Combine(temp.FullName,"previous.json.gz");
    using(var gzip=new GZipStream(File.Create(oldFile),CompressionLevel.Fastest))
        JsonSerializer.Serialize(gzip,earlier);
    Require(Study.Read(oldFile).Results.Count==4,"version 0.1.0");
    var pendingTrial=Fake(5,quick[4],451,true);
    using(var locked=File.OpenRead(path)){
        saved.Results.Add(pendingTrial);
        Require(!saved.TrySave()&&saved.HistoryWriteErrors==1,"locked history does not abort testing");
        Require(Study.Read(path).Results.Count==5,"recover newer .new snapshot");
        saved.Results.RemoveAt(4);
    }
    Require(saved.TrySave()&&!File.Exists(path+".new"),"checkpoint after lock release");
    File.WriteAllText(path+".new","truncated");
    Require(Study.Read(path).Results.Count==4,"corrupt pending file");
    Require(saved.TrySave(),"rewrite pending file");
    var mainFolder=Path.Combine(temp.FullName,"Проверка с пробелами");
    var backup=Path.Combine(temp.FullName,"backup");
    var auto=saved.AutoSave(mainFolder,backup)!;
    var markdown=saved.Markdown();
    Require(auto.Folder==mainFolder&&!Directory.Exists(backup),"save near executable");
    Require(!markdown.Contains("<script>")&&markdown.Contains("3 из 4")&&markdown.Contains("Тайм-аут")&&markdown.Contains("500 мс"),"Markdown contents");
    Require(auto.FilePath.EndsWith(".json")&&Directory.GetFiles(mainFolder).Length==1,"only JSON while running");
    saved.Results.Add(Fake(5,quick[4],451,true));
    saved.StopReason="user-stop";
    var stopReport=saved.AutoSave(mainFolder,backup)!;
    Require(stopReport.FilePath==auto.FilePath&&Directory.GetFiles(mainFolder).Length==1,"same report on stop");
    using(var snapshot=JsonDocument.Parse(File.ReadAllBytes(auto.FilePath))){
        Require(snapshot.RootElement.GetProperty("Results").GetArrayLength()==5&&
            snapshot.RootElement.GetProperty("StopReason").GetString()=="user-stop","latest snapshot on stop");
    }
    saved.StopReason=null;
    var lockedPath=Path.Combine(temp.FullName,"not-a-directory");
    File.WriteAllText(lockedPath,"keep");
    var fallback=saved.AutoSave(lockedPath,backup)!;
    Require(fallback.InBackupFolder&&fallback.Folder==backup&&File.ReadAllText(lockedPath)=="keep","read-only fallback");
    Require(saved.AutoSave(lockedPath,lockedPath)==null,"no writable path");
    using(var locked=File.OpenRead(auto.FilePath)){
        var whenLocked=saved.AutoSave(mainFolder,backup)!;
        Require(whenLocked.InBackupFolder&&Directory.GetFiles(mainFolder,"*.tmp").Length==0,"locked report");
    }
    for(int i=saved.Results.Count;i<quick.Count;i++)saved.Results.Add(Fake(i+1,quick[i],111,true));
    saved.AutoSave(mainFolder,backup);
    using(var finished=JsonDocument.Parse(File.ReadAllBytes(auto.FilePath))){
        Require(finished.RootElement.GetProperty("Complete").GetBoolean()&&Directory.GetFiles(mainFolder).Length==1,"complete snapshot after resume");
    }
    var other=earlier.AutoSave(mainFolder,backup)!;
    Require(other.FilePath!=auto.FilePath&&Directory.GetFiles(mainFolder,"*.json").Length==2,"separate series");
    string report=Path.Combine(temp.FullName,"test.zip");
    string standalone=Path.Combine(temp.FullName,"test.json");
    sample.Export(standalone);
    sample.Export(report);
    using(var zip=ZipFile.OpenRead(report)){
        Require(zip.Entries.Count==4&&zip.GetEntry("report.md")!=null&&zip.GetEntry("results.csv")==null,"files");
        foreach(var entry in zip.Entries){
            using var reader=new StreamReader(entry.Open());
            var str=reader.ReadToEnd();
            Require(!str.Contains(sample.LocalMarker),"local marker");
            foreach(var key in new[]{"DeviceId","PrivateKey","License","Token","PeerKey","Reserved","private-key"})
                Require(!str.Contains(key,StringComparison.OrdinalIgnoreCase),"private field "+key);
            if(entry.Name=="summary.html")Require(!str.Contains("<script>"),"escape");
            if(entry.Name=="report.json")Require(str==File.ReadAllText(standalone)&&JsonDocument.Parse(str).RootElement.GetProperty("Results").GetArrayLength()==4,"standalone file matches full ZIP data");
        }
    }
    if(args.Length>=2&&args[0]=="--fixture"){
        File.Copy(standalone,args[1],true);
        File.Copy(report,Path.ChangeExtension(args[1],".zip"),true);
    }
}finally{File.Delete(path);File.Delete(path+".new");temp.Delete(true);}
if(args.Length==4&&args[2]=="--core"){
    string Key()=>Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    using var udp=new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0));
    var isolated=new Identity{PrivateKey=Key(),PeerKey=Key(),IPv4="192.0.2.1",
        Reserved=[0,0,0],Server="127.0.0.1",Port=((System.Net.IPEndPoint)udp.Client.LocalEndPoint!).Port};
    using var stop=new CancellationTokenSource(15000);
    var runner=await Runner.Create(args[3],isolated,20,stop.Token);
    System.Diagnostics.Process FindChild(){
        foreach(var proc in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(args[3]))){
            try{
                if(string.Equals(proc.MainModule?.FileName,Path.GetFullPath(args[3]),StringComparison.OrdinalIgnoreCase)){
                    _=proc.Handle; // Pin this instance before cancellation, even if its PID is recycled.
                    return proc;
                }
            }catch(System.ComponentModel.Win32Exception){ /* unrelated process without access */ }
            catch(InvalidOperationException){ /* an unrelated process has exited */ }
            proc.Dispose();
        }
        throw new Exception("Local test process not found while sending UDP");
    }
    var run=runner.Measure(1,new Trial("custom","test",Plans.B,Recovery:true),stop.Token);
    System.Diagnostics.Process? child=null;
    try {
        var first=udp.ReceiveAsync(stop.Token).AsTask();
        await Task.WhenAny(first,run);
        if(run.IsCompleted)await run;
        Require((await first).Buffer.Length>0,"local UDP");
        child=FindChild();
    } finally {
        stop.Cancel();
        try{await run;throw new Exception("cancellation");}catch(OperationCanceledException){}
    }
    Require(run.IsCanceled,"stop");
    using(child)Require(child.WaitForExit(3000),"orphan");
    Console.WriteLine("Local engine and cancellation OK");
}
Console.WriteLine("OK");

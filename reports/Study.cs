using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Tester;

public sealed record Participant(string Provider,string City,string Network);
public sealed record Score(string Group,string Code,int Attempts,int Successful,int Fast,int? MedianMs)
{
    public double Rate=>100.0*Successful/Attempts;
}
public sealed partial class Study
{
    public int Schema {get;init;}=1;
    public const string CurrentVersion="0.1.2";
    public string Version {get;init;}=CurrentVersion;
    public string Core {get;init;}=Runner.CoreVersion;
    public string Windows {get;init;}=Environment.OSVersion.Version.ToString();
    public Guid Id {get;init;}=Guid.NewGuid();
    public DateTimeOffset Created {get;init;}=DateTimeOffset.UtcNow;
    public required Participant Participant {get;init;}
    public int Mode {get;init;}
    public int Timeout {get;init;}
    public int UdpPort {get;init;}
    public bool Manual {get;init;}
    public string? LocalMarker {get;set;}
    public required List<Trial> Plan {get;init;}
    public List<Measurement> Results {get;init;}=[];
    public List<DateTimeOffset> Starts {get;init;}=[];
    public bool Complete=>Results.Count==Plan.Count;
    public string? StopReason {get;set;}
    public int HistoryWriteErrors {get;set;}
    public string Name=>$"Report_{Created:yyyyMMdd_HHmmss}_{Id.ToString("N")[..8]}";
    public static string Storage=>Path.Combine(Registration.Folder,"history");

    public void Save()
    {
        Directory.CreateDirectory(Storage);
        var path=Path.Combine(Storage,Id.ToString("N")+".json.gz");
        // Keep the last complete .new snapshot until the next one is ready.
        string temp=path+".writing";
        using(var file=File.Create(temp))
        using(var gz=new GZipStream(file,CompressionLevel.Fastest))
            JsonSerializer.Serialize(gz,this);
        File.Move(temp,path+".new",true);
        for(int attempt=0;;attempt++){
            try{File.Move(path+".new",path,true);return;}
            catch(IOException) when(attempt<2){Thread.Sleep(40*(attempt+1));}
        }
    }
    public bool TrySave(){
        try{Save();return true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){
            HistoryWriteErrors++;
            return false;
        }
    }

    public static Study Read(string path)
    {
        if(path.EndsWith(".new",StringComparison.OrdinalIgnoreCase))path=path[..^4];
        if(!File.Exists(path))return ReadSnapshot(path+".new");
        var saved=ReadSnapshot(path);
        if(File.Exists(path+".new")){
            try{
                var pending=ReadSnapshot(path+".new");
                if(pending.Id==saved.Id && pending.LocalMarker==saved.LocalMarker && pending.Created==saved.Created &&
                   pending.Plan.Count==saved.Plan.Count && pending.Results.Count>saved.Results.Count)
                    return pending;
            }catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){
                // A failed or partial write must not hide a valid checkpoint.
            }
        }
        return saved;
    }
    static Study ReadSnapshot(string path)
    {
        using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        using var gz=new GZipStream(file,CompressionMode.Decompress);
        var s=JsonSerializer.Deserialize<Study>(gz)??throw new InvalidDataException();
        if(s.Schema!=1||s.Version is not ("0.1.0" or "0.1.1" or CurrentVersion)||s.Plan.Count is <1 or >2000||s.Results.Count>s.Plan.Count)
            throw new InvalidDataException();
        return s;
    }

    public static bool Counted(Measurement r)=>r.Test.Group!="warmup"&&r.Samples[0].Reason!="invalid-settings";
    public Score[] Scores()=>Results.Where(Counted).GroupBy(m=>(m.Test.Group,m.Test.Code)).Select(g=>{
        var times=g.Where(m=>m.Ok).Select(m=>m.TimeMs!.Value).Order().ToArray();
        int n=times.Length;
        return new Score(g.Key.Group,g.Key.Code,g.Count(),n,times.Count(t=>t<1000),
            n==0?null:(times[(n-1)/2]+times[n/2]+1)/2);
    }).OrderByDescending(x=>x.Rate).ThenByDescending(x=>x.Fast/(double)x.Attempts).ThenBy(x=>x.MedianMs??int.MaxValue).ToArray();

    public static string Description(string code)=>code switch{
        "A"=>"A   6 / 10 / 50", "B"=>"B   12 / 24 / 1250 + I2–I5",
        "C"=>"C   6 / 10 / 50 + I2–I5","D"=>"D   12 / 24 / 1250",_=>code};

    void WriteJson(Stream stream,Score[] scores)
    {
        JsonSerializer.Serialize(stream,new{Schema,Id,Created,Version,Core,Windows,Mode,Timeout,Participant,UdpPort,Manual,Complete,
            Planned=Plan.Count,Starts,Scores=scores,Results,StopReason,HistoryWriteErrors});
    }

    void WriteZip(Stream stream)
    {
        using var archive=new ZipArchive(stream,ZipArchiveMode.Create,true);
        void Text(string file,string body){
            using var w=new StreamWriter(archive.CreateEntry(file).Open());
            w.Write(body);
        }
        var scores=Scores();
        using(var json=archive.CreateEntry("report.json").Open())WriteJson(json,scores);
        Text("report.md",Markdown());
        var log=new StringBuilder();
        log.AppendLine($"id={Id} version={Version} core={Core} trials={Results.Count}/{Plan.Count} timeout={Timeout}s");
        foreach(var m in Results){
            var t=m.Test;
            log.AppendLine($"{m.Started:O} #{m.Number} {t.Group} {t.Code} options={JsonSerializer.Serialize(t.Profile.Options())} mtu={t.Profile.Mtu} keepalive={t.Profile.Keepalive}");
            log.AppendLine($"  gapMs={m.GapMs} startPeriodMs={m.PeriodMs} handshakeTx={m.Sent} handshakeRx={m.Accepted} cookies={m.Cookie} dnsErrors={m.DnsErrors} udpOut={m.UdpSent} udpIn={m.UdpReceived} dropped={m.Dropped}");
            foreach(var r in m.Samples){
                log.AppendLine($"  {r.Start:O} {r.Stage} http={r.Status} ms={r.ElapsedMs} bytes={r.Bytes} result={r.Reason}");
            }
        }
        Text("diagnostics.log",log.ToString());
        string Esc(string s)=>WebUtility.HtmlEncode(s);
        var html=new StringBuilder("<!doctype html><html lang=ru><meta charset=utf-8><title>Original Network Tester</title><style>body{font:16px system-ui;color:#15304a;margin:5% auto;max-width:980px}td,th{padding:10px;text-align:right}table{width:100%;border-collapse:collapse}td:first-child,th:first-child{text-align:left}th{background:#164555;color:white}tr:nth-child(even){background:#e8f6f5}h2{color:#007269}</style><h1>Original Network Tester</h1>");
        html.Append($"<p>{Esc(Participant.Provider)} — {Esc(Participant.City)}. {Esc(Participant.Network)}</p><p>{Created:u}. Выполнено {Results.Count} из {Plan.Count}. Тайм-аут {Timeout} с.</p>");
        html.Append("<p>В зачёт идёт первый запрос каждой попытки. Медиана рассчитана для успешных ответов. Запуски с конфликтами параметров отмечены в журнале. Повторные запросы после обрыва смотрите в report.md.</p>");
        foreach(var block in scores.GroupBy(x=>x.Group)){
            html.Append($"<h2>{Esc(block.Key)}</h2><table><tr><th>Вариант</th><th>Успехи</th><th>Доля</th><th>До 1 с</th><th>Медиана, мс</th></tr>");
            foreach(var v in block)
                html.Append($"<tr><td>{Esc(Description(v.Code))}</td><td>{v.Successful}/{v.Attempts}</td><td>{v.Rate:F1}%</td><td>{v.Fast}</td><td>{v.MedianMs?.ToString()??"—"}</td></tr>");
            html.Append("</table>");
        }
        Text("summary.html",html.Append("</html>").ToString());
    }
}

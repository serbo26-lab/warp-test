using System.Globalization;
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
public sealed class Study
{
    public int Schema {get;init;}=1;
    public string Version {get;init;}="0.1.0";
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
    public string Name=>$"Report_{Created:yyyyMMdd_HHmm}_{Id.ToString("N")[..8]}";
    public static string Storage=>Path.Combine(Registration.Folder,"history");

    public void Save()
    {
        Directory.CreateDirectory(Storage);
        var path=Path.Combine(Storage,Id.ToString("N")+".json.gz");
        using(var file=File.Create(path+".new"))
        using(var gz=new GZipStream(file,CompressionLevel.Fastest))
            JsonSerializer.Serialize(gz,this);
        File.Move(path+".new",path,true);
    }
    public static Study Read(string path)
    {
        using var file=File.OpenRead(path);
        using var gz=new GZipStream(file,CompressionMode.Decompress);
        var s=JsonSerializer.Deserialize<Study>(gz)??throw new InvalidDataException();
        if(s.Schema!=1||s.Version!="0.1.0"||s.Plan.Count is <1 or >2000||s.Results.Count>s.Plan.Count)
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

    public void Export(string path)
    {
        using var stream=File.Create(path);
        using var archive=new ZipArchive(stream,ZipArchiveMode.Create);
        void Text(string file,string body,bool bom=false){
            using var w=new StreamWriter(archive.CreateEntry(file).Open(),new UTF8Encoding(bom));
            w.Write(body);
        }
        var scores=Scores();
        using(var json=archive.CreateEntry("report.json").Open())
            JsonSerializer.Serialize(json,new{Schema,Id,Created,Version,Core,Windows,Mode,Timeout,Participant,UdpPort,Manual,Complete,
                Planned=Plan.Count,Starts,Scores=scores,Results});
        var csv=new StringBuilder("run;group;variant;stage;utc;jc;jmin;jmax;pause_s;actual_pause_ms;start_to_start_ms;sent;accepted;cookie;dns_errors;status;success;ms;bytes;reason;udp_out;udp_in;udp_dropped\r\n");
        var log=new StringBuilder();
        log.AppendLine($"id={Id} version={Version} core={Core} trials={Results.Count}/{Plan.Count} timeout={Timeout}s");
        foreach(var m in Results){
            var t=m.Test;
            log.AppendLine($"{m.Started:O} #{m.Number} {t.Group} {t.Code} options={JsonSerializer.Serialize(t.Profile.Options())} mtu={t.Profile.Mtu} keepalive={t.Profile.Keepalive}");
            log.AppendLine($"  gapMs={m.GapMs} startPeriodMs={m.PeriodMs} handshakeTx={m.Sent} handshakeRx={m.Accepted} cookies={m.Cookie} dnsErrors={m.DnsErrors} udpOut={m.UdpSent} udpIn={m.UdpReceived} dropped={m.Dropped}");
            foreach(var r in m.Samples){
                log.AppendLine($"  {r.Start:O} {r.Stage} http={r.Status} ms={r.ElapsedMs} bytes={r.Bytes} result={r.Reason}");
                csv.AppendLine(string.Join(";",m.Number,t.Group,t.Code,r.Stage,r.Start.ToString("O"),t.Profile.Jc,t.Profile.Jmin,t.Profile.Jmax,
                    t.Pause,m.GapMs,m.PeriodMs,m.Sent,m.Accepted,m.Cookie,m.DnsErrors,r.Status,r.Success,r.ElapsedMs,r.Bytes,r.Reason,m.UdpSent,m.UdpReceived,m.Dropped));
            }
        }
        Text("results.csv",csv.ToString(),true);Text("diagnostics.log",log.ToString());
        string Esc(string s)=>WebUtility.HtmlEncode(s);
        var html=new StringBuilder("<!doctype html><html lang=ru><meta charset=utf-8><title>Original Network Tester</title><style>body{font:16px system-ui;color:#15304a;margin:5% auto;max-width:980px}td,th{padding:10px;text-align:right}table{width:100%;border-collapse:collapse}td:first-child,th:first-child{text-align:left}th{background:#164555;color:white}tr:nth-child(even){background:#e8f6f5}h2{color:#007269}</style><h1>Original Network Tester</h1>");
        html.Append($"<p>{Esc(Participant.Provider)} — {Esc(Participant.City)}. {Esc(Participant.Network)}</p><p>{Created:u}. Выполнено {Results.Count} из {Plan.Count}. Тайм-аут {Timeout} с.</p>");
        html.Append("<p>В зачёт идёт первый запрос каждой попытки. Медиана рассчитана для успешных ответов. Запуски с конфликтами параметров отмечены в журнале. Повторные запросы после обрыва смотрите в results.csv.</p>");
        foreach(var block in scores.GroupBy(x=>x.Group)){
            html.Append($"<h2>{Esc(block.Key)}</h2><table><tr><th>Вариант</th><th>Успехи</th><th>Доля</th><th>До 1 с</th><th>Медиана, мс</th></tr>");
            foreach(var v in block)
                html.Append($"<tr><td>{Esc(Description(v.Code))}</td><td>{v.Successful}/{v.Attempts}</td><td>{v.Rate:F1}%</td><td>{v.Fast}</td><td>{v.MedianMs?.ToString()??"—"}</td></tr>");
            html.Append("</table>");
        }
        Text("summary.html",html.Append("</html>").ToString());
    }
}

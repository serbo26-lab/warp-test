using System.Globalization;
using System.Text.RegularExpressions;

namespace Tester;

public sealed record Settings
{
    static string ReadTemplate()
    {
        using var r=new StreamReader(typeof(Settings).Assembly.GetManifestResourceStream("first.txt")!);
        return r.ReadToEnd().Trim();
    }
    public static readonly string DefaultI1=ReadTemplate();
    public static readonly string[] Fixed8=["<b 0x0102030405060708>","<b 0x3e3f404142434445>","<b 0x7b7c7d7e7f808182>","<b 0xb8b9babbbcbdbebf>"];
    public int Jc {get;init;}=6;
    public int Jmin {get;init;}=10;
    public int Jmax {get;init;}=50;
    public string[] I {get;init;}=[DefaultI1,"","","",""];
    public int[] S {get;init;}=[0,0,0,0];
    public string[] H {get;init;}=["1","2","3","4"];
    public bool DisableCookies {get;init;}=true;
    public bool RandomTrailers {get;init;}
    public int Mtu {get;init;}=1280;
    public int Keepalive {get;init;}=25;
    public int Version {get;init;}=3;
    public string[] J {get;init;}=["","",""];
    public int Itime {get;init;}
    public bool HeaderProtection {get;init;}
    public string[] Timing {get;init;}=["27-97","116-131","6-9","171-196","9-16","18-26"];
    public static readonly string[] TimingNames=["content-padding-addition","rekey-after-time","rekey-timeout","reject-after-time","keepalive-timeout","max-handshake-attempts"];
    public static (uint Low,uint High) Range(string v)
    {
        var p=v.Split('-');
        if(p.Length>2||!uint.TryParse(p[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint a)
          ||!uint.TryParse(p[^1],NumberStyles.None,CultureInfo.InvariantCulture,out uint b)||a>b)
            throw new FormatException("Неверные границы диапазона.");
        return (a,b);
    }

    public string? Error()
    {
        if(Jc is <0 or >64 || Jmin<0 || Jmax<Jmin || Jmax>1350 || (Jc>0 && Jmax==0))
            return "Проверьте Jc (0–64), Jmin и Jmax (0–1350).";
        if(Version is <1 or >3 || Mtu is <1000 or >1420 || Keepalive is <0 or >600)
            return "Проверьте версию (1–3), MTU (1000–1420) и Keepalive (0–600).";
        if(S.Length!=4||H.Length!=4||I.Length!=5||Timing.Length!=6||S.Any(x=>x is <0 or >256))return "Проверьте поля S (0–256).";
        if(J.Length!=3||Itime is <0 or >600)return "Проверьте J1–J3 и Itime (0–600).";
        foreach(var v in I.Concat(J)){
            if(v=="") continue;
            if(Regex.IsMatch(v,@"\A<b 0x(?:[a-fA-F0-9]{2}){1,1350}>\z"))continue;
            if(Regex.IsMatch(v,@"\A<r [0-9]{1,4}>\z") && int.Parse(v[3..^1]) is >=1 and <=1350) continue;
            return "Для I или J1–J3 укажите <b 0x0102>, <r 8> или оставьте поле пустым. До 1350 байт.";
        }
        try {
            var h=H.Select(Range).ToArray();
            for(int i=0;i<4;i++)for(int j=0;j<i;j++)
                if(h[i].Low<=h[j].High && h[i].High>=h[j].Low)return "Диапазоны H пересекаются.";
            for(int i=0;Version==3&&i<6;i++) {
                var t=Range(Timing[i]);
                if(t.Low<(i==0?0:1)||t.High>(i switch{0=>256,5=>64,_=>3600}))return "Недопустимый диапазон таймера или дополнения.";
            }
        } catch(FormatException){return "Задайте целое число или диапазон через дефис.";}
        return null;
    }
    public Dictionary<string,object> Options()
    {
        var o=new Dictionary<string,object>{{"version",Version},{"jc",Jc},{"jmin",Jmin},{"jmax",Jmax}};
        for(int i=0;i<5;i++)if(I[i]!="")o["i"+(i+1)]=I[i];
        for(int i=0;i<4;i++){o["s"+(i+1)]=S[i];o["h"+(i+1)]=H[i];}
        if(Version==3){
            for(int i=0;i<6;i++)o[TimingNames[i]]=Timing[i];
            o["disable-cookies"]=DisableCookies;o["random-trailers"]=RandomTrailers;
        }else if(Version==1){
            for(int i=0;i<3;i++)if(J[i]!="")o["j"+(i+1)]=J[i];
            if(Itime!=0)o["itime"]=Itime;
        }
        return o;
    }
}

public record Trial(string Group,string Code,Settings Profile,int Pause=0,bool Recovery=false,bool Media=false);
public static class Plans
{
    public static readonly Settings A=new();
    public static readonly Settings D=A with {Jc=12,Jmin=24,Jmax=1250};
    public static readonly Settings C=A with {I=[Settings.DefaultI1,..Settings.Fixed8]};
    public static readonly Settings B=D with {I=C.I};
    static string Bytes(int len,int offset)=>"<b 0x"+Convert.ToHexString(Enumerable.Range(1,len).Select(n=>(byte)(n+offset)).ToArray()).ToLowerInvariant()+">";
    static string[] Pack(int[] sizes,string type) => [Settings.DefaultI1,..sizes.Select((n,j)=>type switch {"random"=>"<r "+n+">","same"=>Bytes(n,0),_=>Bytes(n,61*j)})];
    public static List<Trial> Create(int mode,int rounds,Settings? custom=null,int pause=0,bool recovery=false,bool media=false)
    {
        if(rounds is <1 or >30 || pause is <0 or >120 || mode is <0 or >3)throw new ArgumentOutOfRangeException();
        List<Trial> list=[];
        if(mode==3){
            var p=custom??throw new ArgumentNullException();
            if(p.Error() is string error)throw new FormatException(error);
            for(int i=0;i<rounds;i++)list.Add(new("custom","custom",p,pause,recovery,media));
            return list;
        }
        Dictionary<char,Settings> four=new(){{'A',A},{'B',B},{'C',C},{'D',D}};
        string[] order=["ABDC","BCAD","CDBA","DACB","ACBD","CDAB","DBCA","BADC","ADCB","DBAC","BCDA","CABD"];
        for(int i=0;i<rounds;i++)
            foreach(char k in order[i%12])list.Add(new("comparison",k.ToString(),four[k],pause,false,media));
        if(mode==0)return list;
        void Add(string group,string code,Settings s)=>list.Add(new(group,code,s,pause));
        for(int pass=0;pass<(mode==2?3:2);pass++){
            int start=list.Count;
            Add("positions","base",A);
            for(int j=1;j<=4;j++){
                var a=A.I.ToArray();a[j]=Settings.Fixed8[0];Add("positions","I"+(j+1),A with{I=[..a]});
                for(int m=1;m<j;m++)a[m]=Settings.Fixed8[0];
                if(j>1)Add("positions","I1-I"+(j+1),A with{I=a});
            }
            Add("positions","move",A with{I=["",Settings.DefaultI1,"","",""]});
            Add("positions","no-J",A with{Jc=0,Jmin=0,Jmax=0});
            Add("sizes","copy",A with{I=Enumerable.Repeat(Settings.DefaultI1,5).ToArray()});
            Add("sizes","base",A);
            foreach(var kind in new[]{"same","fixed","random"})
                foreach(int n in new[]{4,8,12,16,24,32,64,512,1250})
                    Add("sizes",kind+"-"+n,A with{I=Pack([n,n,n,n],kind)});
            foreach(var kind in new[]{"fixed","random"})foreach(int[] ns in new int[][]{[4,8,12,16],[8,16,24,32]})
                Add("sizes",kind+"-"+string.Join("-",ns),A with{I=Pack(ns,kind)});
            foreach(int c in new[]{0,1,2,3,4,5,6,7,8,9,10,12,16,24,32}) Add("jc",c.ToString(),A with{Jc=c});
            foreach(int l in new[]{0,1,4,8,9,10,11,16,24,32,40,48,49,50})Add("jmin",l.ToString(),A with{Jmin=l});
            foreach(int u in new[]{10,11,16,24,32,40,50,64,96,128,256,512,1024,1250})Add("jmax",u.ToString(),A with{Jmax=u});
            Add("combos","base",A);
            foreach(int c in new[]{6,12,32})foreach(int l in new[]{11,16,24})foreach(int u in new[]{96,1024,1250})
                Add("combos",$"{c}/{l}/{u}",A with{Jc=c,Jmin=l,Jmax=u});
            if(pass==1)list.Reverse(start,list.Count-start);
        }
        if(mode==1)return list;
        for(int j=0;j<4;j++)foreach(int n in new[]{0,1,2,4,0,8,16,32,0,64,128,256,0,1,0}){
            int[] s=new int[4];s[j]=n;Add("s"+(j+1),n.ToString(),A with{S=s});
        }
        string[] ranges=["1 1 2 1-2 0 0-1 1-1 5 5-8 0-1 1 255 1000-2000 0-1 1 0-1 0-1 1",
        "2 2 1 3 2-3 0 2-2 5 5-8 2 255 1000-2000 2-2 2","3 3 2 4 3-4 0 3-3 5 5-8 3 255 1000-2000 5-8 3",
        "4 4 3 3-4 0 4-5 4-4 5 5-8 4-5 4 255 1000-2000 4-8 4 4-5 4-8 4-5 4-5 4"];
        for(int j=0;j<4;j++)foreach(string h in ranges[j].Split(' ')){
            var headers=A.H.ToArray();headers[j]=h;Add("h"+(j+1),h,A with{H=headers});
        }
        foreach(var item in new[]{("base",A),("fixed-8",C),("fixed-4",A with{I=Pack([4,4,4,4],"fixed")}),("random",A with{I=Pack([8,16,24,32],"random")})})
            list.Add(new("recovery",item.Item1,item.Item2,0,true));
        list.Add(new("warmup","B",B));
        var gaps=new[]{0,5,10,20,30};
        for(int i=0;i<10;i++)foreach(int j in i<5?new[]{0,1,4,2,3}:new[]{3,2,4,1,0}){
            int sec=gaps[(i+j)%5];list.Add(new("interval",sec.ToString(),B,sec));
        }
        return list;
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Tester;

public sealed class Identity
{
    public string DeviceId {get;set;} = "";
    public string Token {get;set;} = "";
    public string License {get;set;} = "";
    public string PrivateKey {get;set;} = "";
    public string PublicKey {get;set;} = "";
    public string IPv4 {get;set;} = "";
    public string IPv6 {get;set;} = "";
    public string PeerKey {get;set;} = "";
    public int[] Reserved {get;set;} = [];
    public string Server {get;set;} = "";
    public int Port {get;set;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string HeaderKey {get;set;}="";

    // Per-study marker stored only in local checkpoints. Prevent mixing different profiles.
    public string Marker(Guid study)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new{study,PrivateKey,PeerKey,IPv4,IPv6,Reserved,Server,Port,HeaderKey})));

    public static bool Key(string k) => k.Length == 44 &&
        Convert.TryFromBase64String(k,new byte[32],out var n) && n==32 && Convert.FromBase64String(k).Any(x=>x!=0);
    public bool Valid() => Key(PrivateKey) && Key(PeerKey) && (HeaderKey=="" || Key(HeaderKey)) &&
        IPAddress.TryParse(IPv4,out var ip) && ip.AddressFamily==AddressFamily.InterNetwork &&
        (IPv6=="" || (IPAddress.TryParse(IPv6,out var v6) && v6.AddressFamily==AddressFamily.InterNetworkV6 && !IPv6.Contains('%'))) &&
        Reserved.Length==3 && Reserved.All(n=>n is >=0 and <=255) &&
        Uri.CheckHostName(Server) is UriHostNameType.Dns or UriHostNameType.IPv4 &&
        Port is >=1 and <=65535;
}

public static class Registration
{
    public const string Terms = "https://www.cloudflare.com/application/terms/";
    const string Api = "https://api.cloudflareclient.com/v0a2158/reg";
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Original Network Tester");
    static readonly string FileName=Path.Combine(Folder,"personal.dpapi");
    public static bool Exists => File.Exists(FileName);
    public static Identity Load()
    {
        var b=ProtectedData.Unprotect(File.ReadAllBytes(FileName),null,DataProtectionScope.CurrentUser);
        try {return JsonSerializer.Deserialize<Identity>(b) ?? throw new InvalidDataException();}
        finally {CryptographicOperations.ZeroMemory(b);}
    }
    static void Save(Identity id)
    {
        Directory.CreateDirectory(Folder);
        var b=JsonSerializer.SerializeToUtf8Bytes(id);
        try {
            var temp=FileName+".new";
            File.WriteAllBytes(temp,ProtectedData.Protect(b,null,DataProtectionScope.CurrentUser));
            File.Move(temp,FileName,true);
        } finally {CryptographicOperations.ZeroMemory(b);}
    }
    public static void Forget() => File.Delete(FileName);

    static async Task<JsonElement> Request(HttpClient client,HttpRequestMessage request,CancellationToken cancel)
    {
        using var resp=await client.SendAsync(request,cancel);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<JsonElement>(cancel);
    }

    // Never automatically repeat a POST. Save the returned identity before requesting details.
    public static async Task<Identity> Prepare(bool consent,CancellationToken cancel)
    {
        if(!consent) throw new InvalidOperationException();
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false})
            {Timeout=TimeSpan.FromSeconds(25),MaxResponseContentBufferSize=1024*1024};
        Identity id;
        if(Exists) id=Load();
        else {
            var key=new X25519PrivateKeyParameters(new SecureRandom());
            id=new Identity{PrivateKey=Convert.ToBase64String(key.GetEncoded()),PublicKey=Convert.ToBase64String(key.GeneratePublicKey().GetEncoded())};
            using var post=new HttpRequestMessage(HttpMethod.Post,Api);
            post.Headers.Add("CF-Client-Version","a-7.21-0721");
            post.Content=JsonContent.Create(new {key=id.PublicKey,tos=DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",System.Globalization.CultureInfo.InvariantCulture),type="PC",model="Original Network Tester",name="Original Network Tester"});
            var data=await Request(client,post,cancel);
            id.DeviceId=data.GetProperty("id").GetString()!;
            id.Token=data.GetProperty("token").GetString()!;
            if(!Guid.TryParse(id.DeviceId,out _) || string.IsNullOrWhiteSpace(id.Token))throw new InvalidDataException();
            Save(id);
            if(data.TryGetProperty("config",out var cfg) && cfg.ValueKind==JsonValueKind.Object){
                try {Fill(id,data);if(id.Valid()){Save(id);return id;}}
                catch(Exception e) when(e is KeyNotFoundException or FormatException or InvalidOperationException or IndexOutOfRangeException){}
            }
        }
        if(id.Valid())return id;
        using var get=new HttpRequestMessage(HttpMethod.Get,Api+"/"+Uri.EscapeDataString(id.DeviceId));
        get.Headers.Authorization=new("Bearer",id.Token);
        var details=await Request(client,get,cancel);
        if(details.GetProperty("id").GetString()!=id.DeviceId)throw new InvalidDataException();
        Fill(id,details);
        if(!id.Valid())throw new InvalidDataException();
        Save(id);
        return id;
    }

    static void Fill(Identity id,JsonElement data)
    {
        var cfg=data.GetProperty("config");
        var addr=cfg.GetProperty("interface").GetProperty("addresses");
        var peer=cfg.GetProperty("peers")[0];
        var endpoint=new Uri("udp://"+peer.GetProperty("endpoint").GetProperty("host").GetString());
        id.Server=endpoint.Host;id.Port=endpoint.Port;
        id.PeerKey=peer.GetProperty("public_key").GetString()!;
        id.IPv4=addr.GetProperty("v4").GetString()!;
        id.IPv6=addr.GetProperty("v6").GetString()!;
        id.Reserved=Convert.FromBase64String(cfg.GetProperty("client_id").GetString()!).Select(x=>(int)x).ToArray();
        if(data.TryGetProperty("account",out var account) && account.ValueKind==JsonValueKind.Object &&
            account.TryGetProperty("license",out var lic))id.License=lic.GetString()??"";
    }
}

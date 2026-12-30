using System.Text;

namespace Tester;

public sealed record SavedReport(string FilePath, bool InBackupFolder)
{
    public string Folder => Path.GetDirectoryName(FilePath)!;
}

public sealed partial class Study
{
    // The single-file runtime extracts resources to a cache. Reports belong next to the executable.
    public static string ProgramFolder=>Path.GetDirectoryName(Environment.ProcessPath)??AppContext.BaseDirectory;
    // Use a sibling temporary file. Readers always get a complete snapshot.
    public void Export(string path)
    {
        path=Path.GetFullPath(path);
        string format=Path.GetExtension(path).ToLowerInvariant();
        if(format is not (".json" or ".md" or ".zip"))throw new ArgumentException("Expected .json, .md or .zip");
        string temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".tmp");
        var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            using(file){
                if(format==".zip")WriteZip(file);
                else if(format==".json")WriteJson(file,Scores());
                else file.Write(Encoding.UTF8.GetBytes(Markdown()));
            }
            File.Move(temp,path,true);
        }finally{File.Delete(temp);}
    }

    public SavedReport? AutoSave(string? directory=null,string? backup=null)
    {
        directory??=ProgramFolder;
        backup??=Path.Combine(Registration.Folder,"Reports");
        foreach(string target in new[]{directory,backup}){
            try{
                Directory.CreateDirectory(target);
                string report=Path.Combine(target,Name+".json");
                Export(report);
                return new(report,target==backup);
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException){
                // Read-only, full or locked destination. Keep the last complete report.
            }
        }
        return null;
    }
}

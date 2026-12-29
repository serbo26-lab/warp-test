using System.Text;

namespace Tester;

public sealed record SavedReport(string MarkdownPath, bool WithArchive, bool InBackupFolder)
{
    public string Folder => Path.GetDirectoryName(MarkdownPath)!;
}

public sealed partial class Study
{
    // Use a sibling temporary file. Readers always get a complete snapshot.
    public void Export(string path)
    {
        path=Path.GetFullPath(path);
        string format=Path.GetExtension(path).ToLowerInvariant();
        if(format is not (".md" or ".zip"))throw new ArgumentException("Expected .md or .zip");
        string temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".tmp");
        var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            using(file){
                if(format==".zip")WriteZip(file);
                else file.Write(Encoding.UTF8.GetBytes(Markdown()));
            }
            File.Move(temp,path,true);
        }finally{File.Delete(temp);}
    }

    public SavedReport? AutoSave(bool includeArchive,string? directory=null,string? backup=null)
    {
        directory??=AppContext.BaseDirectory;
        backup??=Path.Combine(Registration.Folder,"Reports");
        SavedReport? saved=null;
        foreach(string target in new[]{directory,backup}){
            try{
                Directory.CreateDirectory(target);
                string md=Path.Combine(target,Name+".md");
                Export(md);
                saved=new(md,false,target==backup);
                if(includeArchive)Export(Path.ChangeExtension(md,".zip"));
                return saved with {WithArchive=includeArchive};
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException){
                // Read-only, full or locked destination. Keep the last complete report.
            }
        }
        return saved;
    }
}

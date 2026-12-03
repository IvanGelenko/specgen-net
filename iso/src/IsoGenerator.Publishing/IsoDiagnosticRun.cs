using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace IsoGenerator.Publishing;

public sealed class IsoDiagnosticRun
{
    static readonly HashSet<string> inputs=new(StringComparer.OrdinalIgnoreCase)
    {
        "snapshot.json","scene.json","symbols.json","run-settings.json","view-selection.json",
        "warnings.txt","IsoSkeyAcadBlockMap.xml","generate.scr","layout-plan.json"
    };
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly object gate=new();
    readonly string job,directory,active;
    string? archive;

    public IsoDiagnosticRun(string job)
    {
        this.job=job;
        directory=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(job)!)!,"Diagnostics");
        active=Path.Combine(directory,$"SpecGen-Iso-{Path.GetFileName(job)}.active.txt");
        WriteOptional(()=>
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(active,job);
        });
    }

    public void Record(string kind,object? data=null)
    {
        string row=JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,elapsedMs=clock.ElapsedMilliseconds,kind,data});
        lock(gate)WriteOptional(()=>File.AppendAllText(Path.Combine(job,"events.jsonl"),row+Environment.NewLine));
    }

    public void RecordLayout(string lineJob,object plan)=>
        WriteOptional(()=>File.WriteAllText(Path.Combine(lineJob,"layout-plan.json"),JsonSerializer.Serialize(plan)));

    public string Complete(string status,Exception? error=null)
    {
        lock(gate)
        {
            if(archive is not null)return archive;
            Record("finish",new{status,error=error?.ToString()});
            Directory.CreateDirectory(directory);
            string result=Path.Combine(directory,$"SpecGen-Iso-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Path.GetFileName(job)}.zip");
            string partial=result+".partial";
            try
            {
                using(var zip=ZipFile.Open(partial,ZipArchiveMode.Create))
                {
                    var options=new EnumerationOptions
                    {
                        RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false
                    };
                    foreach(var path in Directory.EnumerateFiles(job,"*",options))
                    {
                        var relative=Path.GetRelativePath(job,path).Replace(Path.DirectorySeparatorChar,'/');
                        if(relative.StartsWith("previous-output/",StringComparison.OrdinalIgnoreCase)||!IsDiagnosticFile(path))continue;
                        // Open before creating the entry so a locked input never leaves a misleading empty file.
                        FileStream stream;
                        try{stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}
                        catch(Exception ex) when(IsFileFailure(ex))
                        {
                            using var skipped=new StreamWriter(zip.CreateEntry("missing/"+relative+".txt").Open());
                            skipped.WriteLine(ex.Message);
                            continue;
                        }
                        using(stream)
                        using(var output=zip.CreateEntry(relative,CompressionLevel.Fastest).Open())
                            stream.CopyTo(output);
                    }
                }
                File.Move(partial,result);
                WriteOptional(()=>File.Delete(active));
                return archive=result;
            }
            finally{WriteOptional(()=>File.Delete(partial));}
        }
    }

    static bool IsDiagnosticFile(string path)=>inputs.Contains(Path.GetFileName(path))||
        Path.GetExtension(path) is ".jsonl" or ".log";

    static void WriteOptional(Action write)
    {
        try{write();}catch(Exception ex) when(IsFileFailure(ex)){}
    }

    static bool IsFileFailure(Exception ex)=>ex is IOException or UnauthorizedAccessException;
}

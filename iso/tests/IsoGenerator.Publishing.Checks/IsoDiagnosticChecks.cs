using System.IO.Compression;
using System.Text.Json;
using IsoGenerator.Publishing;

internal static class IsoDiagnosticChecks
{
    internal static void Run()
    {
        string root=Path.Combine(Path.GetTempPath(),"iso-diagnostic-test-"+Guid.NewGuid().ToString("N"));
        string job=Path.Combine(root,"Jobs",Guid.NewGuid().ToString("N"));
        string sheet=Path.Combine(job,"line-01","sheet-01");
        Directory.CreateDirectory(sheet);
        var run=new IsoDiagnosticRun(job);
        run.Record("start",new{line="KSN011"});
        var active=Path.Combine(job,"events.jsonl");
        if(!File.ReadAllText(active).Contains("KSN011"))throw new Exception("No durable event before completion.");
        string pointer=Directory.GetFiles(Path.Combine(root,"Diagnostics"),"*.active.txt").Single();
        if(File.ReadAllText(pointer)!=job)throw new Exception("No recovery pointer before completion.");
        run.RecordLayout(job,new{sheetCount=5});
        File.WriteAllText(Path.Combine(sheet,"console.log"),"Native worker error");
        File.WriteAllText(Path.Combine(sheet,"scene.json"),"{}");
        File.WriteAllText(Path.Combine(job,"snapshot.json"),"{}");
        File.WriteAllText(Path.Combine(job,"append-data.json"),"{}");
        File.WriteAllText(Path.Combine(sheet,"output.dwg"),"drawing");
        var error=new IOException("A native worker failed",new FormatException("Invalid input"));
        string zip=run.Complete("failed",error);
        if(Path.GetDirectoryName(zip)!=Path.Combine(root,"Diagnostics"))throw new Exception("Diagnostic archive is inside job retention.");
        if(File.Exists(pointer))throw new Exception("An exported run still looks active.");
        using var archive=ZipFile.OpenRead(zip);
        var paths=archive.Entries.Select(e=>e.FullName).ToHashSet();
        if(!paths.SetEquals(new[]{"events.jsonl","snapshot.json","layout-plan.json","line-01/sheet-01/console.log","line-01/sheet-01/scene.json"}))
            throw new Exception("Unexpected diagnostic export contents: "+string.Join(", ",paths));
        using var events=new StreamReader(archive.GetEntry("events.jsonl")!.Open());
        var lines=events.ReadToEnd().Split('\n',StringSplitOptions.RemoveEmptyEntries);
        using var end=JsonDocument.Parse(lines[^1]);
        if(end.RootElement.GetProperty("kind").GetString()!="finish"||
           !lines[^1].Contains("Invalid input"))throw new Exception("Final outcome or nested exception missing.");
        foreach(string outcome in new[]{"success","cancelled"})
        {
            string another=Path.Combine(root,"Jobs",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(another);
            var fresh=new IsoDiagnosticRun(another);
            string result=fresh.Complete(outcome);
            using var bundle=ZipFile.OpenRead(result);
            using var timestamp=new StreamReader(bundle.GetEntry("events.jsonl")!.Open());
            using var finish=JsonDocument.Parse(timestamp.ReadToEnd());
            if(finish.RootElement.GetProperty("data").GetProperty("status").GetString()!=outcome)
                throw new Exception("Incorrect diagnostic completion status.");
        }
        Console.WriteLine("Diagnostic success, failure, cancellation and artifact selection verified.");
    }
}

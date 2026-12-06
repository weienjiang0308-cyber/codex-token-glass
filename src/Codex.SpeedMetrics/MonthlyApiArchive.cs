using System.Text.Json;
using System.Globalization;

namespace Codex.SpeedMetrics;
public sealed record MonthlyApiValue(string Month,long Tokens,int Responses,bool Closed);
public static class MonthlyApiArchive
{
    public static IReadOnlyList<MonthlyApiValue> Update(IEnumerable<MonthlyApiValue> previous,IEnumerable<UsageEntry> entries,DateOnly today)
    {
        var current=today.ToString("yyyy-MM",CultureInfo.InvariantCulture);
        var rows=previous.ToDictionary(x=>x.Month,StringComparer.Ordinal);
        foreach(var group in entries.DistinctBy(e=>e.Id).GroupBy(e=>e.At.UtcDateTime.ToString("yyyy-MM",CultureInfo.InvariantCulture)))
        {
            var sum=UsageTotals.Sum(group);
            // A closed month is final unless the logs now hold more of it. Fewer responses means
            // history was deleted: keep the archived total instead of shrinking it to what remains.
            if(rows.TryGetValue(group.Key,out var old)&&old.Closed&&sum.Responses<=old.Responses)continue;
            rows[group.Key]=new(group.Key,sum.Total,sum.Responses,
                string.CompareOrdinal(group.Key,current)<0);
        }
        foreach(var key in rows.Keys.ToArray())
            if(string.CompareOrdinal(key,current)<0)rows[key]=rows[key] with {Closed=true};
        return rows.Values.OrderBy(x=>x.Month,StringComparer.Ordinal).ToArray();
    }
    public static IReadOnlyList<MonthlyApiValue> Save(string path,IEnumerable<UsageEntry> entries,DateOnly today)
    {
        var previous=ReadPrevious(path,out var current);
        var updated=Update(previous,entries,today);
        var content=JsonSerializer.Serialize(updated,new JsonSerializerOptions{WriteIndented=true});
        if(current!=content)WriteDurably(path,content,keepBackup:current is not null);
        return updated;
    }

    /// <summary>
    /// The archive as last saved. A file that no longer parses (a crash or power loss can leave it
    /// zero-filled) is set aside and the last good copy is used, so one bad write cannot stop the
    /// monthly summary for good. <paramref name="current"/> is the readable main file's text, or null.
    /// </summary>
    private static MonthlyApiValue[] ReadPrevious(string path,out string? current)
    {
        current=null;
        if(File.Exists(path))
        {
            var text=File.ReadAllText(path);
            if(TryParse(text,out var rows)){current=text;return rows;}
            try{File.Move(path,path+".unreadable",true);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
        var backup=path+".bak";
        if(File.Exists(backup)&&TryParse(File.ReadAllText(backup),out var saved))return saved;
        return Array.Empty<MonthlyApiValue>();
    }

    private static bool TryParse(string text,out MonthlyApiValue[] rows)
    {
        rows=Array.Empty<MonthlyApiValue>();
        try
        {
            var parsed=JsonSerializer.Deserialize<MonthlyApiValue[]>(text);
            if(parsed is null||parsed.Any(row=>row is null||string.IsNullOrEmpty(row.Month)))return false;
            rows=parsed;return true;
        }
        catch(JsonException){return false;}
    }

    private static void WriteDurably(string path,string content,bool keepBackup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var bytes=new System.Text.UTF8Encoding(false).GetBytes(content);
                stream.Write(bytes,0,bytes.Length);
                // Reach the disk before the rename, or a power loss can leave a renamed file of zeros.
                stream.Flush(flushToDisk:true);
            }
            if(keepBackup)
            {
                try{File.Replace(temporary,path,path+".bak",ignoreMetadataErrors:true);return;}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or PlatformNotSupportedException){}
            }
            File.Move(temporary,path,true);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}

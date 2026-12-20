using System.Text.RegularExpressions;
namespace NightReignRecorder.Core;
public static class SteamSdkLocator
{
    public static string? Find(string legacyToolPath,string steamPath,string? appRoot=null)
    {
        static string? Existing(string path)=>File.Exists(path)?Path.GetFullPath(path):null;
        try
        {
            var local=Existing(Path.Combine(appRoot??AppContext.BaseDirectory,"native","steam_api64.dll"));
            if(local!=null)return local;
            var libraries=new List<string>{Path.GetFullPath(steamPath)};
            foreach(string file in new[]{Path.Combine(steamPath,"steamapps","libraryfolders.vdf"),Path.Combine(steamPath,"config","libraryfolders.vdf")})
                if(File.Exists(file) && new FileInfo(file).Length<=2*1024*1024)
                    foreach(Match match in Regex.Matches(File.ReadAllText(file),"\"path\"\\s*\"([^\"]+)\""))
                    {
                        var value=match.Groups[1].Value.Replace("\\\\","\\");
                        if(Path.IsPathFullyQualified(value) && !value.StartsWith("\\\\",StringComparison.Ordinal))libraries.Add(value);
                    }
            foreach(var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string folder="ELDEN RING NIGHTREIGN";
                var manifest=Path.Combine(library,"steamapps","appmanifest_2622380.acf");
                if(File.Exists(manifest) && new FileInfo(manifest).Length<=256*1024)
                {
                    var match=Regex.Match(File.ReadAllText(manifest),"\"installdir\"\\s*\"([^\"]+)\"");
                    if(match.Success)
                    {
                        var value=match.Groups[1].Value;
                        if(value.Length>0 && value!=".." && value.IndexOfAny(['\\','/',':'])<0)folder=value;
                    }
                }
                foreach(var directory in new[]{Path.Combine(library,"steamapps","common",folder,"Game"),Path.Combine(library,"steamapps","common",folder)})
                    if(Existing(Path.Combine(directory,"steam_api64.dll")) is {} sdk)return sdk;
            }
            if(!string.IsNullOrWhiteSpace(legacyToolPath))
            {
                string full=Path.GetFullPath(legacyToolPath);
                return Existing(Path.GetFileName(full).Equals("steam_api64.dll",StringComparison.OrdinalIgnoreCase)?full:Path.Combine(Path.GetDirectoryName(full)!,"steam_api64.dll"));
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        return null;
    }
}

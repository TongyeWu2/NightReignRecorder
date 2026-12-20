using NightReignRecorder.Core;
public static class SteamSdkLocatorTests
{
    public static Task Run(string root)
    {
        root=Path.Combine(root,"run-"+Guid.NewGuid().ToString("N"));
        var app=Path.Combine(root,"app");var steam=Path.Combine(root,"steam");var library=Path.Combine(root,"游戏 库");var legacy=Path.Combine(root,"legacy");
        foreach(var dir in new[]{app,steam,library,legacy,Path.Combine(steam,"steamapps"),Path.Combine(library,"steamapps")})Directory.CreateDirectory(dir);
        string game=Path.Combine(library,"steamapps","common","Nightreign Test","Game");Directory.CreateDirectory(game);
        string dll=Path.Combine(game,"steam_api64.dll");File.WriteAllBytes(dll,[]);
        File.WriteAllText(Path.Combine(steam,"steamapps","libraryfolders.vdf"),"\"libraryfolders\"{\"1\"{\"path\" \""+library.Replace("\\","\\\\")+"\"}}");
        File.WriteAllText(Path.Combine(library,"steamapps","appmanifest_2622380.acf"),"\"AppState\"{\"installdir\" \"Nightreign Test\"}");
        string old=Path.Combine(legacy,"SteamP2PInfo.exe");File.WriteAllBytes(Path.Combine(legacy,"steam_api64.dll"),[]);
        if(SteamSdkLocator.Find(old,steam,app)!=Path.GetFullPath(dll))throw new Exception("Installed game SDK was not preferred");
        File.Delete(dll);
        if(SteamSdkLocator.Find(old,steam,app)!=Path.GetFullPath(Path.Combine(legacy,"steam_api64.dll")))throw new Exception("Fallback incorrectly requires external EXE");
        Directory.CreateDirectory(Path.Combine(app,"native"));File.WriteAllBytes(Path.Combine(app,"native","steam_api64.dll"),[]);
        if(SteamSdkLocator.Find(old,steam,app)!=Path.GetFullPath(Path.Combine(app,"native","steam_api64.dll")))throw new Exception("Local SDK override missing");
        return Task.CompletedTask;
    }
}

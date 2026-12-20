using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NightReignRecorder.Core;

public static class UpdateTests
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static async Task<Exception> Fails(Func<Task> action){try{await action();}catch(Exception e){return e;}throw new Exception("Expected update rejection");}
    static Dictionary<string,byte[]> Files()=>new()
    {
        ["NightReignRecorder/NightReignRecorder.exe"]="new-recorder"u8.ToArray(),
        ["NightReignRecorder/NightReignRecorder.dll"]="new-code"u8.ToArray(),
        ["NightReignRecorder/NightReignRecorder.runtimeconfig.json"]="{}"u8.ToArray(),
        ["NightReignLauncher/NightReignLauncher.exe"]="new-launcher"u8.ToArray(),
        ["NightReignLauncher/NightReignLauncher.dll"]="new-launcher-code"u8.ToArray(),
        ["NightReignLauncher/NightReignLauncher.runtimeconfig.json"]="{}"u8.ToArray()
    };
    static byte[] Zip(Dictionary<string,byte[]> files)
    {
        using var stream=new MemoryStream();
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true))
            foreach(var file in files){using var output=zip.CreateEntry(file.Key).Open();output.Write(file.Value);}
        return stream.ToArray();
    }
    sealed class Server:HttpMessageHandler
    {
        public byte[] Bytes=Zip(Files());public string? WrongUrl;public bool BadChecksum,MissingChecksum,Draft,Redirect,Denied;
        public int Calls;
        public string Name="NightReignRecorder-V2.8.0-Windows-x64.zip";
        public string Base=>$"https://github.com/{GithubUpdateClient.Repository}/releases/download/v2.8.0/";
        public byte[] Metadata()
        {
            var assets=new List<object>{new{name=Name,size=Bytes.Length,browser_download_url=WrongUrl??Base+Name}};
            if(!MissingChecksum)assets.Add(new{name=Name+".sha256",size=Name.Length+67,browser_download_url=Base+Name+".sha256"});
            return JsonSerializer.SerializeToUtf8Bytes(new{tag_name="v2.8.0",name="NightReignRecorder v2.8.0",body="更新说明",draft=Draft,prerelease=false,assets});
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;Check(!request.Headers.Contains("Authorization"),"Private authorization sent to GitHub updater");
            var uri=request.RequestUri!.AbsoluteUri;
            if(Denied)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent("private-server-message")});
            byte[] bytes;
            if(uri.StartsWith("https://api.github.com/repos/"+GithubUpdateClient.Repository+"/releases/",StringComparison.Ordinal))bytes=Metadata();
            else if(uri==Base+Name+".sha256")
            {
                if(Redirect)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect){Headers={Location=new Uri("https://untrusted.invalid/asset")}});
                string hash=BadChecksum?new string('0',64):Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
                bytes=Encoding.ASCII.GetBytes(hash+"  "+Name+"\n");
            }
            else if(uri==Base+Name)bytes=Bytes;else throw new Exception("Unexpected update host");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)});
        }
    }
    public static async Task Run(string root)
    {
        root=Path.Combine(root,"run-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var results=new List<string>();int number=0;
        async Task Test(string name,Func<Task> action){await action();results.Add("PASS "+name);}
        string Case()=>Path.Combine(root,(++number).ToString());
        await Test("Fixed official release, version comparison and verified download",async()=>
        {
            var server=new Server();using var client=new GithubUpdateClient(server);var release=await client.Latest();
            Check(release.Version==new Version(2,8,0)&&release.IsNewerThan(new Version(2,7,0,0))&&!release.IsNewerThan(new Version(2,8,0,0)),"Version comparison failed");
            string folder=Case();var download=await client.Download(release,folder);
            Check(File.ReadAllBytes(download.Archive).SequenceEqual(server.Bytes)&&download.Sha256==UpdatePackage.FileHash(download.Archive),"Downloaded bytes unverified");
            var package=UpdatePackage.Extract(download.Archive,Path.Combine(folder,"extracted"));
            Check(package.ProgramFiles.Length==6&&package.FileHashes.Count==6,"Package structure or hashes missing");
        });
        await Test("Reject missing checksum, draft and external asset origin",async()=>
        {
            foreach(var server in new[]{new Server{MissingChecksum=true},new Server{Draft=true},new Server{WrongUrl="https://untrusted.invalid/asset"}})
            {
                using var client=new GithubUpdateClient(server);
                Check(await Fails(async()=>await client.Latest()) is InvalidDataException,"Untrusted release accepted");
            }
        });
        await Test("Checksum mismatch and untrusted redirects never produce an installable file",async()=>
        {
            foreach(var server in new[]{new Server{BadChecksum=true},new Server{Redirect=true}})
            {
                using var client=new GithubUpdateClient(server);var release=await client.Latest();string path=Case();
                await Fails(async()=>await client.Download(release,path));
                Check(!File.Exists(Path.Combine(path,release.ZipName))&&!Directory.GetFiles(path,"*.download").Any(),"Rejected package left installable bytes");
            }
        });
        await Test("GitHub errors omit remote content",async()=>
        {
            using var client=new GithubUpdateClient(new Server{Denied=true});
            var error=await Fails(async()=>await client.Latest());
            Check(!error.ToString().Contains("private-server-message"),"Server content leaked");
        });
        await Test("Reject traversal, ADS, reserved devices, private data and duplicate paths",async()=>
        {
            foreach(string extra in new[]{"../escape.dll","NightReignRecorder/../../escape.dll","C:/escape.dll","/escape.dll",
                "NightReignRecorder/file.dll:stream","NightReignRecorder/CON.dll","NightReignRecorder/config.json",
                "NightReignRecorder/logs/private.txt","NightReignRecorder/steam_api64.dll","NightReignRecorder/nightreignrecorder.DLL"})
            {
                string folder=Case();Directory.CreateDirectory(folder);var files=Files();files[extra]=[1];string zip=Path.Combine(folder,"bad.zip");File.WriteAllBytes(zip,Zip(files));
                Check(await Fails(()=>{UpdatePackage.Extract(zip,Path.Combine(folder,"out"));return Task.CompletedTask;}) is InvalidDataException,"Unsafe ZIP accepted: "+extra);
                Check(!Directory.Exists(Path.Combine(folder,"out")),"Rejected ZIP created extraction output");
            }
        });
        await Test("Drive-root update paths remain rooted",()=>
        {
            string drive=Path.GetPathRoot(Path.GetFullPath(root))!;
            Check(UpdateInstaller.ContainedPath(drive,Path.Combine("NightReignRecorder","test.dll"))==Path.Combine(drive,"NightReignRecorder","test.dll"),"Drive root became a relative path");
            return Task.CompletedTask;
        });
        await Test("Apply preserves private JSON and creates program backups",()=>
        {
            string folder=Case();Directory.CreateDirectory(folder);string zip=Path.Combine(folder,"good.zip");File.WriteAllBytes(zip,Zip(Files()));
            var package=UpdatePackage.Extract(zip,Path.Combine(folder,"package"));
            string target=Path.Combine(folder,"installation");Directory.CreateDirectory(Path.Combine(target,"NightReignRecorder"));Directory.CreateDirectory(Path.Combine(target,"NightReignLauncher"));
            string config=Path.Combine(target,"NightReignRecorder","config.json");File.WriteAllText(config,"private-settings");
            string old=Path.Combine(target,"NightReignRecorder","NightReignRecorder.exe");File.WriteAllText(old,"old-recorder");
            var result=UpdateInstaller.Apply(package,target);
            Check(File.ReadAllText(config)=="private-settings"&&File.ReadAllText(old)=="new-recorder","Data lost or update not applied");
            Check(File.ReadAllText(Path.Combine(result.BackupDirectory,"NightReignRecorder","NightReignRecorder.exe"))=="old-recorder","Old program not backed up");
            return Task.CompletedTask;
        });
        await Test("Tampered extracted file rolls back previous replacements",async()=>
        {
            string folder=Case();Directory.CreateDirectory(folder);string zip=Path.Combine(folder,"good.zip");File.WriteAllBytes(zip,Zip(Files()));
            var package=UpdatePackage.Extract(zip,Path.Combine(folder,"package"));string target=Path.Combine(folder,"installation");
            foreach(string dir in new[]{"NightReignRecorder","NightReignLauncher"})Directory.CreateDirectory(Path.Combine(target,dir));
            string exe=Path.Combine(target,"NightReignRecorder","NightReignRecorder.exe"),dll=Path.Combine(target,"NightReignRecorder","NightReignRecorder.dll");
            File.WriteAllText(exe,"old-exe");File.WriteAllText(dll,"old-dll");
            File.WriteAllText(Path.Combine(package.Directory,"NightReignRecorder","NightReignRecorder.dll"),"tampered");
            var error=await Fails(()=>{UpdateInstaller.Apply(package,target);return Task.CompletedTask;});
            Check(error is UpdateApplyException{RollbackSucceeded:true}&&File.ReadAllText(exe)=="old-exe"&&File.ReadAllText(dll)=="old-dll","Rollback did not restore original files");
        });
        await Test("Locked target preserves data and restores earlier files",async()=>
        {
            string folder=Case();Directory.CreateDirectory(folder);string zip=Path.Combine(folder,"good.zip");File.WriteAllBytes(zip,Zip(Files()));
            var package=UpdatePackage.Extract(zip,Path.Combine(folder,"package"));string target=Path.Combine(folder,"installation");
            foreach(string dir in new[]{"NightReignRecorder","NightReignLauncher"})Directory.CreateDirectory(Path.Combine(target,dir));
            string exe=Path.Combine(target,"NightReignRecorder","NightReignRecorder.exe"),dll=Path.Combine(target,"NightReignRecorder","NightReignRecorder.dll");
            File.WriteAllText(exe,"old-exe");File.WriteAllText(dll,"old-dll");
            using(var locked=new FileStream(dll,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                var error=await Fails(()=>{UpdateInstaller.Apply(package,target);return Task.CompletedTask;});
                Check(error is UpdateApplyException{RollbackSucceeded:true}&&File.ReadAllText(exe)=="old-exe","Locked-file update was not rolled back");
            }
            Check(File.ReadAllText(dll)=="old-dll","Locked target was changed");
        });
        File.WriteAllLines(Path.Combine(root,"update-test-results.txt"),results);
    }
}

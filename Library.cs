using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace PlayBPM;

sealed class Library(string directory)
{
    SqliteConnection Open()
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(directory,"library.db")}.ToString());
        db.Open();
        return db;
    }
    public void Init()
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS analysis(id TEXT PRIMARY KEY, result TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS library(kind TEXT, path TEXT, PRIMARY KEY(kind,path));
            CREATE TABLE IF NOT EXISTS moves(old_path TEXT,new_path TEXT,changed TEXT DEFAULT CURRENT_TIMESTAMP);
            """;
        cmd.ExecuteNonQuery();
    }
    public Dictionary<string,List<string>> Read()
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT kind,path FROM library ORDER BY rowid";
        using var reader=cmd.ExecuteReader();
        Dictionary<string,List<string>> data=[];
        while(reader.Read()){
            var key=reader.GetString(0);
            if(!data.ContainsKey(key))data[key]=[];
            data[key].Add(reader.GetString(1));
        }
        return data;
    }
    public void Write(Dictionary<string,IEnumerable<string>> state)
    {
        using var db=Open();
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="DELETE FROM library";
        cmd.ExecuteNonQuery();
        cmd.CommandText="INSERT OR IGNORE INTO library VALUES($kind,$path)";
        var key=cmd.Parameters.Add("$kind",SqliteType.Text);
        var value=cmd.Parameters.Add("$path",SqliteType.Text);
        foreach(var pair in state){
            key.Value=pair.Key;
            foreach(var path in pair.Value){value.Value=path;cmd.ExecuteNonQuery();}
        }
        tx.Commit();
    }
    public Result? Get(string file)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        return Get(file,cmd);
    }
    public IEnumerable<(Track,Result?)> Cached(Track[] items,Func<string,string> cachePath)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        foreach(var t in items){
            Result? result;
            try{result=Get(cachePath(t.PathName),cmd);}
            catch(IOException){continue;}catch(UnauthorizedAccessException){continue;}
            yield return (t,result);
        }
    }
    Result? Get(string file,SqliteCommand cmd)
    {
        cmd.CommandText="SELECT result FROM analysis WHERE id=$id";
        if(cmd.Parameters.Count==0)cmd.Parameters.Add("$id",SqliteType.Text);
        cmd.Parameters[0].Value=Path.GetFileNameWithoutExtension(file);
        if(cmd.ExecuteScalar() is string value)return JsonSerializer.Deserialize<Result>(value);
        if(!File.Exists(file))return null;
        Result? r;
        try{r=JsonSerializer.Deserialize<Result>(File.ReadAllText(file));}catch(JsonException){return null;}
        if(r!=null)Put(file,r);
        return r;
    }
    public void Put(string file,Result result)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT OR REPLACE INTO analysis VALUES($id,$value)";
        cmd.Parameters.AddWithValue("$id",Path.GetFileNameWithoutExtension(file));
        cmd.Parameters.AddWithValue("$value",JsonSerializer.Serialize(result));
        cmd.ExecuteNonQuery();
    }
    public void Moved(string from,string to)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO moves(old_path,new_path) VALUES($from,$to)";
        cmd.Parameters.AddWithValue("$from",from);
        cmd.Parameters.AddWithValue("$to",to);
        cmd.ExecuteNonQuery();
    }
}

public partial class MainWindow
{
    readonly Library library=new(storage);
    readonly HashSet<string> folders=new(StringComparer.OrdinalIgnoreCase),offline=new(StringComparer.OrdinalIgnoreCase),
        excluded=new(StringComparer.OrdinalIgnoreCase),hiddenDirs=new(StringComparer.OrdinalIgnoreCase),
        singles=new(StringComparer.OrdinalIgnoreCase);
    readonly List<FileSystemWatcher> watchers=[];
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromSeconds(1.5)};
    bool ready,closing,busy,pending;
    int revision;
    void Save(bool paths=false)
    {
        if(!ready)return;
        try{
            if(paths)library.Write(new(){
                ["root"]=roots,["single"]=singles,["skip"]=excluded,["hidden"]=hiddenDirs,["initialized"]=["1"]
            });
            File.WriteAllText(prefs+".tmp",JsonSerializer.Serialize(new Settings([],Volume.Value,night,current?.PathName,theme,roots.ToArray(),selectedDir,includeChildren,rbEnabled,xmlPath,looseNames)));
            File.Move(prefs+".tmp",prefs,true);
        }catch(Exception ex){Status.Text="Error al guardar: "+ex.Message;}
    }
    async Task InitializeLibrary(Settings? saved)
    {
        try{
            library.Init();
            var state=library.Read();
            if(state.ContainsKey("initialized")){
                roots.UnionWith(state.GetValueOrDefault("root")??[]);
                singles.UnionWith(state.GetValueOrDefault("single")??[]);
                excluded.UnionWith(state.GetValueOrDefault("skip")??[]);
                hiddenDirs.UnionWith(state.GetValueOrDefault("hidden")??[]);
            }else{
                roots.UnionWith(saved?.Roots??[]);
                foreach(var file in saved?.Paths??[])
                    if(!roots.Any(r=>Under(file,r)))singles.Add(file);
            }
        }catch(Exception ex){
            MessageBox.Show(this,"No se pudo abrir la biblioteca. Se conservarán tus datos.\n"+ex.Message);
            Close();return;
        }
        ready=true;
        debounce.Tick+=(_,_)=>{debounce.Stop();RefreshLibrary(null,null);};
        UpdateRbUi();
        await Reload(saved?.Current);
        if(closing)return;
        var args=Environment.GetCommandLineArgs().Skip(1).Select(Path.GetFullPath).ToArray();
        if(args.Length>0)await Add(args);
    }
    void Schedule()
    {
        if(closing)return;
        debounce.Stop();debounce.Start();
    }
    void Watch()
    {
        foreach(var w in watchers)w.Dispose();
        watchers.Clear();
        foreach(var path in roots.Where(r=>!offline.Contains(r))){
            try{
                var w=new FileSystemWatcher(path){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite};
                void Changed(object s,FileSystemEventArgs e){
                    if(Under(e.FullPath,storage))return;
                    if(e.ChangeType==WatcherChangeTypes.Changed&&!Extensions.Split(' ').Contains(Path.GetExtension(e.FullPath).TrimStart('.'),StringComparer.OrdinalIgnoreCase))return;
                    Dispatcher.InvokeAsync(Schedule);
                }
                w.Created+=Changed;w.Deleted+=Changed;w.Renamed+=Changed;w.Changed+=Changed;
                w.Error+=(_,_)=>Dispatcher.InvokeAsync(Schedule);
                watchers.Add(w);w.EnableRaisingEvents=true;
            }catch(IOException){}catch(ArgumentException){}catch(UnauthorizedAccessException){}
        }
    }
    async void RefreshLibrary(object? sender,RoutedEventArgs? e)=>await Reload();
    async Task Reload(string? restore=null,string[]? added=null)
    {
        if(closing)return;
        if(busy){pending=true;return;}
        busy=true;
        try{
            var initial=revision==0;
            var newPaths=added??[];
            var localRoots=roots.ToArray();
            var standalone=singles.ToArray();
            var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var valid=Extensions.Split(' ').ToHashSet(StringComparer.OrdinalIgnoreCase);
            var opts=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System};
            var addedRoots=new List<string>();
            await Task.Run(()=>{
                void Walk(string folder){
                    if(hiddenDirs.Contains(folder)||!dirs.Add(folder))return;
                    try{
                        foreach(var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*",opts)){
                            if(entry is DirectoryInfo)Walk(entry.FullName);
                            else if(valid.Contains(entry.Extension.TrimStart('.'))&&!excluded.Contains(entry.FullName))found.Add(entry.FullName);
                        }
                    }catch(IOException){missing.Add(folder);}catch(UnauthorizedAccessException){missing.Add(folder);}
                }
                foreach(var p in newPaths){
                    if(Directory.Exists(p))addedRoots.Add(Path.TrimEndingDirectorySeparator(p));
                    else if(File.Exists(p))found.Add(p);
                }
                foreach(var p in addedRoots.Concat(localRoots)){
                    if(!Directory.Exists(p))missing.Add(p);
                    else Walk(p);
                }
                foreach(var p in standalone)if(File.Exists(p)&&!excluded.Contains(p))found.Add(p);
            });
            if(closing)return;
            revision++;
            batch?.Cancel();
            roots.UnionWith(addedRoots);
            foreach(var p in newPaths)if(found.Contains(p)&&!roots.Any(d=>Under(p,d)))singles.Add(p);
            folders.Clear();folders.UnionWith(dirs);
            offline.Clear();offline.UnionWith(missing);
            var previous=tracks.ToDictionary(t=>t.PathName,StringComparer.OrdinalIgnoreCase);
            var selection=List.SelectedItems.Cast<Track>().ToArray();
            tracks.Clear();
            foreach(var path in found.Order(StringComparer.CurrentCultureIgnoreCase)){
                if(!previous.TryGetValue(path,out var t))t=new Track(path,tracks.Count+1);
                t.Index=tracks.Count+1;tracks.Add(t);
            }
            if(current!=null&&!tracks.Contains(current))ResetPlayer();
            if(added!=null)Search.Clear();
            var pick=added==null?tracks.FirstOrDefault(t=>t.PathName==restore):
                tracks.FirstOrDefault(t=>newPaths.Any(p=>Under(t.PathName,p)));
            if(added!=null)selectedDir=added.Length==1?pick?.DirectoryName??addedRoots.FirstOrDefault():null;
            BuildFolders(selectedDir);
            if(added==null&&!initial){
                List.SelectedItems.Clear();
                foreach(var t in selection)if(List.Items.Contains(t))List.SelectedItems.Add(t);
            }
            if(rbEnabled)await ReadReferences();
            if(pick!=null&&(added!=null||initial))LoadTrack(pick,added!=null);
            else if(added!=null||initial||missing.Count>0||current==null)Status.Text=missing.Count>0?$"{missing.Count} carpeta(s) sin conexión · F5 para actualizar":"LISTO";
            Save(true);
            Watch();
            _=RestoreCache(tracks.ToArray());
        }catch(Exception ex){Status.Text="Biblioteca: "+ex.Message;}
        finally{busy=false;if(pending){pending=false;Schedule();}}
    }
}

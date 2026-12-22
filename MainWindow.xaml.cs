using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Win32;
using LibVLCSharp.Shared;
using Player=LibVLCSharp.Shared.MediaPlayer;
using Color=System.Windows.Media.Color;

namespace PlayBPM;

public partial class App:Application {}
record Settings(string[] Paths, double Volume, bool Night, string? Current,string? Theme=null,string[]? Roots=null,string? Directory=null,bool Recursive=false);
class Track(string path,int index):INotifyPropertyChanged
{
    public string PathName=>path;
    public string DirectoryName {get;}=Path.GetDirectoryName(path)!;
    public string Name=>Path.GetFileNameWithoutExtension(path);
    public string Ext=>Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    public bool Active;
    public string Number=>Active?"▶":index.ToString("00");
    public string Bpm=>Analysis?.Tempo??"—";
    public string Key=>Analysis?.Key??"—";
    public string Length=>Duration>0?MainWindow.Time(Duration):"—";
    public double Duration;
    public Result? Analysis;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh()=>PropertyChanged?.Invoke(this,new(null));
}
public partial class MainWindow:Window
{
    readonly List<Track> tracks=[];
    readonly LibVLC engine;
    readonly Player player;
    Media? media;
    Track? current;
    bool loop,night,stopped=true;
    int generation;
    CancellationTokenSource scan=new();
    CancellationTokenSource? batch;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    const string Extensions="mp3 wav wave flac aiff aif aifc m4a m4b m4p mp4 wma ogg oga opus aac ac3 dts alac ape wv mpc caf amr au snd tak dsf dff webm mka mkv mp2 mp1 mid mod it xm s3m tta spx mpa m4v mov";
    static readonly string storage=File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"))
        ?Path.Combine(AppContext.BaseDirectory,"data")
        :Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PlayBPM");
    static readonly string prefs=Path.Combine(storage,"settings.json");
    public MainWindow()
    {
        InitializeComponent();
        Core.Initialize();
        engine=new LibVLC("--no-video","--no-osd","--no-metadata-network-access");
        player=new Player(engine);
        player.EndReached+=(_,_)=>{
            var id=generation;
            Dispatcher.InvokeAsync(()=>{if(id==generation&&!stopped)Step(loop?0:1,true);});
        };
        player.EncounteredError+=(_,_)=>Dispatcher.InvokeAsync(()=>{stopped=true;Status.Text="No se pudo reproducir. Verificá el archivo y el formato.";});
        Directory.CreateDirectory(storage);
        List.ItemsSource=tracks;
        List.Items.Filter=o=>Matches((Track)o);
        timer.Tick+=(_,_)=>UpdateClock();
        timer.Start();
        Loaded+=async(_,_)=>{
            Settings? saved=null;
            try{saved=JsonSerializer.Deserialize<Settings>(File.ReadAllText(prefs));}catch{}
            Volume.Value=saved?.Volume??75;
            VolumeChange(null,null);
            night=saved?.Night==true;
            theme=saved?.Theme is "Matrix" or "Classic"?saved.Theme:"Orange";
            ApplyTheme();
            var args=Environment.GetCommandLineArgs().Skip(1).ToArray();
            if(args.Length==0){
                includeChildren=saved?.Recursive==true;
                selectedDir=saved?.Directory;
                if(saved?.Roots!=null)roots.UnionWith(saved.Roots);
            }
            await Add(args.Length>0?args:saved?.Paths??[],args.Length>0,saved?.Current);
        };
        Closing+=(_,_)=>{
            timer.Stop();scan.Cancel();batch?.Cancel();generation++;
            try{File.WriteAllText(prefs,JsonSerializer.Serialize(new Settings(tracks.Select(t=>t.PathName).ToArray(),Volume.Value,night,current?.PathName,theme,roots.ToArray(),selectedDir,includeChildren)));}catch{}
            player.Stop();player.Dispose();media?.Dispose();engine.Dispose();
        };
    }
    static IEnumerable<string> Expand(string[] paths)
    {
        var valid=Extensions.Split(' ').ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var p in paths){
            if(File.Exists(p)){yield return p;continue;}
            if(!Directory.Exists(p))continue;
            var opts=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System};
            foreach(var file in Directory.EnumerateFiles(p,"*",opts).Where(f=>valid.Contains(Path.GetExtension(f).TrimStart('.'))).Order(StringComparer.CurrentCultureIgnoreCase))yield return file;
        }
    }
    async Task Add(string[] paths,bool start=true,string? restore=null)
    {
        if(paths.Length>0)Status.Text="Leyendo archivos…";
        string[] files;
        try{files=await Task.Run(()=>Expand(paths).ToArray());}
        catch{Status.Text="No se pudo leer la carpeta.";return;}
        Search.Clear();
        var known=tracks.ToDictionary(t=>t.PathName,StringComparer.OrdinalIgnoreCase);
        int firstNew=tracks.Count;
        foreach(var path in files)if(!known.ContainsKey(path)){
            var t=new Track(path,tracks.Count+1);
            tracks.Add(t);known[path]=t;
        }
        if(files.Length==0){BuildFolders(null);Status.Text=paths.Length==0?"LISTO":"No se encontraron archivos de audio.";return;}
        var pick=known[files[0]];
        if(!start&&restore!=null&&known.TryGetValue(restore,out var old))pick=old;
        if(start){
            foreach(var path in paths)if(Directory.Exists(path))roots.Add(Path.TrimEndingDirectorySeparator(path));
        }else if(roots.Count==0){
            InferRoots();
            selectedDir=pick.DirectoryName;
        }
        BuildFolders(start?(paths.Length>1?null:pick.DirectoryName):selectedDir);
        LoadTrack(pick,start);
        _=RestoreCache(tracks.Skip(firstNew).Where(x=>x!=pick).ToArray());
    }
    static string CachePath(string path)
    {
        var fi=new FileInfo(path);
        var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")));
        return Path.Combine(storage,id+".json");
    }
    async Task RestoreCache(Track[] added)
    {
        var results=await Task.Run(()=>{
            var rows=new List<(Track,Result)>();
            foreach(var t in added){
                try{
                    var file=CachePath(t.PathName);
                    if(File.Exists(file)&&JsonSerializer.Deserialize<Result>(File.ReadAllText(file)) is Result r)rows.Add((t,r));
                }catch{}
            }
            return rows;
        });
        foreach(var (t,r) in results)if(t!=current){
            t.Analysis=r;t.Duration=r.Seconds;t.Refresh();
        }
    }
    async void AnalyzeList(object sender,RoutedEventArgs e)
    {
        if(batch!=null){batch.Cancel();return;}
        batch=new();
        var ct=batch.Token;
        var queue=List.Items.Cast<Track>().ToArray();
        int n=0;
        try{
            foreach(var t in queue){
                ct.ThrowIfCancellationRequested();
                Batch.Content=$"Cancelar {++n}/{queue.Length}";
                if(t==current||t.Analysis!=null)continue;
                try{
                    var cache=CachePath(t.PathName);
                    Result? r=null;
                    if(File.Exists(cache)){
                        try{r=JsonSerializer.Deserialize<Result>(await File.ReadAllTextAsync(cache,ct));}catch(JsonException){}
                    }
                    if(r==null){
                        var info=await Scan.Probe(t.PathName,ct);
                        r=(await Scan.Analyze(t.PathName,info.Seconds,ct)) with {Seconds=info.Seconds};
                        ct.ThrowIfCancellationRequested();
                        if(t!=current&&!File.Exists(cache))File.WriteAllText(cache,JsonSerializer.Serialize(r));
                    }
                    if(t!=current){t.Analysis=r;t.Duration=r.Seconds;t.Refresh();}
                }catch(OperationCanceledException){break;}
                catch{continue;}
            }
        }catch(OperationCanceledException){}
        finally{batch.Dispose();batch=null;Batch.Content="Analizar lista";}
    }
    void LoadTrack(Track t,bool play=true)
    {
        scan.Cancel();scan.Dispose();scan=new();
        generation++;
        player.Stop();media?.Dispose();media=null;
        if(current!=null){current.Active=false;current.Refresh();}
        current=t;t.Active=true;t.Refresh();
        if(List.Items.Contains(t)){List.SelectedItem=t;List.ScrollIntoView(t);}
        TitleLine.Text=t.Name;TitleLine.ToolTip=t.Name;Format.Text=t.Ext;Quality.Text="";
        Tempo.Text=Tone.Text="…";Cover.Source=null;
        Status.Text="Analizando BPM y tonalidad…";
        stopped=true;ResizeWave(null,null);UpdateClock();
        if(play)Start();
        _=Inspect(t,scan.Token);
    }
    async Task Inspect(Track t,CancellationToken ct)
    {
        try{
            var cache=CachePath(t.PathName);
            var info=await Scan.Probe(t.PathName,ct);
            ct.ThrowIfCancellationRequested();
            t.Duration=info.Seconds;t.Refresh();Quality.Text=info.Quality;
            _=ShowArt(t,info.Cover,ct);
            Result? result=null;
            try{if(File.Exists(cache))result=JsonSerializer.Deserialize<Result>(await File.ReadAllTextAsync(cache,ct));}catch(IOException){}catch(JsonException){}
            result??=await Scan.Analyze(t.PathName,t.Duration,ct);
            ct.ThrowIfCancellationRequested();
            t.Analysis=result with {Seconds=t.Duration};t.Refresh();
            Tempo.Text=t.Bpm;Tone.Text=t.Key;
            Status.Text="Análisis local  /  BPM y tonalidad estimados  ·  Camelot";
            if(result.Peaks.Length==0&&t.Duration<=7200){
                var peaks=await Scan.Wave(t.PathName,t.Duration,ct);
                ct.ThrowIfCancellationRequested();
                t.Analysis=t.Analysis with {Peaks=peaks};
            }
            ResizeWave(null,null);
            if(result.Peaks.Length==0||result.Seconds==0)try{File.WriteAllText(cache,JsonSerializer.Serialize(t.Analysis));}catch(IOException){}
        }catch(OperationCanceledException){}
        catch{if(!ct.IsCancellationRequested){Tempo.Text=Tone.Text="—";Status.Text="Análisis no disponible. Comprobá el archivo y FFmpeg.";}}
    }
    async Task ShowArt(Track t,bool embedded,CancellationToken ct)
    {
        try{
            byte[]? data=null;
            if(embedded)data=await Scan.Art(t.PathName,ct);
            if(data==null||data.Length==0){
                var dir=Path.GetDirectoryName(t.PathName)!;
                var f=new[]{"cover.jpg","folder.jpg","cover.png","front.jpg"}.Select(x=>Path.Combine(dir,x)).FirstOrDefault(File.Exists);
                if(f==null)return;
                data=await File.ReadAllBytesAsync(f,ct);
            }
            ct.ThrowIfCancellationRequested();
            using var s=new MemoryStream(data);
            var b=new BitmapImage();b.BeginInit();b.StreamSource=s;b.CacheOption=BitmapCacheOption.OnLoad;b.DecodePixelWidth=340;b.EndInit();Cover.Source=b;
        }catch{}
    }
    void Start()
    {
        if(current==null)return;
        media??=new Media(engine,current.PathName,FromType.FromPath);
        stopped=!player.Play(media);
        player.Volume=(int)Volume.Value;
    }
    void Toggle(object? sender,RoutedEventArgs? e)
    {
        if(current==null){Files(null,null);return;}
        if(stopped)Start();else player.SetPause(player.IsPlaying);
    }
    void Stop(object? s,RoutedEventArgs? e){generation++;stopped=true;player.Stop();UpdateClock();}
    void Step(int delta,bool automatic=false)
    {
        if(current==null)return;
        if(delta==0){LoadTrack(current);return;}
        var visible=List.Items;
        int pos=visible.IndexOf(current);
        if(visible.Count==0||automatic&&(pos<0||pos+delta>=visible.Count)){Stop(null,null);return;}
        int i=pos<0?(delta>0?0:visible.Count-1):(pos+delta+visible.Count)%visible.Count;
        LoadTrack((Track)visible[i]);
    }
    void Next(object s,RoutedEventArgs e)=>Step(1);
    void Previous(object s,RoutedEventArgs e)=>Step(-1);
    void Repeat(object s,RoutedEventArgs e){loop=!loop;Loop.SetResourceReference(ForegroundProperty,loop?"Mint":"Ink");}
    void SeekClick(object s,MouseButtonEventArgs e)
    {
        if(!stopped&&player.IsSeekable)player.Position=(float)(e.GetPosition(Seek).X/Seek.ActualWidth);
    }
    public static string Time(double sec)=>$"{(int)sec/60:00}:{(int)sec%60:00}";
    void UpdateClock()
    {
        double sec=stopped?0:Math.Max(0,player.Time/1000.0);
        Clock.Text=Time(sec);Total.Text=" / "+Time(current?.Duration>0?current.Duration:Math.Max(0,player.Length/1000.0));
        PlayButton.Content=player.IsPlaying?"\uE769":"\uE768";
        double x=stopped?0:Math.Max(0,player.Position*Seek.ActualWidth);
        Played.Clip=new RectangleGeometry(new Rect(0,0,x,Seek.ActualHeight));
        CursorLine.Margin=new Thickness(x,0,0,0);
    }
    void ResizeWave(object? s,SizeChangedEventArgs? e)
    {
        var peaks=current?.Analysis?.Peaks;
        double mid=Seek.ActualHeight/2;
        var g=new StreamGeometry();
        using(var ctx=g.Open()){
            for(double x=2;x<Seek.ActualWidth;x+=3){
                var h=peaks is {Length:>0}?Math.Max(1,mid*peaks[(int)(x/Seek.ActualWidth*peaks.Length)]/255):1;
                ctx.BeginFigure(new Point(x,mid-h),false,false);ctx.LineTo(new Point(x,mid+h),true,false);
            }
        }
        g.Freeze();Wave.Data=Played.Data=g;
    }
    void VolumeChange(object? s,RoutedPropertyChangedEventArgs<double>? e)
    {
        if(player==null)return;
        player.Volume=(int)Volume.Value;Vol.Text=$"{(int)Volume.Value}%";
    }
    async void Files(object? s,RoutedEventArgs? e)
    {
        var dialog=new OpenFileDialog{Multiselect=true,Filter="Audio|*."+Extensions.Replace(" ",";*.")+"|Todos los archivos|*.*"};
        if(dialog.ShowDialog()==true)await Add(dialog.FileNames);
    }
    async void Folder(object s,RoutedEventArgs e)
    {
        var dialog=new OpenFolderDialog{Multiselect=true,Title="Elegí tus carpetas de música"};
        if(dialog.ShowDialog()==true)await Add(dialog.FolderNames);
    }
    async void Dropped(object s,DragEventArgs e){if(e.Data.GetData(DataFormats.FileDrop) is string[] paths)await Add(paths);}
    void Filter(object? s,System.Windows.Controls.TextChangedEventArgs? e)
    {
        if(List==null)return;
        System.Windows.Data.CollectionViewSource.GetDefaultView(tracks).Refresh();
        Hint.Visibility=Search.Text.Length==0?Visibility.Visible:Visibility.Hidden;
        Count.Text=List.Items.Count==1?"1 PISTA":$"{List.Items.Count} PISTAS";Empty.Visibility=List.Items.Count==0?Visibility.Visible:Visibility.Hidden;
        Empty.Text=tracks.Count==0?"Soltá archivos o carpetas acá":selectedDir!=null&&!includeChildren&&Search.Text.Length==0?"Elegí una subcarpeta o activá [Subcarpetas]":"Sin resultados";
    }
    void Pick(object? s,MouseButtonEventArgs? e)
    {
        if(e!=null&&System.Windows.Controls.ItemsControl.ContainerFromElement(List,(DependencyObject)e.OriginalSource)==null)return;
        if(List.SelectedItem is Track t)LoadTrack(t);
    }
    void Clear(object s,RoutedEventArgs e)
    {
        Stop(null,null);scan.Cancel();batch?.Cancel();tracks.Clear();current=null;Search.Clear();Filter(null,null);
        roots.Clear();BuildFolders(null);
        TitleLine.Text="Arrastrá música o abrí una carpeta";TitleLine.ToolTip=null;Quality.Text=Format.Text="";
        Tempo.Text=Tone.Text="—";Cover.Source=null;Status.Text="LISTO";ResizeWave(null,null);
    }
    void Keys(object s,KeyEventArgs e)
    {
        if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){Search.Focus();Search.SelectAll();e.Handled=true;return;}
        if(e.Key==Key.Escape){Search.Clear();List.Focus();return;}
        if(Folders.IsKeyboardFocusWithin&&e.Key!=Key.Space&&Keyboard.Modifiers==ModifierKeys.None){
            if(e.Key==Key.Enter&&List.Items.Count>0){List.SelectedIndex=0;List.Focus();e.Handled=true;}
            return;
        }
        if(e.Key==Key.Enter){if(Search.IsKeyboardFocused&&List.Items.Count>0)List.SelectedIndex=0;Pick(null,null);List.Focus();e.Handled=true;return;}
        if(Search.IsKeyboardFocused)return;
        switch(e.Key){
            case Key.Space:Toggle(null,null);break;
            case Key.Right:case Key.Left:
                int d=e.Key==Key.Right?1:-1;
                if(Keyboard.Modifiers==ModifierKeys.Control)Step(d);
                else if(!stopped&&player.IsSeekable)player.Time=Math.Max(0,player.Time+d*5000);
                break;
            default:return;
        }
        e.Handled=true;
    }
    void NightClick(object? s,RoutedEventArgs? e)
    {
        night=!night;
        ApplyTheme();
    }
    void Minimize(object s,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void Maximize(object s,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    void Exit(object s,RoutedEventArgs e)=>Close();
}

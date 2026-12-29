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
record Settings(string[] Paths, double Volume, bool Night, string? Current,string? Theme=null,string[]? Roots=null,string? Directory=null,bool Recursive=false,bool Rekordbox=false,string? Xml=null,bool MatchNames=false);
class Track(string path,int index):INotifyPropertyChanged
{
    public string PathName=>path;
    public string DirectoryName {get;}=Path.GetDirectoryName(path)!;
    public string Name=>Path.GetFileNameWithoutExtension(path);
    public string Ext=>Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    public bool Active;
    public int Index=index;
    public string Number=>Active?"▶":Index.ToString("00");
    public Reference? Rb;
    public string Bpm=>Rb?.Bpm??Analysis?.Tempo??"—";
    public string Key=>Rb?.Key??Analysis?.Key??"—";
    public string Details=>PathName+(Rb==null?"":"\n"+Rb.Description)+(Analysis?.Report is {} r?"\n"+r.Summary+"\n"+r.Detail:"");
    public string Band=>Analysis?.Report switch {
        {Warning:true}=>"Revisar",
        {Cutoff:not null}=>"Corte",
        {Label:"Banda amplia"}=>"Amplia",
        {Label:"Banda limitada"}=>"Limitada",
        {Label:"Banda variable"}=>"Variable",
        {Label:"Sin corte claro"}=>"Sin corte",
        null=>"—",_=>"Incierta"
    };
    public bool Suspect=>Analysis?.Report?.Warning==true;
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
            theme=saved?.Theme??"Orange";
            ApplyTheme();
            includeChildren=saved?.Recursive==true;
            selectedDir=saved?.Directory;
            rbEnabled=saved?.Rekordbox==true;xmlPath=saved?.Xml;looseNames=saved?.MatchNames==true;
            await InitializeLibrary(saved);
        };
        Closing+=(_,e)=>{
            if(busy){e.Cancel=true;Status.Text="Esperá a que termine la operación de archivos.";return;}
            timer.Stop();scan.Cancel();batch?.Cancel();generation++;
            closing=true;debounce.Stop();foreach(var w in watchers)w.Dispose();
            Save();
            player.Stop();player.Dispose();media?.Dispose();engine.Dispose();
        };
    }
    async Task Add(string[] paths)
    {
        if(busy||!ready){Status.Text="Actualizando carpetas. Intentá de nuevo en unos segundos.";return;}
        Status.Text="Leyendo archivos…";
        foreach(var path in paths){
            excluded.RemoveWhere(p=>Under(p,path));
            hiddenDirs.RemoveWhere(p=>Under(p,path));
        }
        await Reload(added:paths);
    }
    static string CachePath(string path)
    {
        var fi=new FileInfo(path);
        var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")));
        return Path.Combine(storage,id+".json");
    }
    async Task RestoreCache(Track[] added)
    {
        int id=revision;
        List<(Track,Result?)> results;
        try{
            results=await Task.Run(()=>library.Cached(added,CachePath)
                .TakeWhile(_=>id==revision&&!closing).ToList());
        }catch(Exception ex){Status.Text="Error al leer la caché: "+ex.Message;return;}
        if(id!=revision||closing)return;
        foreach(var (t,r) in results)if(t!=current){
            t.Analysis=r;t.Duration=r?.Seconds??0;t.Refresh();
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
                if(t==current||t.Analysis?.Report!=null)continue;
                try{
                    var cache=CachePath(t.PathName);
                    Result? r=library.Get(cache);
                    if(r?.Report==null){
                        var info=await Scan.Probe(t.PathName,ct);
                        r??=await Scan.Analyze(t.PathName,info.Seconds,ct);
                        r=r with {Seconds=info.Seconds,Report=await Scan.CheckQuality(t.PathName,info,ct)};
                        ct.ThrowIfCancellationRequested();
                        if(t!=current)library.Put(cache,r);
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
        if(managing)return;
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
    async Task Inspect(Track t,CancellationToken ct,bool force=false)
    {
        Bandwidth.Text="Analizando espectro…";Bandwidth.ToolTip=null;
        Bandwidth.SetResourceReference(ForegroundProperty,"Muted");
        try{
            var cache=CachePath(t.PathName);
            var info=await Scan.Probe(t.PathName,ct);
            ct.ThrowIfCancellationRequested();
            t.Duration=info.Seconds;t.Refresh();Quality.Text=info.Quality;
            _=ShowArt(t,info.Cover,ct);
            Result? result=force?null:library.Get(cache);
            if(!force&&t.Rb is {Bpm:not null,Key:not null})ShowValues(t);
            result??=await Scan.Analyze(t.PathName,t.Duration,ct);
            ct.ThrowIfCancellationRequested();
            t.Analysis=result with {Seconds=t.Duration};t.Refresh();
            ShowValues(t);
            ResizeWave(null,null);
            if(result.Report==null)library.Put(cache,t.Analysis);
            bool needWave=result.Peaks.Length==0&&t.Duration<=7200;
            var report=result.Report??await Scan.CheckQuality(t.PathName,info,ct);
            ct.ThrowIfCancellationRequested();
            t.Analysis=t.Analysis with {Report=report};
            t.Refresh();
            Bandwidth.Text=report?.Summary??"Espectro no disponible";
            Bandwidth.ToolTip=report?.Detail;
            Bandwidth.SetResourceReference(ForegroundProperty,report?.Warning==true?"Gold":report?.Label=="Banda amplia"?"Mint":"Muted");
            if(needWave){
                var peaks=await Scan.Wave(t.PathName,t.Duration,ct);
                ct.ThrowIfCancellationRequested();
                t.Analysis=t.Analysis with {Peaks=peaks};
            }
            ResizeWave(null,null);
            if(result.Report==null||needWave)library.Put(cache,t.Analysis);
        }catch(OperationCanceledException){
            if(current==t&&!scan.IsCancellationRequested&&force)Bandwidth.Text="Análisis cancelado";
        }
        catch{if(!ct.IsCancellationRequested){Bandwidth.Text="Espectro no disponible";Status.Text="Análisis incompleto. Comprobá el archivo y FFmpeg.";}}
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
        if(current==null){
            if(List.SelectedItem is Track chosen)LoadTrack(chosen);
            else if(List.Items.Count>0)LoadTrack((Track)List.Items[0]);
            else Files(null,null);
            return;
        }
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
    int wheelDelta;
    void VolumeWheel(object sender,MouseWheelEventArgs e)
    {
        wheelDelta+=e.Delta;
        int steps=wheelDelta/Mouse.MouseWheelDeltaForOneLine;
        wheelDelta%=Mouse.MouseWheelDeltaForOneLine;
        if(steps!=0)Volume.Value=Math.Clamp(Math.Round(Volume.Value)+steps*2,Volume.Minimum,Volume.Maximum);
        e.Handled=true;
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
    void ResetPlayer()
    {
        Stop(null,null);scan.Cancel();media?.Dispose();media=null;
        if(current!=null){current.Active=false;current.Refresh();}
        current=null;
        TitleLine.Text="Arrastrá música o abrí una carpeta";TitleLine.ToolTip=null;Quality.Text=Format.Text="";
        Bandwidth.Text="";Bandwidth.ToolTip=null;
        Tempo.Text=Tone.Text="—";Cover.Source=null;Status.Text="LISTO";ResizeWave(null,null);UpdateClock();
    }
    void Clear(object s,RoutedEventArgs e)
    {
        if(busy||!Confirm("¿Quitar todas las carpetas y pistas de PlayBPM? Se conservan los archivos y sus análisis."))return;
        ResetPlayer();batch?.Cancel();revision++;tracks.Clear();Search.Clear();
        roots.Clear();singles.Clear();offline.Clear();excluded.Clear();hiddenDirs.Clear();folders.Clear();
        BuildFolders(null);Watch();Save(true);
    }
    void Keys(object s,KeyEventArgs e)
    {
        if(Preferences.IsOpen){if(e.Key==Key.Escape)Preferences.IsOpen=false;return;}
        if(e.Key==Key.F5){RefreshLibrary(null,null);e.Handled=true;return;}
        if(List.IsKeyboardFocusWithin&&e.Key is Key.Delete or Key.F2){Operate(e.Key==Key.Delete?"trash":"rename");e.Handled=true;return;}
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
        Save();
    }
    void Minimize(object s,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void Maximize(object s,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    void Exit(object s,RoutedEventArgs e)=>Close();
}

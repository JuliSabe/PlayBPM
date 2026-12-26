using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Xml;
using Microsoft.Win32;

namespace PlayBPM;

record Reference(string? Bpm,string? Key,string Source,bool ByName=false)
{
    public string Description=>"Rekordbox · "+Source;
}
record ReferenceReport(Dictionary<string,Reference> Matches,string Summary,string Counts,string Warning);
static class Rekordbox
{
    static string? Tempo(double n)=>n is >=20 and <=500?n.ToString("0.##",CultureInfo.CurrentCulture):null;
    static string? Tone(string? key)
    {
        if(string.IsNullOrWhiteSpace(key))return null;
        key=key.Trim().Replace("♯","#").Replace("♭","b");
        string[] names=["C","C#","D","Eb","E","F","F#","G","Ab","A","Bb","B"];
        string[] aliases=["C","Db","D","D#","E","F","Gb","G","G#","A","A#","B"];
        for(int i=0;i<12;i++)foreach(bool minor in new[]{false,true}){
            var suffix=minor?"m":"";
            var wheel=((i*7+(minor?4:7))%12+1).ToString()+(minor?"A":"B");
            if(key==names[i]+suffix||key==aliases[i]+suffix||key==wheel)return names[i]+suffix+" · "+wheel;
        }
        return key;
    }
    static (string,string)? Grid(string file)
    {
        if(new FileInfo(file).Length>16_000_000)return null;
        var b=File.ReadAllBytes(file);
        int Int(int pos)=>BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(pos,4));
        if(b.Length<28||!b.AsSpan(0,4).SequenceEqual("PMAI"u8))return null;
        string? path=null,bpm=null;
        for(int i=Int(4);i>=12&&i<=b.Length-12;){
            int size=Int(i+8);
            if(size<12||size>b.Length-i)break;
            string name=Encoding.ASCII.GetString(b,i,4);
            if(name=="PPTH"&&size>=16&&Int(i+12)>0&&Int(i+12)<=size-16)
                path=Encoding.BigEndianUnicode.GetString(b,i+16,Int(i+12)).TrimEnd('\0').Replace('/','\\');
            if(name=="PQTZ"&&size>=32){
                var counts=new Dictionary<int,int>();
                int n=Math.Min(Int(i+20),(size-24)/8);
                for(int k=0;k<n;k++){
                    int v=BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i+26+8*k,2));
                    if(v>0)counts[v]=counts.GetValueOrDefault(v)+1;
                }
                if(counts.Count>0)bpm=Tempo(counts.MaxBy(k=>k.Value).Key/100.0);
            }
            i+=size;
        }
        return string.IsNullOrEmpty(path)||bpm==null?null:(path,bpm);
    }
    public static ReferenceReport Read(string[] paths,string? xml,bool names)
    {
        var matches=new Dictionary<string,Reference>(StringComparer.OrdinalIgnoreCase);
        var targets=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
        int issues=0,withoutPath=0;
        string warning="";
        if(xml!=null)try{
            using var input=File.OpenRead(xml);
            using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null});
            if(reader.MoveToContent()!=XmlNodeType.Element||reader.LocalName!="DJ_PLAYLISTS")
                throw new XmlException();
            while(reader.Read()){
                if(reader.NodeType!=XmlNodeType.Element||reader.LocalName!="TRACK"||
                    !Uri.TryCreate(reader["Location"],UriKind.Absolute,out var uri)||!uri.IsFile)continue;
                string path=uri.LocalPath;
                if(uri.IsLoopback&&uri.AbsolutePath.Length>3&&uri.AbsolutePath[2]==':')
                    path=Uri.UnescapeDataString(uri.AbsolutePath[1..]).Replace('/','\\');
                if(!targets.Contains(path))continue;
                double.TryParse(reader["AverageBpm"],NumberStyles.Float,CultureInfo.InvariantCulture,out var n);
                var bpm=Tempo(n);var key=Tone(reader["Tonality"]);
                if(bpm!=null||key!=null)matches[path]=new(bpm,key,"XML");
            }
            if(matches.Count==0&&paths.Length>0)warning="El XML no aportó datos. Revisá que las rutas de las pistas sigan siendo las mismas.";
        }catch(Exception ex){
            matches.Clear();
            warning=ex is XmlException?"El archivo no es un XML de colección válido. Volvé a exportarlo desde Rekordbox.":"No se pudo abrir el XML. Elegí el archivo nuevamente.";
        }
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Pioneer","rekordbox","share","PIONEER","USBANLZ");
        var loose=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        try{
            if(Directory.Exists(folder))foreach(var f in Directory.EnumerateFiles(folder,"ANLZ*.DAT",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint})){
                try{
                    if(Grid(f) is not (string path,string bpm))continue;
                    if(targets.Contains(path)){
                        if(matches.GetValueOrDefault(path)?.Bpm==null)
                            matches[path]=new(bpm,matches.GetValueOrDefault(path)?.Key,"BPM por ruta");
                    }else if(path.StartsWith("?\\")){
                        withoutPath++;
                        if(!names)continue;
                        var key=Path.GetFileName(path);
                        if(!loose.TryAdd(key,bpm))loose[key]=null;
                    }
                }catch(IOException){issues++;}catch(UnauthorizedAccessException){issues++;}
            }
        }catch(Exception){issues++;}
        if(names)foreach(var group in paths.GroupBy(p=>Path.GetFileName(p),StringComparer.OrdinalIgnoreCase)){
            if(group.Count()!=1||loose.GetValueOrDefault(group.Key) is not string bpm)continue;
            string path=group.First();
            if(matches.GetValueOrDefault(path)?.Bpm==null)
                matches[path]=new(bpm,matches.GetValueOrDefault(path)?.Key,"BPM por nombre",true);
        }
        int byName=matches.Values.Count(r=>r.ByName);
        string summary=paths.Length==0?"Agregá música para buscar coincidencias.":$"Datos de Rekordbox: {matches.Count} de {paths.Length} pistas";
        string counts=paths.Length==0?"":$"Con BPM: {matches.Values.Count(r=>r.Bpm!=null)}  ·  Con tonalidad: {matches.Values.Count(r=>r.Key!=null)}";
        if(names&&byName>0)counts+=$"\nBPM identificados por nombre: {byName}";
        if(!names&&withoutPath>0&&paths.Length>0)counts+=$"\nAnálisis locales sin ruta: {withoutPath}";
        if(issues>0)warning+=$" No se pudieron leer algunos análisis locales ({issues}).";
        return new(matches,summary,counts,warning.Trim());
    }
}

public partial class MainWindow
{
    bool rbEnabled,looseNames;
    string? xmlPath;
    int rbRequest;
    void ShowValues(Track t)
    {
        Tempo.Text=t.Bpm;Tone.Text=t.Key;
        Status.Text=t.Rb is not Reference r?"Análisis local  /  BPM y tonalidad estimados  ·  Camelot":
            "BPM: "+(r.Bpm==null?"PlayBPM":"Rekordbox ("+r.Source.Replace("BPM ","")+")")+
            "  ·  Tonalidad: "+(r.Key==null?"PlayBPM":"Rekordbox (XML)");
    }
    void UpdateRbUi()
    {
        RbSwitch.Content=rbEnabled?"[x] Usar datos de Rekordbox":"[ ] Usar datos de Rekordbox";
        RbPanel.Visibility=rbEnabled?Visibility.Visible:Visibility.Collapsed;
        RbXml.Content=xmlPath==null?"Elegir XML de colección…":"Cambiar XML…";
        RbRemove.Visibility=RbFile.Visibility=RbUpdate.Visibility=xmlPath==null?Visibility.Collapsed:Visibility.Visible;
        RbFile.Text=Path.GetFileName(xmlPath);
        RbFile.ToolTip=xmlPath;
        RbXml.ToolTip=xmlPath;
        RbNames.Content=(looseNames?"[x]":"[ ]")+" Buscar BPM por nombre de archivo";
    }
    async Task ReadReferences()
    {
        var request=++rbRequest;
        var paths=tracks.Select(t=>t.PathName).ToArray();
        if(rbEnabled)RbSummary.Text="Buscando coincidencias…";
        RbCounts.Text="";RbWarning.Visibility=Visibility.Collapsed;
        var result=rbEnabled?await Task.Run(()=>Rekordbox.Read(paths,xmlPath,looseNames)):default;
        if(closing||request!=rbRequest)return;
        RbSummary.Text=result?.Summary??"";
        RbCounts.Text=result?.Counts??"";
        RbCounts.Visibility=RbCounts.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        RbWarning.Text=result?.Warning??"";
        RbWarning.Visibility=RbWarning.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        foreach(var t in tracks){
            t.Rb=result?.Matches.GetValueOrDefault(t.PathName);t.Refresh();
        }
        if(current!=null){
            ShowValues(current);
            if(current.Analysis==null&&(current.Rb?.Bpm==null||current.Rb.Key==null)){
                scan.Cancel();scan.Dispose();scan=new();
                _=Inspect(current,scan.Token);
            }
        }
    }
    async void ToggleRb(object s,RoutedEventArgs e){
        rbEnabled=!rbEnabled;UpdateRbUi();Save();await ReadReferences();
    }
    async void ToggleNames(object s,RoutedEventArgs e){
        looseNames=!looseNames;UpdateRbUi();Save();await ReadReferences();
    }
    async void RemoveXml(object s,RoutedEventArgs e){
        xmlPath=null;UpdateRbUi();Save();await ReadReferences();
    }
    async void ChooseXml(object s,RoutedEventArgs e){
        var dialog=new OpenFileDialog{Filter="Colección de Rekordbox|*.xml"};
        Preferences.IsOpen=false;
        if(dialog.ShowDialog(this)==true){
            xmlPath=dialog.FileName;UpdateRbUi();Save();await ReadReferences();
        }
        Preferences.IsOpen=true;
    }
}

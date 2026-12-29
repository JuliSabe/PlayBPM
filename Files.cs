using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Interaction=Microsoft.VisualBasic.Interaction;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace PlayBPM;

public partial class MainWindow
{
    bool managing;
    bool Confirm(string question)=>MessageBox.Show(this,question,"PlayBPM",MessageBoxButton.YesNo,
        MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void Error(string text)=>MessageBox.Show(this,text,"PlayBPM",MessageBoxButton.OK,MessageBoxImage.Warning);
    static string? AskName(string title,string initial)
    {
        var name=Interaction.InputBox(title,"PlayBPM",initial).Trim();
        if(name=="")return null;
        if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name is "." or "..")
            throw new IOException("Nombre no válido.");
        return name;
    }
    void PlaySelected(object sender,RoutedEventArgs e)=>Pick(null,null);
    void Reveal(object sender,RoutedEventArgs e)
    {
        if(List.SelectedItem is Track t)
            try{Process.Start("explorer.exe",$"/select,\"{t.PathName}\"");}catch(Exception ex){Error(ex.Message);}
    }
    async void Rescan(object sender,RoutedEventArgs e)
    {
        if(batch!=null||busy)return;
        batch=new();
        var ct=batch.Token;
        Batch.Content="Cancelar";
        try{
            foreach(var t in List.SelectedItems.Cast<Track>().ToArray()){
                ct.ThrowIfCancellationRequested();
                if(t==current){
                    scan.Cancel();scan.Dispose();scan=new();
                    using var link=CancellationTokenSource.CreateLinkedTokenSource(ct,scan.Token);
                    await Inspect(t,link.Token,true);
                    continue;
                }
                var file=CachePath(t.PathName);
                var info=await Scan.Probe(t.PathName,ct);
                var result=await Scan.Analyze(t.PathName,info.Seconds,ct);
                ct.ThrowIfCancellationRequested();
                if(t==current)continue;
                t.Duration=info.Seconds;
                var report=await Scan.CheckQuality(t.PathName,info,ct);
                ct.ThrowIfCancellationRequested();
                if(t==current)continue;
                t.Analysis=result with {Seconds=info.Seconds,Peaks=t.Analysis?.Peaks??[],Report=report};
                library.Put(file,t.Analysis);
                t.Refresh();
            }
        }catch(OperationCanceledException){}catch(Exception ex){Error(ex.Message);}
        finally{batch.Dispose();batch=null;Batch.Content="Analizar lista";}
    }
    async void NewFolder(object s,RoutedEventArgs e)
    {
        if(busy||selectedDir==null){Error("Elegí una carpeta disponible.");return;}
        try{
            var name=AskName("Nombre de la nueva subcarpeta","");
            if(name==null)return;
            if(!Directory.Exists(selectedDir))throw new IOException("La carpeta no está disponible.");
            var path=Path.Combine(selectedDir,name);
            if(Directory.Exists(path))throw new IOException("Esa carpeta ya existe.");
            Directory.CreateDirectory(path);
            if(!roots.Any(r=>Under(path,r)))roots.Add(path);
            selectedDir=path;
            await Reload();
        }catch(Exception ex){Error(ex.Message);}
    }
    async void ForgetFolder(object s,RoutedEventArgs e)
    {
        if(busy||selectedDir is not string dir||!Confirm($"¿Quitar de PlayBPM esta carpeta y sus subcarpetas?\n{dir}\n\nLos archivos se conservan."))return;
        roots.RemoveWhere(r=>Under(r,dir));
        singles.RemoveWhere(p=>Under(p,dir));
        if(roots.Any(r=>Under(dir,r)))hiddenDirs.Add(dir);
        selectedDir=null;
        await Reload();
    }
    Point? dragAt;
    Track[]? dragSelection;
    void DragBegin(object sender,MouseButtonEventArgs e)
    {
        dragAt=null;dragSelection=null;
        if(e.ClickCount!=1||Keyboard.Modifiers!=ModifierKeys.None)return;
        if(ItemsControl.ContainerFromElement(List,(DependencyObject)e.OriginalSource) is not ListBoxItem row)return;
        dragAt=e.GetPosition(List);
        dragSelection=row.IsSelected?List.SelectedItems.Cast<Track>().ToArray():[(Track)row.DataContext];
    }
    void DragMoveTracks(object sender,MouseEventArgs e)
    {
        if(dragAt is not Point p||dragSelection==null||e.LeftButton!=MouseButtonState.Pressed)return;
        if((e.GetPosition(List)-p).Length<8)return;
        dragAt=null;
        var data=new DataObject("PlayBPM.Tracks",dragSelection);
        DragDrop.DoDragDrop(List,data,DragDropEffects.Move|DragDropEffects.Copy);
    }
    void FolderDrop(object sender,DragEventArgs e)
    {
        if(sender is not TreeViewItem {Tag:string dir}||e.Data.GetData("PlayBPM.Tracks") is not Track[] items)return;
        e.Handled=true;
        Operate(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?"copy":"move",dir,items);
    }
    void Manage(object sender,RoutedEventArgs e)=>Operate((string)((MenuItem)sender).Tag);
    async void Operate(string action,string? dir=null,Track[]? items=null)
    {
        items??=List.SelectedItems.Cast<Track>().ToArray();
        if(items.Length==0||busy)return;
        if(action=="rename"&&items.Length!=1){Error("Elegí una sola pista para renombrar.");return;}
        busy=managing=true;
        var errors=new List<string>();
        var changed=false;
        var resume=false;
        string? resumePath=null;
        try{
            string? newName=null;
            if(action is "copy" or "move"&&dir==null){
                var dialog=new OpenFolderDialog{Title="Carpeta de destino"};
                if(dialog.ShowDialog(this)!=true)return;
                dir=dialog.FolderName;
            }
            if(action=="rename"){
                newName=AskName("Nuevo nombre, sin extensión:",items[0].Name);
                if(newName==null)return;
                dir=items[0].DirectoryName;
            }
            if(dir!=null&&!Directory.Exists(dir))throw new IOException("El destino no está disponible.");
            var warning=action is "move" or "rename" or "trash"
                ?"\n\nSi usás Rekordbox, puede perder la ubicación de estas pistas.":"";
            var title=action switch{
                "trash"=>"¿Enviar a la papelera de Windows?",
                "move"=>"¿Mover a "+dir+"?",
                "copy"=>"¿Copiar a "+dir+"?",
                "rename"=>"¿Renombrar a "+newName+Path.GetExtension(items[0].PathName)+"?",
                _=>"¿Quitar de PlayBPM sin borrar del disco?"
            };
            if(!Confirm(title+"\n\n"+string.Join("\n",items.Take(4).Select(t=>t.PathName))+
                (items.Length>4?$"\n… y {items.Length-4} más":"")+warning))return;
            batch?.Cancel();
            foreach(var t in items){
                var source=t.PathName;
                try{
                    string? destination=null;
                    if(dir!=null){
                        destination=Path.Combine(dir,newName==null?Path.GetFileName(source):newName+Path.GetExtension(source));
                        if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("El destino ya existe.");
                    }
                    if(action=="trash"&&new DriveInfo(Path.GetPathRoot(source)!).DriveType!=DriveType.Fixed)
                        throw new IOException("Usá el Explorador para borrar de unidades externas o de red.");
                    if(t==current&&action!="copy"){
                        resume=player.IsPlaying;resumePath=source;
                        ResetPlayer();
                    }
                    if(action=="forget"){
                        singles.Remove(source);excluded.Add(source);changed=true;
                        if(resumePath==source)resumePath=null;
                        continue;
                    }
                    if(action=="trash"){
                        FileSystem.DeleteFile(source,UIOption.AllDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
                        if(File.Exists(source))continue;
                        singles.Remove(source);changed=true;
                        if(resumePath==source)resumePath=null;
                        continue;
                    }
                    if(destination==null)continue;
                    var oldCache=CachePath(source);
                    await Task.Run(()=>{
                        if(action=="copy")File.Copy(source,destination,false);
                        else File.Move(source,destination,false);
                    });
                    changed=true;
                    if(action!="copy"){
                        singles.Remove(source);
                        if(resumePath==source)resumePath=destination;
                    }
                    excluded.Remove(destination);
                    if(!roots.Any(r=>Under(destination,r))||hiddenDirs.Any(r=>Under(destination,r)))singles.Add(destination);
                    if(action!="copy")library.Moved(source,destination);
                    if(library.Get(oldCache) is Result r)library.Put(CachePath(destination),r);
                }catch(OperationCanceledException){break;}
                catch(Exception ex){errors.Add(t.Name+": "+ex.Message);}
            }
        }catch(Exception ex){errors.Add(ex.Message);}
        finally{
            busy=managing=false;
            if(changed)await Reload();
            if(resumePath!=null&&tracks.FirstOrDefault(t=>t.PathName==resumePath) is Track next)LoadTrack(next,resume);
            if(pending)Schedule();
            if(errors.Count>0)Error(string.Join("\n",errors.Take(5)));
        }
    }
}

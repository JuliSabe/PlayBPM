using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PlayBPM;

public partial class MainWindow
{
    string theme="Orange";
    void ThemeClick(object sender,RoutedEventArgs e)
    {
        theme=((Button)sender).Name;
        ApplyTheme();
    }
    void ApplyTheme()
    {
        string[] keys=["Shell","Panel","Screen","Metal","Line","Selected","Ink","Muted","Mint","Gold"];
        string[] colors=theme switch{
            "Matrix"=>["09150F","061009","020805","10231A","193827","14502C","CDFFDA","8FBEA0","39FF70","AEFF64"],
            "Orange"=>["181514","100E0D","090807","26201C","422F21","5A3015","FFEFDB","C2AE9F","FF882D","FFD071"],
            _=>["21272F","10151A","080E11","29313A","39434F","24504B","EBF1F4","A6B5BF","58FDC0","FFCB68"]
        };
        for(int i=0;i<keys.Length;i++){
            var c=(Color)ColorConverter.ConvertFromString("#"+colors[i]);
            double factor=night?(i<6?.59:.76):1;
            Resources[keys[i]]=new SolidColorBrush(Color.FromRgb((byte)(c.R*factor),(byte)(c.G*factor),(byte)(c.B*factor)));
        }
        foreach(var b in new[]{Classic,Orange,Matrix}){
            b.SetResourceReference(BackgroundProperty,b.Name==theme?"Mint":"Metal");
            b.SetResourceReference(ForegroundProperty,b.Name==theme?"Screen":"Muted");
        }
        Night.SetResourceReference(ForegroundProperty,night?"Mint":"Ink");
    }

    readonly HashSet<string> roots=new(StringComparer.OrdinalIgnoreCase);
    string? selectedDir;
    bool includeChildren,building;
    static bool Under(string path,string parent)=>
        path.Equals(parent,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(Path.EndsInDirectorySeparator(parent)?parent:parent+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    bool Matches(Track t)=>
        (selectedDir==null||t.DirectoryName.Equals(selectedDir,StringComparison.OrdinalIgnoreCase)||
        includeChildren&&Under(t.DirectoryName,selectedDir))&&
        t.Name.Contains(Search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase);

    // Older playlists only stored individual file paths.
    void InferRoots()
    {
        foreach(var drive in tracks.Select(t=>t.DirectoryName).Distinct(StringComparer.OrdinalIgnoreCase)
                  .GroupBy(d=>Path.GetPathRoot(d),StringComparer.OrdinalIgnoreCase)){
            var ancestor=drive.First();
            foreach(var dir in drive)
                while(!Under(dir,ancestor)&&Path.GetDirectoryName(ancestor) is string parent)ancestor=parent;
            roots.Add(ancestor);
        }
    }
    static TreeViewItem Node(string? path,int count)
    {
        var header=new DockPanel();
        var icon=new System.Windows.Shapes.Path{
            Data=Geometry.Parse(path==null?"M0,2H13 M0,6H13 M0,10H13":"M0,1H5L7,3H13V11H0Z M0,5H13"),
            StrokeThickness=1.1,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,7,0)};
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Mint");
        header.Children.Add(icon);
        var number=new TextBlock{Text=count.ToString(),FontSize=11,Margin=new Thickness(5,1,9,0)};
        number.SetResourceReference(ForegroundProperty,"Muted");
        DockPanel.SetDock(number,Dock.Right);header.Children.Add(number);
        var name=path==null?"Todas las pistas":Path.GetFileName(path);
        header.Children.Add(new TextBlock{Text=name.Length==0?path:name,TextTrimming=TextTrimming.CharacterEllipsis});
        var item=new TreeViewItem{Header=header,Tag=path,ToolTip=path??name};
        System.Windows.Automation.AutomationProperties.SetName(item,name.Length==0?path:name);
        return item;
    }
    void BuildFolders(string? select)
    {
        building=true;
        Folders.Items.Clear();
        var all=Node(null,tracks.Count);
        Folders.Items.Add(all);
        var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in tracks.GroupBy(t=>t.DirectoryName,StringComparer.OrdinalIgnoreCase)){
            var dir=group.Key;
            if(!roots.Any(root=>Under(dir,root)))roots.Add(dir);
            int n=group.Count();
            while(true){
                counts[dir]=counts.GetValueOrDefault(dir)+n;
                if(roots.Contains(dir)&&!roots.Any(root=>!root.Equals(dir,StringComparison.OrdinalIgnoreCase)&&Under(dir,root)))break;
                if(Path.GetDirectoryName(dir) is not string parent)break;
                dir=parent;
            }
        }
        var nodes=new Dictionary<string,TreeViewItem>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in counts.Keys)
            nodes[path]=Node(path,counts[path]);
        foreach(var (path,node) in nodes.OrderBy(k=>k.Key,StringComparer.CurrentCultureIgnoreCase)){
            if(Path.GetDirectoryName(path) is string parent&&nodes.TryGetValue(parent,out var parentNode))
                parentNode.Items.Add(node);
            else Folders.Items.Add(node);
            node.IsExpanded=roots.Contains(path)||select!=null&&Under(select,path);
        }
        var chosen=select!=null&&nodes.TryGetValue(select,out var match)?match:all;
        chosen.IsSelected=true;
        building=false;
        DisplayFolder(chosen.Tag as string);
        chosen.BringIntoView();
    }
    void SelectFolder(object s,RoutedPropertyChangedEventArgs<object> e)
    {
        if(!building&&e.NewValue is TreeViewItem node){
            node.IsExpanded=true;
            DisplayFolder(node.Tag as string);
        }
    }
    void IncludeChildren(object s,RoutedEventArgs e)
    {
        includeChildren=!includeChildren;
        DisplayFolder(selectedDir);
    }
    void DisplayFolder(string? dir)
    {
        selectedDir=dir;
        Location.Text=dir??"Todas las pistas";
        Recursive.IsEnabled=dir!=null;
        Recursive.Content=includeChildren||dir==null?"[x] Subcarpetas":"[ ] Subcarpetas";
        Recursive.SetResourceReference(ForegroundProperty,dir==null?"Muted":includeChildren?"Mint":"Ink");
        Filter(null,null);
        if(current!=null&&List.Items.Contains(current))List.SelectedItem=current;
        if(List.Items.Count>0)List.ScrollIntoView(List.Items[0]);
    }
}

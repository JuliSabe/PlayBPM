using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PlayBPM;

public partial class MainWindow
{
    string theme="Orange";
    void OpenOptions(object s,RoutedEventArgs e)=>Preferences.IsOpen=true;
    void CloseOptions(object s,RoutedEventArgs e)=>Preferences.IsOpen=false;
    void SwitchSettings(object sender,RoutedEventArgs e)
    {
        bool rb=sender==RbTab;
        Appearance.Visibility=rb?Visibility.Collapsed:Visibility.Visible;
        Integration.Visibility=rb?Visibility.Visible:Visibility.Collapsed;
        UpdateTabs();
    }
    void UpdateTabs(){
        foreach(var tab in new[]{LookTab,RbTab}){
            bool selected=(tab==RbTab)==(Integration.Visibility==Visibility.Visible);
            tab.SetResourceReference(BackgroundProperty,selected?"Selected":"Metal");
            tab.SetResourceReference(ForegroundProperty,selected?"Mint":"Muted");
        }
    }
    void ThemeClick(object sender,RoutedEventArgs e)
    {
        theme=((Button)sender).Name;
        ApplyTheme();
        Save();
    }
    void ApplyTheme()
    {
        string[] keys=["Shell","Panel","Screen","Metal","Line","Selected","Ink","Muted","Mint","Gold"];
        string[] colors=theme switch{
            "Ice"=>["101B28","091421","050D15","16283A","223F57","185270","DFF6FF","99BBD4","5CDAFF","9EAFFF"],
            "Plum"=>["1B1527","120C1C","0C0813","2B203C","44305F","563382","F4E8FF","C0A7DA","C395FF","FFA6CE"],
            "Ruby"=>["201215","140B0E","0E0507","32181D","50212B","6F2031","FFE8EA","DBA3AA","FF536E","FFAF71"],
            "Amber"=>["1B180F","131006","0B0903","292413","473819","594519","FFF4CD","CABC8C","FFCA38","FFE59A"],
            "Mono"=>["191A1C","111214","08090B","24262A","34363A","454950","F0F1F4","B0B5BF","FFFFFF","C1C8D5"],
            "Synth"=>["19112C","100A20","080517","281A42","3D2960","5C2872","F9EBFF","C6ACED","FF61D8","42F5FF"],
            "Matrix"=>["09150F","061009","020805","10231A","193827","14502C","CDFFDA","8FBEA0","39FF70","AEFF64"],
            "Orange"=>["181514","100E0D","090807","26201C","422F21","5A3015","FFEFDB","C2AE9F","FF882D","FFD071"],
            _=>["21272F","10151A","080E11","29313A","39434F","24504B","EBF1F4","A6B5BF","58FDC0","FFCB68"]
        };
        for(int i=0;i<keys.Length;i++){
            var c=(Color)ColorConverter.ConvertFromString("#"+colors[i]);
            double factor=night?(i<6?.59:.76):1;
            Resources[keys[i]]=new SolidColorBrush(Color.FromRgb((byte)(c.R*factor),(byte)(c.G*factor),(byte)(c.B*factor)));
        }
        foreach(Button b in Themes.Children){
            b.Margin=new Thickness(2);
            b.SetResourceReference(BackgroundProperty,b.Name==theme?"Mint":"Metal");
            b.SetResourceReference(ForegroundProperty,b.Name==theme?"Screen":"Muted");
        }
        Night.SetResourceReference(ForegroundProperty,night?"Mint":"Ink");
        Night.Content=night?"[x] Modo nocturno":"[ ] Modo nocturno";
        UpdateTabs();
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
        item.MouseRightButtonDown+=(_,e)=>{item.IsSelected=true;item.Focus();e.Handled=true;};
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
        foreach(var dir in folders.Concat(roots))counts[dir]=0;
        foreach(var group in tracks.GroupBy(t=>t.DirectoryName,StringComparer.OrdinalIgnoreCase)){
            var dir=group.Key;
            int n=group.Count();
            if(!roots.Any(root=>Under(dir,root))){counts[dir]=n;continue;}
            while(true){
                counts[dir]=counts.GetValueOrDefault(dir)+n;
                if(roots.Contains(dir)&&!roots.Any(root=>!root.Equals(dir,StringComparison.OrdinalIgnoreCase)&&Under(dir,root)))break;
                if(Path.GetDirectoryName(dir) is not string parent)break;
                dir=parent;
            }
        }
        var nodes=new Dictionary<string,TreeViewItem>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in counts.Keys){
            var node=nodes[path]=Node(path,counts[path]);
            if(offline.Contains(path))node.Opacity=.5;
            node.AllowDrop=true;
            node.Drop+=FolderDrop;
        }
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
            Save();
        }
    }
    void IncludeChildren(object s,RoutedEventArgs e)
    {
        includeChildren=!includeChildren;
        DisplayFolder(selectedDir);
        Save();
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

using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.Json;

class WheelTest
{
    [STAThread]
    static void Main()
    {
        var dir=AppContext.BaseDirectory;
        File.WriteAllText(Path.Combine(dir,"portable.flag"),"");
        var app=new Application();
        var window=new PlayBPM.MainWindow();
        var slider=(Slider)window.FindName("Volume");
        var label=(TextBlock)window.FindName("Vol");
        void Wheel(int delta,int expected,bool over=true){
            var args=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){
                RoutedEvent=Mouse.PreviewMouseWheelEvent
            };
            (over?(UIElement)slider:label).RaiseEvent(args);
            Console.WriteLine($"{delta} sobre {(over?"barra":"texto")}: {label.Text}");
            if(slider.Value!=expected||label.Text!=expected+"%"||args.Handled!=over)
                throw new Exception("Volumen incorrecto");
        }
        window.Loaded+=async (_,_)=>{
            await System.Threading.Tasks.Task.Delay(500);
            slider.Value=75;
            Wheel(120,77);Wheel(-120,75);Wheel(2400,100);Wheel(-7200,0);
            Wheel(60,0);Wheel(60,2);Wheel(120,2,false);
            window.Close();
        };
        app.Run(window);
        using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"data","settings.json")));
        if(settings.RootElement.GetProperty("Volume").GetDouble()!=2)throw new Exception("Volumen sin guardar");
    }
}

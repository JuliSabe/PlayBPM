using PlayBPM;
using System.Diagnostics;
using System.Text.Json;

var tmp=Directory.CreateTempSubdirectory("PlayBPM-test-");
try {
    string FileName(string name)=>Path.Combine(tmp.FullName,name);
    void Generate(string output,params string[] args){
        var psi=new ProcessStartInfo("ffmpeg"){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"-v","error"}.Concat(args).Append(FileName(output)))psi.ArgumentList.Add(arg);
        using var proc=Process.Start(psi)!;
        proc.WaitForExit();
        if(proc.ExitCode!=0)throw new Exception("FFmpeg: "+output);
    }
    Generate("directo.flac","-f","lavfi","-i","anoisesrc=color=pink:seed=12:r=44100:d=12");
    Generate("baja.mp3","-i",FileName("directo.flac"),"-ac","2","-b:a","128k");
    Generate("alta.mp3","-i",FileName("directo.flac"),"-ac","2","-b:a","320k");
    Generate("convertido.flac","-i",FileName("baja.mp3"));
    Generate("inflado.mp3","-i",FileName("baja.mp3"),"-b:a","320k");
    Generate("silencio.wav","-f","lavfi","-i","anullsrc=r=48000:d=8");
    Generate("tono.wav","-f","lavfi","-i","sine=frequency=440:duration=8");
    Generate("corto.wav","-i",FileName("directo.flac"),"-t","3");
    Generate("limitado.wav","-i",FileName("directo.flac"),"-ar","22050");
    Generate("fase.flac","-i",FileName("directo.flac"),"-af","pan=stereo|c0=c0|c1=-1*c0");
    Generate("suave.flac","-i",FileName("directo.flac"),"-af","lowpass=f=6000,lowpass=f=6000");
    Generate("pausas.flac","-f","lavfi","-i","anoisesrc=color=pink:seed=12:r=44100:d=14","-af","volume=0:enable='lt(t,2)+between(t,6,8)+gt(t,12)'");
    Generate("variable.flac","-i",FileName("baja.mp3"),"-i",FileName("alta.mp3"),"-filter_complex","[0:a][1:a]concat=n=2:v=0:a=1");
    foreach(var (name,expected) in new[]{
        ("directo.flac","Banda amplia"),("alta.mp3","Banda amplia"),("baja.mp3","Corte espectral"),
        ("convertido.flac","Posible recodificación"),("inflado.mp3","Posible recodificación"),
        ("silencio.wav","No concluyente"),("tono.wav","No concluyente"),
        ("corto.wav","No concluyente"),("limitado.wav","Banda limitada"),
        ("fase.flac","Banda amplia"),("suave.flac","Sin corte claro"),
        ("pausas.flac","Banda amplia"),("variable.flac","Banda variable")
    }){
        var path=FileName(name);
        var report=await Scan.CheckQuality(path,await Scan.Probe(path,default),default);
        Console.WriteLine($"{name}: {report?.Summary}");
        if(report?.Label!=expected)throw new Exception("Se esperaba: "+expected);
        var cached=Scan.ReadCached(JsonSerializer.Serialize(new Result("120","Am",[],12,report)));
        if(cached?.Report!=report)throw new Exception("Caché nueva");
    }
    var old=Scan.ReadCached("""{"Tempo":"120","Key":"Am","Peaks":"AQI=","Seconds":12,"Report":{"Label":"No concluyente","Reason":"Anterior"}}""");
    if(old?.Report!=null || old?.Peaks.Length!=2)throw new Exception("Caché anterior");
    using var cancel=new CancellationTokenSource();
    cancel.Cancel();
    try{
        await Scan.CheckQuality("",new Info(10,"",false,44100,"flac",0),cancel.Token);
        throw new Exception("Faltó cancelar");
    }catch(OperationCanceledException){}
}finally{tmp.Delete(true);}

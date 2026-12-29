using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NAudio.Dsp;

namespace PlayBPM;

record Info(double Seconds, string Quality, bool Cover, int Hz,string Codec,double Kbps);
record Result(string Tempo, string Key, byte[] Peaks,double Seconds=0,AudioReport? Report=null);

static partial class Scan
{
    public static Result? ReadCached(string json)
    {
        var result=JsonSerializer.Deserialize<Result>(json);
        return result?.Report is {Version: not 2} ? result with {Report=null} : result;
    }
    static async Task<byte[]> Run(string exe, CancellationToken token, params string[] args)
    {
        var bin=Path.Combine(AppContext.BaseDirectory,"ffmpeg",exe+".exe");
        if(!File.Exists(bin)){
            bin=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
                .Where(Path.IsPathFullyQualified).Select(d=>Path.Combine(d,exe+".exe"))
                .FirstOrDefault(File.Exists)??throw new FileNotFoundException(exe);
        }
        var start=new ProcessStartInfo(bin){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        foreach(var a in args) start.ArgumentList.Add(a);
        using var p=Process.Start(start)!;
        using var reg=token.Register(()=>{try{p.Kill(true);}catch{}});
        using var mem=new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(mem,token);
        await p.WaitForExitAsync(token);
        token.ThrowIfCancellationRequested();
        if(p.ExitCode!=0)throw new InvalidDataException($"{exe} no pudo leer el archivo.");
        return mem.ToArray();
    }
    public static async Task<Info> Probe(string path,CancellationToken ct)
    {
        using var doc=JsonDocument.Parse(await Run("ffprobe",ct,"-v","error","-show_entries","format=duration,bit_rate:stream=codec_type,codec_name,bit_rate,sample_rate:stream_disposition=attached_pic","-of","json",path));
        var root=doc.RootElement;
        var fmt=root.GetProperty("format");
        var streams=root.GetProperty("streams").EnumerateArray();
        var audio=streams.First(x=>x.GetProperty("codec_type").GetString()=="audio");
        double Num(JsonElement el,string key)=>el.TryGetProperty(key,out var prop)&&double.TryParse(prop.ToString(),System.Globalization.CultureInfo.InvariantCulture,out var n)?n:0;
        double rate=Num(audio,"bit_rate"), hz=Num(audio,"sample_rate");
        if(rate==0) rate=Num(fmt,"bit_rate");
        return new(Num(fmt,"duration"),(rate>0?$"{rate/1000:0} kbps":"—")+$"   /   {hz/1000:0.##} kHz",
            streams.Any(s=>s.TryGetProperty("disposition",out var d)&&Num(d,"attached_pic")==1),
            (int)hz,audio.TryGetProperty("codec_name",out var codec)?codec.GetString()??"":"",Num(audio,"bit_rate")/1000);
    }
    public static Task<byte[]> Art(string path,CancellationToken ct)=>Run("ffmpeg",ct,"-v","error","-i",path,"-map","0:v:0","-frames:v","1","-vf","scale=320:320:force_original_aspect_ratio=decrease","-c:v","png","-f","image2pipe","-");
    static Task<byte[]> Samples(string path,double offset,int seconds,int hz,CancellationToken ct)=>Run("ffmpeg",ct,"-v","error","-ss",offset.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture),"-i",path,"-map","0:a:0","-t",seconds.ToString(),"-ac","1","-ar",hz.ToString(),"-f","s16le","-");
    public static async Task<Result> Analyze(string path,double duration,CancellationToken ct)
    {
        var bytes=await Samples(path,Math.Min(45,Math.Max(0,(duration-55)*.35)),55,11025,ct);
        var data=new short[bytes.Length/2];
        Buffer.BlockCopy(bytes,0,data,0,data.Length*2);
        return await Task.Run(()=>new Result(Tempo(data,ct),Key(data,ct),[]),ct);
    }
    public static async Task<byte[]> Wave(string path,double duration,CancellationToken ct)
    {
        if(duration>7200)return [];
        var bytes=await Samples(path,0,7201,2000,ct);
        return await Task.Run(()=>{
            var peaks=new double[1000];
            for(int i=0;i+1<bytes.Length;i+=2){
                int k=(int)((long)i*peaks.Length/bytes.Length);
                double a=BitConverter.ToInt16(bytes,i);
                peaks[k]+=a*a;
            }
            double max=Math.Max(1,peaks.Order().ElementAt(985));
            return peaks.Select(x=>(byte)(255*Math.Min(1,Math.Pow(x/max,.36)))).ToArray();
        },ct);
    }
    static double[] Spectrum(short[] input,int pos,Complex[] buf,int power)
    {
        int n=buf.Length;
        for(int i=0;i<n;i++){
            buf[i].X=(float)(input[pos+i]*FastFourierTransform.HannWindow(i,n)); buf[i].Y=0;
        }
        FastFourierTransform.FFT(true,power,buf);
        var mags=new double[n/2];
        for(int i=0;i<mags.Length;i++)mags[i]=Math.Sqrt(buf[i].X*buf[i].X+buf[i].Y*buf[i].Y);
        return mags;
    }
    static string Tempo(short[] data,CancellationToken ct)
    {
        if(data.Length<11025*5)return "—";
        const int hop=55;
        var buf=new Complex[512];
        var prev=new double[256];
        var flux=new double[(data.Length-512)/hop];
        for(int i=0;i<flux.Length;i++){
            ct.ThrowIfCancellationRequested();
            var m=Spectrum(data,i*hop,buf,9);
            for(int j=1;j<m.Length;j++){
                var v=Math.Log(1+m[j]);
                flux[i]+=Math.Max(0,v-prev[j])*(j<9?4:1);
                prev[j]=v;
            }
        }
        var on=new double[flux.Length];
        for(int i=20;i<on.Length-20;i++){
            double avg=0;
            for(int j=i-20;j<=i+20;j++)avg+=flux[j];
            on[i]=Math.Max(0,flux[i]-avg/41);
        }
        var ac=new double[720];
        for(int k=0;k<ac.Length;k++)
            for(int i=k;i<on.Length;i++)ac[k]+=on[i]*on[i-k];
        double Corr(double lag){
            int i=(int)lag;
            return ac[i]+(ac[i+1]-ac[i])*(lag-i);
        }
        double best=0,bpm=0;
        for(int z=7000;z<=19000;z++){
            double b=z/100.0,lag=60*11025.0/hop/b;
            double score=(Corr(lag)+.68*Corr(2*lag)+.45*Corr(3*lag)+.4*Corr(4*lag))*Math.Exp(-.55*Math.Pow(Math.Log(b/126),2));
            if(score>best){best=score;bpm=b;}
        }
        if(best<ac[0]*.14||best==0)return "—";
        return Math.Abs(bpm-Math.Round(bpm))<.25?bpm.ToString("0"):bpm.ToString("0.0");
    }
    static string Key(short[] data,CancellationToken ct)
    {
        var chroma=new double[12];
        var buf=new Complex[8192];
        for(int i=0;i+8192<=data.Length;i+=4096){
            ct.ThrowIfCancellationRequested();
            var mag=Spectrum(data,i,buf,13);
            var frame=new double[12];
            for(int k=34;k<1500;k++){
                if(mag[k]<1||mag[k]<=mag[k-1]||mag[k]<mag[k+1])continue;
                double f=k+.5*(mag[k-1]-mag[k+1])/(mag[k-1]+mag[k+1]-2*mag[k]);
                double midi=69+12*Math.Log2(f*11025/8192/440);
                int note=(int)Math.Round(midi);
                frame[note%12]+=Math.Pow(mag[k],.68)*(1-Math.Abs(note-midi));
            }
            var sum=frame.Sum();
            if(sum>0)for(int j=0;j<12;j++)chroma[j]+=frame[j]/sum;
        }
        if(chroma.Sum()==0)return "—";
        double[][] profiles=[[6.35,2.23,3.48,2.33,4.38,4.09,2.52,5.19,2.39,3.66,2.29,2.88],[6.33,2.68,3.52,5.38,2.6,3.53,2.54,4.75,3.98,2.69,3.34,3.17]];
        string[] names=["C","C#","D","Eb","E","F","F#","G","Ab","A","Bb","B"];
        int[][] wheel=[[8,3,10,5,12,7,2,9,4,11,6,1],[5,12,7,2,9,4,11,6,1,8,3,10]];
        double best=0;string label="—";
        for(int mode=0;mode<2;mode++){
            var p=profiles[mode];double avg=p.Average();
            for(int root=0;root<12;root++){
                double score=Enumerable.Range(0,12).Sum(j=>chroma[(root+j)%12]*(p[j]-avg))/Math.Sqrt(p.Sum(v=>(v-avg)*(v-avg)));
                if(score>best){best=score;label=names[root]+(mode==1?"m":"")+" · "+wheel[mode][root]+(mode==1?"A":"B");}
            }
        }
        return label;
    }
}

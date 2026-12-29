using System.Globalization;
using System.IO;
using NAudio.Dsp;

namespace PlayBPM;

record AudioReport(string Label,string Reason,double? Cutoff=null,bool Warning=false,int Version=0)
{
    public double? TypicalKhz {get;init;}
    public string Summary=>Cutoff is double hz ? $"{Label} · {hz/1000:0.##} kHz" :
        TypicalKhz is double limit ? $"{Label} · hasta ~{limit:0.##} kHz" : Label;
    public string Detail=>Reason+"\nUn filtro del máster también puede limitar los agudos. El espectro por sí solo no certifica el origen.";
}

static partial class Scan
{
    // Usar el audio de origen: la señal de 11 kHz de BPM perdería todos los agudos.
    public static async Task<AudioReport?> CheckQuality(string path,Info info,CancellationToken ct)
    {
        var report=await InspectSpectrum(path,info,ct).ConfigureAwait(false);
        return report==null?null:report with {Version=2};
    }

    static async Task<AudioReport?> InspectSpectrum(string path,Info info,CancellationToken ct)
    {
        if(info.Hz<=0 || info.Seconds<6)
            return new("No concluyente","Se necesitan al menos seis segundos de audio y una frecuencia conocida.");
        if(info.Hz<40000)
            return new("Banda limitada",$"El muestreo de origen limita el audio a menos de {info.Hz/2000.0:0.##} kHz.");
        int hz=Math.Min(96000,info.Hz);
        List<Observation> samples=[];
        int count=(int)Math.Min(7,Math.Floor(info.Seconds/2));
        int[] first=[0,count/2,count-1];
        int attempted=0;
        try{
            foreach(int index in first.Concat(Enumerable.Range(0,count).Except(first))){
                ct.ThrowIfCancellationRequested();
                var offset=(index+.5)*info.Seconds/count-1;
                attempted++;
                var pcm=await Run("ffmpeg",ct,"-v","error","-ss",offset.ToString("0.###",CultureInfo.InvariantCulture),
                    "-i",path,"-map","0:a:0","-t","2","-ac","2","-ar",hz.ToString(CultureInfo.InvariantCulture),"-f","f32le","-").ConfigureAwait(false);
                var observation=await Task.Run(()=>Measure(pcm,hz,ct),ct).ConfigureAwait(false);
                if(observation!=null)samples.Add(observation);
                if(attempted==3 && samples.Count==3 && samples.All(s=>s.Wide))break;
            }
        }catch(Exception ex) when(ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception){
            ct.ThrowIfCancellationRequested();
            return null; // Reintentar en la próxima lectura sin descartar BPM ni la onda.
        }
        var cuts=samples.Where(s=>s.Edge>0).Select(s=>s.Edge).Order().ToArray();
        string codec=info.Codec.ToUpperInvariant();
        bool lossless=info.Codec.StartsWith("pcm_") || info.Codec is "flac" or "alac" or "ape" or "tta";
        string evidence=$"{codec} · {samples.Count} de {attempted} fragmentos útiles.";
        if(samples.Count<2)
            return new("No concluyente",evidence+"\nFalta señal suficiente entre 2 y 8 kHz para comparar los agudos.");
        int wide=samples.Count(s=>s.Wide);
        var reaches=samples.Select(s=>s.Reach).Order().ToArray();
        double typical=reaches[reaches.Length/2]/1000d;
        evidence+=$"\nExtensión típica: {typical:0.##} kHz (energía en bandas contiguas, umbral de −40 dB respecto de los medios).";
        if(cuts.Length*3>=samples.Count*2 && cuts[^1]-cuts[0]<=500 && wide==0){
            double edge=cuts[cuts.Length/2];
            bool suspect=(lossless && edge<=18000) ||
                (info.Codec is "mp3" or "aac" && info.Kbps>=240 && edge<=17000);
            string reason=evidence+$"\nCaída de al menos 28 dB cerca de {edge/1000:0.##} kHz en {cuts.Length} fragmentos.";
            return new(suspect?"Posible recodificación":"Corte espectral",reason+
                (suspect?" Compatible con una fuente previa con pérdidas.":" Puede ser propio del formato o del máster."),edge,suspect);
        }
        if(wide>=2 && wide*2>=samples.Count && cuts.All(c=>c>=19500))
            return new("Banda amplia",evidence+$"\nHay señal entre 18 y 19,5 kHz en {wide} fragmentos. Sin corte temprano evidente."){TypicalKhz=typical};
        if(cuts.Length>0 || reaches[^1]-reaches[0]>=3000)
            return new("Banda variable",evidence+$"\nExtensión observada: {reaches[0]/1000d:0.##} a {reaches[^1]/1000d:0.##} kHz. No hay un corte consistente."){TypicalKhz=typical};
        return new("Sin corte claro",evidence+"\nNo se detectó una caída abrupta y repetida. La distribución de agudos puede ser propia de la mezcla."){TypicalKhz=typical};
    }

    record Observation(int Edge,bool Wide,int Reach);
    static Observation? Measure(byte[] bytes,int hz,CancellationToken ct)
    {
        const int size=4096,step=250;
        var pcm=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,float>(bytes);
        if(pcm.Length<2*hz)return null;
        var fft=new Complex[size];
        var window=new float[size];
        for(int i=0;i<size;i++)window[i]=(float)FastFourierTransform.HannWindow(i,size);
        int bands=Math.Min(26000,hz/2)/step;
        double[] power=new double[bands];
        int frames=0;
        // Sumar potencias por canal evita cancelar agudos estéreo en contrafase.
        for(int pos=0;pos+2*size<=pcm.Length;pos+=2*size)
        for(int channel=0;channel<2;channel++){
            ct.ThrowIfCancellationRequested();
            double energy=0;
            for(int j=0;j<size;j++){
                float x=pcm[pos+2*j+channel];
                energy+=x*x;
                fft[j].X=x*window[j];fft[j].Y=0;
            }
            if(!double.IsFinite(energy)||energy/size<1e-6)continue;
            frames++;
            FastFourierTransform.FFT(true,12,fft);
            for(int j=1;j<size/2;j++){
                int band=j*hz/(size*step);
                if(band>=bands)break;
                power[band]+=fft[j].X*fft[j].X+fft[j].Y*fft[j].Y;
            }
        }
        if(frames<5)return null;
        double reference=power[8..32].Order().ElementAt(12);
        if(reference<1e-10*frames)return null;
        double Db(int i)=>10*Math.Log10(Math.Max(1e-14,power[i]/reference));
        int reach=0;
        for(int i=2;i<bands;i++)
            if(Db(i)>-40 && Db(i-1)>-40 && Db(i-2)>-40)reach=(i+1)*step;
        if(reach==0)return null;
        // Exigir señal antes del borde, una caída de 28 dB y ausencia de recuperación.
        // Dejar margen hasta Nyquist para no confundir el filtro natural del muestreo.
        bool wide=Enumerable.Range(72,6).Count(i=>Db(i)>-35)>=5;
        for(int i=10000/step;i<=Math.Min(bands-7,23000/step);i++){
            double before=Math.Min(Db(i-3),Math.Min(Db(i-2),Db(i-1)));
            if(before< -38)continue;
            double after=Math.Max(Db(i+1),Math.Max(Db(i+2),Db(i+3)));
            if(after> -50 || before-after<28)continue;
            if(Enumerable.Range(i+1,bands-i-1).Any(k=>Db(k)>-45))continue;
            return new(i*step,wide&&i*step>=19500,reach);
        }
        return new(0,wide,reach);
    }
}

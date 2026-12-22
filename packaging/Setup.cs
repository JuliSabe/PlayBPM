using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Instalar PlayBPM")]
[assembly: AssemblyVersion("1.0.0.0")]

class Setup : Form
{
    const string Url = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip";
    const string Digest = "B9BBBB3ACECE000CBEEC994F856649354E52C773807841E78908374B24D658FD";
    static readonly string Target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PlayBPM");
    readonly Label status = new Label { Left=24, Top=66, Width=445, Height=72 };
    readonly Button install = new Button { Left=314, Top=169, Width=151, Height=35, Text="Instalar", FlatStyle=FlatStyle.Flat };
    readonly ProgressBar progress = new ProgressBar { Left=24, Top=143, Width=441, Height=9 };

    [STAThread]
    static int Main(string[] args)
    {
        // Verify the exact payload in an isolated directory without creating shortcuts.
        if (args.Length==2 && args[0]=="--extract") {
            try {
                if (Directory.Exists(args[1])) return 2;
                Extract(args[1], null).GetAwaiter().GetResult();
                return 0;
            } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        Application.EnableVisualStyles();
        Application.Run(new Setup());
        return 0;
    }

    Setup()
    {
        Text="Instalar PlayBPM";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize=new Size(490,226);
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        BackColor=Color.FromArgb(20,17,15);
        ForeColor=Color.Bisque;
        Font=new Font("Segoe UI",10);
        Controls.Add(new Label { Text="> PlayBPM_", Left=20, Top=16, AutoSize=true, ForeColor=Color.DarkOrange, Font=new Font("Consolas",22,FontStyle.Bold) });
        status.Text="Instala PlayBPM para tu usuario y crea accesos directos. Se necesita Internet para descargar FFmpeg (114 MB) de GitHub.\nCerrá PlayBPM antes de continuar.";
        Controls.AddRange(new Control[] {status,progress,install});
        install.ForeColor=Color.DarkOrange;
        install.Click+=Install;
        FormClosing+=(s,e)=>e.Cancel=!install.Enabled;
    }

    static async Task Extract(string folder, Action<int> report)
    {
        Directory.CreateDirectory(folder);
        var zip=Path.Combine(folder,"ffmpeg.zip");
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        using (var client=new WebClient()) {
            client.Headers[HttpRequestHeader.UserAgent]="PlayBPM-Setup/1.0";
            if (report!=null) client.DownloadProgressChanged+=(s,e)=>report(e.ProgressPercentage);
            await client.DownloadFileTaskAsync(new Uri(Url),zip);
        }
        await Task.Run(()=>{
            using (var hash=SHA256.Create())
            using (var file=File.OpenRead(zip))
                if (BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=Digest)
                    throw new InvalidDataException("No se pudo verificar la descarga de FFmpeg.");
            var tools=Directory.CreateDirectory(Path.Combine(folder,"ffmpeg")).FullName;
            using (var archive=ZipFile.OpenRead(zip))
                foreach (var name in new[]{"ffmpeg.exe","ffprobe.exe","LICENSE","README.txt"})
                    archive.Entries.Single(e=>e.Name==name).ExtractToFile(Path.Combine(tools,name));
            File.Delete(zip);
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("app.zip"))
            using (var archive=new ZipArchive(stream,ZipArchiveMode.Read))
                archive.ExtractToDirectory(folder);
        });
    }

    async void Install(object sender, EventArgs e)
    {
        install.Enabled=false;
        var stage=Target+"-"+Guid.NewGuid().ToString("N");
        var backup=stage+".old";
        try {
            if (Process.GetProcessesByName("PlayBPM").Length>0)
                throw new IOException("Cerrá PlayBPM y volvé a intentar.");
            status.Text="Descargando FFmpeg…";
            await Extract(stage, percent=>{
                progress.Value=percent;
                status.Text=percent==100?"Verificando y extrayendo archivos…":"Descargando FFmpeg… "+percent+"%";
            });
            if (Directory.Exists(Target)) {
                if (!File.Exists(Path.Combine(Target,"PlayBPM.exe")))
                    throw new IOException("Ya existe la carpeta "+Target+". Revisá su contenido.");
                Directory.Move(Target,backup);
            }
            try { Directory.Move(stage,Target); }
            catch { if (Directory.Exists(backup)) Directory.Move(backup,Target); throw; }
            var exe=Path.Combine(Target,"PlayBPM.exe");
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach (var folder in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.Programs}) {
                dynamic link=shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(folder),"PlayBPM.lnk"));
                link.TargetPath=exe;
                link.WorkingDirectory=Target;
                link.IconLocation=exe+",0";
                link.Save();
            }
            if (Directory.Exists(backup))
                MessageBox.Show("La versión anterior quedó en "+backup+". Podés eliminar esa carpeta cuando hayas revisado su contenido.","PlayBPM");
            Process.Start(exe);
            install.Enabled=true;
            Close();
        } catch(Exception ex) {
            status.Text="No se pudo completar la instalación.";
            MessageBox.Show(ex.Message,"PlayBPM",MessageBoxButtons.OK,MessageBoxIcon.Error);
            install.Enabled=true;
        } finally {
            try { if (Directory.Exists(stage)) Directory.Delete(stage,true); } catch(IOException) {}
        }
    }
}

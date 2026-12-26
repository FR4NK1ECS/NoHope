// vodka-loader: lanzador con panel de ajustes para vodka (fork de larp).
//
// Va junto a vodka.exe y todo lo busca en esa carpeta: no tiene rutas fijas.
// No usa la red. Solo abre tres programas: vodka.exe, una copia de sí mismo
// como administrador (únicamente para escribir el ajuste de NVIDIA) y el
// Explorador (para abrir carpetas).
//
// Uso:
//   vodka-loader.exe                  Lanza el juego sin ventana (así lo abre Steam).
//                                     Con Shift pulsado, o si falta la carpeta del
//                                     juego, abre antes el panel.
//   vodka-loader.exe <opciones>       Pasa las opciones a vodka.exe tal cual.
//   vodka-loader.exe --ajustes        Abre el panel (Guardar, Restaurar, Jugar).
//   vodka-loader.exe --solo-mostrar   Escribe logs\steam.log sin abrir el juego.
//   vodka-loader.exe --nvidia <0x40000000|0x80000000|borrar>
//                                     Uso interno: la copia elevada que escribe el
//                                     ajuste de NVIDIA. No hace nada más.
//
// Archivos (todos en esta carpeta):
//   ruta-juego.txt                      carpeta del juego (la de 1-preparar.cmd y jugar.cmd)
//   loader.ini                          consola y opciones de "vodka.exe run"
//   ajustes.txt (+ .bak)                variables LARP_*: NOMBRE=valor, comentarios con #
//   data\7952987A\settings.ini (+ .bak) ajustes del menú F10 de vodka
//   RTX40MFG-UI.ini                     solo FirstLaunchMenuShown=1, si se usa MFG-Unlocker
//   logs\steam.log                      salida de vodka.exe (la anterior: steam.previous.log)
// Fuera de ella solo se escribe el ajuste 0x001ABC0F del perfil de NVIDIA de
// vodka.exe, que guarda el driver.
//
// Compilar con el csc.exe de Windows (.NET Framework 4.x, C# 5):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /codepage:65001
//     /target:winexe /platform:x64 /optimize+ /r:System.Windows.Forms.dll
//     /r:System.Drawing.dll /out:vodka-loader.exe vodka-loader.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

static class Program
{
    public static readonly string Here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    public static readonly string VodkaExe = Path.Combine(Here, "vodka.exe");
    public const string GameExe = "game_scarlett_master.exe";
    // La página de códigos de la consola (la de cmd.exe, 1-preparar.cmd y jugar.cmd).
    static readonly Encoding Oem = Encoding.GetEncoding(GetOEMCP());

    static StreamWriter log;
    static readonly object logLock = new object();

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll")] static extern int GetOEMCP();

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            // La copia elevada: escribe el ajuste de NVIDIA y termina.
            if (args.Length == 2 && args[0] == "--nvidia") return Nvidia.Write(args[1]);

            Application.EnableVisualStyles();
            bool panel = (GetAsyncKeyState(0x10) & 0x8000) != 0;   // Shift pulsado ahora mismo
            if (args.Length > 0 && args[0] == "--ajustes") { panel = true; args = Skip(args, 1); }
            if (!panel && args.Length == 0 && GameError(ReadGameDir()) != null) panel = true;   // Inicio la pide
            if (panel)
            {
                Look.Start();
                var form = new PanelForm { NeedsGame = args.Length == 0 };
                Application.Run(form);
                if (!form.Play) return 0;
            }
            return Launch(args);
        }
        catch (Exception e)
        {
            Fail("Error inesperado: " + e.Message);
            return 1;
        }
    }

    // Abre vodka.exe como vodka-steam.cs: variables solo para este proceso (vodka.exe
    // las hereda), sin cmd.exe ni PowerShell en medio (si no, el overlay de Steam no
    // aparece), salida a logs\steam.log, y espera a que termine para que Steam sepa
    // que sigues jugando.
    static int Launch(string[] args)
    {
        if (!File.Exists(VodkaExe)) { Fail("No encuentro vodka.exe en " + Here); return 1; }

        bool dryRun = args.Length > 0 && args[0] == "--solo-mostrar";
        string[] rest = dryRun ? Skip(args, 1) : args;
        var options = LoaderIni.Load();
        string arguments = JoinArgs(rest);
        if (arguments.Length == 0)
        {
            string game = ReadGameDir();
            string error = GameError(game);
            if (error != null) { Fail(error); return 1; }
            arguments = "run " + Quote(Path.Combine(game, GameExe)) + " --execute --console " + options["consola"];
            if (options["stream_budget"] != "") arguments += " --stream-budget " + options["stream_budget"];
            if (options["card_budget"] != "") arguments += " --card-budget " + options["card_budget"];
            if (options["saltar_intro"] == "1") arguments += " -- -skipToIIS";
        }

        string logs = Path.Combine(Here, "logs");
        Directory.CreateDirectory(logs);
        string logPath = Path.Combine(logs, "steam.log");
        string previous = Path.Combine(logs, "steam.previous.log");
        try
        {
            if (File.Exists(logPath))
            {
                if (File.Exists(previous)) File.Delete(previous);
                File.Move(logPath, previous);
            }
        }
        catch (IOException) { }
        log = new StreamWriter(logPath, false, new UTF8Encoding(false));
        log.AutoFlush = true;

        WriteLine("vodka-loader: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        WriteLine("vodka-loader: " + Quote(VodkaExe) + " " + arguments);

        // Limpia variables gestionadas heredadas para que un entorno padre no contamine el lanzamiento.
        foreach (string managed in new[] { "LARP_XESS_FG", "LARP_MFG_UNLOCKER", "LARP_DLSS_INT8", "LARP_DLSS_INT8_DIR", "LARP_DLSS_INT8_FG", "LARP_STREAMLINE_DIR", "LARP_FSR_PATH", "LARP_XESS_PATH" })
            Environment.SetEnvironmentVariable(managed, null);

        // Variables solo para este proceso y vodka.exe, que las hereda.
        Set("LARP_DATA_DIR", Path.Combine(Here, "data"));
        Set("LARP_CACHE_DIR", Path.Combine(Here, "cache"));
        Set("LARP_DLSS_PATH", Path.Combine(Here, "dlss"));
        Set("LARP_SHADER_REPLACE", Path.Combine(Here, "shader-replace"));
        if (Exists(@"streamline\sl.interposer.dll")) Set("LARP_STREAMLINE_DIR", Path.Combine(Here, "streamline"));
        if (Exists(@"fsr\amd_fidelityfx_loader_dx12.dll")) Set("LARP_FSR_PATH", Path.Combine(Here, "fsr"));
        if (Exists(@"xess\libxess.dll") || Exists(@"xess\libxess_fg.dll")) Set("LARP_XESS_PATH", Path.Combine(Here, "xess"));

        // Las de SDL que pone Steam: que no ofrezca su mando virtual, y que vodka
        // decida qué mandos ignora SDL (deja el DualSense a su lector). Sin esto el
        // DualSense pierde la vibración y los gatillos adaptativos.
        Set("SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD", "0");
        Set("SDL_GAMECONTROLLER_IGNORE_DEVICES", null);

        ReadSettings(Path.Combine(Here, "ajustes.txt"));

        // Generación de fotogramas y DLSS INT8: el proxy INT8 y MFG-Unlocker enganchan
        // NGX y nunca deben cargarse a la vez (environment.rs / streamline.rs).
        string xessFg = XessFrameGeneration();
        if (xessFg != null) Set("LARP_XESS_FG", xessFg);
        string int8Mode = (Environment.GetEnvironmentVariable("LARP_DLSS_INT8") ?? "").Trim();
        bool int8Active = int8Mode.Length > 0 && !int8Mode.Equals("off", StringComparison.OrdinalIgnoreCase);
        bool mfg = false;
        if (int8Active)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LARP_MFG_UNLOCKER")))
                Set("LARP_MFG_UNLOCKER", null);
            bool hasInt8 = Exists(@"dlss-int8\dlssg_sm86.dll");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LARP_DLSS_INT8_DIR")) && hasInt8)
                Set("LARP_DLSS_INT8_DIR", Path.Combine(Here, "dlss-int8"));
            if (xessFg == null && options["usar_mfg"] == "1" && hasInt8
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LARP_DLSS_INT8_FG")))
                Set("LARP_DLSS_INT8_FG", "1");
        }
        else if (xessFg == null && options["usar_mfg"] == "1" && Exists(@"mfg\MFGUnlocker.dll"))
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LARP_MFG_UNLOCKER")))
                Set("LARP_MFG_UNLOCKER", Path.Combine(Here, @"mfg\MFGUnlocker.dll"));
            mfg = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LARP_MFG_UNLOCKER"));
        }

        if (dryRun)
        {
            WriteLine("vodka-loader: --solo-mostrar, no se abre vodka.exe");
            log.Dispose();
            return 0;
        }
        if (mfg) MarkMfgMenuSeen();

        var psi = new ProcessStartInfo(VodkaExe, arguments);
        psi.WorkingDirectory = Here;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);

        int code;
        using (Process p = Process.Start(psi))
        {
            if (p == null)
            {
                WriteLine("vodka-loader: no se pudo iniciar vodka.exe");
                log.Dispose();
                return 1;
            }
            p.OutputDataReceived += (s, e) => { if (e.Data != null) WriteLine(e.Data); };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) WriteLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit();
            code = p.ExitCode;
        }
        WriteLine("vodka-loader: vodka.exe termino con codigo " + code);
        log.Dispose();
        return code;
    }

    static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, string.IsNullOrEmpty(value) ? null : value);
        WriteLine("vodka-loader: " + name + (string.IsNullOrEmpty(value) ? " quitada" : "=" + value));
    }

    // ajustes.txt: una variable por línea (NOMBRE=valor); valor vacío la quita.
    static void ReadSettings(string path)
    {
        if (!File.Exists(path))
        {
            WriteLine("vodka-loader: sin ajustes.txt");
            return;
        }
        foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                WriteLine("vodka-loader: ajustes.txt, linea ignorada: " + line);
                continue;
            }
            Set(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
        }
    }

    // "2", "3" o "4" si settings.ini pide la generación de fotogramas de XeSS.
    static string XessFrameGeneration()
    {
        var settings = new SettingsIni(SettingsPath());
        if (!settings.ValueOf("frame_generator").Equals("xess", StringComparison.OrdinalIgnoreCase)) return null;
        string times = settings.ValueOf("frame_generation").ToLowerInvariant();
        return times == "2x" || times == "3x" || times == "4x" ? times.Substring(0, 1) : null;
    }

    // Que el menú de MFG-Unlocker no salga encima del juego la primera vez: la
    // línea [Overlay] FirstLaunchMenuShown=1 de RTX40MFG-UI.ini (como el oficial).
    static void MarkMfgMenuSeen()
    {
        var ini = new TextFile(Path.Combine(Here, "RTX40MFG-UI.ini"));
        int header = -1;
        for (int i = 0; i < ini.Lines.Count; i++)
        {
            string line = TextFile.Body(ini.Lines[i]).Trim();
            if (line.StartsWith("[")) { header = line.Equals("[Overlay]", StringComparison.OrdinalIgnoreCase) ? i : -1; continue; }
            int eq = line.IndexOf('=');
            if (header < 0 || eq < 0 || !line.Substring(0, eq).Trim().Equals("FirstLaunchMenuShown", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Substring(eq + 1).Trim() == "1") return;
            ini.Lines[i] = "FirstLaunchMenuShown=1" + TextFile.Ending(ini.Lines[i]);
            ini.Save(false);
            return;
        }
        string nl = ini.Newline;
        int at = ini.Lines.FindIndex(l => TextFile.Body(l).Trim().Equals("[Overlay]", StringComparison.OrdinalIgnoreCase));
        if (at < 0) { ini.Lines.Add("[Overlay]" + nl); at = ini.Lines.Count - 1; }
        for (int i = 0; i < ini.Lines.Count; i++) if (TextFile.Ending(ini.Lines[i]) == "") ini.Lines[i] += nl;
        ini.Lines.Insert(at + 1, "FirstLaunchMenuShown=1" + nl);
        ini.Save(false);
    }

    public static bool Exists(string relative) { return File.Exists(Path.Combine(Here, relative)); }

    // La carpeta de datos: data\ junto al loader, salvo que ajustes.txt diga otra.
    public static string DataDir()
    {
        string dir = new AjustesTxt().Get("LARP_DATA_DIR");
        return dir != "" ? dir : Path.Combine(Here, "data");
    }

    public static string SettingsPath() { return Path.Combine(DataDir(), @"7952987A\settings.ini"); }

    public static string ReadGameDir()
    {
        string file = Path.Combine(Here, "ruta-juego.txt");
        if (!File.Exists(file)) return null;
        byte[] bytes = File.ReadAllBytes(file);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { text = Oem.GetString(bytes); }
        foreach (string line in text.Split('\n'))
        {
            string dir = line.Trim().Trim('"');   // con comillas, si viene de «Copiar como ruta»
            if (dir.Length > 0) return dir.TrimEnd('\\');
        }
        return null;
    }

    // En la página de códigos de la consola, como lo escribe 1-preparar.cmd y lo
    // lee jugar.cmd (set /p). Si esa página no tiene alguna letra, en UTF-8, que al
    // leer también se acepta.
    public static void WriteGameDir(string dir)
    {
        Encoding encoding = Oem.GetString(Oem.GetBytes(dir)) == dir ? Oem : new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(Here, "ruta-juego.txt"), dir + "\r\n", encoding);
    }

    public static string GameError(string game)
    {
        if (string.IsNullOrEmpty(game)) return "No hay carpeta del juego (ruta-juego.txt).";
        if (game.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "La carpeta de ruta-juego.txt no es válida: " + game;
        if (!File.Exists(Path.Combine(game, GameExe))) return "No está " + GameExe + " en " + game;
        return null;
    }

    public static bool VodkaRunning()
    {
        Process[] running = Process.GetProcessesByName("vodka");
        foreach (Process p in running) p.Dispose();
        return running.Length > 0;
    }

    public static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        using (Process.Start("explorer.exe", Quote(dir))) { }
    }

    static string[] Skip(string[] a, int n)
    {
        var r = new string[Math.Max(0, a.Length - n)];
        Array.Copy(a, n, r, 0, r.Length);
        return r;
    }

    static string JoinArgs(string[] a)
    {
        var sb = new StringBuilder();
        foreach (string s in a)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Quote(s));
        }
        return sb.ToString();
    }

    // Comillas como las entiende vodka.exe (reglas de Windows para argumentos).
    public static string Quote(string a)
    {
        if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
        var sb = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in a)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); slashes = 0; continue; }
            sb.Append('\\', slashes);
            slashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', slashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    static void WriteLine(string text)
    {
        lock (logLock)
        {
            if (log != null) log.WriteLine(text);
        }
    }

    static void Fail(string message)
    {
        WriteLine("vodka-loader: " + message);
        MessageBox.Show(message, "vodka-loader", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

// loader.ini: lo propio del loader, clave=valor. Un valor que no se entiende
// se ignora (vale el de fábrica), así nunca llega nada raro a la línea de comandos.
static class LoaderIni
{
    static string IniPath { get { return Path.Combine(Program.Here, "loader.ini"); } }

    // Clave, valor de fábrica y valores admitidos.
    static readonly string[,] Table =
    {
        { "consola", "series-s", "^series-[xs]$" },
        { "saltar_intro", "0", "^[01]$" },
        { "usar_mfg", "1", "^[01]$" },
        { "stream_budget", "", "^([1-9][0-9]*)?$" },
        { "card_budget", "", "^([1-9][0-9]*)?$" },
    };

    public static string Default(string key)
    {
        for (int i = 0; i < Table.GetLength(0); i++) if (Table[i, 0] == key) return Table[i, 1];
        return "";
    }

    public static Dictionary<string, string> Load()
    {
        var values = new Dictionary<string, string>();
        for (int i = 0; i < Table.GetLength(0); i++) values[Table[i, 0]] = Table[i, 1];
        if (!File.Exists(IniPath)) return values;
        foreach (string line in File.ReadAllLines(IniPath))
        {
            int eq = line.IndexOf('=');
            if (line.TrimStart().StartsWith("#") || eq <= 0) continue;
            string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
            for (int i = 0; i < Table.GetLength(0); i++)
                if (Table[i, 0] == key && Regex.IsMatch(value, Table[i, 2])) values[key] = value;
        }
        return values;
    }

    public static void Save(Dictionary<string, string> values)
    {
        var text = new StringBuilder("# vodka-loader: sus propios ajustes. Las variables LARP_* van en ajustes.txt.\r\n");
        for (int i = 0; i < Table.GetLength(0); i++) text.Append(Table[i, 0] + "=" + values[Table[i, 0]] + "\r\n");
        File.WriteAllText(IniPath, text.ToString(), Encoding.ASCII);
    }
}

// Un archivo de texto que se edita línea a línea sin tocar nada más: se lee
// byte a byte como Latin-1, así la codificación, el BOM y los finales de línea
// vuelven tal cual al guardarlo.
class TextFile
{
    static readonly Encoding Bytes = Encoding.GetEncoding(28591);
    public readonly string FilePath;
    public readonly bool Exists;   // si estaba al leerlo: el panel se construye según esto
    public readonly List<string> Lines = new List<string>();   // cada una con su final de línea

    public TextFile(string path)
    {
        FilePath = path;
        Exists = File.Exists(path);
        if (!Exists) return;
        foreach (string line in Regex.Split(Bytes.GetString(File.ReadAllBytes(path)), "(?<=\n)"))
            if (line.Length > 0) Lines.Add(line);
    }

    public static string Body(string line) { return line.TrimEnd('\r', '\n'); }
    public static string Ending(string line) { return line.Substring(Body(line).Length); }
    // El texto de una línea tal como se ve (los archivos son UTF-8).
    public static string Show(string line) { return Encoding.UTF8.GetString(Bytes.GetBytes(Body(line))); }
    // Convierte texto Unicode a los bytes UTF-8 representados en Latin-1 para escribirlo sin corrupción.
    public static string Raw(string text) { return Bytes.GetString(Encoding.UTF8.GetBytes(text)); }

    // El final de línea del archivo; CRLF si aún no tiene ninguno.
    public string Newline
    {
        get
        {
            string first = Lines.FirstOrDefault(l => l.EndsWith("\n"));
            return first == null || first.EndsWith("\r\n") ? "\r\n" : "\n";
        }
    }

    public void Save(bool backup)
    {
        string bak = FilePath + ".bak";
        if (backup && File.Exists(FilePath))
        {
            // Sin el atributo de solo lectura, que se copia y luego impediría sobrescribirla.
            if (File.Exists(bak)) File.SetAttributes(bak, FileAttributes.Normal);
            File.Copy(FilePath, bak, true);
            File.SetAttributes(bak, FileAttributes.Normal);
        }
        File.WriteAllBytes(FilePath, Bytes.GetBytes(string.Concat(Lines)));
    }
}

// ajustes.txt: una variable por línea (NOMBRE=valor), comentarios con #.
class AjustesTxt : TextFile
{
    public AjustesTxt() : base(Path.Combine(Program.Here, "ajustes.txt")) { }

    // El nombre de la variable de una línea, o null si es comentario o está vacía.
    static string Name(string line)
    {
        string text = Body(line).Trim().TrimStart('\u00EF', '\u00BB', '\u00BF');   // sin BOM
        int eq = text.IndexOf('=');
        return text.Length == 0 || text[0] == '#' || text[0] == ';' || eq <= 0 ? null : text.Substring(0, eq).Trim();
    }

    static bool Is(string line, string name) { return string.Equals(Name(line), name, StringComparison.OrdinalIgnoreCase); }

    // Su valor (gana la última línea, como al lanzar), o "" si no está.
    public string Get(string name)
    {
        string value = "";
        foreach (string line in Lines)
            if (Is(line, name)) { string text = Show(line); value = text.Substring(text.IndexOf('=') + 1).Trim(); }
        return value;
    }

    // Cambia solo el valor de su última línea, o la añade al final; con valor
    // vacío borra sus líneas.
    public void Put(string name, string value)
    {
        string rawValue = Raw(value);
        bool done = false;
        for (int i = Lines.Count - 1; i >= 0; i--)
        {
            if (!Is(Lines[i], name)) continue;
            if (value == "") Lines.RemoveAt(i);
            else if (!done)
            {
                string text = Body(Lines[i]);
                Lines[i] = text.Substring(0, text.IndexOf('=') + 1) + rawValue + Ending(Lines[i]);
                done = true;
            }
        }
        if (value == "" || done) return;
        if (Lines.Count == 0) Lines.Add("# vodka: variables LARP_* (NOMBRE=valor, una por linea; # para comentarios)\r\n");
        if (Ending(Lines[Lines.Count - 1]) == "") Lines[Lines.Count - 1] += Newline;
        Lines.Add(Raw(name) + "=" + rawValue + Newline);
    }
}

// Una opción de settings.ini con lo que dicen sus dos comentarios:
//   ; Nombre. Descripción
//   ; Values: default, off, on. Takes effect at once. LARP_X wins over it.
class IniOption
{
    public string Section, Key, Label, Help, Effect, WinsVar, Value;
    public List<string> Values = new List<string>();
    public int Line;             // su línea "clave = valor" (la última, la que vale)
}

class SettingsIni : TextFile
{
    public readonly List<IniOption> Options = new List<IniOption>();

    public SettingsIni(string path) : base(path)
    {
        string section = "";
        for (int i = 0; i < Lines.Count; i++)
        {
            string text = Show(Lines[i]).Trim();
            if (text.StartsWith("[")) { section = text.Trim('[', ']'); continue; }
            if (text.Length == 0 || text[0] == ';' || text[0] == '#' || text.IndexOf('=') <= 0) continue;
            string key = text.Substring(0, text.IndexOf('=')).Trim();
            IniOption option = Options.FirstOrDefault(o => o.Key == key);
            if (option == null)
            {
                option = Describe(i);
                option.Section = section;
                option.Key = key;
                if (option.Label == "") option.Label = key;   // la añadió F10, sin comentarios
                Options.Add(option);
            }
            option.Line = i;
            option.Value = text.Substring(text.IndexOf('=') + 1).Split(';', '#')[0].Trim();
        }
    }

    // Lee los comentarios que hay justo encima de la línea "clave = valor".
    IniOption Describe(int line)
    {
        var option = new IniOption { Effect = "", Help = "" };
        var about = new List<string>();
        for (int i = line - 1; i >= 0; i--)
        {
            string text = Show(Lines[i]).Trim();
            if (!text.StartsWith(";")) break;
            text = text.Substring(1).Trim();
            if (text.StartsWith("Values:")) ReadValues(option, text);
            else about.Insert(0, text);
        }
        string all = string.Join(" ", about);
        int dot = all.IndexOf(". ");
        option.Label = dot > 0 ? all.Substring(0, dot) : all;
        option.Help = dot > 0 ? all.Substring(dot + 2) : "";
        if (!option.Values.Contains("default")) option.Values.Insert(0, "default");
        return option;
    }

    static void ReadValues(IniOption option, string text)
    {
        int end = text.IndexOf(". Takes effect");
        foreach (string item in text.Substring(7, (end < 0 ? text.Length : end) - 7).Split(','))
        {
            Match range = Regex.Match(item.Trim(), @"^(-?\d+) to (-?\d+)$");
            if (range.Success)
            {
                int from, to;   // "0 to 30": cada número (como mucho 500, por si el archivo está mal)
                if (int.TryParse(range.Groups[1].Value, out from) && int.TryParse(range.Groups[2].Value, out to))
                    for (long n = from; n <= Math.Min((long)to, from + 500L); n++) option.Values.Add(n.ToString());
            }
            else if (item.Trim().Length > 0) option.Values.Add(item.Trim());
        }
        option.Effect = text.Contains("next start") ? "al reiniciar el juego"
            : text.Contains("renderer's resources") ? "al momento (rehace los gráficos)" : "al momento";
        Match wins = Regex.Match(text, @"(LARP_\w+) wins over it");
        if (wins.Success) option.WinsVar = wins.Groups[1].Value;
    }

    public string ValueOf(string key)
    {
        IniOption option = Options.FirstOrDefault(o => o.Key == key);
        return option == null ? "" : option.Value;
    }

    public bool Has(string key) { return Options.Any(o => o.Key == key); }

    // Cambia solo el valor de "clave = valor", con sus espacios y su comentario.
    public void Set(string key, string value)
    {
        IniOption option = Options.FirstOrDefault(o => o.Key == key);
        if (option == null) { Add(key, value); return; }
        string line = Body(Lines[option.Line]);
        int eq = line.IndexOf('=');
        string after = line.Substring(eq + 1);
        int start = after.Length - after.TrimStart().Length;
        int end = after.IndexOfAny(new[] { ';', '#' });
        if (end < start) end = after.Length;
        int length = after.Substring(start, end - start).TrimEnd().Length;
        Lines[option.Line] = line.Substring(0, eq + 1) + after.Substring(0, start) + Raw(value)
            + after.Substring(start + length) + Ending(Lines[option.Line]);
    }

    // Una clave que el archivo no tiene (vodka no añade las nuevas a un settings.ini
    // antiguo): al final de su sección, como la añade el menú F10 (settings/file.rs).
    void Add(string key, string value)
    {
        string nl = Newline, section = Preset.Section(key);
        if (Lines.Count > 0 && Ending(Lines[Lines.Count - 1]) == "") Lines[Lines.Count - 1] += nl;
        int header = Lines.FindIndex(l => Body(l).Trim() == "[" + section + "]");
        if (header < 0)
        {
            Lines.Add(nl);
            Lines.Add("[" + section + "]" + nl);
            header = Lines.Count - 1;
        }
        int at = header;
        for (int i = header + 1; i < Lines.Count && !Body(Lines[i]).Trim().StartsWith("["); i++)
        {
            string text = Body(Lines[i]).Trim();
            if (text.Length > 0 && text[0] != ';' && text[0] != '#' && text.IndexOf('=') > 0) at = i;
        }
        Lines.Insert(at + 1, Raw(key) + " = " + Raw(value) + nl);
        foreach (IniOption other in Options) if (other.Line > at) other.Line++;
        Options.Add(new IniOption { Section = section, Key = key, Value = value, Line = at + 1 });
    }
}

// El perfil «PS5 Pro» del lanzador oficial de vodka v0.9.2
// (launcher/src/graphics-presets.ts, proDetail). vodka.exe solo conoce series-s y
// series-x: PS5 Pro es Series X con estos valores en settings.ini.
static class Ps5Pro
{
    public const string Id = "ps5-pro";
    public const double MinVramGb = 11.5;   // needsMoreVram: por debajo avisa, sin impedirlo

    public static readonly string[,] Detail =
    {
        { "bvh_quality", "ultra" }, { "rt_directional_shadows", "low" }, { "rt_lod_light_shadows", "on" },
        { "rt_dynamic_shadows", "on" }, { "global_illumination_quality", "high" }, { "reflection_quality", "ultra" },
        { "full_reflections", "on" }, { "mirror_quality", "high" }, { "directional_shadow_quality", "high" },
        { "local_shadow_quality", "high" }, { "shadow_soft_shadows", "high" }, { "directional_screen_space_shadow_quality", "2" },
        { "lighting_quality", "high" }, { "particle_quality", "high" }, { "subsurface_scatter_quality", "high" },
        { "tessellation", "high" }, { "texture_quality", "high" }, { "volumetrics_quality", "high" },
        { "water_quality", "high" }, { "async_compute_enabled", "on" }, { "damage_models_enabled", "on" },
        { "decal_quality", "high" }, { "decoration_resolution_shift", "0" }, { "deepsurface_quality", "high" },
        { "fur_display_quality", "high" }, { "hair_gpu_memory_budget", "high" }, { "hair_simulation_quality", "high" },
        { "texture_streaming_quality", "high" }, { "ped_max_texture_quality", "ultra" }, { "ped_prop_max_texture_quality", "ultra" },
        { "pom_quality", "high" }, { "shadow_alpha_shadow_quality", "high" }, { "shadow_alpha_tinted_shadows", "on" },
        { "shadow_grass_shadows", "high" }, { "shadow_long_shadows", "on" }, { "shadow_particle_shadows", "on" },
        { "tree_tessellation_enabled", "off" }, { "vehicle_max_texture_quality", "ultra" }, { "vehicle_hd_count", "2" },
        { "volumetrics_lighting_quality", "medium" }, { "volumetrics_raymarch_resolution_unclamped", "on" },
        { "water_lighting_quality", "high" }, { "water_simulation_quality", "high" }, { "water_surface_wave_sim_quality", "high" },
        { "weapon_max_texture_quality", "high" }, { "map_msaa", "on" }, { "vrs_enabled", "off" }, { "timecycle_quality", "medium" },
    };

    // Los valores que pone: los de arriba y, solo con NVIDIA, Ray Reconstruction y
    // Reflex en boost (consoleProfileEdit).
    public static Dictionary<string, string> Values(bool nvidia)
    {
        var values = new Dictionary<string, string>();
        for (int i = 0; i < Detail.GetLength(0); i++) values[Detail[i, 0]] = Detail[i, 1];
        values["ray_reconstruction"] = nvidia ? "on" : "default";
        values["reflex"] = nvidia ? "boost" : "default";
        return values;
    }

    // Puesto si más de la mitad del detalle coincide (activeProDetail): así un PS5 Pro
    // con algún ajuste cambiado a mano sigue siendo PS5 Pro.
    public static bool IsOn(Func<string, string> valueOf)
    {
        int same = 0;
        for (int i = 0; i < Detail.GetLength(0); i++) if (valueOf(Detail[i, 0]) == Detail[i, 1]) same++;
        return same * 2 > Detail.GetLength(0);
    }
}

// Los preajustes de calidad del lanzador oficial (graphics-presets.ts, profiles y
// graphicsPresets), con sus textos en español (locales/es.ts). Los sitios de Leonida
// son solo el dibujo de su postal.
class Preset
{
    public string Id, Label, Place, Hint, Mode, Draw, Density;

    static Preset P(string id, string label, string place, string mode, string draw, string density, string hint)
    {
        return new Preset { Id = id, Label = label, Place = place, Mode = mode, Draw = draw, Density = density, Hint = hint };
    }

    public static readonly Preset[] All =
    {
        P("max-fps", "FPS máximos", "Port Gellhorn", "performance", "50%", "40%", "Máximos FPS para GPU de 8 GB. Imagen menos nítida."),
        P("performance", "Rendimiento", "Los Cayos", "balanced", "70%", "50%", "Juego fluido con imagen clara."),
        P("balanced", "Equilibrado", "Grassrivers", "quality", "80%", "75%", "El mejor equilibrio entre nitidez y FPS."),
        P("quality", "Calidad", "Vice City", "quality", "100%", "100%", "Distancia de dibujado y densidad de población máximas, con reescalado nítido."),
    };

    public Dictionary<string, string> Values(bool nvidia, string generator)
    {
        return new Dictionary<string, string>
        {
            { "frame_generator", generator }, { "frame_generation", "2x" },
            { "upscaler", nvidia ? "dlss" : "fsr" }, { "upscaler_mode", Mode },
            { "texture_detail", Id == "max-fps" ? "1 level down" : "full" },
            { "draw_scale", Draw }, { "lod_scale", "default" },
            { "crowd_density", Density }, { "traffic_density", Density },
        };
    }

    public static string ModeName(string mode)
    {
        switch (mode)
        {
            case "native": return "Nativo";
            case "ultra quality": return "Ultra calidad";
            case "quality": return "Calidad";
            case "balanced": return "Equilibrado";
            case "performance": return "Rendimiento";
            case "ultra performance": return "Ultra rendimiento";
            default: return mode;
        }
    }

    // La sección de settings.ini de cada clave de los perfiles (crates/larp-game/src/settings.rs).
    public static string Section(string key)
    {
        string[] picture = { "full_reflections", "ray_reconstruction", "reflex", "frame_generator", "frame_generation", "upscaler", "upscaler_mode", "texture_detail", "draw_scale", "crowd_density", "traffic_density" };
        return picture.Contains(key) ? "picture" : "untested";
    }
}

// Una opción del panel que no está en settings.ini: una variable LARP_* de
// ajustes.txt, o una opción del propio loader (loader.ini). Valores y textos
// sacados del código de vodka v0.9.2.
class Opt
{
    public string Tab, Name, Label, Help, Pattern;   // Pattern: se puede escribir otro valor que cumpla esto
    public string[] Choices;                          // "valor=texto"; valor vacío = sin poner
    public string Ini;                                // la opción de settings.ini que la sustituye, si el archivo la tiene

    public bool InLoaderIni { get { return !Name.StartsWith("LARP_"); } }
    public static string Value(string choice) { return choice.Substring(0, choice.IndexOf('=')); }
    public static string Text(string choice) { return choice.Substring(choice.IndexOf('=') + 1); }

    // Las resoluciones que admite LARP_RESOLUTION (crates/larp-game/src/settings.rs).
    public static readonly string[] VodkaSizes =
    {
        "5120x2160", "5120x1440", "3840x2400", "3840x2160", "3840x1600", "3840x1080", "3440x1440", "2880x1920",
        "2880x1800", "2560x1600", "2560x1440", "2560x1080", "2160x1440", "1920x1200", "1920x1080", "1680x1050",
        "1664x936", "1600x1200", "1600x900", "1440x1080", "1440x900", "1280x960", "1280x800", "1280x720",
    };

    const string Integer = @"^\d+$", Number = @"^-?\d+(\.\d+)?$";
    const string No = "=No", Yes = "1=Sí";

    static Opt O(string tab, string name, string label, string help, string pattern, params string[] choices)
    {
        return new Opt { Tab = tab, Name = name, Label = label, Help = help, Pattern = pattern, Choices = choices };
    }

    Opt NowIn(string ini) { Ini = ini; return this; }

    public static readonly List<Opt> All = new List<Opt>
    {
        O("General", "consola", "Consola", "Series S pide menos VRAM: la recomendada con 10 GB o menos. Series X añade detalle. "
            + "PS5 Pro es el perfil de máxima calidad de vodka 0.9.2 (12 GB de VRAM o más): el juego arranca como Series X, con 48 ajustes gráficos de settings.ini puestos por ti; "
            + "en NVIDIA activa también Ray Reconstruction (necesita dlss\\nvngx_dlssd.dll) y Reflex en boost. Al volver a otra consola, el panel deshace esos ajustes.", null,
            "series-s=Series S", "series-x=Series X", Ps5Pro.Id + "=PS5 Pro"),
        O("General", "LARP_RESOLUTION", "Resolución de salida", "Tamaño de la imagen, al arrancar. En la lista, las de tus monitores y las demás que admite vodka: cualquier otra la ignora.",
            @"^\d+x\d+$", "=Por defecto (la del juego)"),
        O("General", "saltar_intro", "Saltar vídeos de inicio", "Pasa -skipToIIS al juego: va directo a la pantalla de título.", null, "0=No", "1=Sí"),
        O("General", "LARP_GAME_LANGUAGE", "Idioma del juego", "Idioma de textos y subtítulos.", null,
            "=El de Windows", "es-ES=Español (España)", "es-MX=Español (Latinoamérica)", "en-US=English", "fr-FR=Français", "de-DE=Deutsch",
            "it-IT=Italiano", "pt-BR=Português (Brasil)", "pt-PT=Português (Portugal)", "ru-RU=Русский", "pl-PL=Polski", "ko-KR=한국어",
            "zh-CN=简体中文", "zh-TW=繁體中文"),
        O("General", "LARP_DLSS_PRESET", "Preset de DLSS", "Modelo de DLSS Super Resolution. Automático elige según el modo de escalado. vodka 0.9.2 ya no admite los presets de la A a la E.", null,
            "=Automático", "M=M", "L=L", "K=K", "J=J"),
        O("General", "usar_mfg", "Usar MFG-Unlocker si está", "Generación de fotogramas DLSS de 2x a 4x en RTX 20/30/40 con mfg\\MFGUnlocker.dll. Las RTX 50 no lo necesitan.", null,
            "1=Sí", "0=No"),
        O("General", "LARP_PERF_OVERLAY", "Overlay de rendimiento", "FPS, tiempo de fotograma y VRAM en pantalla. F9 lo cambia durante la partida.", null,
            No, "mini=Simple", "1=Completo").NowIn("perf_overlay"),
        O("General", "LARP_HIDE_PIPELINE_BANNER", "Ocultar la barra «Compiling pipelines»", "Oculta la barra de progreso; la compilación sigue en segundo plano.", null, No, Yes),
        O("General", "LARP_ULTRAWIDE", "Ultrawide (VI-Ultrawide)", "Juega a la resolución propia del monitor (21:9, 32:9) con el HUD ajustado. Sus opciones están en ultrawide\\uw-options.ini.", null, No, Yes),
        O("General", "LARP_NO_TEARING", "Sin tearing", "vodka presenta con tearing (menos latencia, G-SYNC/FreeSync). Actívalo si ves una línea de corte horizontal.", null, No, Yes),
        O("General", "LARP_VSYNC", "VSync", "Sincroniza cada imagen con el refresco de la pantalla.", null, No, Yes),
        O("General", "LARP_DISPLAY", "Pantalla del juego", "En qué monitor se abre el juego.", null, "=La última que usó", "primary=La principal"),
        O("General", "LARP_NO_LETTERBOX", "Quitar las bandas negras", "Quita las bandas negras de las escenas. Solo con el ejecutable 1.0.2.1 del juego.", null, No, Yes),

        O("Mando", "LARP_DUALSENSE", "Lectura del DualSense", "Lee los mandos PlayStation directamente (gatillos, luz, hápticos).", null,
            "=Automática", "1=Siempre, junto a los Xbox", "native=Nativa (prefiere el lector de vodka a SDL)", "0=Nunca"),
        O("Mando", "LARP_DS_TRIGGERS", "Gatillos adaptativos", "Los efectos de gatillo de PS5 en L2/R2 (resistencia de las armas, el acelerador).", null,
            "=Automáticos (con mando PlayStation)", "0=Desactivados", "1=Forzados (curva PS5 también en mandos Xbox)"),
        O("Mando", "LARP_DS_TRIGGER_STRENGTH", "Dureza de los gatillos", "", null, "=Fuerte (PS5)", "medium=Media", "weak=Suave", "off=Sin resistencia").NowIn("controller_trigger_strength"),
        O("Mando", "LARP_DS_HAPTICS", "Vibración háptica", "Los efectos hápticos de PS5 en el mando.", null,
            "=Automática", "0=Desactivada"),
        O("Mando", "LARP_DS_LIGHTBAR", "Barra de luz", "Dinámica: la pone el juego (las luces de policía, etc.). También admite un color #RRGGBB.", @"^#?[0-9A-Fa-f]{6}$",
            "=Dinámica (el juego)", "off=Apagada", "blue=Azul", "red=Roja", "amber=Ámbar", "magenta=Magenta", "white=Blanca").NowIn("controller_light_bar_color"),
        O("Mando", "LARP_MNK", "Ratón y teclado", "Las teclas están en bindings.ini, junto a vodka.exe (o en el menú F10 › Controls).", null,
            "=Activados", "0=Desactivados"),
        O("Mando", "LARP_PROMPTS", "Iconos de botones", "Los iconos de botones en pantalla. Por defecto, lo que diga Prompts en bindings.ini.", null,
            "=Según bindings.ini", "auto=Automático", "keys=Teclado", "playstation=PlayStation", "xbox=Xbox"),
        O("Mando", "LARP_HIDE_PAD_CURSOR", "Ocultar el puntero con el mando", "Oculta el puntero del ratón mientras usas el mando.", null, No, Yes),

        O("Avanzado", "stream_budget", "Presupuesto de streaming (MB)", "--stream-budget: baja los presupuestos de texturas y geometría que el juego carga.", @"^[1-9]\d*$", "=No pasar"),
        O("Avanzado", "card_budget", "VRAM para vodka (MB)", "--card-budget: la VRAM que vodka cree tener, si es menor que la real.", @"^[1-9]\d*$", "=No pasar"),
        O("Avanzado", "LARP_DLSS_INT8", "DLSS INT8 (solo RTX 20/30)", "Acelerador INT8 para DLSS en RTX 20/30. Necesita la carpeta dlss-int8\\.", null,
            "=Desactivado", "auto-precision=Automático, precisión", "auto-performance=Automático, rendimiento", "m-int8=Preset M, precisión",
            "m-perf=Preset M, rendimiento", "l-int8=Preset L, precisión", "l-perf=Preset L, rendimiento"),
        O("Avanzado", "LARP_RR_PRESET", "Preset de Ray Reconstruction", "Automático usa el F, o el E si el driver de NVIDIA es anterior al 580. vodka 0.9.2 solo admite D, E y F.", null,
            "=Automático (F)", "e=E", "d=D", "default=El de NVIDIA"),
        O("Avanzado", "LARP_DLSS_KEEP_SR", "Mantener Super Resolution con RR", "No: libera Super Resolution mientras Ray Reconstruction está activo (menos VRAM; los cambios tardan más). Automático decide según la VRAM libre.", null,
            "=Automático", "1=Sí", "0=No"),
        O("Avanzado", "LARP_RR_PREWARM_SR", "Preparar el escalador de reserva", "No: no lo crea por adelantado (menos VRAM).", null, "=Sí", "0=No"),
        O("Avanzado", "LARP_ASYNC_COMPUTE", "Cómputo asíncrono", "La cola de cómputo asíncrono de la gráfica.", null, "=Activado", "0=Desactivado"),
        O("Avanzado", "LARP_SUBRENDER_WORKERS", "Hilos de grabación", "Sin poner, los que vodka decida.", null, "=Por defecto", "5=5", "6=6", "7=7", "8=8"),
        O("Avanzado", "LARP_LAZY_PIPELINES", "Pipelines perezosos", "No prepara la lista completa de pipelines al arrancar: arranca antes, con más tirones la primera vez.", null, No, Yes),
        O("Avanzado", "LARP_IN_WORLD_PIPELINE_WORKERS", "Hilos de pipelines en partida", "Un número; como mucho, los del arranque.", Integer, "=Por defecto"),
        O("Avanzado", "LARP_KEEP_GRAPHICS_PIPELINES", "Pipelines en RAM", "Guarda más pipelines en RAM: arranque más lento y más memoria.", null,
            "=Selectivo", "base=Base", "all=Todos (con variantes)"),
        O("Avanzado", "LARP_MIP_BIAS", "Sesgo de mips", "Se suma al del juego. Automático: el consejo de NVIDIA para DLSS (solo con DLSS/FSR). También un número: negativo, más nítido; positivo, más borroso.", Number,
            "=Por defecto", "auto=Automático", "auto-soft=Automático suave", "off=Desactivado"),
        O("Avanzado", "LARP_KEPT_MIPS_MB", "Mips conservados (MiB)", "", Integer, "=Por defecto"),
        O("Avanzado", "LARP_DSTORAGE_CACHE_GB", "Caché de DirectStorage (GB)", "Tope de la caché en disco.", Integer, "=Por defecto"),
        O("Avanzado", "LARP_DS_TOUCHPAD", "Panel táctil del DualSense", "", null, "=Completo", "map=Solo el mapa", "swipes=Solo los gestos", "split=Dividido", "off=Desactivado").NowIn("controller_touchpad"),
        O("Avanzado", "LARP_HAPTICS_GAIN_DB", "Ganancia háptica (dB)", "De -24 a +24 dB sobre la del juego. Sin poner, 0.", Number, "=Por defecto (0)"),
        O("Avanzado", "LARP_MOUSE_RAW_THREAD", "Hilo de ratón raw", "", null, "=Activado", "0=Desactivado"),
        O("Avanzado", "LARP_PIPELINE_BANNER", "Barra de pipelines", "", null, "=Siempre", "startup=Solo al arrancar"),
        O("Avanzado", "LARP_HDR_PAPER_WHITE", "HDR: brillo del HUD (nits)", "De 80 a 500. Sin poner, 150. Solo con HDR.", Integer, "=Por defecto (150)").NowIn("hdr_paper_white"),
        O("Avanzado", "LARP_HDR_MAX_NITS", "HDR: brillo máximo (nits)", "De 200 a 10000. Sin poner, el que dice el monitor. Solo con HDR.", Integer, "=Por defecto"),
        O("Avanzado", "LARP_WEATHER_FIX", "Arreglo del tiempo (experimental)", "Corrige climas atascados y el avance de las estaciones.", null, No, Yes),
        O("Avanzado", "LARP_NO_MODS", "Cargar mods", "Los .dll y .asi de la carpeta mods\\ junto a vodka.exe. Tienen acceso total al PC.", null, "=Sí", "1=No"),
    };
}

// Un control del panel y dónde se guarda su valor.
class Field
{
    public string Store, Key, Original, Default;   // Store: ruta, loader, ajustes o settings; Default null: no se restaura
    public Func<string> Get;
    public Action<string> Set;
    public Func<string, string> Check;              // el error del valor, o null
}

// El ajuste 0x001ABC0F (shader heap) del perfil de NVIDIA que tiene vodka.exe,
// por NVAPI DRS como crates/larp-gpu/src/nvprofile.rs, pero escribiendo el valor
// exacto: vodka lo combina con OR (valor | 0x40000000) y el loader no.
static class Nvidia
{
    const uint Setting = 0x001ABC0F;
    const string OwnProfile = "larp";   // donde vodka mete vodka.exe si no está en ningún perfil
    const int SettingNotFound = -160, ProfileNotFound = -163, ExeNotFound = -166;

    // nvapi64.dll solo exporta esta función: da las demás por su número
    // (nvapi_interface.h de NVIDIA; los de nvprofile.rs, más GetProfileInfo y
    // DeleteProfileSetting).
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Initialize();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateSession(out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OnSession(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FindApplication(IntPtr session, [In] byte[] path, out IntPtr profile, [In, Out] byte[] application);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetProfile(IntPtr session, [In] byte[] nameOrInfo, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OnProfile(IntPtr session, IntPtr profile, [In, Out] byte[] data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetSetting(IntPtr session, IntPtr profile, uint id, [In, Out] byte[] setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DeleteSetting(IntPtr session, IntPtr profile, uint id);

    class NvError : Exception
    {
        public readonly int Status;
        public NvError(string message, int status) : base(message) { Status = status; }
    }

    static T Api<T>(uint id) where T : class
    {
        IntPtr function = QueryInterface(id);
        if (function == IntPtr.Zero) throw new NvError("NVAPI no tiene la función 0x" + id.ToString("X8"), 1);
        return Marshal.GetDelegateForFunctionPointer(function, typeof(T)) as T;
    }

    static void Check(int status, string call)
    {
        if (status == 0) return;
        string why = status == -137 ? " (faltan permisos de administrador)" : status == -6 ? " (no hay gráfica NVIDIA)" : "";
        throw new NvError(call + " devolvió " + status + why, status);
    }

    // Las estructuras de NVAPI como bytes: el tamaño, con la versión 1 delante.
    // NVDRS_PROFILE: 4116 bytes, nombre en +4. NVDRS_APPLICATION: 12296, nombre
    // en +8. NVDRS_SETTING: 12320, id en +4100, tipo en +4104, valor en +8220.
    static byte[] Struct(int size)
    {
        var bytes = new byte[size];
        BitConverter.GetBytes((uint)size | 1u << 16).CopyTo(bytes, 0);
        return bytes;
    }

    // NvAPI_UnicodeString: 2048 caracteres UTF-16, con su cero al final.
    static byte[] Text(string text)
    {
        var bytes = new byte[4096];
        Encoding.Unicode.GetBytes(text).CopyTo(bytes, 0);
        return bytes;
    }

    class Session : IDisposable
    {
        public readonly IntPtr H;
        public Session()
        {
            Check(Api<Initialize>(0x0150E828)(), "NvAPI_Initialize");
            Check(Api<CreateSession>(0x0694D52E)(out H), "NvAPI_DRS_CreateSession");
            Check(Api<OnSession>(0x375DBD6B)(H), "NvAPI_DRS_LoadSettings");
        }
        public void Dispose() { Api<OnSession>(0xDAD9CFF8)(H); }
    }

    // El perfil que tiene vodka.exe (por su ruta; el driver también lo encuentra
    // por el nombre del archivo).
    static int FindVodka(Session s, out IntPtr profile)
    {
        return Api<FindApplication>(0xEEE566B2)(s.H, Text(Program.VodkaExe), out profile, Struct(12296));
    }

    public class State { public string Error, Profile; public uint? Value; }

    // Solo lee: no necesita permisos de administrador.
    public static State Read()
    {
        var state = new State();
        try
        {
            using (var s = new Session())
            {
                IntPtr profile;
                int found = FindVodka(s, out profile);
                if (found == ExeNotFound) return state;   // en ningún perfil
                Check(found, "NvAPI_DRS_FindApplicationByName");
                byte[] info = Struct(4116);
                Check(Api<OnProfile>(0x61CD6FD6)(s.H, profile, info), "NvAPI_DRS_GetProfileInfo");
                state.Profile = Encoding.Unicode.GetString(info, 4, 4096).Split('\0')[0];
                byte[] setting = Struct(12320);
                int status = Api<GetSetting>(0x73BF8338)(s.H, profile, Setting, setting);
                if (status == SettingNotFound) return state;
                Check(status, "NvAPI_DRS_GetSetting");
                if (BitConverter.ToUInt32(setting, 4104) != 0) throw new NvError("el ajuste no es un número (DWORD)", 1);
                state.Value = BitConverter.ToUInt32(setting, 8220);
            }
        }
        catch (DllNotFoundException) { state.Error = "no hay nvapi64.dll: este PC no tiene gráfica NVIDIA o le falta su driver."; }
        catch (NvError e) { state.Error = e.Message; }
        catch (Exception e) { state.Error = e.Message; }
        return state;
    }

    // Lo que hace la copia elevada: pone el valor exacto (o lo borra) en el
    // perfil que tiene vodka.exe; si no está en ninguno, lo mete en "larp" (y crea
    // ese perfil si no existe), como vodka. Devuelve 0, o el error de NVAPI.
    public static int Write(string value)
    {
        if (value != "0x40000000" && value != "0x80000000" && value != "borrar") return 1;
        try
        {
            using (var s = new Session())
            {
                IntPtr profile;
                int found = FindVodka(s, out profile);
                if (found == ExeNotFound)
                {
                    if (value == "borrar") return 0;   // ningún perfil lo cambia: ya es el de fábrica
                    int status = Api<GetProfile>(0x7E4A9A0B)(s.H, Text(OwnProfile), out profile);
                    if (status == ProfileNotFound)
                    {
                        byte[] info = Struct(4116);
                        Encoding.Unicode.GetBytes(OwnProfile).CopyTo(info, 4);
                        Check(Api<GetProfile>(0xCC176068)(s.H, info, out profile), "NvAPI_DRS_CreateProfile");
                    }
                    else Check(status, "NvAPI_DRS_FindProfileByName");
                    byte[] application = Struct(12296);
                    Encoding.Unicode.GetBytes("vodka.exe").CopyTo(application, 8);
                    Check(Api<OnProfile>(0x4347A9DE)(s.H, profile, application), "NvAPI_DRS_CreateApplication");
                }
                else Check(found, "NvAPI_DRS_FindApplicationByName");

                if (value == "borrar")
                {
                    int status = Api<DeleteSetting>(0xE4A26362)(s.H, profile, Setting);
                    if (status != SettingNotFound) Check(status, "NvAPI_DRS_DeleteProfileSetting");
                }
                else
                {
                    byte[] setting = Struct(12320);
                    BitConverter.GetBytes(Setting).CopyTo(setting, 4100);   // el tipo (+4104) queda en 0: DWORD
                    BitConverter.GetBytes(Convert.ToUInt32(value, 16)).CopyTo(setting, 8220);
                    Check(Api<OnProfile>(0x577DD202)(s.H, profile, setting), "NvAPI_DRS_SetSetting");
                }
                Check(Api<OnSession>(0xFCBC7E14)(s.H), "NvAPI_DRS_SaveSettings");
            }
            return 0;
        }
        catch (NvError e) { return e.Status; }
        catch (Exception) { return 1; }
    }

    public static string Describe(uint? value)
    {
        if (value == null) return "512 MB (de fábrica: el perfil no tiene el ajuste)";
        return (value.Value >> 20) + " MB (0x" + value.Value.ToString("X8") + ")";
    }
}

// La gráfica y los monitores.
static class Gpu
{
    public class Adapter { public string Name; public double VramGb; public bool Nvidia; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AdapterDesc   // DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
    delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);
    delegate int GetDesc1(IntPtr adapter, out AdapterDesc desc);
    delegate uint Release(IntPtr unknown);

    // Un método COM por su posición en la tabla del objeto.
    static T Method<T>(IntPtr com, int slot) where T : class
    {
        IntPtr function = Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(function, typeof(T)) as T;
    }

    // Las gráficas de verdad, por DXGI como el lanzador oficial (WMI da mal la
    // VRAM). Posiciones: IUnknown::Release 2, IDXGIFactory1::EnumAdapters1 12,
    // IDXGIAdapter1::GetDesc1 10.
    public static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");   // IDXGIFactory1
        IntPtr factory, adapter;
        if (CreateDXGIFactory1(ref iid, out factory) != 0) return list;
        for (uint i = 0; Method<EnumAdapters1>(factory, 12)(factory, i, out adapter) == 0; i++)
        {
            AdapterDesc d;
            bool real = Method<GetDesc1>(adapter, 10)(adapter, out d) == 0 && (d.Flags & 2) == 0   // 2: la de software
                && ((ulong)d.DedicatedVideoMemory > 0 || d.VendorId == 0x10DE || d.VendorId == 0x1002 || d.VendorId == 0x8086);
            if (real) list.Add(new Adapter { Name = d.Description, VramGb = (ulong)d.DedicatedVideoMemory / 1073741824.0, Nvidia = d.VendorId == 0x10DE });
            Method<Release>(adapter, 2)(adapter);
        }
        Method<Release>(factory, 2)(factory);
        return list;
    }

    // La generación de una NVIDIA por su nombre (hardware.rs, adapter_family), o "".
    public static string Architecture(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("rtx"))
            foreach (string word in lower.Split(' '))
                if (word == "blackwell" || word == "ada") return word;
                else if (word == "quadro") return "turing";
        string[,] models = { { "titanrtx", "turing" }, { "rtxa", "ampere" }, { "rtx2050", "ampere" }, { "rtx20", "turing" }, { "gtx16", "turing" }, { "rtx30", "ampere" }, { "rtx40", "ada" }, { "rtx50", "blackwell" } };
        for (int i = 0; i < models.GetLength(0); i++) if (lower.Replace(" ", "").Contains(models[i, 0])) return models[i, 1];
        return "";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode   // DEVMODEW, 220 bytes
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, ref DevMode devMode);

    // La resolución de cada monitor, como opciones "valor=texto": los monitores
    // salen de Screen.AllScreens y su modo actual se pide a Windows, porque
    // Screen.Bounds viene reducido si Windows amplía el texto (125 %, 150 %).
    public static string[] Monitors()
    {
        var list = new List<string>();
        foreach (Screen screen in Screen.AllScreens)
        {
            var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
            bool ok = EnumDisplaySettings(screen.DeviceName, -1, ref mode);   // -1: el modo actual
            string size = ok ? mode.PelsWidth + "x" + mode.PelsHeight : screen.Bounds.Width + "x" + screen.Bounds.Height;
            list.Add(size + "=" + size + ", monitor " + (list.Count + 1) + (screen.Primary ? " (principal)" : ""));
        }
        return list.ToArray();
    }
}

// Las DLL que fija scripts\get-runtimes.ps1 y si las que hay son esas.
static class Runtimes
{
    // {componente, archivo relativo a esta carpeta, SHA-256}, o null sin el script.
    public static List<string[]> Pinned()
    {
        string script = Path.Combine(Program.Here, @"scripts\get-runtimes.ps1");
        if (!File.Exists(script)) return null;
        var list = new List<string[]>();
        string label = "", folder = "";
        foreach (string line in File.ReadAllLines(script))
        {
            Match m = Regex.Match(line, @"^    (\w+) = @\{");
            if (m.Success) { label = m.Groups[1].Value; folder = ""; continue; }
            m = Regex.Match(line, @"^\s*Label = '([^']*)'");
            if (m.Success) { label = m.Groups[1].Value; continue; }
            m = Regex.Match(line, @"^\s*Folder = '([^']*)'");
            if (m.Success) { folder = m.Groups[1].Value; continue; }
            m = Regex.Match(line, @"New-RuntimeFile '([^']+\.dll)' '([0-9A-Fa-f]{64})'");
            if (m.Success) list.Add(new[] { label, Path.Combine(folder, m.Groups[1].Value.Replace('/', '\\')), m.Groups[2].Value });
        }
        return list;
    }

    public static string Check(string relative, string sha256)
    {
        string file = Path.Combine(Program.Here, relative);
        if (!File.Exists(file)) return "falta";
        try { return Compare(file, sha256); }
        catch (IOException) { return "no se puede leer ahora"; }
        catch (UnauthorizedAccessException) { return "sin permiso para leerlo"; }
    }

    static string Compare(string file, string sha256)
    {
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var hash = SHA256.Create())
        {
            string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
            return actual.Equals(sha256, StringComparison.OrdinalIgnoreCase) ? "correcto" : "distinto (SHA-256 " + actual.Substring(0, 16) + "…)";
        }
    }
}

// ---- El aspecto ----

// Colores del tema «leonida» del lanzador oficial (launcher/src/theme.css), letras
// y medidas. Todo se mide en píxeles a 100 % y S() lo pasa a la escala de Windows.
static class Look
{
    public static readonly Color Bg = Rgb(0x120A0D), Raised = Rgb(0x1C1015), Surface = Rgb(0x28171E), Hover = Rgb(0x362029),
        Border = Rgb(0x472A36), Strong = Rgb(0x754356), Ink = Rgb(0xFFF5EE), Muted = Rgb(0xD1AEB9), Faint = Rgb(0xA57F8B),
        Accent = Rgb(0xFF9442), OnAccent = Rgb(0x1A0A04), Pink = Rgb(0xFF4D8D), Ok = Rgb(0x34E0B8), Warn = Rgb(0xFFD166), Danger = Rgb(0xFF6A8C);

    public static float K = 1;
    public static Font Body, Bold, Small, Head, Title, Icons;

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string app, string ids);

    // Antes de crear la primera ventana: sin esto Windows estira el panel (borroso)
    // en pantallas al 125 % o 150 %. Solo se llama si se abre el panel.
    public static void Start(float scale = 0)
    {
        if (scale == 0)
        {
            SetProcessDPIAware();
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96;
        }
        Application.SetCompatibleTextRenderingDefault(false);   // las etiquetas miden el texto igual que Look.Height
        K = scale;
        Body = Letter(13, FontStyle.Regular, "Segoe UI");
        Bold = Letter(13, FontStyle.Regular, "Segoe UI Semibold", "Segoe UI");
        Small = Letter(12, FontStyle.Regular, "Segoe UI");
        Head = Letter(19, FontStyle.Regular, "Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI Semibold");
        Title = Letter(28, FontStyle.Regular, "Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI Semibold");
        Icons = Letter(16, FontStyle.Regular, "Segoe MDL2 Assets");
    }

    public static int S(float pixels) { return (int)Math.Round(pixels * K); }
    public static Color Rgb(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }

    public static Color Mix(Color a, Color b, double t)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    // La primera de esas letras que tenga este Windows.
    public static Font Letter(float pixels, FontStyle style, params string[] families)
    {
        foreach (string family in families)
        {
            var font = new Font(family, pixels * K, style, GraphicsUnit.Pixel);
            if (font.Name.Equals(family, StringComparison.OrdinalIgnoreCase)) return font;
            font.Dispose();
        }
        return new Font(FontFamily.GenericSansSerif, pixels * K, style, GraphicsUnit.Pixel);
    }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Box(Graphics g, RectangleF r, float radius, Color fill, Color line, float width = 1)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        r.Inflate(-width / 2, -width / 2);
        using (GraphicsPath path = Round(r, radius))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(line, width))
        {
            g.FillPath(brush, path);
            if (line.A > 0) g.DrawPath(pen, path);
        }
    }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    public static int Height(string text, Font font, int width) { return text == "" ? 0 : TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), Wrap).Height; }

    // Escribe un párrafo y devuelve dónde acaba.
    public static int Paragraph(Graphics g, string text, Font font, Color color, int x, int y, int width)
    {
        int height = Height(text, font, width);
        TextRenderer.DrawText(g, text, font, new Rectangle(x, y, width, height), color, Wrap);
        return y + height;
    }

    public static void Line(Graphics g, string text, Font font, Color color, Rectangle r, TextFormatFlags flags = TextFormatFlags.Left)
    {
        TextRenderer.DrawText(g, text, font, r, color, flags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    // La flecha de un desplegable.
    public static void Arrow(Graphics g, int width, int height)
    {
        float x = width - 14 * K, y = height / 2f - 1 * K, d = 4 * K;
        using (var pen = new Pen(Muted, 1.6f * K)) g.DrawLines(pen, new[] { new PointF(x - d, y - d / 2), new PointF(x, y + d / 2), new PointF(x + d, y - d / 2) });
    }

    // Barra de título oscura (Windows 10 2004 o posterior) y de este color (Windows 11).
    public static void DarkTitle(Form form)
    {
        int on = 1, color = ColorTranslator.ToWin32(Raised);
        try
        {
            DwmSetWindowAttribute(form.Handle, 20, ref on, 4);
            DwmSetWindowAttribute(form.Handle, 35, ref color, 4);
        }
        catch (DllNotFoundException) { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, string l);

    // El texto gris de una caja vacía (EM_SETCUEBANNER).
    public static void Placeholder(TextBox box, string text) { box.HandleCreated += delegate { SendMessage(box.Handle, 0x1501, new IntPtr(1), text); }; }

    // Barras de desplazamiento oscuras. Donde Windows no las tenga, quedan las normales.
    public static void DarkScroll(Control control)
    {
        control.HandleCreated += delegate { DarkScroll(control.Handle); };
    }

    public static void DarkScroll(IntPtr window) { SetWindowTheme(window, "DarkMode_Explorer", null); }
}

// La base de todo lo que se pulsa: un botón pintado aquí, con teclado y foco normales.
abstract class Pressable : Button
{
    protected bool Hot, Down;
    bool on;

    protected Pressable()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }

    // Elegido, en los que funcionan como una opción de varias.
    public bool On
    {
        get { return on; }
        set
        {
            if (on == value) return;
            on = value;
            Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }

    // Su valor, para lectores de pantalla.
    protected virtual string Said { get { return ""; } }

    protected bool Ringed { get { return Focused && ShowFocusCues; } }

    protected override void OnMouseEnter(EventArgs e) { Hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected sealed override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent == null ? Look.Bg : Parent.BackColor);
        Draw(e.Graphics);
    }

    protected abstract void Draw(Graphics g);

    protected override AccessibleObject CreateAccessibilityInstance() { return new Access(this); }

    class Access : ControlAccessibleObject
    {
        readonly Pressable owner;
        public Access(Pressable owner) : base(owner) { this.owner = owner; }
        public override AccessibleStates State { get { return base.State | (owner.On && owner.AccessibleRole != AccessibleRole.Default ? AccessibleStates.Checked : AccessibleStates.None); } }
        public override string Value { get { return owner.Said; } }
        public override string DefaultAction { get { return "Pulsar"; } }
        public override void DoDefaultAction() { owner.PerformClick(); }
    }
}

// Un botón corriente; Main: el de Jugar. On: hay algo que guardar.
class LeoButton : Pressable
{
    public bool Main;

    protected override void Draw(Graphics g)
    {
        var r = new Rectangle(0, 0, Width, Height);
        if (Main)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color a = Look.Accent, b = Look.Pink;
            if (Hot) { a = Look.Mix(a, Color.White, .18); b = Look.Mix(b, Color.White, .18); }
            if (Down) { a = Look.Mix(a, Color.Black, .15); b = Look.Mix(b, Color.Black, .15); }
            using (GraphicsPath path = Look.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), Look.S(8)))
            using (var brush = new LinearGradientBrush(r, a, b, 20f)) g.FillPath(brush, path);
        }
        else
        {
            Color fill = !Enabled ? Look.Bg : Down ? Look.Raised : Hot ? Look.Hover : Look.Surface;
            Look.Box(g, r, Look.S(6), fill, On ? Look.Accent : Enabled ? Look.Strong : Look.Border);
        }
        if (Ringed) Look.Box(g, RectangleF.Inflate(r, -3 * Look.K, -3 * Look.K), Look.S(5), Color.Transparent, Main ? Look.OnAccent : Look.Accent, 2 * Look.K);
        Look.Line(g, Text, Main ? Look.Head : Look.Bold, Main ? Look.OnAccent : Enabled ? Look.Ink : Look.Faint, r, TextFormatFlags.HorizontalCenter);
    }
}

// Una entrada del menú de la izquierda.
class NavButton : Pressable
{
    public string Icon = "";

    protected override void Draw(Graphics g)
    {
        if (On || Hot || Ringed)
            Look.Box(g, new RectangleF(Look.S(10), Look.S(1), Width - Look.S(20), Height - Look.S(2)), Look.S(6), On ? Look.Hover : Look.Surface, Ringed ? Look.Accent : Color.Transparent, Ringed ? 2 * Look.K : 1);
        Color ink = On ? Look.Ink : Look.Muted;
        if (Look.Icons.Name == "Segoe MDL2 Assets")
            Look.Line(g, Icon, Look.Icons, On ? Look.Accent : Look.Faint, new Rectangle(Look.S(22), Look.S(1), Look.S(26), Height), TextFormatFlags.NoPadding);
        Look.Line(g, Text, On ? Look.Bold : Look.Body, ink, new Rectangle(Look.S(50), 0, Width - Look.S(64), Height));
    }
}

// Una consola, como matrícula de Leonida.
class Plate : Pressable
{
    public string Caption = "", Sticker = "";
    Font small, big, tiny;

    protected override void Draw(Graphics g)
    {
        if (big == null)
        {
            small = Look.Letter(13, FontStyle.Regular, "Bahnschrift SemiBold", "Bahnschrift", "Segoe UI Semibold");
            big = Look.Letter(44, FontStyle.Regular, "Bahnschrift SemiBold Condensed", "Bahnschrift", "Impact");
            tiny = Look.Letter(11, FontStyle.Regular, "Segoe UI Semibold", "Segoe UI");
        }
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double off = On ? 0 : Hot ? .45 : .64;   // apagada si no es la elegida
        Func<int, Color> tone = rgb => Look.Mix(Look.Rgb(rgb), Look.Raised, off);
        float edge = 4 * Look.K;
        var r = new RectangleF(edge, edge, Width - edge * 2, Height - edge * 2);
        if (On || Ringed) Look.Box(g, new RectangleF(0, 0, Width, Height), Look.S(12), Color.Transparent, Ringed && !On ? Look.Ink : Look.Accent, 2 * Look.K);
        using (GraphicsPath path = Look.Round(r, Look.S(9)))
        using (var paper = new LinearGradientBrush(r, Color.White, Color.White, 90f))
        {
            paper.InterpolationColors = new ColorBlend { Colors = new[] { tone(0xFFF8F0), tone(0xFFEBD8), tone(0xFFB98A), tone(0xFF8FA0) }, Positions = new[] { 0f, .5f, .84f, 1f } };
            g.FillPath(paper, path);
        }
        // El sol detrás de los números, como las naranjas de las matrículas de Florida.
        float sun = r.Height * .62f;
        using (var brush = new SolidBrush(Color.FromArgb(95, tone(0xFFA24D)))) g.FillEllipse(brush, r.X + (r.Width - sun) / 2, r.Y + (r.Height - sun) / 2, sun, sun);
        Look.Box(g, RectangleF.Inflate(r, -3 * Look.K, -3 * Look.K), Look.S(7), Color.Transparent, tone(0x9C2F62), 1.5f * Look.K);
        using (var hole = new SolidBrush(Look.Bg))
            foreach (float x in new[] { r.X + r.Width * .17f, r.X + r.Width * .83f })
                g.FillEllipse(hole, x - 5 * Look.K, r.Y + 9 * Look.K, 10 * Look.K, 6 * Look.K);
        using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        using (var ink = new SolidBrush(tone(0x7A1748)))
        using (var light = new SolidBrush(Color.FromArgb(150, tone(0xFFFFFF))))
        {
            g.DrawString("LEONIDA", small, ink, new RectangleF(r.X, r.Y + 5 * Look.K, r.Width, 16 * Look.K), center);
            var middle = new RectangleF(r.X - 10, r.Y + 21 * Look.K, r.Width + 20, 50 * Look.K);
            middle.Offset(1.5f * Look.K, 1.5f * Look.K);
            g.DrawString(Text, big, light, middle, center);
            middle.Offset(-1.5f * Look.K, -1.5f * Look.K);
            g.DrawString(Text, big, ink, middle, center);
            g.DrawString(Caption, tiny, ink, new RectangleF(r.X, r.Bottom - 22 * Look.K, r.Width, 16 * Look.K), center);
            if (Sticker == "") return;
            // La pegatina de la esquina.
            float w = g.MeasureString(Sticker, tiny).Width + 8 * Look.K;
            var tag = new RectangleF(r.Right - w - 1 * Look.K, r.Y - 3 * Look.K, w, 17 * Look.K);
            Look.Box(g, tag, 3 * Look.K, Look.Mix(Look.Warn, Look.Raised, On ? 0 : .12), Look.OnAccent);
            using (var dark = new SolidBrush(Look.OnAccent)) g.DrawString(Sticker, tiny, dark, tag, center);
        }
    }
}

// Un preajuste de calidad, como postal de un sitio de Leonida.
class Postcard : Pressable
{
    public string Place = "", Id = "";
    Bitmap art;
    Font script, from;

    protected override void Draw(Graphics g)
    {
        float edge = 4 * Look.K;
        int caption = Look.S(26);
        var card = new Rectangle((int)edge, (int)edge, Width - 2 * (int)edge, Height - caption - 2 * (int)edge);
        int white = Look.S(5);
        var picture = Rectangle.Inflate(card, -white, -white);
        if (picture.Width < 8 || picture.Height < 8) return;
        if (art == null || art.Size != picture.Size)
        {
            if (art != null) art.Dispose();
            art = Art.Postcard(Id, picture.Width, picture.Height);
            float size = Math.Min(1.3f, picture.Width / 150f / Look.K);
            script = Look.Letter(17 * size, FontStyle.Bold, "Segoe Script", "Segoe Print", "Segoe UI");
            from = Look.Letter(10 * size, FontStyle.Bold, "Segoe Script", "Segoe Print", "Segoe UI");
        }
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var paper = new SolidBrush(Look.Rgb(0xFFF1E3))) g.FillRectangle(paper, card);
        g.DrawImageUnscaled(art, picture.Location);
        if (Place != "")
        {
            Write(g, "Saludos desde", from, picture.X + Look.S(5), picture.Y + Look.S(4));
            Write(g, Place, script, picture.X + Look.S(4), picture.Y + Look.S(4) + from.Height * .7f);
        }
        if (!On)
            using (var shade = new SolidBrush(Color.FromArgb(!Enabled ? 190 : Hot ? 70 : 120, Look.Bg))) g.FillRectangle(shade, card);
        if (On || Ringed) Look.Box(g, new RectangleF(0, 0, Width, Height - caption), Look.S(5), Color.Transparent, Ringed && !On ? Look.Ink : Look.Accent, 2 * Look.K);
        g.TextRenderingHint = TextRenderingHint.SystemDefault;
        Look.Line(g, Text, Look.Bold, On ? Look.Ink : Enabled ? Look.Muted : Look.Faint, new Rectangle(0, Height - caption, Width, caption), TextFormatFlags.HorizontalCenter);
    }

    static void Write(Graphics g, string text, Font font, float x, float y)
    {
        using (var shadow = new SolidBrush(Color.FromArgb(190, 40, 8, 36))) g.DrawString(text, font, shadow, x + 1.4f * Look.K, y + 1.4f * Look.K);
        using (var ink = new SolidBrush(Look.Rgb(0xFFF8EC))) g.DrawString(text, font, ink, x, y);
    }

    protected override void Dispose(bool disposing) { if (disposing && art != null) art.Dispose(); base.Dispose(disposing); }
}

// Elegir uno de varios valores. Un ComboBox de Windows por opción tardaba 4 segundos
// en abrir la página del DualSense; esto es un botón que saca su lista al pulsarlo.
class Picker : Pressable
{
    public readonly List<string> Items = new List<string>();
    public event EventHandler Changed;
    int index = -1, closedAt = Environment.TickCount - 1000;   // TickCount es negativo tras 25 días encendido
    string typed = "";
    int typedAt;

    public Picker()
    {
        Size = new Size(Look.S(262), Look.S(28));
        AccessibleRole = AccessibleRole.ComboBox;
    }

    // Un valor que no está en la lista se añade: se muestra y se conserva.
    public string Value
    {
        get { return index < 0 ? "" : Items[index]; }
        set
        {
            int at = Items.IndexOf(value);
            if (at < 0) { Items.Add(value); at = Items.Count - 1; }
            Choose(at);
        }
    }

    void Choose(int at)
    {
        if (at < 0 || at >= Items.Count || at == index) return;
        index = at;
        Invalidate();
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        if (Changed != null) Changed(this, EventArgs.Empty);
    }

    protected override string Said { get { return Value; } }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (Environment.TickCount - closedAt > 200) Drop();   // si no, este clic es el que la cerró
    }

    protected override bool IsInputKey(Keys key)
    {
        Keys code = key & Keys.KeyCode;
        return code == Keys.Up || code == Keys.Down || base.IsInputKey(key);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.F4 || e.Alt && (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)) Drop();
        else if (e.KeyCode == Keys.Up) Choose(Math.Max(0, index - 1));
        else if (e.KeyCode == Keys.Down) Choose(index + 1);
        else if (e.KeyCode == Keys.Home) Choose(0);
        else if (e.KeyCode == Keys.End) Choose(Items.Count - 1);
        else return;
        e.Handled = true;
    }

    // Escribir salta al valor que empieza así.
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (e.KeyChar <= ' ') return;
        typed = (Environment.TickCount - typedAt > 900 ? "" : typed) + e.KeyChar;
        typedAt = Environment.TickCount;
        Choose(Items.FindIndex(t => t.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)));
    }

    void Drop()
    {
        var list = new ListBox { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, BackColor = Look.Surface, ForeColor = Look.Ink, Font = Look.Body, ItemHeight = Look.S(26), IntegralHeight = false, AccessibleName = AccessibleName };
        list.Items.AddRange(Items.ToArray());
        list.SelectedIndex = index;
        int widest = Items.Max(t => TextRenderer.MeasureText(t, Look.Body).Width) + Look.S(36);
        var size = new Size(Math.Max(Width - 2, Math.Min(widest, Look.S(420))), Math.Min(Items.Count, 12) * list.ItemHeight);
        Look.DarkScroll(list);
        list.DrawItem += (s, e) =>
        {
            if (e.Index < 0) return;
            using (var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Look.Strong : Look.Surface)) e.Graphics.FillRectangle(brush, e.Bounds);
            Look.Line(e.Graphics, (string)list.Items[e.Index], Look.Body, e.Index == index ? Look.Accent : Look.Ink, new Rectangle(e.Bounds.X + Look.S(7), e.Bounds.Y, e.Bounds.Width - Look.S(10), e.Bounds.Height));
        };
        var item = new ToolStripControlHost(list) { AutoSize = false, Size = size, Margin = Padding.Empty, Padding = Padding.Empty };
        var popup = new ToolStripDropDown { AutoSize = false, Size = new Size(size.Width + 2, size.Height + 2), Padding = new Padding(1), BackColor = Look.Strong, DropShadowEnabled = true };
        popup.Items.Add(item);
        Action take = () => { int at = list.SelectedIndex; popup.Close(); Focus(); Choose(at); };
        list.MouseMove += (s, e) => { int at = list.IndexFromPoint(e.Location); if (at >= 0 && at < list.Items.Count) list.SelectedIndex = at; };
        list.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) take(); };
        list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || e.KeyCode == Keys.F4) { e.Handled = e.SuppressKeyPress = true; take(); } };
        popup.Closed += delegate { closedAt = Environment.TickCount; Invalidate(); BeginInvoke(new Action(popup.Dispose)); };
        Point below = PointToScreen(new Point(0, Height + 1));
        bool up = below.Y + popup.Height > Screen.FromControl(this).WorkingArea.Bottom;
        popup.Show(up ? PointToScreen(new Point(0, -popup.Height - 1)) : below);
        list.Focus();
    }

    protected override void Draw(Graphics g)
    {
        var list = Parent as RowList;   // la fila elegida tiene otro fondo
        if (list != null && list.Current != null && list.Current.Control == this) g.Clear(Look.Raised);
        Look.Box(g, new RectangleF(0, 0, Width, Height), Look.S(5), Hot ? Look.Hover : Look.Surface, Focused ? Look.Accent : Look.Border, Focused ? 2 * Look.K : 1);
        Look.Line(g, Value, Look.Body, Look.Ink, new Rectangle(Look.S(6), 0, Width - Look.S(30), Height));
        Look.Arrow(g, Width, Height);
    }
}

// Lo mismo, pero también se puede escribir otro valor. La rueda del ratón mueve la
// página, no cambia el valor.
class EditCombo : ComboBox
{
    [StructLayout(LayoutKind.Sequential)]
    struct ComboInfo { public int Size; public Rectangle Item, Button; public int State; public IntPtr Combo, Edit, List; }
    [DllImport("user32.dll")] static extern bool GetComboBoxInfo(IntPtr combo, ref ComboInfo info);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
    [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
    [DllImport("gdi32.dll")] static extern int SetBkColor(IntPtr dc, int color);
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);
    static readonly IntPtr Back = CreateSolidBrush(ColorTranslator.ToWin32(Look.Surface)), Letters = Look.Body.ToHfont();
    IntPtr edit;

    public EditCombo()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        ItemHeight = Look.S(22);
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Look.Surface;
        ForeColor = Look.Ink;
        Font = Look.Body;
        Width = Look.S(262);
        MaxDropDownItems = 12;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var info = new ComboInfo { Size = Marshal.SizeOf(typeof(ComboInfo)) };
        if (!GetComboBoxInfo(Handle, ref info)) return;
        Look.DarkScroll(info.List);
        edit = info.Edit;   // al pintar el control aquí, WinForms ya no le da la letra a su caja de texto
        SendMessage(edit, 0x30, Letters, IntPtr.Zero);
        PlaceEdit();
    }

    protected override void OnHandleDestroyed(EventArgs e) { edit = IntPtr.Zero; base.OnHandleDestroyed(e); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); PlaceEdit(); }

    void PlaceEdit()
    {
        if (edit == IntPtr.Zero) return;
        int height = Font.Height;
        MoveWindow(edit, Look.S(8), (Height - height) / 2, Width - Look.S(36), height, true);
        if (!Focused) SelectionLength = 0;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool over = (e.State & DrawItemState.Selected) != 0;
        using (var brush = new SolidBrush(over ? Look.Strong : Look.Surface)) e.Graphics.FillRectangle(brush, e.Bounds);
        Look.Line(e.Graphics, GetItemText(Items[e.Index]), Font, Look.Ink, Rectangle.FromLTRB(e.Bounds.Left + Look.S(5), e.Bounds.Top, e.Bounds.Right, e.Bounds.Bottom));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var list = Parent as RowList;   // la fila elegida tiene otro fondo
        e.Graphics.Clear(list != null && list.Current != null && list.Current.Control == this ? Look.Raised : Look.Bg);
        Look.Box(e.Graphics, new RectangleF(0, 0, Width, Height), Look.S(5), Look.Surface, Focused || DroppedDown ? Look.Accent : Look.Border, Focused ? 2 * Look.K : 1);
        Look.Arrow(e.Graphics, Width, Height);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x20A && !DroppedDown && Parent != null) { SendMessage(Parent.Handle, m.Msg, m.WParam, m.LParam); return; }
        base.WndProc(ref m);
        if (m.Msg != 0x133) return;   // WM_CTLCOLOREDIT: los colores de la caja de texto
        SetTextColor(m.WParam, ColorTranslator.ToWin32(Look.Ink));
        SetBkColor(m.WParam, ColorTranslator.ToWin32(Look.Surface));
        m.Result = Back;
    }
}

// Los dibujos: Leonida pintada con código, sin archivos de imagen.
static class Art
{
    static Color C(int rgb, int alpha = 255) { return Color.FromArgb(alpha, Look.Rgb(rgb)); }
    static PointF P(float x, float y) { return new PointF(x, y); }

    static void Blend(Graphics g, RectangleF r, float[] stops, params int[] colors)
    {
        using (var brush = new LinearGradientBrush(RectangleF.Inflate(r, 0, 1), Color.Black, Color.Black, 90f))
        {
            brush.InterpolationColors = new ColorBlend { Positions = stops, Colors = colors.Select(c => C(c)).ToArray() };
            g.FillRectangle(brush, r);
        }
    }

    static void Oval(Graphics g, Color color, float x, float y, float w, float h) { using (var b = new SolidBrush(color)) g.FillEllipse(b, x - w / 2, y - h / 2, w, h); }
    static void Rect(Graphics g, Color color, float x, float y, float w, float h) { using (var b = new SolidBrush(color)) g.FillRectangle(b, x, y, w, h); }
    static void Shape(Graphics g, Color color, params PointF[] points) { using (var b = new SolidBrush(color)) g.FillPolygon(b, points); }
    static void Curve(Graphics g, Color color, params PointF[] points) { using (var b = new SolidBrush(color)) g.FillClosedCurve(b, points, FillMode.Winding, .4f); }
    static void Stroke(Graphics g, Color color, float width, params PointF[] points)
    {
        using (var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawCurve(pen, points, .5f);
    }

    static void Sun(Graphics g, float x, float y, float r, int color, int glow)
    {
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(x - r * 3.4f, y - r * 3.4f, r * 6.8f, r * 6.8f);
            using (var brush = new PathGradientBrush(path) { CenterPoint = P(x, y), CenterColor = C(glow, 170), SurroundColors = new[] { C(glow, 0) } }) g.FillPath(brush, path);
        }
        Oval(g, C(color), x, y, r * 2, r * 2);
    }

    // Una palmera en silueta: tronco curvo y hojas que caen, cada una con sus foliolos.
    static void Palm(Graphics g, float x, float y, float h, float lean, Color color, int seed)
    {
        var random = new Random(seed);
        PointF top = P(x + lean, y - h);
        float w = h * .032f;
        using (var trunk = new GraphicsPath())
        using (var brush = new SolidBrush(color))
        {
            trunk.AddBezier(P(x - w, y), P(x - w * .6f, y - h * .4f), P(top.X - lean * .35f - w * .5f, y - h * .75f), P(top.X - w * .45f, top.Y));
            trunk.AddBezier(P(top.X + w * .45f, top.Y), P(top.X - lean * .35f + w * .5f, y - h * .75f), P(x + w * .6f, y - h * .4f), P(x + w, y));
            trunk.CloseFigure();
            g.FillPath(brush, trunk);
        }
        float size = h * .5f;
        for (int i = 0; i < 9; i++)
        {
            double angle = Math.PI * (-1.13 + 1.26 * i / 8) + (random.NextDouble() - .5) * .2;
            float length = size * (.78f + (float)random.NextDouble() * .34f);
            float dx = (float)Math.Cos(angle), dy = (float)Math.Sin(angle);
            PointF mid = P(top.X + dx * length * .5f, top.Y + dy * length * .62f - length * .13f);
            PointF end = P(top.X + dx * length, top.Y + dy * length * .66f + length * .24f);
            PointF last = top;
            using (var rib = new Pen(color, h * .011f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var leaf = new Pen(color, h * .0105f) { EndCap = LineCap.Triangle })
                for (int k = 1; k <= 22; k++)
                {
                    float t = k / 22f, u = 1 - t;
                    PointF at = P(u * u * top.X + 2 * u * t * mid.X + t * t * end.X, u * u * top.Y + 2 * u * t * mid.Y + t * t * end.Y);
                    g.DrawLine(rib, last, at);
                    float tx = at.X - last.X, ty = at.Y - last.Y, n = (float)Math.Sqrt(tx * tx + ty * ty) + .0001f;
                    tx /= n; ty /= n;
                    float l = length * .21f * (float)Math.Sin(Math.PI * (.12 + .84 * t));
                    // A cada lado, hacia la punta y vencidos por el peso.
                    g.DrawLine(leaf, at, P(at.X + (tx * .75f - ty * .62f) * l, at.Y + (ty * .75f + tx * .62f) * l + l * .22f));
                    g.DrawLine(leaf, at, P(at.X + (tx * .75f + ty * .62f) * l, at.Y + (ty * .75f - tx * .62f) * l + l * .3f));
                    last = at;
                }
        }
        Oval(g, color, top.X, top.Y + h * .012f, h * .05f, h * .045f);
    }

    // Edificios con remates escalonados, como los art déco de Ocean Drive.
    static void Skyline(Graphics g, float x0, float x1, float ground, float low, float high, Color color, int lights, int seed)
    {
        var random = new Random(seed);
        float x = x0;
        while (x < x1)
        {
            float w = high * (.16f + (float)random.NextDouble() * .2f), h = low + (high - low) * (float)Math.Pow(random.NextDouble(), 1.6);
            Rect(g, color, x, ground - h, w, h + 1);
            int kind = random.Next(4);
            if (kind == 0) { Rect(g, color, x + w * .2f, ground - h * 1.08f, w * .6f, h * .1f); Rect(g, color, x + w * .38f, ground - h * 1.17f, w * .24f, h * .12f); }
            else if (kind == 1) Rect(g, color, x + w * .47f, ground - h * 1.25f, Math.Max(1, w * .06f), h * .28f);
            else if (kind == 2) Rect(g, color, x, ground - h * 1.05f, w * .45f, h * .07f);
            if (lights != 0)
            {
                float cell = Math.Max(2.2f, high * .035f);
                for (float wy = ground - h + cell; wy < ground - cell; wy += cell * 1.5f)
                    for (float wx = x + cell * .6f; wx < x + w - cell * .7f; wx += cell * 1.3f)
                        if (random.NextDouble() < .28) Rect(g, C(lights, 120 + random.Next(130)), wx, wy, cell * .55f, cell * .7f);
            }
            x += w + (random.NextDouble() < .3 ? high * .05f : 0);
        }
    }

    static void Glitter(Graphics g, float x, float top, float bottom, float width, Color color, int seed)
    {
        var random = new Random(seed);
        for (float y = top; y < bottom; y += Math.Max(2, (bottom - top) / 22))
        {
            float t = (y - top) / (bottom - top), w = width * (.35f + t) * (.4f + (float)random.NextDouble() * .6f);
            Oval(g, Color.FromArgb((int)(color.A * (1 - t * .75f)), color), x + ((float)random.NextDouble() - .5f) * width * (.3f + t), y, w, Math.Max(1, (bottom - top) / 40));
        }
    }

    static void Birds(Graphics g, Color color, float size, params PointF[] at)
    {
        foreach (PointF p in at)
            Stroke(g, color, size * .13f, P(p.X - size, p.Y - size * .25f), P(p.X - size * .45f, p.Y - size * .42f), p, P(p.X + size * .45f, p.Y - size * .42f), P(p.X + size, p.Y - size * .2f));
    }

    static Bitmap Canvas(int width, int height, Action<Graphics> draw)
    {
        var bitmap = new Bitmap(Math.Max(1, width), Math.Max(1, height));
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            draw(g);
        }
        return bitmap;
    }

    // La cabecera: el atardecer de Vice City desde el agua. Abajo se funde con el panel.
    public static Bitmap Hero(int width, int height)
    {
        return Canvas(width, height, g =>
        {
            float h = height, w = width, sea = h * .64f, sun = w * .60f;
            Blend(g, new RectangleF(0, 0, w, sea), new[] { 0f, .3f, .58f, .82f, 1f }, 0x24103A, 0x5E2468, 0xC43F7F, 0xFF7F55, 0xFFC879);
            Sun(g, sun, sea - h * .10f, h * .17f, 0xFFF0C2, 0xFFC27A);
            var random = new Random(6);
            for (int i = 0; i < 26; i++)
            {
                float y = h * (.10f + .40f * (float)random.NextDouble()), l = w * (.05f + .16f * (float)random.NextDouble());
                Oval(g, C(i % 3 == 0 ? 0xFFB48A : 0xFF7FA0, 34), w * (float)random.NextDouble(), y, l, h * .018f);
            }
            Skyline(g, w * .24f, w * 1.0f, sea, h * .05f, h * .24f, C(0x96386F), 0, 11);
            Skyline(g, w * .34f, w * .90f, sea, h * .06f, h * .36f, C(0x4B1B4A), 0xFFD98A, 24);
            Blend(g, new RectangleF(0, sea, w, h - sea), new[] { 0f, .3f, 1f }, 0xD85B6E, 0x5F2350, 0x120A0D);
            Glitter(g, sun, sea + 2, h * .97f, h * .5f, C(0xFFE3A6, 210), 3);
            Rect(g, C(0x351338), 0, sea - h * .012f, w, h * .02f);
            Birds(g, C(0x351338), h * .045f, P(w * .455f, h * .20f), P(w * .485f, h * .26f), P(w * .43f, h * .28f));
            Palm(g, w * .865f, h * 1.04f, h * .80f, -h * .10f, C(0x1B0A1A), 4);
            Palm(g, w * .945f, h * 1.05f, h * .98f, h * .08f, C(0x140812), 9);
            Palm(g, w * .80f, h * 1.02f, h * .52f, h * .05f, C(0x260F26), 15);
            // La orilla de las palmeras, y sombra a la izquierda para el texto.
            Curve(g, C(0x140812), P(w * .74f, h * 1.05f), P(w * .82f, h * .955f), P(w * .93f, h * .92f), P(w * 1.05f, h * .93f), P(w * 1.05f, h * 1.2f), P(w * .74f, h * 1.2f));
            using (var shade = new LinearGradientBrush(new RectangleF(-1, 0, w * .66f + 2, h), Color.Black, Color.Black, 0f))
            {
                shade.InterpolationColors = new ColorBlend { Positions = new[] { 0f, .55f, 1f }, Colors = new[] { C(0x120A0D, 220), C(0x120A0D, 130), C(0x120A0D, 0) } };
                g.FillRectangle(shade, 0, 0, w * .66f, h);
            }
            using (var fade = new LinearGradientBrush(new RectangleF(0, h * .82f - 1, w, h * .18f + 2), C(0x120A0D, 0), C(0x120A0D), 90f)) g.FillRectangle(fade, 0, h * .82f, w, h * .18f + 1);
        });
    }

    // Las postales. Las de menos calidad salen con menos píxeles, como la imagen que
    // da su preajuste (el lanzador oficial hace lo mismo con su logotipo).
    public static Bitmap Postcard(string id, int width, int height)
    {
        int grain = id == "max-fps" ? Math.Max(2, height / 34) : id == "performance" ? Math.Max(1, height / 62) : 1;
        Bitmap scene = Canvas(width / grain, height / grain, g =>
        {
            g.ScaleTransform(width / grain / 160f, height / grain / 100f);
            if (id == "max-fps") PortGellhorn(g);
            else if (id == "performance") Keys(g);
            else if (id == "balanced") Grassrivers(g);
            else if (id == "quality") ViceCity(g);
            else Back(g);
        });
        if (grain == 1) return scene;
        using (scene)
            return Canvas(width, height, g =>
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(scene, 0, 0, width, height);
            });
    }

    // Un motel de carretera en la costa olvidada.
    static void PortGellhorn(Graphics g)
    {
        Blend(g, new RectangleF(0, 0, 160, 66), new[] { 0f, .6f, 1f }, 0x2FA7B8, 0x9ED9C6, 0xFFE2A8);
        Sun(g, 40, 58, 9, 0xFFFBE0, 0xFFE9A8);
        Rect(g, C(0x3E7F86), 0, 62, 160, 6);
        Rect(g, C(0xE9B27A), 0, 68, 160, 32);
        Rect(g, C(0xF2E3CF), 66, 52, 66, 20);
        Rect(g, C(0xE4567A), 63, 49, 72, 5);
        for (int i = 0; i < 4; i++) { Rect(g, C(0x2A7C8C), 71 + i * 16, 58, 5, 14); Rect(g, C(0x553047), 78 + i * 16, 60, 4, 5); }
        Rect(g, C(0x553047), 142, 26, 3, 50);
        Rect(g, C(0xE4567A), 126, 22, 32, 16);
        Rect(g, C(0xFFE9B0), 129, 25, 26, 4);
        Rect(g, C(0xFFE9B0), 129, 31, 18, 3);
        Shape(g, C(0x4B4350), P(0, 100), P(0, 86), P(160, 78), P(160, 100));
        for (int i = 0; i < 5; i++) Shape(g, C(0xFFE08A), P(4 + i * 34, 94 - i * 1.7f), P(20 + i * 34, 93.2f - i * 1.7f), P(20 + i * 34, 95.4f - i * 1.7f), P(4 + i * 34, 96.4f - i * 1.7f));
        Palm(g, 22, 84, 50, 5, C(0x23504A), 5);
    }

    // El puente que une los Cayos, y una lancha.
    static void Keys(Graphics g)
    {
        Blend(g, new RectangleF(0, 0, 160, 50), new[] { 0f, 1f }, 0x1F8FD0, 0xBCEBF0);
        Oval(g, C(0xFFFFFF, 210), 112, 26, 40, 9); Oval(g, C(0xFFFFFF, 230), 102, 22, 20, 10); Oval(g, C(0xFFFFFF, 220), 122, 23, 16, 8);
        Oval(g, C(0xFFFFFF, 150), 30, 42, 46, 5);
        Blend(g, new RectangleF(0, 50, 160, 50), new[] { 0f, .45f, 1f }, 0x1590B8, 0x21C4C4, 0x8FEBD4);
        for (int i = 0; i < 15; i++)
        {
            float t = i / 14f, x = 160 - t * 112, y = 60 - t * 9, s = 1 - t * .8f;
            Rect(g, C(0xC9B9A6), x - 1.6f * s, y, 3.2f * s, 13 * s);
        }
        Shape(g, C(0xF6E9D6), P(160, 55), P(160, 61.5f), P(46, 51.6f), P(46, 50.4f));
        Curve(g, C(0xF7DFA8), P(-8, 62), P(14, 53), P(40, 53.5f), P(56, 57), P(30, 62));
        Curve(g, C(0x2C8A5A), P(-6, 56), P(10, 49), P(28, 49), P(42, 54), P(16, 56));
        Palm(g, 22, 55, 27, 4, C(0x1C6B4A), 5); Palm(g, 34, 55, 20, 5, C(0x237A54), 8);
        Shape(g, C(0xFFFFFF, 170), P(36, 86), P(72, 79), P(72, 82), P(44, 90));
        Shape(g, C(0xFFFFFF), P(68, 77), P(112, 74), P(104, 83), P(74, 84));
        Shape(g, C(0xE4567A), P(70, 80.4f), P(107, 78.4f), P(104, 83), P(74, 84));
        Shape(g, C(0x1D3B57), P(82, 76), P(88, 70), P(97, 70), P(96, 75));
    }

    // Los humedales al amanecer: un caimán, juncos y una garza.
    static void Grassrivers(Graphics g)
    {
        Blend(g, new RectangleF(0, 0, 160, 56), new[] { 0f, .5f, 1f }, 0x5B4A8A, 0xF08A6A, 0xFFD890);
        Sun(g, 112, 47, 11, 0xFFF6D0, 0xFFD890);
        var random = new Random(2);
        for (int i = 0; i < 24; i++) Oval(g, C(0x6D4A5E), i * 7.2f, 54 - (float)random.NextDouble() * 3, 14, 8 + (float)random.NextDouble() * 7);
        Blend(g, new RectangleF(0, 55, 160, 45), new[] { 0f, .5f, 1f }, 0xF2A56C, 0x8C5B5C, 0x2C2B36);
        Glitter(g, 112, 57, 84, 26, C(0xFFF0B8, 220), 5);
        // El caimán: morro, ojo, lomo y cola a ras de agua.
        Curve(g, C(0x1E2A26), P(34, 78), P(44, 75.5f), P(52, 74.5f), P(57, 71), P(62, 73.5f), P(74, 72), P(92, 71.5f), P(108, 74), P(126, 77.5f), P(108, 79), P(62, 80));
        for (int i = 0; i < 9; i++) Shape(g, C(0x1E2A26), P(68 + i * 5, 73), P(70.5f + i * 5, 69.4f), P(73 + i * 5, 73));
        Oval(g, C(0xFFD166), 57, 73, 2.2f, 1.8f);
        for (int i = 0; i < 3; i++) Stroke(g, C(0xFFE3B8, 110), .7f, P(26 - i * 7, 81 + i * 3), P(66, 83 + i * 3), P(124 + i * 7, 81 + i * 3));
        // La garza.
        Stroke(g, C(0xFFF5EE), 1.1f, P(141, 76), P(141, 64)); Stroke(g, C(0xFFF5EE), 1.1f, P(144, 76), P(143, 64));
        Curve(g, C(0xFFF5EE), P(135, 60), P(142, 56), P(149, 58), P(154, 64), P(145, 65.5f));
        Stroke(g, C(0xFFF5EE), 2.2f, P(139, 59), P(135.5f, 53), P(138.5f, 48), P(136, 44)); Stroke(g, C(0xFF9442), 1.2f, P(135, 44), P(129, 45.4f));
        for (int i = 0; i < 46; i++)
        {
            float x = i * 3.6f - 2, reed = (i < 11 || i > 36 ? 26 : 10) + (float)random.NextDouble() * 12, bend = ((float)random.NextDouble() - .4f) * 7;
            Stroke(g, C(i % 3 == 0 ? 0x3E5A36 : 0x233A2A), 1.3f, P(x, 102), P(x + bend * .3f, 102 - reed * .6f), P(x + bend, 102 - reed));
        }
    }

    // Ocean Drive de noche: hoteles art déco con neón y su reflejo.
    static void ViceCity(Graphics g)
    {
        Blend(g, new RectangleF(0, 0, 160, 80), new[] { 0f, .5f, .85f, 1f }, 0x1B0F3B, 0x6A2470, 0xE0527E, 0xFF9A5C);
        var random = new Random(8);
        for (int i = 0; i < 26; i++) Oval(g, C(0xFFFFFF, 90 + random.Next(120)), (float)random.NextDouble() * 160, (float)random.NextDouble() * 34, .9f, .9f);
        Skyline(g, -4, 164, 78, 12, 40, C(0x43205C), 0xFFC879, 31);
        Hotel(g, 6, 44, 42, 0x3E8FA0, 0x5FF2E4, 1); Hotel(g, 56, 36, 50, 0xC85A84, 0xFF8FC0, 2); Hotel(g, 104, 46, 38, 0xD9925A, 0xFFE08A, 3);
        Blend(g, new RectangleF(0, 80, 160, 20), new[] { 0f, .3f, 1f }, 0x3A1D45, 0x241232, 0x140A1E);
        Glitter(g, 28, 83, 99, 26, C(0x5FF2E4, 150), 1); Glitter(g, 74, 83, 99, 22, C(0xFF5FA8, 170), 2); Glitter(g, 127, 83, 99, 28, C(0xFFD166, 150), 3);
        // Un descapotable, con sus luces.
        Curve(g, C(0xF4F0F2), P(86, 87.6f), P(89, 84.4f), P(97, 83.6f), P(101, 80.8f), P(106, 83.4f), P(118, 84), P(121, 87.8f));
        Oval(g, C(0x120A0D), 94, 88, 6, 6); Oval(g, C(0x120A0D), 113.5f, 88, 6, 6); Oval(g, C(0xFF4F79), 120, 85.6f, 2.4f, 1.6f);
        Palm(g, 52, 84, 46, -3, C(0x170A20), 5); Palm(g, 98, 82, 38, 4, C(0x170A20), 8); Palm(g, 153, 85, 52, -5, C(0x120818), 12);
    }

    static void Hotel(Graphics g, float x, float w, float h, int wall, int neon, int kind)
    {
        float top = 80 - h;
        Rect(g, C(wall), x, top, w, h);
        Rect(g, C(wall), x + w * .36f, top - 9, w * .28f, 10);
        Rect(g, C(0xFFFFFF, 45), x + w * .36f, top - 9, w * .28f, h + 9);
        for (float y = top + 6; y < 72; y += 9)
            foreach (float at in new[] { .08f, .22f, .68f, .82f }) { Rect(g, C(0x2A1240, 200), x + w * at, y, w * .1f, 5); if ((int)(y + at * 100 + kind) % 3 == 0) Rect(g, C(0xFFE7A8), x + w * at, y, w * .1f, 5); }
        for (int i = 0; i < 3; i++)
        {
            float y = top + 3 + i * 9;
            Stroke(g, C(neon, 70), 2.6f, P(x, y), P(x + w, y)); Stroke(g, C(neon), .8f, P(x, y), P(x + w, y));
        }
        Stroke(g, C(neon, 80), 3, P(x + w * .5f, top - 8), P(x + w * .5f, 66)); Stroke(g, C(neon), 1, P(x + w * .5f, top - 8), P(x + w * .5f, 66));
        Rect(g, C(neon, 210), x + w * .3f, 72, w * .4f, 1.6f);
        Rect(g, C(0xFFE7A8), x + w * .36f, 73.6f, w * .28f, 6.4f);
    }

    // El reverso de una postal: la que escribes tú.
    static void Back(Graphics g)
    {
        Blend(g, new RectangleF(0, 0, 160, 100), new[] { 0f, 1f }, 0xFFF4E6, 0xF6DCC4);
        Stroke(g, C(0xB9828C), .9f, P(84, 12), P(84, 50), P(84, 90));
        // El sello, con el sol y una palmera, y el matasellos.
        using (var edge = new Pen(C(0xFFFFFF), 3) { DashStyle = DashStyle.Dot }) { Rect(g, C(0xFFFFFF), 121, 10, 28, 32); g.DrawRectangle(edge, 121, 10, 28, 32); }
        Blend(g, new RectangleF(124, 13, 22, 26), new[] { 0f, .6f, 1f }, 0x7A2A72, 0xFF6A78, 0xFFC879);
        Oval(g, C(0xFFF0C2), 137, 31, 10, 10); Rect(g, C(0x5F2350), 124, 34, 22, 5); Palm(g, 130, 38, 18, 2, C(0x2B1030), 5);
        using (var ink = new Pen(C(0x7A2A72, 130), 1.1f)) { g.DrawEllipse(ink, 101, 14, 24, 24); g.DrawEllipse(ink, 105, 18, 16, 16); for (int i = 0; i < 3; i++) g.DrawBezier(ink, 125, 20 + i * 5, 132, 16 + i * 5, 138, 24 + i * 5, 148, 19 + i * 5); }
        for (int i = 0; i < 3; i++) Rect(g, C(0xB9828C), 94, 60 + i * 12, i == 2 ? 36 : 54, .9f);
        // Unas líneas a mano.
        var random = new Random(3);
        for (int i = 0; i < 5; i++)
        {
            var line = new List<PointF>();
            float end = i == 4 ? 44 : 66 + (float)random.NextDouble() * 10;
            for (float x = 12; x < end; x += 2.1f) line.Add(P(x, 24 + i * 13 + (random.NextDouble() < .16 ? 0 : ((float)random.NextDouble() - .5f) * 6)));
            Stroke(g, C(0x4A2A6A), 1.1f, line.ToArray());
        }
    }

    // El emblema: icono de la ventana y del menú.
    public static Bitmap Badge(int size)
    {
        return Canvas(size, size, g =>
        {
            g.ScaleTransform(size / 64f, size / 64f);
            using (GraphicsPath path = Look.Round(new RectangleF(1, 1, 62, 62), 14))
            {
                g.SetClip(path);
                Blend(g, new RectangleF(0, 0, 64, 64), new[] { 0f, .45f, .72f, 1f }, 0x5E2468, 0xE0507F, 0xFF9442, 0xFFC879);
                Oval(g, C(0xFFF0C2), 34, 42, 30, 30);
                Rect(g, C(0x4B1B4A), 0, 48, 64, 16);
                Rect(g, C(0xFFD98A), 24, 51, 22, 1.8f); Rect(g, C(0xFFD98A), 28, 55, 14, 1.6f);
                Palm(g, 20, 62, 44, 8, C(0x1B0A1A), 5);
            }
        });
    }
}

// Una fila de una página: una opción (nombre y control), un párrafo o un control suelto.
class Row
{
    public string Name = "", Text = "", Group = "", Key = "", Help = "", Where = "", Warn = "", Wins = "";   // Wins: la variable que manda sobre ella
    public Color Ink = Look.Muted;
    public Control Control;
    public Field Field;
    public bool Fill;         // ocupa lo que quede de alto
    public bool Shown, NewGroup;
    public Rectangle Box;     // sin contar el desplazamiento
}

// Las filas de una página. Los nombres se pintan aquí: con 200 opciones, una
// etiqueta de Windows por cada una haría lenta la página.
class RowList : Panel
{
    public readonly List<Row> Rows = new List<Row>();
    public Action<Row> Picked;   // la fila que está bajo el ratón o tiene el foco
    public Row Current;
    string filter = "";

    public RowList()
    {
        DoubleBuffered = true;
        AutoScroll = true;
        Dock = DockStyle.Fill;
        BackColor = Look.Bg;
        Look.DarkScroll(this);
    }

    public string Filter { set { filter = value.Trim(); AutoScrollPosition = Point.Empty; Arrange(); } }

    public void Add(Row row)
    {
        Rows.Add(row);
        if (row.Text != "") row.Control = new Label { UseMnemonic = false };   // una etiqueta: la leen los lectores de pantalla
        if (row.Name != "")
        {
            row.Control.AccessibleName = (row.Group == "" ? "" : row.Group + ": ") + row.Name;   // para lectores de pantalla
            row.Control.AccessibleDescription = (row.Warn + " " + row.Help).Trim();
            row.Control.MouseEnter += delegate { Pick(row); };
            row.Control.Enter += delegate { Pick(row); };
        }
        Controls.Add(row.Control);
    }

    public void Pick(Row row)
    {
        if (row == Current || row.Name == "") return;
        if (Current != null) Current.Control.Invalidate();
        Current = row;
        row.Control.Invalidate();
        Invalidate();
        if (Picked != null) Picked(row);
    }

    bool Matches(Row row)
    {
        return filter == "" || new[] { row.Group, row.Name, row.Key, row.Help }.Any(t =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(t, filter, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
    }

    public void Arrange()
    {
        SuspendLayout();
        // Siempre con el hueco de la barra vertical: así no baila al aparecer.
        int width = Math.Max(Look.S(300), Width - SystemInformation.VerticalScrollBarWidth), pad = Look.S(28), y = Look.S(6), scroll = AutoScrollPosition.Y;
        string group = "";
        foreach (Row row in Rows)
        {
            row.Shown = Matches(row);
            row.Control.Visible = row.Shown;
            if (!row.Shown) continue;
            row.NewGroup = row.Group != group;
            group = row.Group;
            if (row.NewGroup) y += Look.S(42);
            int height = row.Text != "" ? Look.Height(row.Text, Look.Body, width - pad * 2) + Look.S(14)
                : row.Fill ? Math.Max(Look.S(180), ClientSize.Height - y - Look.S(16))
                : row.Name == "" ? row.Control.Height + Look.S(14) : Look.S(row.Warn == "" ? 40 : 58);
            row.Box = new Rectangle(pad - Look.S(12), y, width - (pad - Look.S(12)) * 2, height);
            if (row.Text != "")
            {
                row.Control.Text = row.Text;
                row.Control.ForeColor = row.Ink;
                row.Control.Bounds = new Rectangle(pad, y + scroll, width - pad * 2, height);
            }
            else
            {
                if (row.Fill) row.Control.Bounds = new Rectangle(pad, y + scroll, width - pad * 2, height);
                else row.Control.Location = new Point(row.Name == "" ? pad : row.Box.Right - Look.S(12) - row.Control.Width, y + scroll + (row.Name == "" ? 0 : (Look.S(40) - row.Control.Height) / 2));
            }
            y += height;
        }
        AutoScrollMinSize = new Size(0, y + Look.S(16));
        ResumeLayout();
        Invalidate();
    }

    // Antes que la base, que decide si hacen falta barras según dónde esté cada control.
    protected override void OnResize(EventArgs e) { Arrange(); base.OnResize(e); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Row row = Rows.FirstOrDefault(r => r.Shown && r.Box.Contains(e.X, e.Y - AutoScrollPosition.Y));
        if (row != null) Pick(row);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        int pad = Look.S(28);
        foreach (Row row in Rows)
        {
            if (!row.Shown) continue;
            Rectangle r = row.Box;
            r.Offset(0, AutoScrollPosition.Y);
            if (r.Bottom < e.ClipRectangle.Top || r.Top - Look.S(42) > e.ClipRectangle.Bottom) continue;
            if (row.NewGroup) Look.Line(g, row.Group, Look.Head, Look.Accent, new Rectangle(pad, r.Top - Look.S(34), r.Width, Look.S(28)));
            if (row.Name == "") continue;
            if (row == Current) Look.Box(g, r, Look.S(6), Look.Raised, Color.Transparent);
            // Un punto: la opción no está en su valor de fábrica.
            bool changed = row.Field != null && row.Field.Default != null && row.Field.Get() != row.Field.Default;
            if (changed) using (var dot = new SolidBrush(Look.Accent)) g.FillEllipse(dot, r.Left + Look.S(3), r.Top + Look.S(17), 6 * Look.K, 6 * Look.K);
            int left = pad, room = row.Control.Left - left - Look.S(10);
            Look.Line(g, row.Name, Look.Body, row == Current || changed ? Look.Ink : Look.Muted, new Rectangle(left, r.Top, room, Look.S(40)));
            if (row.Warn != "") Look.Line(g, row.Warn, Look.Small, Look.Danger, new Rectangle(left, r.Top + Look.S(35), r.Right - left - Look.S(12), Look.S(18)), TextFormatFlags.Right);
        }
        if (filter != "" && !Rows.Any(r => r.Shown))
            Look.Paragraph(g, "Ninguna opción de esta página coincide con «" + filter + "».", Look.Body, Look.Muted, pad, Look.S(10), ClientSize.Width - pad * 2);
    }
}

// El título de una página, su explicación y, si es larga, el buscador.
class PageHead : Control
{
    readonly string intro;
    public readonly TextBox Search;

    public PageHead(string title, string intro, RowList list)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = title;
        this.intro = intro;
        AccessibleDescription = intro;
        Dock = DockStyle.Top;
        BackColor = Look.Bg;
        if (list.Rows.Count < 14) return;
        Search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Look.Surface, ForeColor = Look.Ink, Font = Look.Body, Width = Look.S(190), AccessibleName = "Buscar una opción en " + title };
        Search.TextChanged += delegate { list.Filter = Search.Text; Invalidate(); };
        Look.Placeholder(Search, "Buscar en esta página");
        Search.GotFocus += delegate { Invalidate(); };
        Search.LostFocus += delegate { Invalidate(); };
        Controls.Add(Search);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Height = Look.S(62) + Look.Height(intro, Look.Body, Math.Max(100, Width - Look.S(56))) + Look.S(12);
        if (Search != null) Search.Location = new Point(Width - Look.S(40) - Search.Width, Look.S(28));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Look.Line(e.Graphics, Text, Look.Title, Look.Ink, new Rectangle(Look.S(26), Look.S(16), Width, Look.S(40)));
        Look.Paragraph(e.Graphics, intro, Look.Body, Look.Muted, Look.S(28), Look.S(62), Math.Max(100, Width - Look.S(56)));
        if (Search == null) return;
        var box = new RectangleF(Search.Left - 32 * Look.K, Search.Top - 7 * Look.K, Search.Width + 44 * Look.K, Search.Height + 13 * Look.K);
        Look.Box(e.Graphics, box, Look.S(6), Look.Surface, Search.Focused ? Look.Accent : Look.Border, Search.Focused ? 2 * Look.K : 1);
        using (var pen = new Pen(Look.Muted, 1.6f * Look.K))
        {
            e.Graphics.DrawEllipse(pen, box.X + 11 * Look.K, box.Y + 8 * Look.K, 9 * Look.K, 9 * Look.K);
            e.Graphics.DrawLine(pen, box.X + 19 * Look.K, box.Y + 16 * Look.K, box.X + 23 * Look.K, box.Y + 20 * Look.K);
        }
    }
}

// A la derecha: qué hace la opción elegida, cuándo se aplica y dónde se guarda.
class InfoPanel : Control
{
    Row row;

    public InfoPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Right;
        Width = Look.S(264);
        BackColor = Look.Raised;
    }

    public Row Row { set { row = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (row == null) return;
        Graphics g = e.Graphics;
        int x = Look.S(20), y = Look.S(24), width = Width - Look.S(40);
        y = Look.Paragraph(g, row.Name, Look.Head, Look.Ink, x, y, width) + Look.S(10);
        if (row.Warn != "") y = Look.Paragraph(g, row.Warn, Look.Body, Look.Danger, x, y, width) + Look.S(10);
        if (row.Help != "") y = Look.Paragraph(g, row.Help, Look.Body, Look.Muted, x, y, width) + Look.S(14);
        Look.Paragraph(g, row.Where, Look.Small, Look.Faint, x, y, width);
    }
}

// El emblema y el nombre, sobre el menú.
class Brand : Control
{
    readonly Bitmap badge = Art.Badge(Look.S(40));
    readonly Font name = Look.Letter(26, FontStyle.Regular, "Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI Semibold");

    public Brand() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Text = "vodka"; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.DrawImageUnscaled(badge, Look.S(20), Look.S(20));
        Look.Line(e.Graphics, "vodka", name, Look.Ink, new Rectangle(Look.S(67), Look.S(16), Width, Look.S(28)));
        Look.Line(e.Graphics, "Leonida", Look.Small, Look.Accent, new Rectangle(Look.S(68), Look.S(43), Width, Look.S(18)));
    }

    protected override void Dispose(bool disposing) { if (disposing) badge.Dispose(); base.Dispose(disposing); }
}

// La cabecera del inicio: el dibujo, el estado y la gráfica.
class Hero : Control
{
    public string Detail = "", Note = "";
    public Color Tone = Look.Ink;
    Bitmap art;
    readonly Font big = Look.Letter(44, FontStyle.Regular, "Bahnschrift SemiBold Condensed", "Bahnschrift", "Segoe UI Semibold");

    public Hero()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.StaticText;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        if (art == null || art.Size != ClientSize)
        {
            if (art != null) art.Dispose();
            art = Art.Hero(Width, Height);
        }
        g.DrawImageUnscaled(art, 0, 0);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var brush = new SolidBrush(Tone)) g.DrawString(Text, big, brush, 24 * Look.K, 44 * Look.K);
        using (var brush = new SolidBrush(Look.Ink)) g.DrawString(Detail, Look.Body, brush, 28 * Look.K, 98 * Look.K);
        using (var brush = new SolidBrush(Look.Muted)) g.DrawString(Note, Look.Small, brush, new RectangleF(28 * Look.K, 142 * Look.K, Width * .5f, Height - 142 * Look.K));
    }

    protected override void Dispose(bool disposing) { if (disposing && art != null) art.Dispose(); base.Dispose(disposing); }
}

// El inicio. Coloca lo suyo antes que la base, que decide si hacen falta barras según
// dónde esté cada control.
class HomePanel : Panel
{
    public Action Place;
    public HomePanel() { AutoScroll = true; Look.DarkScroll(this); }
    protected override void OnResize(EventArgs e) { if (Place != null) Place(); base.OnResize(e); }
}

// Una página del panel y su botón en el menú.
class Page
{
    public string Title;
    public Panel Panel;
    public RowList List;     // null en el inicio
    public PageHead Head;
    public NavButton Nav;
    public Action Opened;
}

// El panel de ajustes.
class PanelForm : Form
{
    public bool Play;        // se pulsó Jugar
    public bool NeedsGame;   // Jugar necesita la carpeta del juego (Steam no pasó opciones)

    readonly List<Field> fields = new List<Field>();
    readonly List<Page> pages = new List<Page>();
    readonly Dictionary<string, string> loader = LoaderIni.Load();
    readonly SettingsIni settings = new SettingsIni(Program.SettingsPath());
    readonly List<Gpu.Adapter> gpus = Gpu.Adapters();
    AjustesTxt ajustes = new AjustesTxt();

    readonly Panel side = new Panel { Dock = DockStyle.Left, Width = Look.S(200), BackColor = Look.Raised };
    readonly Panel host = new Panel { Dock = DockStyle.Fill, BackColor = Look.Bg };
    readonly InfoPanel info = new InfoPanel { Visible = false };
    readonly Label banner = new Label { Dock = DockStyle.Top, BackColor = Look.Rgb(0x3A2610), ForeColor = Look.Warn, Padding = new Padding(Look.S(28), Look.S(8), Look.S(28), Look.S(8)), UseMnemonic = false };
    readonly Label status = new Label { ForeColor = Look.Ink, AutoEllipsis = true, UseMnemonic = false };
    readonly Label summary = new Label { ForeColor = Look.Faint, AutoEllipsis = true, UseMnemonic = false };
    LeoButton saveButton;
    Page current;
    bool busy = true;        // cambiando muchos controles a la vez

    static readonly string[] GameFiles = { "appdata0.rpf", @"data\ttdb\graphics\ttdb_graphics.ttpf" };   // pcsetup.rs

    public PanelForm()
    {
        Text = "vodka-loader";
        Font = Look.Body;
        BackColor = Look.Bg;
        ForeColor = Look.Ink;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        using (Bitmap badge = Art.Badge(64)) Icon = Icon.FromHandle(badge.GetHicon());
        Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Look.S(1120), Look.S(706));
        MinimumSize = new Size(Math.Min(Look.S(980), screen.Width), Math.Min(Look.S(560), screen.Height));
        Size = new Size(Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
        StartPosition = FormStartPosition.CenterScreen;

        BuildHome();
        BuildOptions("General", "\uE713", "General");
        BuildIni("Gráficos", "\uE7F4", "picture", "Los ajustes de settings.ini, los mismos del menú F10 del juego. «default» deja el valor del juego.");
        BuildOptions("Mando y teclado", "\uE765", "Mando");
        BuildIni("DualSense", "\uE7FC", "controller", "Las opciones del mando de settings.ini, las mismas del menú F10: luz, altavoz, gatillos, panel táctil y qué pulsa cada botón. «default» deja el valor de vodka.");
        BuildOptions("Avanzado", "\uE9E9", "Avanzado");
        BuildIni("Sin probar", "\uE9CE", "untested", "Ajustes que el juego lee pero cuyo efecto en PC no se ha comprobado ([untested] de settings.ini).");
        foreach (string section in settings.Options.Select(o => o.Section).Distinct().Where(s => s != "picture" && s != "untested" && s != "controller").ToList())
            BuildIni("[" + section + "]", "\uE9CE", section, "");
        BuildNvidia();
        BuildComponents();
        BuildLogs();
        BuildFrame();

        AddMissing();
        SetUpConsole();
        busy = false;
        Open(pages[0]);
        Touched("");
        RefreshBanner();
        Activated += delegate { RefreshBanner(); PaintHome(); };
        FormClosing += (s, e) =>
        {
            if (!Play && fields.Any(f => f.Get() != f.Original)
                && MessageBox.Show("Hay cambios sin guardar. ¿Salir sin guardarlos?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.No)
                e.Cancel = true;
        };
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Look.DarkTitle(this); }

    // Ctrl+S guarda y Ctrl+F busca en la página.
    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == (Keys.Control | Keys.S)) { Save(); return true; }
        if (keys == (Keys.Control | Keys.F) && current.Head != null && current.Head.Search != null) { current.Head.Search.Focus(); return true; }
        return base.ProcessCmdKey(ref msg, keys);
    }

    // ---- El marco: menú, páginas y barra de abajo ----

    void BuildFrame()
    {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = Look.S(68), BackColor = Look.Raised };
        saveButton = Btn("Guardar", 104, delegate { Save(); });
        LeoButton restore = Btn("Restaurar valores de fábrica", 214, delegate { Restore(); }), play = Btn("Jugar", 150, delegate { PlayClicked(); });
        play.Main = true;
        play.Height = Look.S(44);
        bar.Controls.AddRange(new Control[] { status, summary, restore, saveButton, play });
        bar.Layout += delegate
        {
            play.Location = new Point(bar.Width - Look.S(20) - play.Width, Look.S(12));
            saveButton.Location = new Point(play.Left - Look.S(12) - saveButton.Width, Look.S(18));
            restore.Location = new Point(saveButton.Left - Look.S(10) - restore.Width, Look.S(18));
            status.SetBounds(Look.S(24), Look.S(14), restore.Left - Look.S(36), Look.S(20));
            summary.SetBounds(Look.S(24), Look.S(35), restore.Left - Look.S(36), Look.S(20));
        };

        var brand = new Brand { Dock = DockStyle.Top, Height = Look.S(84) };
        side.Controls.AddRange(pages.Select(p => (Control)p.Nav).ToArray());
        side.Layout += delegate
        {
            // Más juntos si la ventana es baja, para que quepan todos.
            int step = Math.Min(Look.S(40), (side.Height - brand.Height) / pages.Count);
            for (int i = 0; i < pages.Count; i++) pages[i].Nav.SetBounds(0, brand.Height + i * step, side.Width, step - Look.S(2));
        };
        side.Controls.Add(brand);

        host.SizeChanged += delegate { SizeBanner(); };
        host.Controls.Add(info);
        host.Controls.Add(banner);
        Controls.Add(host);   // primero el que llena; luego los de los lados
        Controls.Add(side);
        Controls.Add(bar);
    }

    Page AddPage(string title, string icon, string intro)
    {
        var page = new Page { Title = title, Panel = intro == null ? new HomePanel() : new Panel() };
        page.Panel.Dock = DockStyle.Fill;
        page.Panel.BackColor = Look.Bg;
        page.Panel.Visible = false;
        page.Nav = new NavButton { Text = title, Icon = icon, AccessibleRole = AccessibleRole.PageTab };
        page.Nav.Click += delegate { Open(page); };
        pages.Add(page);
        host.Controls.Add(page.Panel);
        if (intro == null) return page;
        page.List = new RowList();
        page.List.Picked = row => { if (current == page) info.Row = row; };
        page.Panel.Controls.Add(page.List);
        return page;
    }

    // Se llama cuando la página ya tiene sus filas: la cabecera necesita saber cuántas.
    static void Finish(Page page, string intro)
    {
        page.Head = new PageHead(page.Title, intro, page.List);
        page.Panel.Controls.Add(page.Head);
        page.List.Arrange();
    }

    void Open(Page page)
    {
        current = page;
        Row first = page.List == null ? null : page.List.Current ?? page.List.Rows.FirstOrDefault(r => r.Name != "");
        info.Visible = first != null;
        DockOrder();
        foreach (Page other in pages) { other.Nav.On = other == page; other.Panel.Visible = other == page; }
        if (first != null) { page.List.Pick(first); info.Row = first; }
        if (page.Opened != null) page.Opened();
    }

    // Lo último de la lista se acopla primero, y WinForms cambia el orden al mostrar por
    // primera vez un control: sin esto la página queda debajo de la ayuda.
    void DockOrder() { info.SendToBack(); banner.SendToBack(); }

    static LeoButton Btn(string text, int width, EventHandler click)
    {
        var button = new LeoButton { Text = text, Size = new Size(Look.S(width), Look.S(32)) };
        button.Click += click;
        return button;
    }

    static Panel Strip(params LeoButton[] buttons)
    {
        var strip = new Panel { Height = Look.S(32), BackColor = Look.Bg };
        int x = 0;
        foreach (LeoButton button in buttons) { button.Location = new Point(x, 0); x += button.Width + Look.S(10); strip.Controls.Add(button); }
        strip.Width = x;
        return strip;
    }

    // ---- Inicio: carpeta del juego, consola y calidad ----

    string gameDir = Program.ReadGameDir() ?? "";
    readonly Hero hero = new Hero();
    readonly Label folder = new Label { AutoEllipsis = true, UseMnemonic = false, ForeColor = Look.Muted };
    readonly Label found = new Label { AutoEllipsis = true, UseMnemonic = false };
    readonly Label consoleNote = new Label { UseMnemonic = false }, presetNote = new Label { UseMnemonic = false, ForeColor = Look.Muted };
    readonly List<Plate> plates = new List<Plate>();
    readonly List<Postcard> cards = new List<Postcard>();
    LeoButton recommended, browse;

    void BuildHome()
    {
        Page page = AddPage("Inicio", "\uE80F", null);
        var home = (HomePanel)page.Panel;
        fields.Add(new Field { Store = "ruta", Key = "ruta-juego.txt", Original = gameDir, Get = () => gameDir, Set = v => gameDir = v, Check = Program.GameError });
        fields.Add(new Field { Store = "loader", Key = "consola", Default = LoaderIni.Default("consola"), Get = () => consoleNow, Set = SetConsole });

        browse = Btn("Cambiar carpeta", 130, delegate
        {
            using (var dialog = new FolderBrowserDialog { Description = "Elige la carpeta que tiene " + Program.GameExe, SelectedPath = gameDir })
                if (dialog.ShowDialog(this) == DialogResult.OK) { gameDir = dialog.SelectedPath.TrimEnd('\\'); Touched(""); }
        });
        var consoleTitle = new Label { Text = "Consola", Font = Look.Head, ForeColor = Look.Ink, AutoSize = true };
        var presetTitle = new Label { Text = "Calidad gráfica", Font = Look.Head, ForeColor = Look.Ink, AutoSize = true };

        string console, texture;
        Recommend(out console, out texture);
        foreach (string[] c in new[] { new[] { "series-s", "SERIES S", "ahorra VRAM" }, new[] { "series-x", "SERIES X", "añade detalle" }, new[] { Ps5Pro.Id, "PS5 PRO", "pide 12 GB de VRAM" } })
        {
            string id = c[0];
            var plate = new Plate { Name = id, Text = c[1], Caption = c[2], Sticker = id == console ? "para tu gráfica" : "", AccessibleRole = AccessibleRole.RadioButton, AccessibleName = "Consola " + c[1] + ", " + c[2] };
            plate.Click += delegate { SetConsole(id); };
            plates.Add(plate);
        }
        foreach (Preset p in Preset.All.Concat(new[] { new Preset { Id = "custom", Label = "Personalizado", Place = "" } }))
        {
            string id = p.Id;
            var card = new Postcard { Name = id, Id = id, Text = p.Label, Place = p.Place, AccessibleRole = AccessibleRole.RadioButton, AccessibleName = "Calidad gráfica: " + p.Label };
            card.Click += delegate { ApplyPreset(id); };
            card.MouseEnter += delegate { DescribePreset(id); };
            card.Enter += delegate { DescribePreset(id); };
            card.MouseLeave += delegate { DescribePreset(PresetNow()); };
            card.Leave += delegate { DescribePreset(PresetNow()); };
            cards.Add(card);
        }
        recommended = Btn("Aplicar recomendado", 156, delegate
        {
            SetConsole(console);
            if (texture != null && FieldOf("texture_detail") != null) FieldOf("texture_detail").Set(texture);
            Touched("Recomendación puesta.");
        });
        recommended.Height = Look.S(28);

        home.Controls.AddRange(new Control[] { browse, folder, found, consoleTitle, presetTitle, consoleNote, recommended, presetNote });
        home.Controls.AddRange(plates.ToArray());
        home.Controls.AddRange(cards.ToArray());
        home.Controls.Add(hero);
        // Coloca todo para ese ancho y devuelve dónde acaba.
        Func<int, int> place = width =>
        {
            int pad = Look.S(28), room = width - pad * 2, start = home.AutoScrollPosition.Y, top = start;
            hero.SetBounds(0, top, width, Look.S(204));
            top += Look.S(204);
            browse.Location = new Point(width - pad - browse.Width, top + Look.S(4));
            folder.SetBounds(pad, top + Look.S(2), browse.Left - pad - Look.S(12), Look.S(18));
            found.SetBounds(pad, top + Look.S(21), browse.Left - pad - Look.S(12), Look.S(18));
            top += Look.S(52);
            consoleTitle.Location = new Point(pad - Look.S(3), top);
            int gap = Look.S(12), w = Math.Min(Look.S(206), (int)(room * .235)), h = Look.S(106), right = pad - Look.S(4) + 3 * (w + gap) + Look.S(4);
            recommended.Location = new Point(right, top - Look.S(4));
            top += Look.S(28);
            for (int i = 0; i < plates.Count; i++) plates[i].SetBounds(pad - Look.S(4) + i * (w + gap), top, w, h);
            consoleNote.SetBounds(right, top + Look.S(4), width - pad - right, h - Look.S(4));
            top += h + Look.S(14);
            presetTitle.Location = new Point(pad - Look.S(3), top);
            top += Look.S(28);
            w = (room + Look.S(8) - gap * 4) / 5;
            h = (int)((w - Look.S(18)) * .625f) + Look.S(18 + 26);
            for (int i = 0; i < cards.Count; i++) cards[i].SetBounds(pad - Look.S(4) + i * (w + gap), top, w, h);
            presetNote.SetBounds(pad, top + h + Look.S(4), room, Look.Height("1\n2\n3", Look.Body, room) + Look.S(2));   // caben tres líneas
            return presetNote.Bottom - start + Look.S(4);
        };
        home.Place = () =>
        {
            home.SuspendLayout();
            int bottom = place(home.Width);
            // Si no cabe de alto, otra vez con el hueco de la barra vertical.
            if (bottom > home.Height) bottom = Math.Max(home.Height + 1, place(home.Width - SystemInformation.VerticalScrollBarWidth));
            home.AutoScrollMinSize = new Size(0, bottom);
            home.ResumeLayout();
        };
    }

    Gpu.Adapter Best { get { return gpus.OrderByDescending(a => a.VramGb).FirstOrDefault(); } }

    // Lo que recomienda el lanzador oficial según la VRAM (pcsetup.rs, recommended_preset).
    void Recommend(out string console, out string texture)
    {
        Gpu.Adapter best = Best;
        bool unknown = best == null || best.VramGb <= 0;   // sin VRAM propia no dice nada
        console = unknown || best.VramGb >= 11 ? null : "series-s";
        texture = unknown || best.VramGb >= 7 ? null : "2 levels down";
    }

    void PaintHome()
    {
        if (busy) return;
        Gpu.Adapter best = Best;
        string error = Program.GameError(gameDir), console, texture;
        string[] missing = error != null ? new string[0] : GameFiles.Where(f => !File.Exists(Path.Combine(gameDir, f))).ToArray();
        bool playing = Program.VodkaRunning();
        hero.Text = playing ? "El juego está abierto" : error != null ? "Falta la carpeta del juego" : missing.Length > 0 ? "Faltan archivos del juego" : "Listo para jugar";
        hero.Tone = !playing && (error != null || missing.Length > 0) ? Look.Warn : Look.Ink;
        hero.Detail = best == null ? "No se pudo leer la gráfica." : best.Name + (best.VramGb > 0 ? ", " + best.VramGb.ToString("0.#") + " GB de VRAM" : "");
        if (gpus.Count > 1) hero.Note = "Este PC tiene " + gpus.Count + " gráficas. Si el juego va lento o se cierra con 0xC0000409, pon vodka.exe en «Alto rendimiento» en Configuración › Sistema › Pantalla › Gráficos.";
        hero.AccessibleName = hero.Text + ". " + hero.Detail + ". " + hero.Note;
        hero.Invalidate();
        folder.Text = gameDir == "" ? "Elige la carpeta que tiene " + Program.GameExe + "." : gameDir;
        found.Text = gameDir == "" ? "" : error ?? (missing.Length > 0 ? "Faltan archivos del juego: " + string.Join(", ", missing) + ". Vuelve a copiarlo." : "Juego encontrado.");
        browse.Text = gameDir == "" ? "Elegir carpeta" : "Cambiar carpeta";
        browse.On = error != null;
        found.ForeColor = error == null && missing.Length == 0 ? Look.Ok : Look.Danger;

        foreach (Plate plate in plates) plate.On = plate.Name == consoleNow;
        bool pro = consoleNow == Ps5Pro.Id, small = best != null && best.VramGb > 0 && best.VramGb < Ps5Pro.MinVramGb;
        consoleNote.Text = pro && !settings.Exists ? "PS5 Pro necesita settings.ini: abre el juego una vez con otra consola, ciérralo y vuelve a abrir este panel."
            : pro ? (small ? "Pide 12 GB de VRAM y tu gráfica tiene " + best.VramGb.ToString("0.#") + "." : "Arranca como Series X, con 48 ajustes gráficos puestos por ti.")
                + (HasNvidia && !Program.Exists(@"dlss\nvngx_dlssd.dll") ? " Falta dlss\\nvngx_dlssd.dll: sin ella no hay Ray Reconstruction." : "")
            : consoleNow == "series-x" ? "Más detalle que Series S, y más VRAM." : "Ahorra VRAM.";
        consoleNote.ForeColor = pro && (small || !settings.Exists) ? Look.Danger : Look.Muted;
        Recommend(out console, out texture);
        // Con menos de 7 GB la recomendación también baja las texturas.
        if (!pro && console == consoleNow && texture != null && settings.Exists) consoleNote.Text += " Con tu VRAM conviene bajar también «Texture detail».";
        recommended.Visible = console != null && (consoleNow != console || texture != null && FieldOf("texture_detail") != null && FieldOf("texture_detail").Get() != texture);

        string now = PresetNow();
        foreach (Postcard card in cards)
        {
            card.On = card.Id == now;
            card.Enabled = settings.Exists && (card.Id != "custom" || now == "custom" || beforePreset != null);
        }
        DescribePreset(now);
    }

    // ---- Consola: Series S, Series X o el perfil PS5 Pro ----

    string consoleNow;
    readonly Dictionary<string, string> beforePro = new Dictionary<string, string>();   // lo que PS5 Pro sustituyó en este panel

    bool HasNvidia { get { Gpu.Adapter best = Best; return best != null && best.Nvidia; } }

    // Las opciones de los perfiles que falten en un settings.ini antiguo: sin
    // control en el panel; al guardar se añaden a su sección.
    void AddMissing()
    {
        if (!settings.Exists) return;
        foreach (string missing in Ps5Pro.Values(HasNvidia).Keys.Concat(Preset.All[0].Values(HasNvidia, "fsr").Keys).Where(k => FieldOf(k) == null).ToList())
        {
            string value = "default";
            fields.Add(new Field { Store = "settings", Key = missing, Original = value, Default = value, Get = () => value, Set = v => value = v });
        }
    }

    void SetUpConsole()
    {
        Field console = FieldOf("consola");
        consoleNow = loader["consola"];
        if (consoleNow == "series-x" && settings.Exists && Ps5Pro.IsOn(k => FieldOf(k).Get())) consoleNow = Ps5Pro.Id;
        console.Original = consoleNow;
        console.Check = v => v != Ps5Pro.Id || settings.Exists ? null
            : "PS5 Pro necesita settings.ini, y vodka lo crea la primera vez que arranca. Abre el juego una vez con Series S o Series X, ciérralo y vuelve a este panel.";
    }

    // Al entrar en PS5 Pro pone sus valores en el panel; al salir devuelve los que
    // había (o «default»), pero solo en los que siguen como los dejó PS5 Pro.
    void SetConsole(string id)
    {
        string old = consoleNow, said = "";
        if (id == old) return;
        consoleNow = id;
        if (settings.Exists && (id == Ps5Pro.Id || old == Ps5Pro.Id))
        {
            bool nested = busy;
            busy = true;
            foreach (KeyValuePair<string, string> pro in Ps5Pro.Values(HasNvidia))
            {
                Field field = FieldOf(pro.Key);
                string before;
                if (id == Ps5Pro.Id) { beforePro[pro.Key] = field.Get(); field.Set(pro.Value); }
                else if (field.Get() == pro.Value) field.Set(beforePro.TryGetValue(pro.Key, out before) ? before : "default");
            }
            if (id != Ps5Pro.Id) beforePro.Clear();
            said = id == Ps5Pro.Id ? "PS5 Pro puesto." : "Ajustes de PS5 Pro quitados.";
            busy = nested;
        }
        Touched(said);
    }

    // ---- Calidad gráfica: los preajustes del lanzador oficial ----

    Dictionary<string, string> beforePreset;   // la mezcla propia que un preajuste sustituyó en este panel

    // DLSS si esta gráfica puede con lo que hay en la carpeta, o FSR (graphics-presets.ts,
    // smartFrameGeneration). unlock: hace falta «Usar MFG-Unlocker». En RTX 20/30 con DLSS
    // INT8 también: vodka solo genera fotogramas con INT8 si le llega MFG-Unlocker
    // (streamline.rs, dlss_int8_fg), y entonces no carga los dos.
    string FrameGenerator(out bool unlock)
    {
        string arch = HasNvidia ? Gpu.Architecture(Best.Name) : "", int8 = FieldOf("LARP_DLSS_INT8").Get();
        bool streamline = Program.Exists(@"streamline\sl.interposer.dll"), old = arch == "turing" || arch == "ampere", fast = int8 != "" && int8 != "off";
        bool neural = settings.Has("neural_rendering") && FieldOf("neural_rendering").Get() == "on";
        bool int8Fg = old && streamline && fast && Program.Exists(@"dlss-int8\dlssg_sm86.dll");
        unlock = old && streamline && !fast && !neural && Program.Exists(@"mfg\MFGUnlocker.dll");
        return streamline && (arch == "ada" || arch == "blackwell") || int8Fg || unlock ? "dlss" : "fsr";
    }

    // El preajuste que coincide con el panel, sin mirar la generación de fotogramas
    // (matchesPreset), o "custom".
    string PresetNow()
    {
        if (!settings.Exists) return "";
        Preset now = Preset.All.FirstOrDefault(p => p.Values(HasNvidia, "").All(v => v.Key.StartsWith("frame_") || FieldOf(v.Key).Get() == v.Value));
        return now == null ? "custom" : now.Id;
    }

    void ApplyPreset(string id)
    {
        string now = PresetNow();
        if (id == now) return;
        bool unlock = false;
        Dictionary<string, string> values = id == "custom" ? beforePreset : Preset.All.First(p => p.Id == id).Values(HasNvidia, FrameGenerator(out unlock));
        if (unlock) values["usar_mfg"] = "1";
        if (now == "custom") beforePreset = values.Keys.ToDictionary(k => k, k => FieldOf(k).Get());
        busy = true;
        foreach (KeyValuePair<string, string> value in values) FieldOf(value.Key).Set(value.Value);
        busy = false;
        Touched("«" + cards.First(c => c.Id == id).Text + "» puesto.");
    }

    void DescribePreset(string id)
    {
        Preset preset = Preset.All.FirstOrDefault(p => p.Id == id);
        if (!settings.Exists) { presetNote.Text = "Los preajustes cambian settings.ini, y vodka lo crea la primera vez que arranca: abre el juego una vez, ciérralo y vuelve a abrir este panel."; return; }
        if (preset == null)
        {
            presetNote.Text = PresetNow() == "custom" ? "Tu propia combinación de los ajustes de la página Gráficos." : "Vuelve a la combinación que tenías antes de elegir un preajuste.";
            return;
        }
        bool unlock;
        string generator = id == PresetNow() ? InEffect("frame_generator") : FrameGenerator(out unlock), times = id == PresetNow() ? InEffect("frame_generation") : "2x";
        presetNote.Text = preset.Hint + "\n" + (HasNvidia ? "DLSS " : "FSR ") + Preset.ModeName(preset.Mode) + ", distancia de dibujado " + preset.Draw + ", peatones y tráfico " + preset.Density
            + (times == "default" || times == "off" ? ", sin generar fotogramas." : ", fotogramas " + times + (generator == "default" ? "." : " con " + generator.ToUpperInvariant() + "."))
            + (generator == "fsr" && times != "default" && times != "off" && !Program.Exists(@"fsr\amd_fidelityfx_loader_dx12.dll") ? " Falta la carpeta fsr: sin ella no se generan." : "");
    }

    // El valor que de verdad usará el juego: el de la variable que manda, o el del panel.
    string InEffect(string key)
    {
        if (!settings.Exists) return "default";
        IniOption option = settings.Options.FirstOrDefault(o => o.Key == key);
        string variable = option == null || option.WinsVar == null ? "" : ajustes.Get(option.WinsVar).ToLowerInvariant();
        return variable != "" ? variable : FieldOf(key).Get();
    }

    Field FieldOf(string key) { return fields.FirstOrDefault(f => f.Key == key); }

    // Algo cambió en el panel: cuenta lo que falta por guardar y repinta.
    void Touched(string said)
    {
        if (busy) return;
        int count = fields.Count(f => f.Get() != f.Original);
        string left = count == 0 ? "No hay cambios sin guardar." : count == 1 ? "1 cambio sin guardar." : count + " cambios sin guardar.";
        status.Text = said == "" ? left : said + " " + left;
        saveButton.On = count > 0;
        string up = InEffect("upscaler"), mode = InEffect("upscaler_mode"), size = FieldOf("LARP_RESOLUTION").Get();
        if (up == "default") up = HasNvidia ? "dlss" : "fsr";
        if (mode == "default") mode = consoleNow == "series-s" ? "quality" : "performance";
        summary.Text = (consoleNow == Ps5Pro.Id ? "PS5 Pro" : consoleNow == "series-x" ? "Series X" : "Series S") + ", "
            + (up == "off" ? "TAAU" : up.ToUpperInvariant() + " " + Preset.ModeName(mode)) + ", " + (size == "" ? "resolución del juego" : size);
        PaintHome();
        if (current.List != null) current.List.Invalidate();
    }

    // ---- Páginas de opciones ----

    void BuildOptions(string title, string icon, string tab)
    {
        const string intro = "Se aplican al arrancar el juego. Pasa el ratón por una opción para ver qué hace. El punto naranja marca las que has cambiado.";
        Page page = AddPage(title, icon, intro);
        foreach (Opt option in Opt.All.Where(o => o.Tab == tab)) AddOption(page.List, option);
        Finish(page, intro);
    }

    void AddOption(RowList list, Opt option)
    {
        if (option.Name == "consola") return;   // está en Inicio
        if (option.Name == "LARP_RESOLUTION")
        {
            string[] monitors = Gpu.Monitors();   // primero las de tus monitores; luego, las demás que admite vodka
            option.Choices = option.Choices.Take(1).Concat(monitors).Concat(Opt.VodkaSizes.Where(v => !monitors.Any(m => Opt.Value(m) == v)).Select(v => v + "=" + v)).ToArray();
        }
        bool inLoader = option.InLoaderIni;
        // Si settings.ini ya tiene esta opción, se cambia allí; la variable solo se
        // muestra si ajustes.txt la trae, para poder quitarla.
        bool moved = option.Ini != null && settings.Has(option.Ini);
        if (moved && ajustes.Get(option.Name) == "") return;
        Control box;
        if (option.Pattern == null)
        {
            var picker = new Picker();
            picker.Items.AddRange(option.Choices.Select(c => Opt.Text(c)));
            box = picker;
        }
        else
        {
            var combo = new EditCombo();
            combo.Items.AddRange(option.Choices.Select(c => Opt.Text(c)).ToArray());
            box = combo;
        }
        SetCombo(box, option, inLoader ? loader[option.Name] : ajustes.Get(option.Name));
        var field = new Field
        {
            Store = inLoader ? "loader" : "ajustes", Key = option.Name, Original = GetCombo(box, option),
            Default = inLoader ? LoaderIni.Default(option.Name) : "",
            Get = () => GetCombo(box, option), Set = v => SetCombo(box, option, v),
            Check = v => option.Pattern == null || v == "" || option.Choices.Any(c => Opt.Value(c) == v) || Regex.IsMatch(v, option.Pattern)
                ? null : option.Label + ": «" + v + "» no es un valor válido.",
        };
        var row = new Row
        {
            Name = option.Label, Key = option.Name, Help = option.Help, Control = box, Field = field,
            Where = "Se aplica al arrancar el juego.\nSe guarda en " + (inLoader ? "loader.ini" : "ajustes.txt") + " como " + option.Name + ".",
        };
        EventHandler changed = delegate
        {
            string v = field.Get();
            if (moved) Warn(list, row, v == "" ? "" : "vodka 0.9.2 la tiene en settings.ini (" + option.Ini + "): quítala de aquí y cámbiala allí.");
            if (option.Name == "LARP_RESOLUTION") Warn(list, row, v == "" || Opt.VodkaSizes.Contains(v) ? "" : "vodka no admite " + v + ": la ignorará.");
            Touched("");
        };
        if (box is Picker) ((Picker)box).Changed += changed;
        else
        {
            box.TextChanged += changed;
            ((EditCombo)box).SelectedIndexChanged += changed;
        }
        fields.Add(field);
        list.Add(row);
        changed(null, null);
    }

    static void SetCombo(Control box, Opt option, string value)
    {
        string known = option.Choices.FirstOrDefault(c => Opt.Value(c) == value), text = known == null ? value : Opt.Text(known);
        if (box is Picker) { ((Picker)box).Value = text; return; }
        var combo = (EditCombo)box;
        combo.SelectedIndex = -1;   // si no, al mostrarse volvería a la opción elegida antes
        if (known != null) combo.SelectedItem = text; else combo.Text = text;
    }

    static string GetCombo(Control box, Opt option)
    {
        string text = box is Picker ? ((Picker)box).Value : box.Text.Trim();
        foreach (string choice in option.Choices) if (Opt.Text(choice) == text) return Opt.Value(choice);
        return text;
    }

    void BuildIni(string title, string icon, string section, string intro)
    {
        Page page = AddPage(title, icon, intro);
        List<IniOption> options = settings.Options.Where(o => o.Section == section).ToList();
        if (!settings.Exists)
            page.List.Add(new Row { Ink = Look.Warn, Text = "No existe " + settings.FilePath + ".\nvodka lo crea la primera vez que arranca: abre el juego una vez, ciérralo y vuelve a abrir este panel." });
        else if (options.Count == 0)
            page.List.Add(new Row { Ink = Look.Warn, Text = "Tu settings.ini es de una versión anterior de vodka y no trae estas opciones: vodka no añade las nuevas a un archivo que ya existe.\n\n"
                + "Puedes cambiarlas en el menú F10 del juego. Para verlas aquí, renombra " + settings.FilePath + ", abre el juego una vez y ciérralo: vodka lo crea completo, "
                + "con todos los ajustes de fábrica (las partidas no se tocan)." });
        foreach (IniOption option in options) AddIni(page.List, option);
        Finish(page, intro);
    }

    // Los botones se llaman igual en cada grupo (menú F10 › Controls).
    static string Group(string key)
    {
        if (!key.StartsWith("controller_remap_")) return "";
        string rest = key.Substring("controller_remap_".Length);
        return rest.StartsWith("drive_") ? "Conducción" : rest.StartsWith("boat_") ? "Barco"
            : rest.StartsWith("fly_") ? "Vuelo" : rest.StartsWith("drone_") ? "Dron" : "A pie";
    }

    // El aviso de una opción de settings.ini sobre la que manda una variable de ajustes.txt.
    string Winner(string variable) { return string.IsNullOrEmpty(variable) || ajustes.Get(variable) == "" ? "" : "Manda " + variable + ", que está en ajustes.txt."; }

    // Pone o quita un aviso.
    void Warn(RowList list, Row row, string warn)
    {
        if (warn == row.Warn) return;
        row.Warn = warn;
        row.Control.AccessibleDescription = (warn + " " + row.Help).Trim();
        list.Arrange();
        if (current != null && current.List == list && list.Current == row) info.Row = row;
    }

    // Un desplegable con los valores de su comentario.
    void AddIni(RowList list, IniOption option)
    {
        var box = new Picker();
        box.Items.AddRange(option.Values);
        box.Value = option.Value;
        var field = new Field { Store = "settings", Key = option.Key, Original = option.Value, Default = "default", Get = () => box.Value, Set = v => box.Value = v };
        fields.Add(field);
        box.Changed += delegate { Touched(""); };
        list.Add(new Row
        {
            Name = option.Label, Group = Group(option.Key), Key = option.Key, Help = option.Help, Control = box, Field = field,
            Where = (option.Effect == "" ? "" : "Se aplica " + option.Effect + ".\n") + "Se guarda en settings.ini como " + option.Key + "."
                + (option.WinsVar != null ? "\nSi ajustes.txt tiene " + option.WinsVar + ", manda esa variable." : ""),
            Wins = option.WinsVar ?? "", Warn = Winner(option.WinsVar),
        });
    }

    // ---- NVIDIA, componentes y registros ----

    Row nvidiaState;
    LeoButton[] nvidiaButtons;
    RowList nvidiaList;

    void BuildNvidia()
    {
        const string intro = "La memoria para shaders del driver (shader heap): el ajuste 0x001ABC0F del perfil de NVIDIA que tiene vodka.exe.";
        Page page = AddPage("NVIDIA", "\uE950", intro);
        nvidiaList = page.List;
        nvidiaState = new Row { Text = " ", Ink = Look.Ink };
        nvidiaButtons = new[]
        {
            Btn("1024 MB", 100, delegate { WriteNvidia("0x40000000"); }),
            Btn("2048 MB", 100, delegate { WriteNvidia("0x80000000"); }),
            Btn("De fábrica (512 MB)", 160, delegate { WriteNvidia("borrar"); }),
        };
        page.List.Add(nvidiaState);
        page.List.Add(new Row { Control = Strip(nvidiaButtons.Concat(new[] { Btn("Volver a leer", 116, delegate { ReadNvidia(); }) }).ToArray()) });
        page.List.Add(new Row { Text = "El driver usa 512 MB de fábrica; si se le queda corto, el juego puede cerrarse con 0x887A0005. Leerlo no necesita permisos; "
            + "escribirlo pide permiso de administrador solo para esa escritura." });
        page.List.Add(new Row { Text = "vodka.exe, en cada arranque, suma 0x40000000 (1024 MB) al valor de su perfil. Con 1024 MB no cambia nada. Con 2048 MB intenta "
            + "escribir 3072 MB (0xC0000000): sin permisos de administrador no puede y solo deja un aviso en su registro. No ejecutes «vodka.exe nvprofile» "
            + "como administrador (lo hacen el lanzador oficial y el paso del perfil de NVIDIA de 1-preparar.cmd): eso sí lo dejaría en 3072 MB." });
        if (Best != null && Best.VramGb < 5)
            page.List.Add(new Row { Ink = Look.Warn, Text = "Con " + Best.VramGb.ToString("0.#") + " GB de VRAM subirlo no está probado: empieza por 1024 MB." });
        Finish(page, intro);
        ReadNvidia();
    }

    void ReadNvidia()
    {
        Nvidia.State read = Nvidia.Read();
        foreach (LeoButton button in nvidiaButtons) button.Enabled = read.Error == null;
        nvidiaState.Text = read.Error != null ? "No disponible: " + read.Error
            : read.Profile == null ? "vodka.exe no está en ningún perfil del driver: vale el de fábrica (512 MB). Al escribir, el loader lo mete en el perfil «larp», como vodka."
            : "Perfil «" + read.Profile + "». Valor: " + Nvidia.Describe(read.Value) + ".";
        nvidiaList.Arrange();
    }

    // Escribe el ajuste con una copia de este programa elevada con «runas»: solo
    // esa copia tiene permisos de administrador; el panel y el juego, no.
    void WriteNvidia(string value)
    {
        var start = new ProcessStartInfo(Application.ExecutablePath, "--nvidia " + value)
        {
            Verb = "runas", UseShellExecute = true, WorkingDirectory = Program.Here,
        };
        int code;
        try
        {
            using (Process p = Process.Start(start))
            {
                if (p == null) { code = -1; }
                else { p.WaitForExit(); code = p.ExitCode; }
            }
        }
        catch (System.ComponentModel.Win32Exception e) { code = e.NativeErrorCode == 1223 ? 1223 : (e.NativeErrorCode != 0 ? e.NativeErrorCode : -1); }
        if (code == 1223) MessageBox.Show("Cancelado: Windows no dio permiso de administrador.", Text);
        else if (code != 0) MessageBox.Show("El driver no aceptó el cambio (código " + code + ").", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        ReadNvidia();
    }

    void BuildComponents()
    {
        const string intro = "Compara cada DLL con el SHA-256 que fija scripts\\get-runtimes.ps1. Solo informa: no descarga nada.";
        Page page = AddPage("Componentes", "\uE71D", intro);
        var list = new ListView { View = View.Details, FullRowSelect = true, OwnerDraw = true, BorderStyle = BorderStyle.None, BackColor = Look.Raised, ForeColor = Look.Ink, HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = "Componentes" };
        list.Columns.Add("Componente", Look.S(230));
        list.Columns.Add("Archivo", Look.S(290));
        list.Columns.Add("Estado", Look.S(240));
        list.DrawColumnHeader += (s, e) =>
        {
            using (var brush = new SolidBrush(Look.Surface)) e.Graphics.FillRectangle(brush, e.Bounds);
            Look.Line(e.Graphics, e.Header.Text, Look.Bold, Look.Muted, Rectangle.Inflate(e.Bounds, -Look.S(6), 0));
        };
        list.DrawItem += (s, e) => e.DrawDefault = true;
        list.DrawSubItem += (s, e) => e.DrawDefault = true;
        Look.DarkScroll(list);
        list.ClientSizeChanged += delegate { list.Columns[2].Width = Math.Max(Look.S(160), list.ClientSize.Width - list.Columns[0].Width - list.Columns[1].Width); };
        EventHandler fill = delegate
        {
            Cursor = Cursors.WaitCursor;
            list.Items.Clear();
            List<string[]> pinned = Runtimes.Pinned();
            if (pinned == null) list.Items.Add(new ListViewItem(new[] { "", @"scripts\get-runtimes.ps1", "no está: no hay hashes con que comparar" }));
            else foreach (string[] dll in pinned)
            {
                string result = Runtimes.Check(dll[1], dll[2]);
                var item = new ListViewItem(new[] { dll[0], dll[1], result });
                item.ForeColor = result == "correcto" ? Look.Ok : result == "falta" ? Look.Faint : Look.Danger;
                list.Items.Add(item);
            }
            Cursor = Cursors.Default;
        };
        page.List.Add(new Row { Control = Strip(Btn("Comprobar de nuevo", 150, fill)) });
        page.List.Add(new Row { Control = list, Fill = true });
        page.Opened = () => { if (list.Items.Count == 0) fill(null, null); };
        Finish(page, intro);
    }

    void BuildLogs()
    {
        string crashes = Path.Combine(Program.DataDir(), @"7952987A\crashes.log");
        string intro = "vodka escribe su salida en logs\\steam.log (la de la partida anterior, en steam.previous.log) y sus cierres en " + crashes + ".";
        Page page = AddPage("Registros", "\uE7C3", intro);
        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            BackColor = Look.Raised, ForeColor = Look.Muted, Font = Look.Letter(12, FontStyle.Regular, "Consolas"), AccessibleName = "Últimos cierres",
        };
        Look.DarkScroll(text);
        EventHandler show = delegate { text.Text = LastCrashes(crashes, 10); };
        page.List.Add(new Row { Control = Strip(Btn("Abrir carpeta logs", 140, delegate { Program.OpenFolder(Path.Combine(Program.Here, "logs")); }), Btn("Ver últimos cierres", 144, show)) });
        page.List.Add(new Row { Control = text, Fill = true });
        page.Opened = () => { if (text.Text == "") show(null, null); };
        Finish(page, intro);
    }

    // Los últimos cierres de crashes.log, el más reciente primero. Cada uno
    // empieza con una línea "unix time <segundos>, process <número>".
    static string LastCrashes(string path, int count)
    {
        if (!File.Exists(path)) return "No hay cierres registrados (no existe " + path + ").";
        string all;
        try
        {
            // vodka lo tiene abierto para escribir mientras se juega.
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file)) all = reader.ReadToEnd();
        }
        catch (IOException e) { return "No se pudo leer " + path + ": " + e.Message; }
        catch (UnauthorizedAccessException e) { return "No se pudo leer " + path + ": " + e.Message; }
        var entries = new List<string>();
        foreach (string line in all.Split('\n'))
        {
            Match start = Regex.Match(line, @"^unix time (\d+), process (\d+)");
            if (start.Success)
            {
                long unixSeconds;
                string when = long.TryParse(start.Groups[1].Value, out unixSeconds) && unixSeconds >= 0 && unixSeconds <= 253402300799L
                    ? DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")
                    : "unix time " + start.Groups[1].Value;
                entries.Add(when + "  (proceso " + start.Groups[2].Value + ")\r\n");
            }
            else if (entries.Count > 0 && line.Trim().Length > 0)
                entries[entries.Count - 1] += "    " + line.Trim() + "\r\n";
        }
        entries.Reverse();
        return entries.Count == 0 ? "crashes.log está vacío." : string.Join("\r\n", entries.Take(count));
    }

    // ---- Avisos, guardar, restaurar y jugar ----

    void RefreshBanner()
    {
        var lines = new List<string>();
        if (Program.VodkaRunning()) lines.Add("vodka.exe está abierto: el panel no escribirá settings.ini (el menú F10 lo escribe en vivo).");
        foreach (IniOption option in settings.Options.Where(o => o.WinsVar != null && ajustes.Get(o.WinsVar) != ""))
            lines.Add("ajustes.txt tiene " + option.WinsVar + ", que gana sobre «" + option.Label + "» de settings.ini: quítala de ajustes.txt para usar el panel.");
        banner.Text = string.Join("\n", lines);
        banner.Visible = lines.Count > 0;
        SizeBanner();
        DockOrder();
        foreach (Page page in pages.Where(p => p.List != null))
            foreach (Row row in page.List.Rows.Where(r => r.Wins != "")) Warn(page.List, row, Winner(row.Wins));
    }

    void SizeBanner()
    {
        int height = Look.Height(banner.Text, Look.Body, host.Width - banner.Padding.Horizontal) + banner.Padding.Vertical;
        if (banner.Height != height) banner.Height = height;
    }

    // Escribe solo lo que cambió, y antes deja una copia .bak de settings.ini y
    // ajustes.txt. settings.ini se vuelve a leer al guardar, para no pisar lo que
    // el menú F10 haya cambiado mientras tanto.
    bool Save()
    {
        List<Field> changed = fields.Where(f => f.Get() != f.Original).ToList();
        foreach (Field field in changed)
        {
            string error = field.Check == null ? null : field.Check(field.Get());
            if (error != null) { MessageBox.Show(error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        }
        if (changed.Any(f => f.Store == "settings") && Program.VodkaRunning())
        {
            // Entrar o salir de PS5 Pro es cambiar la consola y settings.ini: o los dos o ninguno.
            Field console = FieldOf("consola");
            bool pro = changed.Contains(console) && (console.Get() == Ps5Pro.Id || console.Original == Ps5Pro.Id);
            MessageBox.Show("vodka.exe está abierto y escribe settings.ini en vivo (menú F10): los cambios de settings.ini no se guardan"
                + (pro ? ", ni el de consola, que va con ellos" : "") + ". Cierra el juego y vuelve a guardar.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            changed.RemoveAll(f => f.Store == "settings" || pro && f == console);
        }
        var saved = new List<string>();
        // Cada archivo por separado: si uno falla, lo ya escrito cuenta como guardado y el
        // resto sigue pendiente. settings.ini va antes que la consola de loader.ini.
        Action<string, string, Action<List<Field>>> write = (store, name, how) =>
        {
            List<Field> group = changed.Where(f => f.Store == store).ToList();
            if (group.Count == 0) return;
            how(group);
            foreach (Field field in group) field.Original = field.Get();
            saved.Add(name);
        };
        string failed = null;
        try
        {
            write("ruta", "ruta-juego.txt", group => Program.WriteGameDir(group[0].Get()));
            write("settings", "settings.ini", group =>
            {
                var file = new SettingsIni(settings.FilePath);
                if (!file.Exists) throw new IOException("ya no existe " + file.FilePath);
                foreach (Field field in group) file.Set(field.Key, field.Get());
                file.Save(true);
            });
            write("ajustes", "ajustes.txt", group =>
            {
                var file = new AjustesTxt();
                foreach (Field field in group) file.Put(field.Key, field.Get());
                file.Save(true);
                ajustes = file;
            });
            write("loader", "loader.ini", group =>
            {
                var values = new Dictionary<string, string>(loader);
                foreach (Field field in group) values[field.Key] = field.Get() == Ps5Pro.Id ? "series-x" : field.Get();   // vodka.exe no conoce ps5-pro
                LoaderIni.Save(values);
                foreach (Field field in group) loader[field.Key] = values[field.Key];
            });
        }
        catch (Exception e) { failed = e.Message; }
        Touched(saved.Count == 0 ? "" : "Guardado a las " + DateTime.Now.ToString("HH:mm") + ": " + string.Join(", ", saved) + ".");
        RefreshBanner();
        if (failed != null) MessageBox.Show("No se pudo guardar todo: " + failed, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        return failed == null;
    }

    void Restore()
    {
        busy = true;
        foreach (Field field in fields) if (field.Default != null) field.Set(field.Default);
        busy = false;
        Touched("Valores de fábrica puestos.");
    }

    void PlayClicked()
    {
        if (Program.VodkaRunning()) { MessageBox.Show("vodka.exe ya está abierto.", Text); return; }
        if (!Save()) return;
        string error = NeedsGame ? Program.GameError(FieldOf("ruta-juego.txt").Get()) : null;
        if (error != null) { Open(pages[0]); MessageBox.Show(error + "\nElígela en Inicio, con «" + browse.Text + "».", Text); return; }
        Play = true;
        Close();
    }
}

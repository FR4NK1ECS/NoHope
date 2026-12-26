// vodka-loader (edición VODKA 0.9.2): lanzador ligero con panel de ajustes,
// separación de partidas/caché, presets de CPU/disco/conducción, precompilación
// offline de shaders, gestor de mods y analizador de rendimiento.
//
// Va junto a vodka.exe y todo lo busca en esa carpeta salvo que el usuario elija
// rutas propias (LARP_DATA_DIR / LARP_CACHE_DIR). No usa la red. Solo abre:
// vodka.exe, una copia elevada de sí mismo (únicamente para escribir el ajuste
// de NVIDIA) y el Explorador (para abrir carpetas).
//
// Uso:
//   vodka-loader.exe                  Abre el panel si abrir_panel_al_iniciar=1 (defecto),
//                                     o lanza directo si está en 0 (modo Steam).
//   vodka-loader.exe --jugar          Lanza el juego directamente sin abrir el panel.
//   vodka-loader.exe <opciones>       Pasa las opciones a vodka.exe tal cual.
//   vodka-loader.exe --ajustes        Abre siempre el panel (Guardar, Restaurar, Jugar).
//   vodka-loader.exe --solo-mostrar   Escribe logs\steam.log sin abrir el juego.
//   vodka-loader.exe --sin-esperar    Lanza vodka.exe y cierra el loader al instante
//                                     (0 % CPU / 0 MB RAM; sin overlay de Steam).
//   vodka-loader.exe --nvidia <0x40000000|0x80000000|borrar>
//                                     Uso interno: copia elevada para NVAPI DRS.
//
// Compilar con el csc.exe de Windows (.NET Framework 4.x, C# 5):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /codepage:65001
//     /target:winexe /platform:x64 /optimize+ /r:System.Windows.Forms.dll
//     /r:System.Drawing.dll /out:vodka-loader.exe vodka-loader.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    public const string LoaderVersion = "0.9.2-opt";
    public static readonly string Here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    public static readonly string VodkaExe = Path.Combine(Here, "vodka.exe");
    public const string GameExe = "game_scarlett_master.exe";
    static readonly Encoding Oem = Encoding.GetEncoding(GetOEMCP());

    static StreamWriter log;
    static readonly object logLock = new object();
    static string logMode = "buffer";
    static DateTime lastFlush = DateTime.UtcNow;

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll")] static extern int GetOEMCP();

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--nvidia") return Nvidia.Write(args[1]);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var bootOptions = LoaderIni.Load();
            bool forcePlay = false;
            bool panel = (GetAsyncKeyState(0x10) & 0x8000) != 0;   // Shift pulsado ahora mismo
            bool detachedFlag = false;
            var filtered = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--ajustes") { panel = true; continue; }
                if (args[i] == "--jugar") { forcePlay = true; continue; }
                if (args[i] == "--sin-esperar") { detachedFlag = true; continue; }
                filtered.Add(args[i]);
            }
            args = filtered.ToArray();

            if (!panel && !forcePlay && args.Length == 0 && bootOptions["abrir_panel_al_iniciar"] == "1")
                panel = true;

            if (!panel && args.Length == 0 && GameError(ReadGameDir()) != null)
            {
                MessageBox.Show("Falta la carpeta del juego: elígela en el panel y pulsa Jugar.", "vodka-loader");
                panel = true;
            }
            if (panel)
            {
                var form = new PanelForm { NeedsGame = args.Length == 0 };
                Application.Run(form);
                if (!form.Play) return 0;
            }
            return Launch(args, detachedFlag);
        }
        catch (Exception e)
        {
            Fail("Error inesperado: " + e.Message);
            return 1;
        }
    }

    public static Dictionary<string, string> BuildRuntimeEnv(Dictionary<string, string> options, out bool useMfg)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        env["LARP_DATA_DIR"] = Path.Combine(Here, "data");
        env["LARP_CACHE_DIR"] = Path.Combine(Here, "cache");
        env["LARP_DLSS_PATH"] = Path.Combine(Here, "dlss");
        env["LARP_SHADER_REPLACE"] = Path.Combine(Here, "shader-replace");
        if (Exists(@"streamline\sl.interposer.dll")) env["LARP_STREAMLINE_DIR"] = Path.Combine(Here, "streamline");
        if (Exists(@"fsr\amd_fidelityfx_loader_dx12.dll")) env["LARP_FSR_PATH"] = Path.Combine(Here, "fsr");
        if (Exists(@"xess\libxess.dll") || Exists(@"xess\libxess_fg.dll")) env["LARP_XESS_PATH"] = Path.Combine(Here, "xess");

        string xessFg = XessFrameGeneration();
        useMfg = xessFg == null && options["usar_mfg"] == "1" && Exists(@"mfg\MFGUnlocker.dll");
        if (xessFg != null) env["LARP_XESS_FG"] = xessFg;
        if (useMfg) env["LARP_MFG_UNLOCKER"] = Path.Combine(Here, @"mfg\MFGUnlocker.dll");

        env["SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD"] = "0";
        env["SDL_GAMECONTROLLER_IGNORE_DEVICES"] = "";

        string ajustesPath = Path.Combine(Here, "ajustes.txt");
        if (File.Exists(ajustesPath))
        {
            foreach (string raw in File.ReadAllLines(ajustesPath, Encoding.UTF8))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                env[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
        }

        string dlssInt8;
        if (env.TryGetValue("LARP_DLSS_INT8", out dlssInt8) && !string.IsNullOrEmpty(dlssInt8))
        {
            string int8Dir;
            if ((!env.TryGetValue("LARP_DLSS_INT8_DIR", out int8Dir) || string.IsNullOrEmpty(int8Dir))
                && Exists(@"dlss-int8\dlssg_sm86.dll"))
                env["LARP_DLSS_INT8_DIR"] = Path.Combine(Here, "dlss-int8");
        }
        return env;
    }

    static int Launch(string[] args, bool detachedFlag)
    {
        if (!File.Exists(VodkaExe)) { Fail("No encuentro vodka.exe en " + Here); return 1; }

        bool dryRun = args.Length > 0 && args[0] == "--solo-mostrar";
        string[] rest = dryRun ? Skip(args, 1) : args;
        var options = LoaderIni.Load();
        bool detached = !dryRun && (detachedFlag || options["cerrar_al_lanzar"] == "1");
        logMode = options["modo_log"];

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

        // En modo buffer/minimo usamos búfer de 32 KB y vaciado periódico para evitar
        // cientos de micro-escrituras a disco por segundo mientras juegas.
        int bufferSize = logMode == "completo" ? 4096 : 32768;
        log = new StreamWriter(logPath, false, new UTF8Encoding(false), bufferSize);
        log.AutoFlush = (logMode == "completo");
        lastFlush = DateTime.UtcNow;

        WriteHeader("vodka-loader " + LoaderVersion + ": " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        WriteHeader("vodka-loader: modo_log=" + logMode + ", cerrar_al_lanzar=" + (detached ? "1" : "0"));
        WriteHeader("vodka-loader: " + Quote(VodkaExe) + " " + arguments);

        bool mfg;
        var env = BuildRuntimeEnv(options, out mfg);
        foreach (KeyValuePair<string, string> kv in env)
        {
            Set(kv.Key, kv.Value);
        }

        if (dryRun)
        {
            WriteHeader("vodka-loader: --solo-mostrar, no se abre vodka.exe");
            CloseLog();
            return 0;
        }
        if (mfg) MarkMfgMenuSeen();

        var psi = new ProcessStartInfo(VodkaExe, arguments);
        psi.WorkingDirectory = Here;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;

        if (detached)
        {
            // Sin loader que lea su salida, el juego escribe su propio registro.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LARP_LOG_FILE")))
            {
                string juego = Path.Combine(logs, "juego.log");
                try { if (File.Exists(juego)) File.Copy(juego, Path.Combine(logs, "juego.previous.log"), true); }
                catch (IOException) { }
                Set("LARP_LOG_FILE", juego);
            }
            WriteHeader("vodka-loader: lanzado en modo independiente (sin esperar; consumo 0 en segundo plano).");
            CloseLog();
            Process pDetached = Process.Start(psi);
            if (pDetached != null) pDetached.Dispose();
            return 0;
        }

        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);

        Process p = Process.Start(psi);
        p.OutputDataReceived += (s, e) => { if (e.Data != null) WriteGameLine(e.Data, false); };
        p.ErrorDataReceived += (s, e) => { if (e.Data != null) WriteGameLine(e.Data, true); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        int code = p.ExitCode;
        p.Dispose();
        WriteHeader("vodka-loader: vodka.exe termino con codigo " + code);
        CloseLog();
        return code;
    }

    static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, string.IsNullOrEmpty(value) ? null : value);
        WriteHeader("vodka-loader: " + name + (string.IsNullOrEmpty(value) ? " quitada" : "=" + value));
    }

    static bool IsImportantLine(string text, bool isStderr)
    {
        if (isStderr) return true;
        string lower = text.ToLowerInvariant();
        return lower.Contains("error") || lower.Contains("warn") || lower.Contains("hitch:")
            || lower.Contains("crash") || lower.Contains("fault") || lower.Contains("0x887a")
            || lower.Contains("device removed") || lower.Contains("stream score")
            || lower.Contains("frame generation: paused") || lower.Contains("nvwgf2umx")
            || lower.Contains("vodka build") || lower.Contains("dstorage:") || lower.Contains("d3d12 background");
    }

    static void WriteHeader(string text)
    {
        lock (logLock)
        {
            if (log != null) log.WriteLine(text);
        }
    }

    static void WriteGameLine(string text, bool isStderr)
    {
        bool important = IsImportantLine(text, isStderr);
        if (logMode == "minimo" && !important) return;
        lock (logLock)
        {
            if (log == null) return;
            log.WriteLine(text);
            if (!log.AutoFlush)
            {
                DateTime now = DateTime.UtcNow;
                if (important || (now - lastFlush).TotalSeconds >= 3.0)
                {
                    log.Flush();
                    lastFlush = now;
                }
            }
        }
    }

    static void CloseLog()
    {
        lock (logLock)
        {
            if (log != null)
            {
                try { log.Flush(); } catch { }
                log.Dispose();
                log = null;
            }
        }
    }

    static string XessFrameGeneration()
    {
        var settings = new SettingsIni(SettingsPath());
        if (!settings.ValueOf("frame_generator").Equals("xess", StringComparison.OrdinalIgnoreCase)) return null;
        string times = settings.ValueOf("frame_generation").ToLowerInvariant();
        return times == "2x" || times == "3x" || times == "4x" ? times.Substring(0, 1) : null;
    }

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

    public static string DataDir()
    {
        string dir = new AjustesTxt().Get("LARP_DATA_DIR");
        return dir != "" ? dir : Path.Combine(Here, "data");
    }

    public static string CacheDir()
    {
        string dir = new AjustesTxt().Get("LARP_CACHE_DIR");
        return dir != "" ? dir : Path.Combine(Here, "cache");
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
            string dir = line.Trim();
            if (dir.Length > 0) return dir.TrimEnd('\\');
        }
        return null;
    }

    public static void WriteGameDir(string dir) { File.WriteAllText(Path.Combine(Here, "ruta-juego.txt"), dir + "\r\n", Oem); }

    public static string GameError(string game)
    {
        if (string.IsNullOrEmpty(game)) return "No hay carpeta del juego (ruta-juego.txt).";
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

    static void Fail(string message)
    {
        WriteHeader("vodka-loader: " + message);
        CloseLog();
        MessageBox.Show(message, "vodka-loader", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

// Detecta rutas oficiales (solo lectura) de %APPDATA%\app.skuza.vodka\launcher-config.json
// y %LOCALAPPDATA%\larp\data|cache sin modificar ni mover nada en el sistema.
static class OfficialPaths
{
    public class Detected { public string GameDir, DataDir, CacheDir, ConfigPath; }

    public static string DefaultDataDir()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"larp\data");
    }

    public static string DefaultCacheDir()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"larp\cache");
    }

    public static Detected Detect()
    {
        var d = new Detected();
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string cfg = Path.Combine(appData, @"app.skuza.vodka\launcher-config.json");
        if (File.Exists(cfg))
        {
            d.ConfigPath = cfg;
            try
            {
                string json = File.ReadAllText(cfg, Encoding.UTF8);
                d.GameDir = JsonString(json, "gameDir") ?? JsonString(json, "game_dir");
                d.DataDir = JsonString(json, "dataDir") ?? JsonString(json, "data_dir");
                d.CacheDir = JsonString(json, "cacheDir") ?? JsonString(json, "cache_dir");
            }
            catch { }
        }
        if (string.IsNullOrEmpty(d.DataDir) && Directory.Exists(DefaultDataDir())) d.DataDir = DefaultDataDir();
        if (string.IsNullOrEmpty(d.CacheDir) && Directory.Exists(DefaultCacheDir())) d.CacheDir = DefaultCacheDir();
        return d;
    }

    static string JsonString(string json, string key)
    {
        Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        if (!m.Success) return null;
        string raw = m.Groups[1].Value;
        raw = raw.Replace("\\\\", "\\").Replace("\\/", "/").Replace("\\\"", "\"");
        return raw.Trim().TrimEnd('\\');
    }

    public static string DriveSpaceNote(string folderPath, out bool lowSpace)
    {
        lowSpace = false;
        try
        {
            if (string.IsNullOrEmpty(folderPath)) return "";
            string root = Path.GetPathRoot(folderPath);
            if (string.IsNullOrEmpty(root)) return "";
            var di = new DriveInfo(root);
            if (!di.IsReady) return "";
            double freeGb = di.AvailableFreeSpace / 1073741824.0;
            double pct = (di.AvailableFreeSpace * 100.0) / Math.Max(1L, di.TotalSize);
            lowSpace = freeGb < 25.0 || pct < 8.0;
            return "Disco " + root.TrimEnd('\\') + " — libre: " + freeGb.ToString("0.0") + " GB (" + pct.ToString("0.0") + "%)"
                + (lowSpace ? " [ESPACIO BAJO]" : "");
        }
        catch { return ""; }
    }
}

// loader.ini: ajustes propios del loader.
static class LoaderIni
{
    static string IniPath { get { return Path.Combine(Program.Here, "loader.ini"); } }

    static readonly string[,] Table =
    {
        { "consola", "series-s", "^series-[xs]$" },
        { "saltar_intro", "0", "^[01]$" },
        { "usar_mfg", "1", "^[01]$" },
        { "stream_budget", "", "^([1-9][0-9]*)?$" },
        { "card_budget", "", "^([1-9][0-9]*)?$" },
        { "modo_log", "buffer", "^(buffer|minimo|completo)$" },
        { "abrir_panel_al_iniciar", "1", "^[01]$" },
        { "cerrar_al_lanzar", "0", "^[01]$" },
        { "tema", "rojo", "^(rojo|oscuro|claro)$" },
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
        var text = new StringBuilder("# vodka-loader " + Program.LoaderVersion + ": sus propios ajustes. Las variables LARP_* van en ajustes.txt.\r\n");
        for (int i = 0; i < Table.GetLength(0); i++) text.Append(Table[i, 0] + "=" + values[Table[i, 0]] + "\r\n");
        File.WriteAllText(IniPath, text.ToString(), Encoding.ASCII);
    }
}

class TextFile
{
    static readonly Encoding Bytes = Encoding.GetEncoding(28591);
    public readonly string FilePath;
    public readonly List<string> Lines = new List<string>();

    public TextFile(string path)
    {
        FilePath = path;
        if (!File.Exists(path)) return;
        foreach (string line in Regex.Split(Bytes.GetString(File.ReadAllBytes(path)), "(?<=\n)"))
            if (line.Length > 0) Lines.Add(line);
    }

    public bool Exists { get { return File.Exists(FilePath); } }
    public static string Body(string line) { return line.TrimEnd('\r', '\n'); }
    public static string Ending(string line) { return line.Substring(Body(line).Length); }
    public static string Show(string line) { return Encoding.UTF8.GetString(Bytes.GetBytes(Body(line))); }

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
        if (backup && Exists) File.Copy(FilePath, FilePath + ".bak", true);
        File.WriteAllBytes(FilePath, Bytes.GetBytes(string.Concat(Lines)));
    }
}

class AjustesTxt : TextFile
{
    public AjustesTxt() : base(Path.Combine(Program.Here, "ajustes.txt")) { }

    static string Name(string line)
    {
        string text = Body(line).Trim().TrimStart('\u00EF', '\u00BB', '\u00BF');
        int eq = text.IndexOf('=');
        return text.Length == 0 || text[0] == '#' || text[0] == ';' || eq <= 0 ? null : text.Substring(0, eq).Trim();
    }

    static bool Is(string line, string name) { return string.Equals(Name(line), name, StringComparison.OrdinalIgnoreCase); }

    public string Get(string name)
    {
        string value = "";
        foreach (string line in Lines)
            if (Is(line, name)) { string text = Show(line); value = text.Substring(text.IndexOf('=') + 1).Trim(); }
        return value;
    }

    public void Put(string name, string value)
    {
        bool done = false;
        for (int i = Lines.Count - 1; i >= 0; i--)
        {
            if (!Is(Lines[i], name)) continue;
            if (value == "") Lines.RemoveAt(i);
            else if (!done)
            {
                string text = Body(Lines[i]);
                Lines[i] = text.Substring(0, text.IndexOf('=') + 1) + EncodeUtf8AsLatin1(value) + Ending(Lines[i]);
                done = true;
            }
        }
        if (value == "" || done) return;
        if (Lines.Count == 0) Lines.Add("# vodka: variables LARP_* (NOMBRE=valor, una por linea; # para comentarios)\r\n");
        if (Ending(Lines[Lines.Count - 1]) == "") Lines[Lines.Count - 1] += Newline;
        Lines.Add(name + "=" + EncodeUtf8AsLatin1(value) + Newline);
    }

    static string EncodeUtf8AsLatin1(string s)
    {
        return Encoding.GetEncoding(28591).GetString(Encoding.UTF8.GetBytes(s));
    }
}

class IniOption
{
    public string Section, Key, Label, Help, Effect, WinsVar, Value;
    public List<string> Values = new List<string>();
    public bool Range;
    public int Min, Max;
    public int Line;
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
                Options.Add(option);
            }
            option.Line = i;
            option.Value = text.Substring(text.IndexOf('=') + 1).Split(';', '#')[0].Trim();
        }
    }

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
                option.Range = true;
                option.Min = int.Parse(range.Groups[1].Value);
                option.Max = int.Parse(range.Groups[2].Value);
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

    public void Set(string key, string value)
    {
        IniOption option = Options.FirstOrDefault(o => o.Key == key);
        if (option == null) return;
        string line = Body(Lines[option.Line]);
        int eq = line.IndexOf('=');
        string after = line.Substring(eq + 1);
        int start = after.Length - after.TrimStart().Length;
        int end = after.IndexOfAny(new[] { ';', '#' });
        if (end < start) end = after.Length;
        int length = after.Substring(start, end - start).TrimEnd().Length;
        Lines[option.Line] = line.Substring(0, eq + 1) + after.Substring(0, start) + value
            + after.Substring(start + length) + Ending(Lines[option.Line]);
    }
}

// Opciones del panel (ajustes.txt y loader.ini) verificadas contra VODKA v0.9.2.
class Opt
{
    public string Tab, Group, Name, Label, Help, Pattern;
    public string[] Choices;

    public bool InLoaderIni { get { return !Name.StartsWith("LARP_"); } }
    public static string Value(string choice) { return choice.Substring(0, choice.IndexOf('=')); }
    public static string Text(string choice) { return choice.Substring(choice.IndexOf('=') + 1); }

    // Las 24 resoluciones admitidas por LARP_RESOLUTION en VODKA v0.9.2 (crates/larp-game/src/settings.rs).
    public static readonly string[] VodkaSizes =
    {
        "5120x2160", "5120x1440", "3840x2400", "3840x2160", "3840x1600", "3840x1080",
        "3440x1440", "2880x1920", "2880x1800", "2560x1600", "2560x1440", "2560x1080",
        "2160x1440", "1920x1200", "1920x1080", "1680x1050", "1664x936", "1600x1200",
        "1600x900", "1440x1080", "1440x900", "1280x960", "1280x800", "1280x720"
    };

    const string Integer = @"^\d+$", PositiveInt = @"^[1-9]\d*$", Number = @"^-?\d+(\.\d+)?$";
    const string No = "=No", Yes = "1=Sí";

    static Opt O(string tab, string group, string name, string label, string help, string pattern, params string[] choices)
    {
        return new Opt { Tab = tab, Group = group, Name = name, Label = label, Help = help, Pattern = pattern, Choices = choices };
    }

    public static readonly List<Opt> All = new List<Opt>
    {
        // ---- GENERAL ----
        O("General", "Juego y pantalla", "consola", "Consola", "La consola que ve el juego (--console). Series S pide menos VRAM y lee menos datos del disco; con 12 GB de VRAM Series X también va bien.", null,
            "series-s=Series S", "series-x=Series X"),
        O("General", "Juego y pantalla", "LARP_DISPLAY", "Monitor del juego", "En qué monitor abre el juego (novedad 0.9.2). Sin poner, recuerda el último usado.", null,
            "=Último usado", "primary=Monitor principal"),
        O("General", "Juego y pantalla", "LARP_RESOLUTION", "Resolución de salida", "Tamaño de la imagen al arrancar. VODKA 0.9.2 admite 24 tamaños (16:9, 16:10, 21:9, 32:9, 4:3).",
            @"^\d+x\d+$", "=Por defecto (la del monitor/juego)"),
        O("General", "Juego y pantalla", "saltar_intro", "Saltar vídeos de inicio", "Pasa -skipToIIS al juego: va directo a la pantalla de título.", null, "0=No", "1=Sí"),
        O("General", "Juego y pantalla", "LARP_GAME_LANGUAGE", "Idioma del juego", "Idioma de textos y subtítulos.", null,
            "=El de Windows", "es-ES=Español (España)", "es-MX=Español (Latinoamérica)", "en-US=English", "fr-FR=Français", "de-DE=Deutsch",
            "it-IT=Italiano", "pt-BR=Português (Brasil)", "pt-PT=Português (Portugal)", "ru-RU=Русский", "pl-PL=Polski", "ko-KR=한국어",
            "zh-CN=简体中文", "zh-TW=繁體中文"),
        O("General", "Juego y pantalla", "LARP_DLSS_PRESET", "Preset DLSS Super Resolution", "En VODKA 0.9.2 los presets A–E fueron eliminados. En Auto, RTX 40/50 usa K en Calidad/Equilibrado, M en Rendimiento y L en Ultra Rendimiento.", null,
            "=Automático (recomendado 0.9.2)", "K=K", "M=M", "L=L", "J=J"),
        O("General", "Juego y pantalla", "usar_mfg", "Usar MFG-Unlocker si está", "Generación de fotogramas DLSS 2x–4x en RTX 20/30/40 con mfg\\MFGUnlocker.dll. Las RTX 50 no lo necesitan.", null,
            "1=Sí", "0=No"),
        O("General", "Juego y pantalla", "LARP_PERF_OVERLAY", "Overlay de rendimiento", "FPS, tiempo de fotograma y VRAM en pantalla. F9 lo cambia durante la partida.", null,
            No, "mini=Simple", "1=Completo"),
        O("General", "Juego y pantalla", "LARP_HIDE_PIPELINE_BANNER", "Ocultar barra «Compiling pipelines»", "Oculta la barra de progreso; la compilación sigue en segundo plano.", null, No, Yes),
        O("General", "Juego y pantalla", "LARP_ULTRAWIDE", "Ultrawide (VI-Ultrawide)", "Juega a la resolución ultrawide del monitor (21:9, 32:9) con HUD ajustado.", null, No, Yes),
        O("General", "Juego y pantalla", "LARP_NO_TEARING", "Sin tearing", "Actívalo si ves cortes horizontales en pantalla.", null, No, Yes),
        O("General", "Juego y pantalla", "LARP_VSYNC", "VSync", "Sincroniza cada imagen con el refresco de la pantalla.", null, No, Yes),
        O("General", "Comportamiento del lanzador", "modo_log", "Modo de registro (logs\\steam.log)", "Búfer (recomendado): agrupa escrituras en RAM y vacía cada 3 s para no castigar el disco. Mínimo: solo avisos, errores y hitches. Completo: escribe cada línea al instante.", null,
            "buffer=Búfer (recomendado, bajo I/O)", "minimo=Mínimo (solo errores/hitches)", "completo=Completo (inmediato)"),
        O("General", "Comportamiento del lanzador", "abrir_panel_al_iniciar", "Abrir panel al hacer doble clic", "Sí (recomendado): al abrir vodka-loader.exe muestra siempre el panel rojo antes de jugar. No: lanza el juego directo (modo Steam; usa Shift o --ajustes para abrir el panel).", null,
            "1=Sí (abrir siempre el panel)", "0=No (lanzar directo, modo Steam)"),
        O("General", "Comportamiento del lanzador", "cerrar_al_lanzar", "Cerrar loader al lanzar", "Sí: abre vodka.exe y cierra el loader al instante (0 % CPU y 0 MB RAM en segundo plano). Déjalo en No si lanzas desde Steam para mantener el overlay.", null,
            "0=No (compatible con Steam)", "1=Sí (consumo 0, fuera de Steam)"),
        O("General", "Comportamiento del lanzador", "tema", "Tema visual del panel", "Aplica al volver a abrir el panel (tras guardar).", null,
            "rojo=Rojo intenso (vodka-project)", "oscuro=Oscuro (azul/gris)", "claro=Claro (Windows)"),

        // ---- RENDIMIENTO Y DISCO (NUEVA PESTAÑA 0.9.2) ----
        O("Rendimiento", "CPU y micro-tirones", "LARP_THIN_CAP_16T", "Limitar traductores en 14–16 hilos", "Reduce traductores de listas GPU de 8 a 6 en CPUs de 14–16 hilos (ej. Ryzen 8C/16T) para dejar margen a subrender y streaming. Muy recomendado.", null, No, Yes),
        O("Rendimiento", "CPU y micro-tirones", "LARP_PIPELINE_WORKERS", "Hilos de pipelines (arranque)", "Hilos que compilan shaders al iniciar. Por defecto se ajustan a la memoria del PC; low, medium y high son un cuarto, la mitad y tres cuartos de los hilos, que pueden ser más.", @"^(low|medium|high|max|[1-9]\d*)$",
            "=Por defecto", "low=Bajo (low)", "medium=Medio (medium)", "high=Alto (high)", "max=Máximo (max)"),
        O("Rendimiento", "CPU y micro-tirones", "LARP_IN_WORLD_PIPELINE_WORKERS", "Hilos de pipelines en partida", "Máximo de hilos compilando shaders mientras juegas (defecto 2 en 16T). Bajarlo a 1 o 2 evita picos de CPU al conducir.", PositiveInt,
            "=Por defecto", "1=1 (mínimo consumo CPU)", "2=2 (equilibrado)", "3=3"),
        O("Rendimiento", "CPU y micro-tirones", "LARP_SUBRENDER_WORKERS", "Hilos de grabación (subrender)", "En 16 hilos el defecto es 8. Bajar a 6 o 7 reduce consumo y temperatura de CPU.", null,
            "=Por defecto", "5=5 (original del juego)", "6=6", "7=7", "8=8"),
        O("Rendimiento", "CPU y micro-tirones", "LARP_FRAME_PACING", "Frame pacing suave (0.9.0+)", "Reduce alternancia de fotogramas cortos/largos cuando limita la CPU. Viene activo por defecto.", null,
            "=Por defecto (Sí)", "1=Sí", "0=No"),
        O("Rendimiento", "CPU y micro-tirones", "LARP_PRESENT_GATE", "Present Gate (0.9.2)", "Divide la espera del límite de FPS entre flip y Present para tiempos más planos. Viene activo por defecto.", null,
            "=Por defecto (Sí)", "1=Sí", "0=No"),
        O("Rendimiento", "CPU y micro-tirones", "LARP_REFLEX_CPU_SLEEP", "Reflex: espera en CPU (NVAPI)", "En «auto» (defecto) evita retrasar la CPU cuando esta limita los FPS; «never» nunca la retrasa (excepto con Frame Generation).", null,
            "=Por defecto (auto)", "auto=Automático", "never=Nunca (never)", "always=Siempre (always)"),
        O("Rendimiento", "CPU y micro-tirones", "LARP_QUEUE_COALESCE", "Agrupar envíos de cola GPU", "Experimental (0.9.0): agrupa envíos en la cola GPU para reducir trabajo de CPU en el hilo de envío.", null, No, Yes),

        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_CACHE_GB", "Caché BCPack en disco (GB)", "Datos ya descomprimidos en cache\\dstorage (hasta 16 GB, dejando siempre espacio libre) para las próximas visitas. «0» BORRA lo guardado y no escribe más: solo si te falta espacio.", Integer,
            "=Por defecto (16 GB)", "0=0 GB (borra lo guardado)", "4=4 GB", "8=8 GB", "16=16 GB"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_STORE_ZLIB", "Caché Zlib en disco", "En 0.9.0+ viene desactivada porque causaba congelamientos al llenarse. En 0.7/0.8 venía activa. Déjala apagada si el disco tiene poco espacio o es lento.", null,
            "=Por defecto (No)", "0=No", "1=Sí (estilo 0.7/0.8)"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_ZLIB_ROTATE", "Rotación de caché Zlib", "Solo aplica si activas Caché Zlib en disco. «0» detiene nuevas escrituras al llegar al tope y evita congelamientos.", null,
            "=Automática", "0=Parar al llenarse (evita congelamientos)", "1=Rotar siempre"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_INFLATE_CACHE_MB", "Caché Zlib en RAM (MiB, máx 2048)", "Guarda bloques descomprimidos en RAM para no releer del disco. Defecto: 192 MB (16 GB RAM), 512 MB (32 GB RAM). En una prueba, con 2048 MiB se leyó un 9 % menos del disco y los FPS no cambiaron.", Integer,
            "=Por defecto", "512=512 MiB", "1024=1024 MiB (1 GB)", "1536=1536 MiB (1,5 GB)", "2048=2048 MiB (2 GB máx)"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_KEPT_MIPS_MB", "Mips de texturas retenidos (MiB)", "Mantiene texturas recién descargadas más tiempo para evitar releer del disco al volver por calles cercanas. Con 12 GB VRAM, 768–1024 MiB va muy bien.", Integer,
            "=Por defecto (128–512 MiB)", "256=256 MiB", "512=512 MiB", "768=768 MiB", "1024=1024 MiB"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_TOPOLOGY_V2", "Topología DirectStorage v2 (16T)", "En CPUs de 16 hilos con 32 GB RAM baja los lectores simultáneos de 12 a 4 primarios (+2 ráfaga), reduciendo contención en CPU y disco.", null, No, Yes),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_WORKERS", "Lectores DirectStorage fijos", "Fija un número exacto de hilos lectores (anula Topología v2). Útil en discos lentos (2–4).", PositiveInt,
            "=Automático", "2=2 (disco muy lento)", "3=3 (disco lento)", "4=4 (equilibrado)", "6=6"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_STREAM_SPEED_RULE", "Regla de carga al conducir rápido", "En «title» (defecto) el juego frena mejoras de textura a alta velocidad. «soft» relaja el freno solo cuando el disco y la memoria están libres; «off» lo quita.", null,
            "=Por defecto (title)", "soft=Suave (soft — recomendado en SSD)", "off=Sin freno (off)"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_ADAPTIVE_MIP_LIMITS", "Límites adaptativos de mips", "Experimental: pide hasta 4x más texturas tras fotogramas lentos. Bueno en SSD rápido; evítalo si el disco va justo.", null, No, Yes),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_BARRIER_PRIO", "Prioridad FIFO DirectStorage (0.9.1+)", "Activo por defecto en 0.9.1+. Pon «No» si quieres probar el orden de carga de pistas anterior (0.7/0.8).", null,
            "=Por defecto (Sí, 0.9.2)", "1=Sí", "0=No (estilo 0.7/0.8)"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_DSTORAGE_SHIELD", "Escudo de lecturas en espera (0.9.1+)", "Activo por defecto en 0.9.1+. Pon «No» solo para comparar con versiones anteriores.", null,
            "=Por defecto (Sí, 0.9.2)", "1=Sí", "0=No (estilo 0.7/0.8)"),
        O("Rendimiento", "Disco, DirectStorage y carga de pistas", "LARP_STREAM_SCORE", "Registrar tiempos de streaming", "Solo diagnóstico: escribe líneas «stream score» en el log para medir cuánto tardan en cargar las texturas.", null, No, Yes),

        O("Rendimiento", "VRAM, RAM y estabilidad GPU", "LARP_RESIDENCY_IDLE_LOW", "Bajar prioridad a texturas inactivas", "Activa la bajada de prioridad WDDM para texturas sin usar: ayuda a mantener VRAM limpia.", null, No, Yes),
        O("Rendimiento", "VRAM, RAM y estabilidad GPU", "LARP_RR_MENU_PLAIN", "Menús ligeros con Ray Reconstruction", "Evita crear un escalador de ~650 MB en menús/cargas cuando usas DLSS Ray Reconstruction.", null, No, Yes),
        O("Rendimiento", "VRAM, RAM y estabilidad GPU", "LARP_DLSS_KEEP_SR", "Super Resolution junto a RR", "En 0.9.2 se libera automáticamente tras 3 s de RR limpio. «0» fuerza liberarlo siempre; «1» lo mantiene siempre en VRAM.", null,
            "=Automático (0.9.2)", "0=Liberar siempre (menos VRAM)", "1=Mantener siempre"),
        O("Rendimiento", "VRAM, RAM y estabilidad GPU", "LARP_HOST_RAM_FLOOR_MB", "Suelo de RAM libre (MiB)", "Omite copias opcionales a GPU si la RAM libre del sistema baja de este valor (ej. 768 o 1024).", PositiveInt,
            "=Desactivado", "768=768 MiB", "1024=1024 MiB", "2048=2048 MiB"),
        O("Rendimiento", "VRAM, RAM y estabilidad GPU", "LARP_D3D12_BG_MODE", "Compilación en 2.º plano D3D12", "Usa «no-work» (requiere Modo desarrollador de Windows) si sufres crashes del compilador NVIDIA (driver 621.47 / crash #1176).", null,
            "=Por defecto", "no-work=Desactivar recompilación en 2.º plano (no-work)"),
        O("Rendimiento", "VRAM, RAM y estabilidad GPU", "LARP_D3D12_DRED", "Diagnóstico de crashes GPU (DRED)", "«hw» guarda migas de pan ligeras ante un crash de GPU; «1» registra detalle completo (añade sobrecarga).", null,
            "=Desactivado", "hw=Ligero (hw)", "1=Completo (1)"),

        // ---- MANDO, TECLADO Y AUDIO ----
        O("Mando", "Mandos y ratón", "LARP_DUALSENSE", "Lectura del DualSense", "Lee los mandos PlayStation directamente por USB o Bluetooth (gatillos, luz, hápticos, altavoz).", null,
            "=Solo si no hay mando Xbox", "1=Siempre, junto a los Xbox", "0=Nunca"),
        O("Mando", "Mandos y ratón", "LARP_DS_TRIGGERS", "Gatillos adaptativos", "Efectos de gatillo PS5 en L2/R2 (resistencia de armas, acelerador).", null,
            "=Automáticos (con mando PlayStation)", "0=Desactivados", "1=Forzados (también en Xbox)"),
        O("Mando", "Mandos y ratón", "LARP_DS_TRIGGER_STRENGTH", "Dureza de los gatillos", "", null, "=Fuerte (PS5)", "medium=Media", "weak=Suave", "off=Sin resistencia"),
        O("Mando", "Mandos y ratón", "LARP_DS_HAPTICS", "Vibración háptica", "Efectos hápticos PS5 en el mando. Desde VODKA 0.9.2 funciona tanto por USB como por Bluetooth.", null,
            "=Automática", "0=Desactivada"),
        O("Mando", "Mandos y ratón", "LARP_DS_LIGHTBAR", "Barra de luz", "Dinámica: la controla el juego (luces de policía, etc.). También admite color #RRGGBB.", @"^#?[0-9A-Fa-f]{6}$",
            "=Dinámica (el juego)", "off=Apagada", "blue=Azul", "red=Roja", "amber=Ámbar", "magenta=Magenta", "white=Blanca"),
        O("Mando", "Mandos y ratón", "LARP_DS_TOUCHPAD", "Panel táctil del DualSense", "", null, "=Completo", "map=Solo el mapa", "split=Dividido", "off=Desactivado"),
        O("Mando", "Mandos y ratón", "LARP_HAPTICS_GAIN_DB", "Ganancia háptica (dB)", "De -24 a +24 dB. Sin poner, +8.", Number, "=Por defecto (+8)"),
        O("Mando", "Mandos y ratón", "LARP_MNK", "Ratón y teclado", "Las teclas están en bindings.ini (o menú F10 › Controls). Pon 0 para jugar solo con mando.", null,
            "=Activados", "0=Desactivados"),
        O("Mando", "Mandos y ratón", "LARP_PROMPTS", "Iconos de botones", "Iconos en pantalla. En 0.9.2 «auto» cambia al instante según el último dispositivo usado.", null,
            "=Según bindings.ini", "auto=Automático", "keys=Teclado", "playstation=PlayStation", "xbox=Xbox"),
        O("Mando", "Mandos y ratón", "LARP_MOUSE_RAW_THREAD", "Hilo de ratón raw", "", null, "=Activado", "0=Desactivado"),
        O("Mando", "Mandos y ratón", "LARP_MOUSE_RAW_BATCH", "Agrupar ratón de alto polling (0.9.1+)", "Útil para ratones de 2000–8000 Hz si notas micro-tirones al mover la cámara.", null, No, Yes),
        O("Mando", "Audio", "LARP_AUDIO_BUFFER_MS", "Búfer de audio (ms)", "Sube este valor (ej. 80–120) si notas chasquidos o cortes de sonido bajo carga de CPU.", PositiveInt,
            "=Por defecto", "60=60 ms", "80=80 ms", "100=100 ms", "120=120 ms"),
        O("Mando", "Audio", "LARP_AUDIO_MMCSS", "Prioridad MMCSS Pro Audio", "Mantiene el hilo de audio en tiempo real para evitar cortes.", null,
            "=Por defecto", "1=Activado", "0=Desactivado"),

        // ---- AVANZADO (GRÁFICOS EXTRA 0.9.2 Y MISC) ----
        O("Avanzado", "Presupuestos de memoria", "stream_budget", "Presupuesto de streaming (MB)", "--stream-budget: baja los presupuestos de texturas y geometría que el juego carga.", PositiveInt, "=No pasar"),
        O("Avanzado", "Presupuestos de memoria", "card_budget", "VRAM para vodka (MB)", "--card-budget: la VRAM que vodka cree tener, si es menor que la real.", PositiveInt, "=No pasar"),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_RR_RAW", "Reflejos sin filtro / Raw reflections", "Novedad 0.9.1: reflejos mucho más nítidos en agua y cristales usando DLSS Ray Reconstruction (requiere RTX + DLSS + RR). Cuesta algunos FPS y ~200 MB VRAM.", null,
            "=Según settings.ini", "1=Activado", "0=Desactivado"),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_FULL_REFLECTIONS", "Reflejos a detalle completo", "Novedad 0.9.0: traza reflejos en agua y cristal a detalle completo en cualquier nivel gráfico.", null,
            "=Según settings.ini", "1=Activado", "0=Desactivado"),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_ANISO_16", "Filtrado anisotrópico 16x", "Activo por defecto en 0.9.0+. Carreteras y suelos más nítidos en ángulo raso.", null,
            "=Por defecto (16x)", "1=16x", "0=El del juego"),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_SECONDARY_MIP_BIAS", "Nitidez de texturas con reescalado", "«sharp» (defecto) usa la nitidez del juego; «soft» reduce parpadeo (shimmer) en rejillas y telas; «off» más borroso.", null,
            "=Por defecto (sharp)", "sharp=Nítido (sharp)", "soft=Suave (menos shimmer)", "off=Desactivado"),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_RAIN_FIX", "Arreglo de lluvia (0.9.0+)", "Activo por defecto en modo libre desde 0.9.0.", null,
            "=Por defecto (Sí)", "1=Sí", "0=No"),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_NO_LETTERBOX", "Quitar bandas negras cinematográficas", "Elimina las barras negras en cinemáticas y cámara inactiva.", null, No, Yes),
        O("Avanzado", "Gráficos y reflejos (0.9.0–0.9.2)", "LARP_MIP_BIAS", "Sesgo manual de mips", "Negativo = más nítido, positivo = más borroso. Con 0.9.0+ normalmente déjalo en Por defecto.", Number,
            "=Por defecto", "auto=Automático", "auto-soft=Automático suave", "off=Desactivado"),
        O("Avanzado", "DLSS / Ray Reconstruction", "LARP_RR_PRESET", "Preset de Ray Reconstruction", "En Auto, VODKA pide F (y cae a E en drivers viejos).", null,
            "=Automático (F)", "default=El de NVIDIA", "d=D", "e=E", "f=F", "g=G", "j=J", "k=K", "l=L", "m=M"),
        O("Avanzado", "DLSS / Ray Reconstruction", "LARP_RR_PREWARM_SR", "Preparar escalador de reserva", "No: ahorra VRAM al no crear por adelantado el escalador de reserva.", null, "=Sí", "0=No"),
        O("Avanzado", "DLSS / Ray Reconstruction", "LARP_DLSS_INT8", "DLSS INT8 (solo RTX 20/30)", "Acelerador INT8 para RTX 20/30. En RTX 40/50 no es necesario.", null,
            "=Desactivado", "auto-precision=Automático, precisión", "auto-performance=Automático, rendimiento", "m-int8=Preset M, precisión",
            "m-perf=Preset M, rendimiento", "l-int8=Preset L, precisión", "l-perf=Preset L, rendimiento"),
        O("Avanzado", "DLSS / Ray Reconstruction", "LARP_DLSS_INT8_FG", "DLSS INT8 Frame Generation", "Activa FG a través de dlss-int8 en RTX 20/30.", null, No, Yes),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_ASYNC_COMPUTE", "Cómputo asíncrono", "Cola de cómputo asíncrono de la gráfica.", null, "=Activado", "0=Desactivado"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_LAZY_PIPELINES", "Pipelines perezosos", "Arranca antes, pero causa más tirones la primera vez que visitas cada zona.", null, No, Yes),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_KEEP_GRAPHICS_PIPELINES", "Retener pipelines en RAM", "Guarda más pipelines en RAM (arranque más lento y más memoria).", null,
            "=Selectivo", "base=Base", "all=Todos (con variantes)"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_PIPELINE_BANNER", "Barra de pipelines", "", null, "=Siempre", "startup=Solo al arrancar"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_HDR_PAPER_WHITE", "HDR: brillo del HUD (nits)", "De 80 a 500. Sin poner, 150. Solo con HDR.", Integer, "=Por defecto (150)"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_HDR_MAX_NITS", "HDR: brillo máximo (nits)", "De 200 a 10000. Sin poner, el del monitor. Solo con HDR.", Integer, "=Por defecto"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_WEATHER_FIX", "Arreglo del tiempo (experimental)", "Corrige climas atascados. Aviso 0.9.1: puede bloquear la misión del huracán.", null, No, Yes),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_SCRIPT_GUARD", "Protección de crashes de misiones (0.9.1+)", "Evita dos cierres conocidos de scripts en misiones de historia. Déjalo activado.", null,
            "=Por defecto (Sí)", "1=Sí", "0=No (solo pruebas)"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_HITCH_MS", "Umbral de reporte de tirones (ms)", "Por defecto registra tirones ≥ 65 ms. Pon 0 para desactivar reportes de hitch.", Integer,
            "=Por defecto (65 ms)", "0=Desactivar reportes", "50=50 ms", "100=100 ms"),
        O("Avanzado", "Motor, HDR y diagnóstico", "LARP_LOG_HITCH_DETAIL", "Detalle extendido de tirones", "Añade desglose de prep_ms / send_*_ms en cada tirón para diagnosticar cuellos de botella.", null, No, Yes),
    };
}

class Field
{
    public string Store, Key, Original, Default, SearchText;
    public TabPage Page;
    public Control FocusControl;
    public Label RowLabel;
    public Func<string> Get;
    public Action<string> Set;
    public Func<string, string> Check;
}

// NVAPI DRS (0x001ABC0F shader heap), igual que el loader original.
static class Nvidia
{
    const uint Setting = 0x001ABC0F;
    const string OwnProfile = "larp";
    const int SettingNotFound = -160, ProfileNotFound = -163, ExeNotFound = -166;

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

    static byte[] Struct(int size)
    {
        var bytes = new byte[size];
        BitConverter.GetBytes((uint)size | 1u << 16).CopyTo(bytes, 0);
        return bytes;
    }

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

    static int FindVodka(Session s, out IntPtr profile)
    {
        return Api<FindApplication>(0xEEE566B2)(s.H, Text(Program.VodkaExe), out profile, Struct(12296));
    }

    public class State { public string Error, Profile; public uint? Value; }

    public static State Read()
    {
        var state = new State();
        try
        {
            using (var s = new Session())
            {
                IntPtr profile;
                int found = FindVodka(s, out profile);
                if (found == ExeNotFound) return state;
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
                    if (value == "borrar") return 0;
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
                    BitConverter.GetBytes(Setting).CopyTo(setting, 4100);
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

    public static string DriverVersion()
    {
        try
        {
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
            {
                if (root == null) return null;
                foreach (string sub in root.GetSubKeyNames())
                {
                    using (RegistryKey k = root.OpenSubKey(sub))
                    {
                        if (k == null) continue;
                        string desc = k.GetValue("DriverDesc") as string;
                        string ver = k.GetValue("DriverVersion") as string;
                        if (desc != null && ver != null && desc.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            // Formato Windows: 32.0.16.2147 -> 621.47
                            string[] parts = ver.Split('.');
                            if (parts.Length == 4 && parts[2].Length >= 1 && parts[3].Length == 4)
                            {
                                string tail = parts[2].Substring(parts[2].Length - 1) + parts[3];
                                return tail.Substring(0, 3) + "." + tail.Substring(3, 2);
                            }
                            return ver;
                        }
                    }
                }
            }
        }
        catch { }
        return null;
    }
}

static class SystemHardware
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static double TotalRamGb()
    {
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref m)) return m.ullTotalPhys / 1073741824.0;
        }
        catch { }
        return 0;
    }
}

static class Gpu
{
    public class Adapter { public string Name; public double VramGb; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct AdapterDesc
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

    static T Method<T>(IntPtr com, int slot) where T : class
    {
        IntPtr function = Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(function, typeof(T)) as T;
    }

    public static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        IntPtr factory, adapter;
        if (CreateDXGIFactory1(ref iid, out factory) != 0) return list;
        for (uint i = 0; Method<EnumAdapters1>(factory, 12)(factory, i, out adapter) == 0; i++)
        {
            AdapterDesc d;
            bool real = Method<GetDesc1>(adapter, 10)(adapter, out d) == 0 && (d.Flags & 2) == 0
                && ((ulong)d.DedicatedVideoMemory > 0 || d.VendorId == 0x10DE || d.VendorId == 0x1002 || d.VendorId == 0x8086);
            if (real) list.Add(new Adapter { Name = d.Description, VramGb = (ulong)d.DedicatedVideoMemory / 1073741824.0 });
            Method<Release>(adapter, 2)(adapter);
        }
        Method<Release>(factory, 2)(factory);
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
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

    public static string[] Monitors()
    {
        var list = new List<string>();
        foreach (Screen screen in Screen.AllScreens)
        {
            var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
            bool ok = EnumDisplaySettings(screen.DeviceName, -1, ref mode);
            string size = ok ? mode.PelsWidth + "x" + mode.PelsHeight : screen.Bounds.Width + "x" + screen.Bounds.Height;
            list.Add(size + "=" + size + ", monitor " + (list.Count + 1) + (screen.Primary ? " (principal)" : ""));
        }
        return list.ToArray();
    }

    public static string[] DisplayChoices()
    {
        var list = new List<string>();
        int idx = 1;
        foreach (Screen screen in Screen.AllScreens)
        {
            var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
            bool ok = EnumDisplaySettings(screen.DeviceName, -1, ref mode);
            string size = ok ? mode.PelsWidth + "x" + mode.PelsHeight : screen.Bounds.Width + "x" + screen.Bounds.Height;
            list.Add(screen.DeviceName + "=Monitor " + idx + " (" + size + (screen.Primary ? ", principal" : "") + ")");
            idx++;
        }
        return list.ToArray();
    }
}

static class Runtimes
{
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
        using (var stream = File.OpenRead(file))
        using (var hash = SHA256.Create())
        {
            string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
            return actual.Equals(sha256, StringComparison.OrdinalIgnoreCase) ? "correcto" : "distinto (SHA-256 " + actual.Substring(0, 16) + "…)";
        }
    }
}

// Analizador de logs\steam.log para diagnosticar tirones, CPU, disco/streaming y crashes.
static class LogAnalyzer
{
    // Con el loader cerrado al lanzar, el juego puede estar escribiendo el registro.
    public static List<string> ReadLines(string path)
    {
        var lines = new List<string>();
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(file, Encoding.UTF8))
        {
            string line;
            while ((line = reader.ReadLine()) != null) lines.Add(line);
        }
        return lines;
    }

    public static string Analyze(string logPath)
    {
        if (!File.Exists(logPath)) return "No existe " + logPath + ".\r\nEjecuta el juego al menos una vez para generar el registro.";
        int hitches = 0, fgPauses = 0, dxgiRemoved = 0, nv621 = 0, streamScores = 0;
        double maxInterval = 0, sumPrep = 0, maxPrep = 0, sumCopies = 0, maxCopies = 0, sumCopiesMb = 0;
        int prepCount = 0, copiesCount = 0;
        string buildLine = null;
        var highlights = new List<string>();

        foreach (string line in ReadLines(logPath))
        {
            if (buildLine == null && line.IndexOf("vodka build", StringComparison.OrdinalIgnoreCase) >= 0) buildLine = line.Trim();
            if (line.IndexOf("hitch: frame interval", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hitches++;
                double iv = ExtractMetric(line, @"frame interval[^0-9]*([0-9]+(?:\.[0-9]+)?)");
                if (iv > maxInterval) maxInterval = iv;
                double pm = ExtractMetric(line, @"prep_ms=([0-9]+(?:\.[0-9]+)?)");
                if (pm >= 0) { sumPrep += pm; if (pm > maxPrep) maxPrep = pm; prepCount++; }
                double cm = ExtractMetric(line, @"copies_ms=([0-9]+(?:\.[0-9]+)?)");
                if (cm >= 0) { sumCopies += cm; if (cm > maxCopies) maxCopies = cm; copiesCount++; }
                double mb = ExtractMetric(line, @"copies_mb=([0-9]+(?:\.[0-9]+)?)");
                if (mb >= 0) sumCopiesMb += mb;
            }
            if (line.IndexOf("DLSS frame generation: paused", StringComparison.OrdinalIgnoreCase) >= 0) fgPauses++;
            if (line.IndexOf("0x887A0005", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("device removed", StringComparison.OrdinalIgnoreCase) >= 0) dxgiRemoved++;
            if (line.IndexOf("nvwgf2umx.dll", StringComparison.OrdinalIgnoreCase) >= 0) nv621++;
            if (line.IndexOf("stream score", StringComparison.OrdinalIgnoreCase) >= 0) streamScores++;
            if (highlights.Count < 8 && (line.IndexOf("ERROR", StringComparison.Ordinal) >= 0 || line.IndexOf("0x887A", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("termino con codigo", StringComparison.OrdinalIgnoreCase) >= 0))
                highlights.Add("  " + line.Trim());
        }

        var sb = new StringBuilder();
        sb.AppendLine("=== ANÁLISIS DE RENDIMIENTO (" + Path.GetFileName(logPath) + ") ===");
        if (buildLine != null) sb.AppendLine("Versión: " + buildLine);
        sb.AppendLine("Tirones detectados (hitches >= 65 ms): " + hitches + (hitches > 0 ? "  |  peor tirón: " + maxInterval.ToString("0.0") + " ms" : ""));
        if (prepCount > 0) sb.AppendLine("CPU preparación (prep_ms): media " + (sumPrep / prepCount).ToString("0.0") + " ms, pico " + maxPrep.ToString("0.0") + " ms");
        if (copiesCount > 0) sb.AppendLine("Copias/streaming en hitches: media " + (sumCopies / copiesCount).ToString("0.0") + " ms, pico " + maxCopies.ToString("0.0") + " ms (total " + sumCopiesMb.ToString("0.0") + " MB)");
        if (fgPauses > 0) sb.AppendLine("Pausas de DLSS Frame Generation: " + fgPauses);
        if (streamScores > 0) sb.AppendLine("Muestras de stream score registradas: " + streamScores);
        if (dxgiRemoved > 0) sb.AppendLine("AVISO: Se detectó caída de GPU (0x887A0005 / Device Removed): " + dxgiRemoved + " menciones.");
        if (nv621 > 0) sb.AppendLine("AVISO: Referencia a nvwgf2umx.dll (posible fallo del compilador NVIDIA 621.47).");

        sb.AppendLine();
        sb.AppendLine("=== RECOMENDACIONES AUTOMÁTICAS ===");
        if (hitches == 0 && dxgiRemoved == 0 && nv621 == 0)
        {
            sb.AppendLine("- No se detectaron tirones graves ni crashes de GPU en este registro.");
        }
        else
        {
            if (prepCount > 0 && (sumPrep / prepCount) > 25.0)
                sb.AppendLine("- Cuello en CPU (prep_ms alto): prueba LARP_THIN_CAP_16T=1, LARP_IN_WORLD_PIPELINE_WORKERS=1 o 2, y precompila shaders antes de jugar.");
            if (copiesCount > 0 && (sumCopies / copiesCount) > 20.0)
                sb.AppendLine("- Cuello en streaming/copias: deja LARP_DSTORAGE_CACHE_GB por defecto y prueba LARP_INFLATE_CACHE_MB=1536, LARP_DSTORAGE_TOPOLOGY_V2=1 y revisa LARP_DSTORAGE_BARRIER_PRIO=0.");
            if (dxgiRemoved > 0)
                sb.AppendLine("- Caída de GPU (0x887A0005): revisa pestaña NVIDIA (shader heap 1024/2048 MB) y activa LARP_RESIDENCY_IDLE_LOW=1 + LARP_RR_MENU_PLAIN=1.");
            if (nv621 > 0)
                sb.AppendLine("- Driver NVIDIA (nvwgf2umx.dll): prueba LARP_D3D12_BG_MODE=no-work (con Modo desarrollador en Windows) o cambiar versión del driver NVIDIA.");
        }
        if (highlights.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== LÍNEAS DESTACADAS ===");
            foreach (string h in highlights) sb.AppendLine(h);
        }
        return sb.ToString();
    }

    static double ExtractMetric(string line, string pattern)
    {
        Match m = Regex.Match(line, pattern);
        double v;
        return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : -1;
    }
}

// Paleta visual (rojo intenso por defecto para distinguir vodka-project).
class Palette
{
    public bool Dark;
    public Color Bg, Surface, ControlBg, ButtonBg, ButtonHover, ButtonDown, ButtonBorder, TabSelected, PlayBg, PlayHover, PlayBorder;
    public Color Text, Muted, Accent, Ok, Warn, Error, BannerBg, BannerText, Highlight, TitleBarBg, TitleBarBorder;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public void ApplyWindowChrome(Form form)
    {
        if (!Dark) return;
        try
        {
            int darkMode = 1;
            DwmSetWindowAttribute(form.Handle, 20, ref darkMode, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
            int capColor = (TitleBarBg.B << 16) | (TitleBarBg.G << 8) | TitleBarBg.R;
            DwmSetWindowAttribute(form.Handle, 35, ref capColor, sizeof(int));   // DWMWA_CAPTION_COLOR (Win11)
            int brdColor = (TitleBarBorder.B << 16) | (TitleBarBorder.G << 8) | TitleBarBorder.R;
            DwmSetWindowAttribute(form.Handle, 34, ref brdColor, sizeof(int));   // DWMWA_BORDER_COLOR (Win11)
        }
        catch { }
    }

    public static Palette Create(string theme)
    {
        if (theme == "claro")
        {
            return new Palette
            {
                Dark = false,
                Bg = SystemColors.Control,
                Surface = SystemColors.Window,
                ControlBg = SystemColors.Window,
                ButtonBg = SystemColors.Control,
                ButtonHover = SystemColors.ControlLight,
                ButtonDown = SystemColors.ControlDark,
                ButtonBorder = SystemColors.ControlDark,
                TabSelected = SystemColors.Window,
                PlayBg = Color.FromArgb(200, 16, 46),
                PlayHover = Color.FromArgb(225, 29, 72),
                PlayBorder = Color.FromArgb(153, 27, 27),
                Text = SystemColors.ControlText,
                Muted = Color.DimGray,
                Accent = Color.FromArgb(190, 18, 45),
                Ok = Color.ForestGreen,
                Warn = Color.DarkOrange,
                Error = Color.Firebrick,
                BannerBg = Color.LightYellow,
                BannerText = Color.Black,
                Highlight = Color.Khaki,
                TitleBarBg = SystemColors.Control,
                TitleBarBorder = SystemColors.ControlDark,
            };
        }
        if (theme == "oscuro")
        {
            return new Palette
            {
                Dark = true,
                Bg = Color.FromArgb(24, 26, 31),
                Surface = Color.FromArgb(32, 36, 44),
                ControlBg = Color.FromArgb(40, 45, 56),
                ButtonBg = Color.FromArgb(48, 55, 68),
                ButtonHover = Color.FromArgb(62, 71, 88),
                ButtonDown = Color.FromArgb(38, 44, 56),
                ButtonBorder = Color.FromArgb(72, 82, 100),
                TabSelected = Color.FromArgb(40, 45, 56),
                PlayBg = Color.FromArgb(37, 99, 235),
                PlayHover = Color.FromArgb(59, 130, 246),
                PlayBorder = Color.FromArgb(96, 165, 250),
                Text = Color.FromArgb(232, 236, 244),
                Muted = Color.FromArgb(156, 166, 184),
                Accent = Color.FromArgb(88, 166, 255),
                Ok = Color.FromArgb(74, 222, 128),
                Warn = Color.FromArgb(251, 191, 36),
                Error = Color.FromArgb(248, 113, 113),
                BannerBg = Color.FromArgb(66, 52, 22),
                BannerText = Color.FromArgb(254, 240, 138),
                Highlight = Color.FromArgb(55, 78, 115),
                TitleBarBg = Color.FromArgb(24, 26, 31),
                TitleBarBorder = Color.FromArgb(72, 82, 100),
            };
        }
        // Por defecto: Rojo intenso (identidad visual de vodka-project)
        return new Palette
        {
            Dark = true,
            Bg = Color.FromArgb(20, 9, 11),
            Surface = Color.FromArgb(33, 13, 17),
            ControlBg = Color.FromArgb(46, 18, 24),
            ButtonBg = Color.FromArgb(68, 20, 29),
            ButtonHover = Color.FromArgb(115, 22, 38),
            ButtonDown = Color.FromArgb(165, 20, 40),
            ButtonBorder = Color.FromArgb(175, 28, 46),
            TabSelected = Color.FromArgb(82, 16, 27),
            PlayBg = Color.FromArgb(220, 20, 44),
            PlayHover = Color.FromArgb(245, 36, 60),
            PlayBorder = Color.FromArgb(255, 86, 102),
            Text = Color.FromArgb(250, 238, 240),
            Muted = Color.FromArgb(208, 164, 172),
            Accent = Color.FromArgb(255, 42, 62),
            Ok = Color.FromArgb(74, 222, 128),
            Warn = Color.FromArgb(251, 191, 36),
            Error = Color.FromArgb(255, 110, 122),
            BannerBg = Color.FromArgb(78, 20, 24),
            BannerText = Color.FromArgb(254, 240, 138),
            Highlight = Color.FromArgb(135, 24, 38),
            TitleBarBg = Color.FromArgb(46, 10, 16),
            TitleBarBorder = Color.FromArgb(220, 20, 44),
        };
    }
}

// Ventana de progreso para precompilar shaders sin bloquear el panel.
class ShaderPrepForm : Form
{
    readonly TextBox output;
    readonly Button cancelBtn;
    readonly Label titleLbl;
    Process proc;
    bool cancelled;

    public ShaderPrepForm(Palette pal, string gameDir, string console, string mode, Dictionary<string, string> env)
    {
        Text = "Precompilar shaders — VODKA 0.9.2";
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(760, 440);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = pal.Bg;
        ForeColor = pal.Text;
        HandleCreated += delegate { pal.ApplyWindowChrome(this); };

        var strip = new Panel { Dock = DockStyle.Top, Height = 3, BackColor = pal.Accent };
        titleLbl = new Label
        {
            Text = "Ejecutando: vodka.exe prepare-shaders --console " + console + " --prepare-mode " + mode + "  (caché: " + (env.ContainsKey("LARP_CACHE_DIR") ? env["LARP_CACHE_DIR"] : "") + ")",
            Location = new Point(12, 12), Size = new Size(736, 36), ForeColor = pal.Text,
        };
        output = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9), Location = new Point(12, 52), Size = new Size(736, 334),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = pal.Surface, ForeColor = pal.Text, BorderStyle = BorderStyle.FixedSingle,
        };
        cancelBtn = new Button
        {
            Text = "Cancelar", Location = new Point(648, 396), Size = new Size(100, 30),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            BackColor = pal.ButtonBg, ForeColor = pal.Text, FlatStyle = pal.Dark ? FlatStyle.Flat : FlatStyle.Standard,
        };
        if (pal.Dark)
        {
            cancelBtn.FlatAppearance.BorderColor = pal.ButtonBorder;
            cancelBtn.FlatAppearance.MouseOverBackColor = pal.ButtonHover;
            cancelBtn.FlatAppearance.MouseDownBackColor = pal.ButtonDown;
        }
        cancelBtn.Click += delegate
        {
            if (proc != null && !proc.HasExited)
            {
                cancelled = true;
                try { proc.Kill(); } catch { }
                Append("Cancelado por el usuario.");
            }
            else Close();
        };
        Controls.AddRange(new Control[] { strip, titleLbl, output, cancelBtn });

        Shown += delegate { StartPrep(gameDir, console, mode, env); };
        FormClosing += (s, e) =>
        {
            if (proc != null && !proc.HasExited)
            {
                if (MessageBox.Show("La precompilación sigue en curso. ¿Detenerla y cerrar?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No)
                {
                    e.Cancel = true;
                    return;
                }
                cancelled = true;
                try { proc.Kill(); } catch { }
            }
        };
    }

    void Append(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(new Action<string>(Append), line); } catch { } return; }
        output.AppendText(line + "\r\n");
    }

    void Done(int code)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(new Action<int>(Done), code); } catch { } return; }
        cancelBtn.Text = "Cerrar";
        titleLbl.Text = cancelled ? "Precompilación cancelada." : (code == 0 ? "Precompilación completada correctamente." : "Terminó con código " + code + ".");
        Append("");
        Append(titleLbl.Text);
    }

    void StartPrep(string gameDir, string console, string mode, Dictionary<string, string> env)
    {
        try
        {
            string args = "prepare-shaders " + Program.Quote(gameDir) + " --console " + console + " --prepare-mode " + mode;
            var psi = new ProcessStartInfo(Program.VodkaExe, args);
            psi.WorkingDirectory = Program.Here;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);
            foreach (KeyValuePair<string, string> kv in env)
            {
                if (string.IsNullOrEmpty(kv.Value))
                {
                    if (psi.EnvironmentVariables.ContainsKey(kv.Key)) psi.EnvironmentVariables.Remove(kv.Key);
                }
                else psi.EnvironmentVariables[kv.Key] = kv.Value;
            }
            Append("Iniciando: " + Program.Quote(Program.VodkaExe) + " " + args);
            proc = Process.Start(psi);
            proc.EnableRaisingEvents = true;
            proc.OutputDataReceived += (s, e) => { if (e.Data != null) Append(e.Data); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) Append(e.Data); };
            proc.Exited += (s, e) => { int c = 0; try { c = proc.ExitCode; } catch { } Done(c); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            Append("No se pudo iniciar vodka.exe: " + ex.Message);
            cancelBtn.Text = "Cerrar";
        }
    }
}

class PanelForm : Form
{
    public bool Play;
    public bool NeedsGame;

    readonly List<Field> fields = new List<Field>();
    readonly ToolTip tip = new ToolTip { AutoPopDelay = 30000 };
    readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    readonly Label banner = new Label { Dock = DockStyle.Top, Padding = new Padding(10, 5, 10, 5) };
    readonly Label status = new Label { Location = new Point(425, 15), Size = new Size(460, 20), AutoEllipsis = true };
    readonly Dictionary<string, string> loader = LoaderIni.Load();
    readonly List<Gpu.Adapter> gpus = Gpu.Adapters();
    readonly Palette pal;
    SettingsIni settings;
    AjustesTxt ajustes = new AjustesTxt();

    // Búsqueda rápida
    TextBox searchBox;
    Label searchCount;
    List<Field> searchMatches = new List<Field>();
    int searchIndex = -1;
    Label lastHighlighted;

    static readonly string[] GameFiles = { "appdata0.rpf", @"data\ttdb\graphics\ttdb_graphics.ttpf" };

    public PanelForm()
    {
        pal = Palette.Create(loader["tema"]);
        settings = new SettingsIni(Program.SettingsPath());

        Text = "VODKA-PROJECT " + Program.LoaderVersion + " — Panel de VODKA 0.9.2";
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(920, 700);
        MinimumSize = new Size(780, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = pal.Bg;
        ForeColor = pal.Text;
        HandleCreated += delegate { pal.ApplyWindowChrome(this); };

        banner.BackColor = pal.BannerBg;
        banner.ForeColor = pal.BannerText;
        status.ForeColor = pal.Muted;

        // Franja superior de identidad visual (rojo intenso por defecto)
        var accentStrip = new Panel { Dock = DockStyle.Top, Height = 3, BackColor = pal.Accent };

        // Barra superior con insignia VODKA-PROJECT + búsqueda rápida
        var topBar = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = pal.Surface };
        var badge = new Label
        {
            Text = "VODKA-PROJECT 0.9.2", Location = new Point(10, 9), Size = new Size(158, 22),
            BackColor = pal.PlayBg, ForeColor = Color.White, Font = new Font(Font, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var searchLbl = new Label { Text = "Buscar:", Location = new Point(180, 12), AutoSize = true, ForeColor = pal.Muted };
        searchBox = new TextBox
        {
            Location = new Point(232, 8), Width = 230, BackColor = pal.ControlBg, ForeColor = pal.Text,
            BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Buscar ajuste",
        };
        var prevBtn = Btn("Anterior", 470, 6, 75, delegate { StepSearch(-1); });
        var nextBtn = Btn("Siguiente", 550, 6, 80, delegate { StepSearch(1); });
        searchCount = new Label { Location = new Point(638, 12), Size = new Size(270, 18), ForeColor = pal.Muted, AutoEllipsis = true };
        searchBox.TextChanged += delegate { UpdateSearch(); };
        searchBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; StepSearch(1); } };
        topBar.Controls.AddRange(new Control[] { badge, searchLbl, searchBox, prevBtn, nextBtn, searchCount });

        // Barra inferior
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = pal.Surface };
        var bottomLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = pal.ButtonBorder };
        bottom.Controls.Add(bottomLine);
        bottom.Controls.Add(Btn("Guardar", 10, 10, 92, delegate { Save(); }));
        bottom.Controls.Add(Btn("Restaurar fábrica", 110, 10, 145, delegate { Restore(); }));
        var playBtn = Btn("Jugar", 263, 10, 106, delegate { PlayClicked(); });
        playBtn.BackColor = pal.PlayBg;
        playBtn.ForeColor = Color.White;
        playBtn.Font = new Font(Font, FontStyle.Bold);
        playBtn.FlatStyle = FlatStyle.Flat;
        playBtn.FlatAppearance.BorderColor = pal.PlayBorder;
        playBtn.FlatAppearance.MouseOverBackColor = pal.PlayHover;
        playBtn.FlatAppearance.MouseDownBackColor = pal.ButtonDown;
        bottom.Controls.Add(playBtn);
        status.Location = new Point(380, 15);
        status.Size = new Size(525, 20);
        bottom.Controls.Add(status);

        if (pal.Dark)
        {
            tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
            tabs.SizeMode = TabSizeMode.Normal;
            tabs.Padding = new Point(10, 4);
            tabs.DrawItem += DrawDarkTab;
        }

        Controls.Add(tabs);
        Controls.Add(banner);
        Controls.Add(topBar);
        Controls.Add(accentStrip);
        Controls.Add(bottom);

        BuildGeneral();
        BuildPerformance();
        BuildOptions("Mando y audio", "Mando");
        BuildIni("Gráficos (F10)", "picture", "Ajustes de settings.ini (los mismos del menú F10 del juego). «default» deja el valor del juego. A la derecha, cuándo se aplica.");
        BuildOptions("Avanzado", "Avanzado");
        BuildIni("Sin probar", "untested", "Ajustes [untested] de settings.ini cuyo efecto en PC no se ha comprobado.");
        foreach (string section in settings.Options.Select(o => o.Section).Distinct().Where(s => s != "picture" && s != "untested").ToList())
            BuildIni("[" + section + "]", section, null);
        BuildMods();
        BuildNvidia();
        BuildComponents();
        BuildLogs();

        RefreshBanner();
        Activated += delegate { RefreshBanner(); };
        FormClosing += (s, e) =>
        {
            if (!Play && fields.Any(f => f.Get() != f.Original)
                && MessageBox.Show("Hay cambios sin guardar. ¿Salir sin guardarlos?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.No)
                e.Cancel = true;
        };
    }

    void DrawDarkTab(object sender, DrawItemEventArgs e)
    {
        TabPage page = tabs.TabPages[e.Index];
        bool selected = (e.Index == tabs.SelectedIndex);
        using (var bg = new SolidBrush(selected ? pal.TabSelected : pal.Bg))
            e.Graphics.FillRectangle(bg, e.Bounds);
        if (selected)
        {
            using (var accent = new SolidBrush(pal.Accent))
                e.Graphics.FillRectangle(accent, e.Bounds.X, e.Bounds.Bottom - 3, e.Bounds.Width, 3);
        }
        using (var font = selected ? new Font(Font, FontStyle.Bold) : new Font(Font, FontStyle.Regular))
            TextRenderer.DrawText(e.Graphics, page.Text, font, e.Bounds, selected ? Color.White : pal.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    // ---- Búsqueda rápida ----

    void UpdateSearch()
    {
        if (lastHighlighted != null) { lastHighlighted.BackColor = Color.Transparent; lastHighlighted = null; }
        string q = searchBox.Text.Trim().ToLowerInvariant();
        searchMatches.Clear();
        searchIndex = -1;
        if (q.Length < 2) { searchCount.Text = ""; return; }
        foreach (Field f in fields)
        {
            if (f.SearchText != null && f.SearchText.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                searchMatches.Add(f);
        }
        searchCount.Text = searchMatches.Count == 0 ? "Sin coincidencias" : searchMatches.Count + " coincidencia(s) — Enter para ir";
        if (searchMatches.Count > 0) StepSearch(1);
    }

    void StepSearch(int delta)
    {
        if (searchMatches.Count == 0) return;
        searchIndex = (searchIndex + delta + searchMatches.Count) % searchMatches.Count;
        Field f = searchMatches[searchIndex];
        if (lastHighlighted != null) lastHighlighted.BackColor = Color.Transparent;
        if (f.Page != null)
        {
            tabs.SelectedTab = f.Page;
            if (f.FocusControl != null) f.Page.ScrollControlIntoView(f.FocusControl);
        }
        if (f.RowLabel != null) { f.RowLabel.BackColor = pal.Highlight; lastHighlighted = f.RowLabel; }
        searchCount.Text = (searchIndex + 1) + " / " + searchMatches.Count + "  (" + (f.Page != null ? f.Page.Text : "") + " › " + f.Key + ")";
    }

    // ---- Ayudantes de construcción ----

    TabPage Page(string title)
    {
        var page = new TabPage(title) { AutoScroll = true, BackColor = pal.Bg, ForeColor = pal.Text };
        tabs.TabPages.Add(page);
        return page;
    }

    static int Y(TabPage page) { return page.Tag == null ? 12 : (int)page.Tag; }

    Button Btn(string text, int x, int y, int width, EventHandler click)
    {
        var button = new Button
        {
            Text = text, Location = new Point(x, y), Size = new Size(width, 28),
            BackColor = pal.ButtonBg, ForeColor = pal.Text,
            FlatStyle = pal.Dark ? FlatStyle.Flat : FlatStyle.Standard,
        };
        if (pal.Dark)
        {
            button.FlatAppearance.BorderColor = pal.ButtonBorder;
            button.FlatAppearance.MouseOverBackColor = pal.ButtonHover;
            button.FlatAppearance.MouseDownBackColor = pal.ButtonDown;
        }
        button.Click += click;
        return button;
    }

    void SectionHeader(TabPage page, string title)
    {
        int y = Y(page) + 4;
        var lbl = new Label
        {
            Text = title.ToUpperInvariant(), ForeColor = pal.Accent,
            Font = new Font(Font, FontStyle.Bold), Location = new Point(10, y), AutoSize = true,
        };
        var line = new Panel { Location = new Point(10, y + 18), Size = new Size(850, 1), BackColor = pal.ButtonBorder };
        page.Controls.Add(lbl);
        page.Controls.Add(line);
        page.Tag = y + 26;
    }

    Label Paragraph(TabPage page, string text, Color color, int width = 850)
    {
        int y = Y(page);
        var label = new Label { Text = text, ForeColor = color, Location = new Point(10, y), AutoSize = true, MaximumSize = new Size(width, 0) };
        page.Controls.Add(label);
        page.Tag = y + label.GetPreferredSize(new Size(width, 0)).Height + 8;
        return label;
    }

    Label Row(TabPage page, string name, Control control, string note, string help, out Label leftOut)
    {
        int y = Y(page);
        var left = new Label { Text = name, Location = new Point(10, y + 4), Size = new Size(290, 20), AutoEllipsis = true, ForeColor = pal.Text };
        var right = new Label { Text = note, Location = new Point(595, y + 4), Size = new Size(270, 20), ForeColor = pal.Muted, AutoEllipsis = true };
        control.Location = new Point(305, y);
        control.AccessibleName = name;
        page.Controls.AddRange(new Control[] { left, control, right });
        if (!string.IsNullOrEmpty(help)) { tip.SetToolTip(left, help); tip.SetToolTip(control, help); }
        page.Tag = y + 29;
        leftOut = left;
        return right;
    }

    void StyleInput(Control c)
    {
        c.BackColor = pal.ControlBg;
        c.ForeColor = pal.Text;
    }

    // ---- PESTAÑA GENERAL ----

    void BuildGeneral()
    {
        var page = Page("General");

        SectionHeader(page, "Rutas del juego, partidas (LARP_DATA_DIR) y caché/shaders (LARP_CACHE_DIR)");

        // 1. Carpeta del juego
        int y = Y(page);
        page.Controls.Add(new Label { Text = "Carpeta del juego (" + Program.GameExe + "):", Location = new Point(10, y), AutoSize = true, ForeColor = pal.Text });
        string game = Program.ReadGameDir() ?? "";
        var gameBox = new TextBox { Text = game, ReadOnly = true, Location = new Point(10, y + 20), Width = 620, BorderStyle = BorderStyle.FixedSingle };
        StyleInput(gameBox);
        var gameFound = new Label { Location = new Point(10, y + 46), Size = new Size(850, 18) };
        Action checkGame = () =>
        {
            string error = Program.GameError(gameBox.Text);
            string[] missing = error != null ? new string[0] : GameFiles.Where(f => !File.Exists(Path.Combine(gameBox.Text, f))).ToArray();
            bool low;
            string space = OfficialPaths.DriveSpaceNote(gameBox.Text, out low);
            gameFound.Text = error != null ? error
                : (missing.Length > 0 ? "Faltan archivos del juego: " + string.Join(", ", missing) : "Juego encontrado." + (space != "" ? "  |  " + space : ""));
            gameFound.ForeColor = error != null || missing.Length > 0 ? pal.Error : (low ? pal.Warn : pal.Ok);
        };
        page.Controls.Add(gameBox);
        page.Controls.Add(gameFound);
        page.Controls.Add(Btn("Examinar…", 638, y + 18, 95, delegate
        {
            using (var dialog = new FolderBrowserDialog { Description = "Elige la carpeta que tiene " + Program.GameExe, SelectedPath = gameBox.Text })
                if (dialog.ShowDialog(this) == DialogResult.OK) { gameBox.Text = dialog.SelectedPath.TrimEnd('\\'); checkGame(); }
        }));
        page.Controls.Add(Btn("Detectar oficial", 740, y + 18, 120, delegate
        {
            OfficialPaths.Detected det = OfficialPaths.Detect();
            if (!string.IsNullOrEmpty(det.GameDir)) { gameBox.Text = det.GameDir; checkGame(); status.Text = "Carpeta del juego detectada desde el launcher oficial."; }
            else MessageBox.Show("No encontré la ruta del juego en la configuración del launcher oficial (%APPDATA%\\app.skuza.vodka).", Text);
        }));
        checkGame();
        fields.Add(new Field
        {
            Store = "ruta", Key = "ruta-juego.txt", Original = game, Page = page, FocusControl = gameBox,
            SearchText = "carpeta juego ruta game_scarlett_master",
            Get = () => gameBox.Text, Check = Program.GameError,
        });
        page.Tag = y + 70;

        // 2. Carpeta de partidas y datos (LARP_DATA_DIR)
        y = Y(page);
        page.Controls.Add(new Label { Text = "Carpeta de partidas y settings.ini (LARP_DATA_DIR — vacío = portable en data\\):", Location = new Point(10, y), AutoSize = true, ForeColor = pal.Text });
        string dataInit = ajustes.Get("LARP_DATA_DIR");
        var dataBox = new TextBox { Text = dataInit, Location = new Point(10, y + 20), Width = 500, BorderStyle = BorderStyle.FixedSingle };
        StyleInput(dataBox);
        var dataInfo = new Label { Location = new Point(10, y + 46), Size = new Size(850, 18) };
        Action checkData = () =>
        {
            string eff = dataBox.Text.Trim() != "" ? dataBox.Text.Trim() : Path.Combine(Program.Here, "data");
            bool hasIni = File.Exists(Path.Combine(eff, @"7952987A\settings.ini"));
            bool hasProfile = Directory.Exists(Path.Combine(eff, "7952987A"));
            dataInfo.Text = "Activa: " + eff + "  |  " + (hasIni ? "settings.ini encontrado" : hasProfile ? "carpeta de partidas detectada" : "carpeta nueva / vacía");
            dataInfo.ForeColor = hasIni || hasProfile ? pal.Ok : pal.Muted;
        };
        dataBox.TextChanged += delegate { checkData(); };
        page.Controls.Add(dataBox);
        page.Controls.Add(dataInfo);
        page.Controls.Add(Btn("Examinar…", 516, y + 18, 90, delegate
        {
            using (var d = new FolderBrowserDialog { Description = "Elige carpeta para partidas y datos (LARP_DATA_DIR)", SelectedPath = dataBox.Text.Trim() != "" ? dataBox.Text.Trim() : Program.DataDir() })
                if (d.ShowDialog(this) == DialogResult.OK) dataBox.Text = d.SelectedPath.TrimEnd('\\');
        }));
        page.Controls.Add(Btn("Partidas oficiales", 612, y + 18, 130, delegate
        {
            OfficialPaths.Detected det = OfficialPaths.Detect();
            string target = !string.IsNullOrEmpty(det.DataDir) ? det.DataDir : OfficialPaths.DefaultDataDir();
            dataBox.Text = target;
            status.Text = "LARP_DATA_DIR apuntado a tus partidas oficiales (pulsa Guardar).";
        }));
        page.Controls.Add(Btn("Portable", 748, y + 18, 112, delegate
        {
            dataBox.Text = "";
            status.Text = "LARP_DATA_DIR en modo portable (data\\ local).";
        }));
        checkData();
        fields.Add(new Field
        {
            Store = "ajustes", Key = "LARP_DATA_DIR", Original = dataInit, Default = "", Page = page, FocusControl = dataBox,
            SearchText = "partidas saves data dir larp_data_dir settings.ini",
            Get = () => dataBox.Text.Trim(), Set = v => dataBox.Text = v,
        });
        page.Tag = y + 70;

        // 3. Carpeta de caché y shaders (LARP_CACHE_DIR)
        y = Y(page);
        page.Controls.Add(new Label { Text = "Carpeta de caché y shaders (LARP_CACHE_DIR — vacío = portable en cache\\):", Location = new Point(10, y), AutoSize = true, ForeColor = pal.Text });
        string cacheInit = ajustes.Get("LARP_CACHE_DIR");
        var cacheBox = new TextBox { Text = cacheInit, Location = new Point(10, y + 20), Width = 500, BorderStyle = BorderStyle.FixedSingle };
        StyleInput(cacheBox);
        var cacheInfo = new Label { Location = new Point(10, y + 46), Size = new Size(850, 18) };
        Action checkCache = () =>
        {
            string eff = cacheBox.Text.Trim() != "" ? cacheBox.Text.Trim() : Path.Combine(Program.Here, "cache");
            bool low;
            string sp = OfficialPaths.DriveSpaceNote(eff, out low);
            cacheInfo.Text = "Activa: " + eff + (sp != "" ? "  |  " + sp : "");
            cacheInfo.ForeColor = low ? pal.Warn : pal.Muted;
        };
        cacheBox.TextChanged += delegate { checkCache(); };
        page.Controls.Add(cacheBox);
        page.Controls.Add(cacheInfo);
        page.Controls.Add(Btn("Examinar…", 516, y + 18, 90, delegate
        {
            using (var d = new FolderBrowserDialog { Description = "Elige carpeta para caché y shaders (LARP_CACHE_DIR)", SelectedPath = cacheBox.Text.Trim() != "" ? cacheBox.Text.Trim() : Program.CacheDir() })
                if (d.ShowDialog(this) == DialogResult.OK) cacheBox.Text = d.SelectedPath.TrimEnd('\\');
        }));
        page.Controls.Add(Btn("Caché oficial", 612, y + 18, 130, delegate
        {
            OfficialPaths.Detected det = OfficialPaths.Detect();
            cacheBox.Text = !string.IsNullOrEmpty(det.CacheDir) ? det.CacheDir : OfficialPaths.DefaultCacheDir();
        }));
        page.Controls.Add(Btn("Portable", 748, y + 18, 112, delegate { cacheBox.Text = ""; }));
        checkCache();
        fields.Add(new Field
        {
            Store = "ajustes", Key = "LARP_CACHE_DIR", Original = cacheInit, Default = "", Page = page, FocusControl = cacheBox,
            SearchText = "cache shaders carpeta disco larp_cache_dir",
            Get = () => cacheBox.Text.Trim(), Set = v => cacheBox.Text = v,
        });
        page.Tag = y + 72;

        // Resumen de hardware
        SectionHeader(page, "Equipo detectado");
        Gpu.Adapter best = gpus.OrderByDescending(a => a.VramGb).FirstOrDefault();
        double ramGb = SystemHardware.TotalRamGb();
        int threads = Environment.ProcessorCount;
        string nvDriver = Nvidia.DriverVersion();
        string console = null, texture = null;
        string hw = (best == null ? "Gráfica: no detectada"
            : "Gráfica: " + best.Name + " (" + best.VramGb.ToString("0.#") + " GB VRAM" + (nvDriver != null ? ", driver " + nvDriver : "") + ")")
            + "  |  RAM: " + (ramGb > 0 ? ramGb.ToString("0") + " GB" : "?") + "  |  CPU: " + threads + " hilos.";
        if (best != null) hw += "\n" + Recommend(best.VramGb, out console, out texture);
        if (nvDriver == "621.47")
            hw += "\nAviso (0.9.2): el driver NVIDIA 621.47 tiene fallos conocidos del compilador de shaders en 2.º plano; si sufres cierres en nvwgf2umx.dll, prueba LARP_D3D12_BG_MODE=no-work (pestaña Rendimiento).";
        if (gpus.Count > 1)
            hw += "\nEste PC tiene " + gpus.Count + " gráficas: asegúrate de poner vodka.exe en «Alto rendimiento» en Windows › Pantalla › Gráficos.";
        int hy = Y(page);
        Paragraph(page, hw, pal.Text, 690);
        if (console != null)
            page.Controls.Add(Btn("Aplicar rec. VRAM", 710, hy, 150, delegate
            {
                Field fCon = FieldOf("consola");
                if (fCon != null) fCon.Set(console);
                Field fTex = FieldOf("texture_detail");
                if (texture != null && fTex != null) fTex.Set(texture);
                status.Text = "Recomendación VRAM aplicada en el panel: pulsa Guardar.";
            }));
        if (Y(page) < hy + 34) page.Tag = hy + 34;

        AddGroupedOptions(page, "General");
    }

    static string Recommend(double gb, out string console, out string texture)
    {
        console = null;
        texture = null;
        if (gb >= 11) { console = "series-x"; return "Con esta VRAM, Series X va bien (o Series S para más FPS y menor carga de disco)."; }
        console = "series-s";
        if (gb >= 7) return "Recomendado: consola Series S.";
        texture = "2 levels down";
        return "Recomendado: consola Series S y «Texture detail» en «2 levels down» (pestaña Gráficos).";
    }

    // ---- PESTAÑA RENDIMIENTO Y DISCO ----

    void BuildPerformance()
    {
        var page = Page("Rendimiento y Disco");
        Paragraph(page, "Perfiles calibrados para VODKA 0.9.2. Al pulsar un preset los valores se cargan en el panel para que puedas revisarlos antes de pulsar Guardar.", pal.Muted);

        int y = Y(page);
        page.Controls.Add(Btn("SSD casi lleno + 32 GB RAM + 16T", 10, y, 250, delegate { ApplyPreset("ssd_lleno_32gb"); }));
        page.Controls.Add(Btn("Conducción rápida (pistas 0.7/0.8)", 268, y, 240, delegate { ApplyPreset("conduccion_07"); }));
        page.Controls.Add(Btn("Menos CPU / Sin tirones", 516, y, 180, delegate { ApplyPreset("menos_cpu"); }));
        page.Controls.Add(Btn("Ahorro VRAM", 704, y, 156, delegate { ApplyPreset("ahorro_vram"); }));
        y += 34;
        page.Controls.Add(Btn("Limpiar tuning (fábrica 0.9.2)", 10, y, 210, delegate { ApplyPreset("fabrica_perf"); }));
        page.Tag = y + 38;

        // Precompilación offline de shaders
        SectionHeader(page, "Precompilar shaders antes de jugar (prepare-shaders)");
        Paragraph(page, "Traduce y prepara los shaders en tu LARP_CACHE_DIR antes de entrar al juego para eliminar picos de CPU y escrituras en partida.", pal.Muted);
        y = Y(page);
        var prepMode = new ComboBox { Location = new Point(10, y), Width = 280, DropDownStyle = ComboBoxStyle.DropDownList };
        StyleInput(prepMode);
        prepMode.Items.AddRange(new object[]
        {
            "Equilibrado (balanced — recomendado)",
            "Completo (full — shaders + pipelines)",
            "Rápido (fast — solo traducir shaders)",
        });
        prepMode.SelectedIndex = 0;
        page.Controls.Add(prepMode);
        page.Controls.Add(Btn("Precompilar shaders ahora", 300, y - 2, 200, delegate
        {
            if (Program.VodkaRunning()) { MessageBox.Show("Cierra vodka.exe antes de precompilar shaders.", Text); return; }
            if (fields.Any(f => f.Get() != f.Original))
            {
                DialogResult r = MessageBox.Show("Hay cambios sin guardar (como consola o carpeta de caché). ¿Guardarlos antes de precompilar?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes && !Save()) return;
            }
            string game = Program.ReadGameDir();
            string err = Program.GameError(game);
            if (err != null) { MessageBox.Show(err + "\nElige primero la carpeta del juego en General.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            string mode = prepMode.SelectedIndex == 1 ? "full" : prepMode.SelectedIndex == 2 ? "fast" : "balanced";
            bool dummyMfg;
            var env = Program.BuildRuntimeEnv(LoaderIni.Load(), out dummyMfg);
            using (var dlg = new ShaderPrepForm(pal, game, LoaderIni.Load()["consola"], mode, env))
                dlg.ShowDialog(this);
        }));
        page.Tag = y + 36;

        AddGroupedOptions(page, "Rendimiento");
    }

    void SetField(string key, string val)
    {
        Field f = FieldOf(key);
        if (f != null && f.Set != null) f.Set(val);
    }

    void ApplyPreset(string id)
    {
        string[] perfKeys =
        {
            "LARP_THIN_CAP_16T", "LARP_PIPELINE_WORKERS", "LARP_IN_WORLD_PIPELINE_WORKERS", "LARP_SUBRENDER_WORKERS",
            "LARP_FRAME_PACING", "LARP_PRESENT_GATE", "LARP_REFLEX_CPU_SLEEP", "LARP_QUEUE_COALESCE",
            "LARP_DSTORAGE_CACHE_GB", "LARP_DSTORAGE_STORE_ZLIB", "LARP_DSTORAGE_ZLIB_ROTATE",
            "LARP_INFLATE_CACHE_MB", "LARP_KEPT_MIPS_MB", "LARP_DSTORAGE_TOPOLOGY_V2", "LARP_DSTORAGE_WORKERS",
            "LARP_STREAM_SPEED_RULE", "LARP_ADAPTIVE_MIP_LIMITS", "LARP_DSTORAGE_BARRIER_PRIO", "LARP_DSTORAGE_SHIELD",
            "LARP_RESIDENCY_IDLE_LOW", "LARP_RR_MENU_PLAIN", "LARP_DLSS_KEEP_SR", "LARP_HOST_RAM_FLOOR_MB",
            "LARP_RR_PREWARM_SR",
        };
        foreach (string k in perfKeys) SetField(k, "");

        // La caché de disco solo se apaga en el preset del SSD casi lleno: ponerla
        // a 0 borra lo guardado.
        // Los límites de hilos son para 14-16 hilos: con más, los quitarían.
        int hilos = Environment.ProcessorCount;
        bool hilos16 = hilos >= 14 && hilos <= 16;
        string cacheRam = SystemHardware.TotalRamGb() >= 23 ? "1536" : "";

        if (id == "ssd_lleno_32gb")
        {
            SetField("LARP_DSTORAGE_CACHE_GB", "0");
            SetField("LARP_DSTORAGE_STORE_ZLIB", "0");
            SetField("LARP_INFLATE_CACHE_MB", "1536");
            SetField("LARP_KEPT_MIPS_MB", "768");
            SetField("LARP_DSTORAGE_TOPOLOGY_V2", "1");
            SetField("LARP_THIN_CAP_16T", "1");
            SetField("LARP_IN_WORLD_PIPELINE_WORKERS", "2");
            SetField("LARP_STREAM_SPEED_RULE", "soft");
            SetField("modo_log", "buffer");
            status.Text = "Preset «SSD casi lleno + 32 GB RAM + 16T» cargado: revisa y pulsa Guardar.";
        }
        else if (id == "conduccion_07")
        {
            SetField("LARP_DSTORAGE_STORE_ZLIB", "0");
            SetField("LARP_INFLATE_CACHE_MB", cacheRam);
            if (gpus.Any(g => g.VramGb >= 11)) SetField("LARP_KEPT_MIPS_MB", "768");
            if (hilos16) SetField("LARP_DSTORAGE_TOPOLOGY_V2", "1");
            SetField("LARP_DSTORAGE_BARRIER_PRIO", "0");
            SetField("LARP_DSTORAGE_SHIELD", "0");
            SetField("LARP_STREAM_SPEED_RULE", "soft");
            if (hilos16) SetField("LARP_THIN_CAP_16T", "1");
            status.Text = "Preset «Conducción rápida (pistas 0.7/0.8)» cargado: revisa y pulsa Guardar.";
        }
        else if (id == "menos_cpu")
        {
            SetField("consola", "series-s");
            if (hilos16)
            {
                SetField("LARP_THIN_CAP_16T", "1");
                SetField("LARP_SUBRENDER_WORKERS", "6");
                SetField("LARP_DSTORAGE_TOPOLOGY_V2", "1");
                SetField("LARP_IN_WORLD_PIPELINE_WORKERS", "1");
            }
            SetField("LARP_FRAME_PACING", "1");
            SetField("LARP_PRESENT_GATE", "1");
            SetField("LARP_REFLEX_CPU_SLEEP", "auto");
            SetField("LARP_QUEUE_COALESCE", "1");
            SetField("LARP_INFLATE_CACHE_MB", cacheRam);
            status.Text = "Preset «Menos CPU / Sin tirones» cargado (incluye Series S): revisa y pulsa Guardar.";
        }
        else if (id == "ahorro_vram")
        {
            SetField("consola", "series-s");
            SetField("LARP_RESIDENCY_IDLE_LOW", "1");
            SetField("LARP_RR_MENU_PLAIN", "1");
            SetField("LARP_DLSS_KEEP_SR", "0");
            SetField("LARP_RR_PREWARM_SR", "0");
            status.Text = "Preset «Ahorro VRAM» cargado: revisa y pulsa Guardar.";
        }
        else
        {
            status.Text = "Ajustes de rendimiento limpiados (valores de fábrica 0.9.2): pulsa Guardar.";
        }
    }

    // ---- PESTAÑAS DE OPCIONES ----

    Field FieldOf(string key) { return fields.FirstOrDefault(f => f.Key == key); }

    void BuildOptions(string title, string tab)
    {
        var page = Page(title);
        Paragraph(page, "Se aplican al arrancar el juego. Pasa el ratón por encima de cada opción para ver su explicación.", pal.Muted);
        AddGroupedOptions(page, tab);
    }

    void AddGroupedOptions(TabPage page, string tab)
    {
        string currentGroup = null;
        foreach (Opt option in Opt.All.Where(o => o.Tab == tab))
        {
            if (option.Group != currentGroup)
            {
                currentGroup = option.Group;
                SectionHeader(page, currentGroup);
            }
            AddOption(page, option);
        }
    }

    void AddOption(TabPage page, Opt option)
    {
        string[] choices = option.Choices;
        if (option.Name == "LARP_RESOLUTION") choices = choices.Concat(Gpu.Monitors()).ToArray();
        else if (option.Name == "LARP_DISPLAY") choices = choices.Concat(Gpu.DisplayChoices()).ToArray();

        bool inLoader = option.InLoaderIni;
        var box = new ComboBox
        {
            Width = 280, DropDownWidth = 390,
            DropDownStyle = option.Pattern == null ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown,
        };
        StyleInput(box);
        foreach (string choice in choices) box.Items.Add(Opt.Text(choice));
        SetCombo(box, choices, inLoader ? loader[option.Name] : ajustes.Get(option.Name));
        Label rowLabel;
        Label note = Row(page, option.Label, box, inLoader ? "loader.ini" : option.Name, option.Help, out rowLabel);
        fields.Add(new Field
        {
            Store = inLoader ? "loader" : "ajustes", Key = option.Name, Original = GetCombo(box, choices),
            Default = inLoader ? LoaderIni.Default(option.Name) : "",
            Page = page, FocusControl = box, RowLabel = rowLabel,
            SearchText = option.Label + " " + option.Name + " " + option.Help,
            Get = () => GetCombo(box, choices), Set = v => SetCombo(box, choices, v),
            Check = v => option.Pattern == null || v == "" || choices.Any(c => Opt.Value(c) == v) || Regex.IsMatch(v, option.Pattern)
                ? null : option.Label + ": «" + v + "» no es un valor válido.",
        });
        if (option.Name != "LARP_RESOLUTION") return;
        EventHandler warn = delegate
        {
            string v = GetCombo(box, choices);
            bool bad = v != "" && !Opt.VodkaSizes.Contains(v);
            note.Text = bad ? "vodka 0.9.2 no la admite: la ignorará" : option.Name;
            note.ForeColor = bad ? pal.Error : pal.Muted;
        };
        box.TextChanged += warn;
        box.SelectedIndexChanged += warn;
        warn(null, null);
    }

    static void SetCombo(ComboBox box, string[] choices, string value)
    {
        foreach (string choice in choices)
            if (Opt.Value(choice) == value) { box.SelectedItem = Opt.Text(choice); return; }
        if (box.DropDownStyle == ComboBoxStyle.DropDown) { box.Text = value; return; }
        if (!box.Items.Contains(value)) box.Items.Add(value);
        box.SelectedItem = value;
    }

    static string GetCombo(ComboBox box, string[] choices)
    {
        string text = box.Text.Trim();
        foreach (string choice in choices) if (Opt.Text(choice) == text) return Opt.Value(choice);
        return text;
    }

    // ---- PESTAÑAS SETTINGS.INI ----

    void BuildIni(string title, string section, string intro)
    {
        var page = Page(title);
        if (!settings.Exists)
        {
            Paragraph(page, "No existe " + settings.FilePath + ".\nVODKA lo crea la primera vez que arranca (o elige tu carpeta de partidas oficiales en General › LARP_DATA_DIR, guarda y vuelve a abrir el panel).", pal.Warn);
            return;
        }
        if (intro != null) Paragraph(page, intro, pal.Muted);
        foreach (IniOption option in settings.Options.Where(o => o.Section == section)) AddIni(page, option);
    }

    void AddIni(TabPage page, IniOption option)
    {
        Control control;
        Func<string> get;
        Action<string> set;
        if (option.Range)
        {
            var box = new Panel { Size = new Size(280, 24), BackColor = pal.Bg };
            var byDefault = new CheckBox { Text = "default", Location = new Point(0, 3), AutoSize = true, ForeColor = pal.Text };
            var number = new NumericUpDown { Minimum = option.Min, Maximum = option.Max, Location = new Point(90, 0), Width = 80 };
            StyleInput(number);
            byDefault.CheckedChanged += delegate { number.Enabled = !byDefault.Checked; };
            box.Controls.Add(byDefault);
            box.Controls.Add(number);
            get = () => byDefault.Checked ? "default" : number.Value.ToString();
            set = v =>
            {
                int n;
                bool isNumber = int.TryParse(v, out n) && n >= option.Min && n <= option.Max;
                byDefault.Checked = !isNumber;
                number.Enabled = isNumber;
                if (isNumber) number.Value = n;
            };
            control = box;
        }
        else
        {
            var box = new ComboBox { Width = 280, DropDownStyle = ComboBoxStyle.DropDownList };
            StyleInput(box);
            box.Items.AddRange(option.Values.ToArray());
            get = () => (string)box.SelectedItem ?? "";
            set = v => { if (!box.Items.Contains(v)) box.Items.Add(v); box.SelectedItem = v; };
            control = box;
        }
        set(option.Value);
        bool overridden = option.WinsVar != null && ajustes.Get(option.WinsVar) != "";
        string help = option.Help + "\n\nSe aplica " + option.Effect + "."
            + (option.WinsVar != null ? "\n" + option.WinsVar + " en ajustes.txt gana sobre esta opción." : "");
        Label rowLabel;
        Label note = Row(page, option.Label, control, overridden ? "manda " + option.WinsVar + " (ajustes.txt)" : option.Effect, help, out rowLabel);
        if (overridden) note.ForeColor = pal.Error;
        fields.Add(new Field
        {
            Store = "settings", Key = option.Key, Original = get(), Default = "default",
            Page = page, FocusControl = control, RowLabel = rowLabel,
            SearchText = option.Label + " " + option.Key + " " + option.Help,
            Get = get, Set = set,
        });
    }

    // ---- PESTAÑA MODS ----

    void BuildMods()
    {
        var page = Page("Mods");
        Paragraph(page, "Gestiona archivos .dll y .asi en la carpeta mods\\ (y en LARP_MODS_DIR si defines una carpeta extra). Desactivar un mod le añade .disabled sin borrarlo.", pal.Muted);

        int y = Y(page);
        page.Controls.Add(new Label { Text = "Carpeta extra de mods (LARP_MODS_DIR, opcional):", Location = new Point(10, y + 4), AutoSize = true, ForeColor = pal.Text });
        string modsDirInit = ajustes.Get("LARP_MODS_DIR");
        var modsDirBox = new TextBox { Text = modsDirInit, Location = new Point(305, y), Width = 440, BorderStyle = BorderStyle.FixedSingle };
        StyleInput(modsDirBox);
        page.Controls.Add(modsDirBox);
        page.Controls.Add(Btn("Examinar…", 752, y - 2, 108, delegate
        {
            using (var d = new FolderBrowserDialog { Description = "Elige carpeta extra de mods (LARP_MODS_DIR)", SelectedPath = modsDirBox.Text })
                if (d.ShowDialog(this) == DialogResult.OK) modsDirBox.Text = d.SelectedPath.TrimEnd('\\');
        }));
        fields.Add(new Field
        {
            Store = "ajustes", Key = "LARP_MODS_DIR", Original = modsDirInit, Default = "", Page = page, FocusControl = modsDirBox,
            SearchText = "mods carpeta extra larp_mods_dir",
            Get = () => modsDirBox.Text.Trim(), Set = v => modsDirBox.Text = v,
        });
        page.Tag = y + 34;

        // Interruptor global LARP_NO_MODS
        string noModsInit = ajustes.Get("LARP_NO_MODS");
        var loadModsBox = new ComboBox { Width = 280, DropDownStyle = ComboBoxStyle.DropDownList };
        StyleInput(loadModsBox);
        string[] modChoices = { "=Sí (cargar mods)", "1=No (desactivar todos los mods)" };
        foreach (string c in modChoices) loadModsBox.Items.Add(Opt.Text(c));
        SetCombo(loadModsBox, modChoices, noModsInit);
        Label ml;
        Row(page, "Cargar mods al iniciar", loadModsBox, "LARP_NO_MODS", "Los .dll/.asi tienen acceso total al PC. Pon No para probar el juego limpio.", out ml);
        fields.Add(new Field
        {
            Store = "ajustes", Key = "LARP_NO_MODS", Original = GetCombo(loadModsBox, modChoices), Default = "",
            Page = page, FocusControl = loadModsBox, RowLabel = ml, SearchText = "cargar mods larp_no_mods",
            Get = () => GetCombo(loadModsBox, modChoices), Set = v => SetCombo(loadModsBox, modChoices, v),
        });

        y = Y(page) + 6;
        var list = new ListView
        {
            View = View.Details, FullRowSelect = true, Location = new Point(10, y + 36), Size = new Size(850, 360),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = pal.Surface, ForeColor = pal.Text, BorderStyle = BorderStyle.FixedSingle,
        };
        list.Columns.Add("Estado", 110);
        list.Columns.Add("Archivo", 280);
        list.Columns.Add("Carpeta", 435);

        Action refreshMods = () =>
        {
            list.Items.Clear();
            var dirs = new List<string>();
            if (modsDirBox.Text.Trim() != "") dirs.Add(modsDirBox.Text.Trim());
            dirs.Add(Path.Combine(Program.Here, "mods"));
            foreach (string d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(d)) continue;
                foreach (string f in Directory.GetFiles(d))
                {
                    string name = Path.GetFileName(f);
                    string lower = name.ToLowerInvariant();
                    bool enabled = lower.EndsWith(".dll") || lower.EndsWith(".asi");
                    bool disabled = lower.EndsWith(".dll.disabled") || lower.EndsWith(".asi.disabled");
                    if (!enabled && !disabled) continue;
                    var item = new ListViewItem(new[] { enabled ? "Activo" : "Desactivado", name, d }) { Tag = f };
                    item.ForeColor = enabled ? pal.Ok : pal.Muted;
                    list.Items.Add(item);
                }
            }
            if (list.Items.Count == 0)
            {
                var empty = new ListViewItem(new[] { "—", "No se encontraron .dll ni .asi", Path.Combine(Program.Here, "mods") });
                empty.ForeColor = pal.Muted;
                list.Items.Add(empty);
            }
        };

        page.Controls.Add(Btn("Actualizar lista", 10, y, 130, delegate { refreshMods(); }));
        page.Controls.Add(Btn("Activar / Desactivar", 148, y, 155, delegate
        {
            if (list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag == null) return;
            string path = (string)list.SelectedItems[0].Tag;
            try
            {
                string dest = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? path.Substring(0, path.Length - ".disabled".Length)
                    : path + ".disabled";
                File.Move(path, dest);
                refreshMods();
            }
            catch (Exception ex) { MessageBox.Show("No se pudo cambiar el estado del mod: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }));
        page.Controls.Add(Btn("Abrir carpeta mods", 311, y, 155, delegate { Program.OpenFolder(Path.Combine(Program.Here, "mods")); }));
        page.Controls.Add(list);
        tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == page && list.Items.Count == 0) refreshMods(); };
    }

    // ---- PESTAÑA NVIDIA ----

    Label nvidiaState;
    Button[] nvidiaButtons;

    void BuildNvidia()
    {
        var page = Page("NVIDIA");
        Paragraph(page, "Shader heap del driver: ajuste 0x001ABC0F del perfil de NVIDIA para vodka.exe. De fábrica es 512 MB; si se queda corto, puede cerrarse con 0x887A0005. Leer no pide permisos; escribir pide permiso de administrador solo para esa acción.", pal.Muted);
        int y = Y(page);
        nvidiaState = new Label { Location = new Point(10, y), Size = new Size(850, 40), ForeColor = pal.Text };
        nvidiaButtons = new[]
        {
            Btn("1024 MB", 10, y + 44, 120, delegate { WriteNvidia("0x40000000"); }),
            Btn("2048 MB", 140, y + 44, 120, delegate { WriteNvidia("0x80000000"); }),
            Btn("De fábrica (512 MB)", 270, y + 44, 170, delegate { WriteNvidia("borrar"); }),
        };
        page.Controls.Add(nvidiaState);
        page.Controls.AddRange(nvidiaButtons);
        page.Controls.Add(Btn("Volver a leer", 450, y + 44, 120, delegate { ReadNvidia(); }));
        page.Tag = y + 86;
        Gpu.Adapter best = gpus.OrderByDescending(a => a.VramGb).FirstOrDefault();
        Paragraph(page, "vodka.exe, en cada arranque, intenta aplicar OR con 0x40000000 (1024 MB). Con 1024 MB no cambia nada; con 2048 MB sin permisos de administrador no lo sube a 3072 MB y solo deja un aviso benigno. Con 12 GB de VRAM, 1024 MB o 2048 MB funcionan muy bien."
            + (best != null && best.VramGb < 5 ? "\n\nCon " + best.VramGb.ToString("0.#") + " GB de VRAM empieza por 1024 MB." : ""), pal.Muted);
        ReadNvidia();
    }

    void ReadNvidia()
    {
        Nvidia.State read = Nvidia.Read();
        foreach (Button button in nvidiaButtons) button.Enabled = read.Error == null;
        nvidiaState.Text = read.Error != null ? "No disponible: " + read.Error
            : read.Profile == null ? "vodka.exe no está en ningún perfil del driver: vale el de fábrica (512 MB). Al escribir, se mete en el perfil «larp»."
            : "Perfil «" + read.Profile + "».  Valor actual: " + Nvidia.Describe(read.Value) + ".";
    }

    void WriteNvidia(string value)
    {
        var start = new ProcessStartInfo(Application.ExecutablePath, "--nvidia " + value)
        {
            Verb = "runas", UseShellExecute = true, WorkingDirectory = Program.Here,
        };
        int code;
        try { using (Process p = Process.Start(start)) { p.WaitForExit(); code = p.ExitCode; } }
        catch (System.ComponentModel.Win32Exception) { code = 1223; }
        if (code == 1223) MessageBox.Show("Cancelado: Windows no dio permiso de administrador.", Text);
        else if (code != 0) MessageBox.Show("El driver no aceptó el cambio (código " + code + ").", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        ReadNvidia();
    }

    // ---- PESTAÑA COMPONENTES ----

    void BuildComponents()
    {
        var page = Page("Componentes");
        Paragraph(page, "Compara cada DLL con el SHA-256 de scripts\\get-runtimes.ps1 y comprueba también dlss-nr-compat\\nvngx_dlssnr.dll (DLSS 5 Neural Rendering). Solo informa.", pal.Muted);
        int y = Y(page);
        var list = new ListView
        {
            View = View.Details, FullRowSelect = true, Location = new Point(10, y + 38), Size = new Size(850, 440),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = pal.Surface, ForeColor = pal.Text, BorderStyle = BorderStyle.FixedSingle,
        };
        list.Columns.Add("Componente", 260);
        list.Columns.Add("Archivo", 300);
        list.Columns.Add("Estado", 265);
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
                item.ForeColor = result == "correcto" ? pal.Ok : result == "falta" ? pal.Muted : pal.Error;
                list.Items.Add(item);
            }
            // Comprobar DLSS 5 Neural Rendering (dlss-nr-compat\nvngx_dlssnr.dll)
            string nrPath = Path.Combine(Program.Here, @"dlss-nr-compat\nvngx_dlssnr.dll");
            string nrState = File.Exists(nrPath)
                ? "presente (" + (new FileInfo(nrPath).Length / 1048576.0).ToString("0.0") + " MB)"
                : "no instalado (opcional)";
            var nrItem = new ListViewItem(new[] { "NVIDIA DLSS 5 Neural Rendering", @"dlss-nr-compat\nvngx_dlssnr.dll", nrState });
            nrItem.ForeColor = File.Exists(nrPath) ? pal.Ok : pal.Muted;
            list.Items.Add(nrItem);
            Cursor = Cursors.Default;
        };
        page.Controls.Add(Btn("Comprobar", 10, y, 120, fill));
        page.Controls.Add(list);
        tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == page && list.Items.Count == 0) fill(s, e); };
    }

    // ---- PESTAÑA REGISTROS Y ANALIZADOR ----

    void BuildLogs()
    {
        var page = Page("Registros");
        // El de la última partida: con «Cerrar loader al lanzar» es juego.log.
        Func<string> ultimo = delegate
        {
            string steam = Path.Combine(Program.Here, @"logs\steam.log"), juego = Path.Combine(Program.Here, @"logs\juego.log");
            return File.Exists(juego) && File.GetLastWriteTimeUtc(juego) > File.GetLastWriteTimeUtc(steam) ? juego : steam;
        };
        string crashes = Path.Combine(Program.DataDir(), @"7952987A\crashes.log");
        Paragraph(page, "Salida del juego: logs\\steam.log, o juego.log con «Cerrar loader al lanzar» (anteriores: *.previous.log). Cierres: " + crashes + ".", pal.Muted);
        int y = Y(page);
        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9), Location = new Point(10, y + 38), Size = new Size(850, 440),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = pal.Surface, ForeColor = pal.Text, BorderStyle = BorderStyle.FixedSingle,
        };
        EventHandler showCrashes = delegate { text.Text = LastCrashes(Path.Combine(Program.DataDir(), @"7952987A\crashes.log"), 10); };
        EventHandler showSteam = delegate { text.Text = TailFile(ultimo(), 180); };
        EventHandler analyze = delegate { text.Text = LogAnalyzer.Analyze(ultimo()); };

        page.Controls.Add(Btn("Abrir carpeta logs", 10, y, 145, delegate { Program.OpenFolder(Path.Combine(Program.Here, "logs")); }));
        page.Controls.Add(Btn("Analizar rendimiento", 163, y, 165, analyze));
        page.Controls.Add(Btn("Ver último registro", 336, y, 160, showSteam));
        page.Controls.Add(Btn("Ver últimos cierres", 504, y, 150, showCrashes));
        page.Controls.Add(text);
        tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedTab == page && text.Text == "") analyze(s, e); };
    }

    static string TailFile(string path, int maxLines)
    {
        if (!File.Exists(path)) return "No existe " + path + ".";
        List<string> lines = LogAnalyzer.ReadLines(path);
        int skip = Math.Max(0, lines.Count - maxLines);
        return (skip > 0 ? "[Mostrando las últimas " + maxLines + " de " + lines.Count + " líneas]\r\n\r\n" : "")
            + string.Join("\r\n", lines.Skip(skip).ToArray());
    }

    static string LastCrashes(string path, int count)
    {
        if (!File.Exists(path)) return "No hay cierres registrados (no existe " + path + ").";
        var entries = new List<string>();
        bool sawNv621 = false;
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.IndexOf("nvwgf2umx.dll", StringComparison.OrdinalIgnoreCase) >= 0) sawNv621 = true;
            Match start = Regex.Match(line, @"^unix time (\d+), process (\d+)");
            if (start.Success)
                entries.Add(DateTimeOffset.FromUnixTimeSeconds(long.Parse(start.Groups[1].Value)).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")
                    + "  (proceso " + start.Groups[2].Value + ")\r\n");
            else if (entries.Count > 0 && line.Trim().Length > 0)
                entries[entries.Count - 1] += "    " + line.Trim() + "\r\n";
        }
        entries.Reverse();
        string header = sawNv621 ? "[AVISO] Se detectó nvwgf2umx.dll en crashes.log (en driver NVIDIA 621.47 suele ser el compilador en 2.º plano; prueba LARP_D3D12_BG_MODE=no-work o cambiar driver).\r\n\r\n" : "";
        return entries.Count == 0 ? "crashes.log está vacío." : header + string.Join("\r\n", entries.Take(count));
    }

    // ---- AVISOS, GUARDAR, RESTAURAR Y JUGAR ----

    void RefreshBanner()
    {
        var lines = new List<string>();
        if (Program.VodkaRunning()) lines.Add("vodka.exe está abierto: el panel no escribirá settings.ini (el menú F10 lo escribe en vivo).");
        foreach (IniOption option in settings.Options.Where(o => o.WinsVar != null && ajustes.Get(o.WinsVar) != ""))
            lines.Add("ajustes.txt tiene " + option.WinsVar + ", que gana sobre «" + option.Label + "» de settings.ini.");
        banner.Text = string.Join("\n", lines);
        banner.Height = TextRenderer.MeasureText(banner.Text, Font, new Size(ClientSize.Width - 20, 0), TextFormatFlags.WordBreak).Height + 10;
        banner.Visible = lines.Count > 0;
    }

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
            MessageBox.Show("vodka.exe está abierto y escribe settings.ini en vivo (menú F10): los cambios de settings.ini no se guardan. Cierra el juego y vuelve a guardar.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            changed.RemoveAll(f => f.Store == "settings");
        }
        bool dataDirChanged = changed.Any(f => f.Key == "LARP_DATA_DIR");
        bool themeChanged = changed.Any(f => f.Key == "tema");
        var saved = new List<string>();
        try
        {
            foreach (Field field in changed.Where(f => f.Store == "ruta")) { Program.WriteGameDir(field.Get()); saved.Add("ruta-juego.txt"); }
            if (changed.Any(f => f.Store == "loader"))
            {
                foreach (Field field in changed.Where(f => f.Store == "loader")) loader[field.Key] = field.Get();
                LoaderIni.Save(loader);
                saved.Add("loader.ini");
            }
            if (changed.Any(f => f.Store == "ajustes"))
            {
                var file = new AjustesTxt();
                foreach (Field field in changed.Where(f => f.Store == "ajustes")) file.Put(field.Key, field.Get());
                file.Save(true);
                ajustes = file;
                saved.Add("ajustes.txt");
            }
            if (changed.Any(f => f.Store == "settings"))
            {
                var file = new SettingsIni(settings.FilePath);
                if (!file.Exists) throw new IOException("ya no existe " + file.FilePath);
                foreach (Field field in changed.Where(f => f.Store == "settings")) file.Set(field.Key, field.Get());
                file.Save(true);
                saved.Add("settings.ini");
            }
        }
        catch (Exception e)
        {
            MessageBox.Show("No se pudo guardar: " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        foreach (Field field in changed) field.Original = field.Get();
        string extra = dataDirChanged ? " (reabre el panel para ver settings.ini de la nueva carpeta)"
            : themeChanged ? " (reabre el panel para aplicar el nuevo tema)" : "";
        status.Text = saved.Count == 0 ? "No hay cambios que guardar."
            : "Guardado a las " + DateTime.Now.ToString("HH:mm") + ": " + string.Join(", ", saved) + "." + extra;
        RefreshBanner();
        return true;
    }

    void Restore()
    {
        foreach (Field field in fields) if (field.Default != null) field.Set(field.Default);
        status.Text = "Valores de fábrica puestos en el panel: pulsa Guardar para escribirlos.";
    }

    void PlayClicked()
    {
        if (Program.VodkaRunning()) { MessageBox.Show("vodka.exe ya está abierto.", Text); return; }
        if (!Save()) return;
        string error = NeedsGame ? Program.GameError(FieldOf("ruta-juego.txt").Get()) : null;
        if (error != null) { MessageBox.Show(error + "\nElige la carpeta del juego en la pestaña General.", Text); return; }
        Play = true;
        Close();
    }
}

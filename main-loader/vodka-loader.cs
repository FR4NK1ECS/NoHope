// NoHope Main Loader (v0.1.0 · Edición Menú GTA VI + Leonida):
// Base visual Leonida de AndyRCC renovada con paleta del menú de GTA VI,
// switches deslizantes, steppers < >, sliders, atenuado de dependencias,
// secciones plegables, perfiles nombrados, presets de 1 clic (Fase 1 GPU
// 12 GB+ VRAM), Test de PC (BETA), plan de energía, gestor de mods y
// precompilación de shaders. 100 % offline, sin red ni actualizaciones.
//
// Uso:
//   vodka-loader.exe                  Abre el panel si abrir_panel_al_iniciar=1 (defecto),
//                                     o lanza el juego directo si está en 0.
//   vodka-loader.exe --jugar          Lanza el juego directo sin abrir el panel (útil en Steam).
//   vodka-loader.exe --sin-esperar    Lanza vodka.exe y cierra el cargador al instante.
//   vodka-loader.exe --ajustes        Abre siempre el panel.
//   vodka-loader.exe --solo-mostrar   Escribe logs\steam.log sin abrir el juego.
//   vodka-loader.exe <opciones>       Pasa las opciones a vodka.exe tal cual.
//   vodka-loader.exe --nvidia <0x40000000|0x80000000|borrar>
//                                     Uso interno elevado para el perfil NVIDIA.
//
// Compilar con el csc.exe de Windows (.NET Framework 4.6+, C# 5):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /codepage:65001
//     /target:winexe /platform:x64 /optimize+ /warn:4
//     /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll
//     /out:vodka-loader.exe vodka-loader.cs

using System;
using System.Collections;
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
using System.Web.Script.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

static class Program
{
    public const string AppVersion = "0.1.0";
    public const string NoHopeCrimsonOverlayTheme =
        "obsidian;bg=#09090a;bg-elevated=#121113;surface=#1c1a1e;surface-hover=#2a2226;border=#3a1c24;border-strong=#46434a;"
        + "fg=#f7f5f6;fg-muted=#b8aeb2;fg-subtle=#7e757a;accent=#dc142c;accent-fg=#ffffff;ok=#4ade80;warn=#fbbf24;danger=#ff6b7a";

    public static readonly string Here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    public static readonly string VodkaExe = Path.Combine(Here, "vodka.exe");
    public const string GameExe = "game_scarlett_master.exe";
    // La página de códigos de la consola (la de cmd.exe, 1-preparar.cmd y jugar.cmd).
    static readonly Encoding Oem = Encoding.GetEncoding(GetOEMCP());

    static StreamWriter log;
    static readonly object logLock = new object();
    static string activeLogMode = "buffer";
    static DateTime lastFlush = DateTime.UtcNow;

    static readonly string[] ManagedEnvClear =
    {
        "LARP_XESS_FG", "LARP_MFG_UNLOCKER", "LARP_DLSS_INT8", "LARP_DLSS_INT8_DIR", "LARP_DLSS_INT8_FG",
        "LARP_STREAMLINE_DIR", "LARP_FSR_PATH", "LARP_XESS_PATH", "LARP_OVERLAY_THEME",
        "LARP_AUDIO_BUFFER_MS", "LARP_AUDIO_MMCSS", "LARP_RAIN_FIX", "LARP_OWNED",
    };

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll")] static extern int GetOEMCP();
    [DllImport("kernel32.dll")] static extern bool SetStdHandle(int which, SafeFileHandle handle);

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            // La copia elevada: escribe el ajuste de NVIDIA y termina.
            if (args.Length == 2 && args[0] == "--nvidia") return Nvidia.Write(args[1]);

            Application.EnableVisualStyles();
            if (!VodkaRunning()) SystemTools.PowerPlanGuard.Restore();
            var bootOptions = LoaderIni.Load();
            bool forcePlay = false, detachedFlag = false;
            bool panel = (GetAsyncKeyState(0x10) & 0x8000) != 0;   // Shift pulsado ahora mismo
            var filtered = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--ajustes") { panel = true; continue; }
                if (args[i] == "--jugar") { forcePlay = true; continue; }
                if (args[i] == "--sin-esperar") { detachedFlag = true; continue; }
                filtered.Add(args[i]);
            }
            args = filtered.ToArray();

            bool dryRun = args.Length > 0 && args[0] == "--solo-mostrar";
            if (!panel && !forcePlay && !dryRun && args.Length == 0 && bootOptions["abrir_panel_al_iniciar"] == "1")
                panel = true;
            if (!panel && !dryRun && args.Length == 0 && GameError(ReadGameDir()) != null)
                panel = true;   // Inicio la pide
            if (panel)
            {
                Look.Start(0, bootOptions["tema_panel"]);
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

    public static Dictionary<string, string> BuildRuntimeEnv(Dictionary<string, string> options, out bool mfg)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in ManagedEnvClear) env[key] = "";
        foreach (Opt opt in Opt.All) if (opt.Name.StartsWith("LARP_")) env[opt.Name] = "";

        env["LARP_DATA_DIR"] = DataDir();
        env["LARP_CACHE_DIR"] = CacheDir();
        env["LARP_DLSS_PATH"] = Path.Combine(Here, "dlss");
        env["LARP_SHADER_REPLACE"] = Path.Combine(Here, "shader-replace");
        if (Exists(@"streamline\sl.interposer.dll")) env["LARP_STREAMLINE_DIR"] = Path.Combine(Here, "streamline");
        if (Exists(@"fsr\amd_fidelityfx_loader_dx12.dll")) env["LARP_FSR_PATH"] = Path.Combine(Here, "fsr");
        if (Exists(@"xess\libxess.dll") || Exists(@"xess\libxess_fg.dll")) env["LARP_XESS_PATH"] = Path.Combine(Here, "xess");

        // Opciones de NoHope desde loader.ini (ajustes.txt puede sobreescribirlas si el usuario las fija a mano).
        if (options["audio_estable"] == "1")
        {
            env["LARP_AUDIO_BUFFER_MS"] = "150";
            env["LARP_AUDIO_MMCSS"] = "1";
        }
        env["LARP_RAIN_FIX"] = options["rain_fix"] == "0" ? "0" : "1";
        var owned = new List<string>();
        if (options["ultimate_edition"] == "1") owned.Add("9PN4LLBR8RCH");
        if (options["vice_city_pack"] == "1") owned.Add("9PLVSSH8849X");
        if (owned.Count > 0) env["LARP_OWNED"] = string.Join(",", owned.ToArray());
        if (options["tema_overlay"] == "nohope-rojo") env["LARP_OVERLAY_THEME"] = NoHopeCrimsonOverlayTheme;
        else if (options["tema_overlay"] == "leonida") env["LARP_OVERLAY_THEME"] = "leonida";

        env["SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD"] = "0";
        env["SDL_GAMECONTROLLER_IGNORE_DEVICES"] = "";
        env["NO_COLOR"] = "1";   // sin códigos de color en los registros ni al precompilar

        string ajustesPath = Path.Combine(Here, "ajustes.txt");
        if (File.Exists(ajustesPath))
        {
            foreach (string raw in File.ReadAllLines(ajustesPath, Encoding.UTF8))
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                if ((k.Equals("LARP_DATA_DIR", StringComparison.OrdinalIgnoreCase)
                    || k.Equals("LARP_CACHE_DIR", StringComparison.OrdinalIgnoreCase)) && v.Length == 0)
                    continue;
                env[k] = v;
            }
        }

        // Generación de fotogramas y DLSS INT8: nunca cargar MFG-Unlocker e INT8 a la vez (colisión NGX).
        string xessFg = XessFrameGeneration();
        if (xessFg != null) env["LARP_XESS_FG"] = xessFg;

        string int8Mode;
        env.TryGetValue("LARP_DLSS_INT8", out int8Mode);
        int8Mode = (int8Mode ?? "").Trim();
        bool int8Active = int8Mode.Length > 0 && !int8Mode.Equals("off", StringComparison.OrdinalIgnoreCase);
        mfg = false;
        if (int8Active)
        {
            env["LARP_MFG_UNLOCKER"] = "";
            bool hasInt8 = Exists(@"dlss-int8\dlssg_sm86.dll");
            string int8Dir;
            if ((!env.TryGetValue("LARP_DLSS_INT8_DIR", out int8Dir) || string.IsNullOrEmpty(int8Dir)) && hasInt8)
                env["LARP_DLSS_INT8_DIR"] = Path.Combine(Here, "dlss-int8");
            string int8Fg;
            if (xessFg == null && hasInt8
                && (!env.TryGetValue("LARP_DLSS_INT8_FG", out int8Fg) || string.IsNullOrEmpty(int8Fg)))
                env["LARP_DLSS_INT8_FG"] = "1";
        }
        else if (xessFg == null && options["usar_mfg"] == "1" && Exists(@"mfg\MFGUnlocker.dll"))
        {
            string existingMfg;
            if (!env.TryGetValue("LARP_MFG_UNLOCKER", out existingMfg) || string.IsNullOrEmpty(existingMfg))
                env["LARP_MFG_UNLOCKER"] = Path.Combine(Here, @"mfg\MFGUnlocker.dll");
            mfg = !string.IsNullOrEmpty(env["LARP_MFG_UNLOCKER"]);
        }

        return env;
    }

    // Abre vodka.exe directamente (sin cmd.exe ni PowerShell en medio).
    static int Launch(string[] args, bool detachedFlag)
    {
        if (!File.Exists(VodkaExe)) { Fail("No encuentro vodka.exe en " + Here); return 1; }

        bool dryRun = args.Length > 0 && args[0] == "--solo-mostrar";
        if (!dryRun && VodkaRunning()) { Fail("vodka.exe ya está abierto."); return 1; }
        string[] rest = dryRun ? Skip(args, 1) : args;
        var options = LoaderIni.Load();
        bool wantsPowerPlan = !dryRun && options["plan_alto_rendimiento"] == "1";
        bool detached = !dryRun && !wantsPowerPlan && (detachedFlag || options["cerrar_al_lanzar"] == "1");
        activeLogMode = options["modo_log"];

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
        try
        {
            int bufSize = activeLogMode == "completo" ? 4096 : 32768;
            log = new StreamWriter(logPath, false, new UTF8Encoding(false), bufSize);
            log.AutoFlush = (activeLogMode == "completo");
            lastFlush = DateTime.UtcNow;
        }
        catch (IOException)
        {
            log = null;
        }

        WriteHeader("NoHope Main Loader v" + AppVersion + ": " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        WriteHeader("NoHope: perfil=" + options["perfil_activo"] + ", modo_log=" + activeLogMode + ", cerrar_al_lanzar=" + (detached ? "1" : "0")
            + (wantsPowerPlan && (detachedFlag || options["cerrar_al_lanzar"] == "1") ? " (esperando para restaurar plan de energia)" : ""));
        WriteHeader("NoHope: " + Quote(VodkaExe) + " " + arguments);

        bool mfg;
        Dictionary<string, string> env = BuildRuntimeEnv(options, out mfg);
        foreach (KeyValuePair<string, string> kv in env) Set(kv.Key, kv.Value);

        if (dryRun)
        {
            WriteHeader("NoHope: --solo-mostrar, no se abre vodka.exe");
            CloseLog();
            return 0;
        }

        if (mfg) MarkMfgMenuSeen();

        SystemTools.PowerPlanGuard powerGuard = options["plan_alto_rendimiento"] == "1" ? SystemTools.PowerPlanGuard.Activate() : null;
        if (powerGuard != null) WriteHeader("NoHope: Plan de energía Alto Rendimiento activado.");

        var psi = new ProcessStartInfo(VodkaExe, arguments);
        psi.WorkingDirectory = Here;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;   // vodka.exe es subsistema consola: oculta el CMD también en modo independiente (CREATE_NO_WINDOW)
        if (!detached)
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);
        }
        else SendOutputTo(Path.Combine(logs, "juego.log"), Path.Combine(logs, "juego.previous.log"), psi);

        int code = 0;
        try
        {
            using (Process p = Process.Start(psi))
            {
                if (p == null)
                {
                    WriteHeader("NoHope: no se pudo iniciar vodka.exe");
                    if (powerGuard != null) powerGuard.Dispose();
                    CloseLog();
                    return 1;
                }
                if (options["boost_prioridad"] == "1")
                {
                    try { p.PriorityClass = ProcessPriorityClass.AboveNormal; WriteHeader("NoHope: prioridad de vodka.exe subida a AboveNormal."); }
                    catch { }
                }
                if (detached)
                {
                    WriteHeader("NoHope: vodka.exe lanzado en segundo plano (PID " + p.Id + "); cerrando cargador.");
                    CloseLog();
                    return 0;
                }
                p.OutputDataReceived += (s, e) => { if (e.Data != null) WriteLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) WriteLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                code = p.ExitCode;
            }
        }
        finally
        {
            if (powerGuard != null) powerGuard.Dispose();
        }
        WriteHeader("NoHope: vodka.exe terminó con código " + code);
        CloseLog();
        return code;
    }

    // Sin cargador que lea su salida, el juego la escribe directamente en este archivo.
    // No con LARP_LOG_FILE: el motor no la admite dentro de una copia del código (NoHope\runtime).
    static FileStream gameOutput;   // abierto hasta salir: el juego hereda su identificador al arrancar

    static void SendOutputTo(string path, string previous, ProcessStartInfo psi)
    {
        try { if (File.Exists(path)) File.Copy(path, previous, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        try
        {
            gameOutput = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete | FileShare.Inheritable);
            bool okOut = SetStdHandle(-11, gameOutput.SafeFileHandle);
            bool okErr = SetStdHandle(-12, gameOutput.SafeFileHandle);
            if (!okOut || !okErr)
                WriteHeader("NoHope: aviso: SetStdHandle no pudo redirigir toda la salida a " + path);
            // .NET solo le pasa las dos salidas de este proceso si se redirige alguna de las tres.
            psi.RedirectStandardInput = true;
            WriteHeader("NoHope: la salida del juego va a " + path);
        }
        catch (IOException e) { WriteHeader("NoHope: el juego se queda sin registro: " + e.Message); }
        catch (UnauthorizedAccessException e) { WriteHeader("NoHope: el juego se queda sin registro: " + e.Message); }
    }

    static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, string.IsNullOrEmpty(value) ? null : value);
        WriteHeader("NoHope: " + name + (string.IsNullOrEmpty(value) ? " quitada" : "=" + value));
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

    // La carpeta de datos: ajustes.txt > launcher-config.json (NoHope) > data\ junto al loader.
    public static string DataDir()
    {
        string dir = new AjustesTxt().Get("LARP_DATA_DIR");
        if (dir != "") return dir;
        string cfg = NoHopePaths.DataDir();
        return !string.IsNullOrEmpty(cfg) ? cfg : Path.Combine(Here, "data");
    }

    // La carpeta de caché de shaders: ajustes.txt > launcher-config.json (NoHope) > cache\ junto al loader.
    public static string CacheDir()
    {
        string dir = new AjustesTxt().Get("LARP_CACHE_DIR");
        if (dir != "") return dir;
        string cfg = NoHopePaths.CacheDir();
        return !string.IsNullOrEmpty(cfg) ? cfg : Path.Combine(Here, "cache");
    }

    public static string SettingsPath() { return Path.Combine(DataDir(), @"7952987A\settings.ini"); }

    public static string ReadGameDir()
    {
        string file = Path.Combine(Here, "ruta-juego.txt");
        if (File.Exists(file))
        {
            byte[] bytes = File.ReadAllBytes(file);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { text = Oem.GetString(bytes); }
            foreach (string line in text.Split('\n'))
            {
                string dir = line.Trim().Trim('"');   // con comillas, si viene de «Copiar como ruta»
                if (dir.Length > 0) return dir.TrimEnd('\\');
            }
        }
        return NoHopePaths.GameDir();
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

    static void WriteHeader(string text)
    {
        lock (logLock)
        {
            if (log == null) return;
            try { log.WriteLine(text); log.Flush(); } catch { }
        }
    }

    static void WriteLine(string text)
    {
        lock (logLock)
        {
            if (log == null) return;
            if (activeLogMode == "minimo" && text.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) < 0
                && text.IndexOf("WARN", StringComparison.OrdinalIgnoreCase) < 0
                && text.IndexOf("panic", StringComparison.OrdinalIgnoreCase) < 0)
                return;
            try
            {
                log.WriteLine(text);
                if (activeLogMode != "completo" && (DateTime.UtcNow - lastFlush).TotalSeconds >= 2.0)
                {
                    log.Flush();
                    lastFlush = DateTime.UtcNow;
                }
            }
            catch { }
        }
    }

    static void CloseLog()
    {
        lock (logLock)
        {
            if (log == null) return;
            try { log.Flush(); log.Dispose(); } catch { }
            log = null;
        }
    }

    static void Fail(string message)
    {
        WriteHeader("NoHope: " + message);
        MessageBox.Show(message, "NoHope v" + AppVersion, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    // Escritura atómica real con File.Replace (nunca borra el destino si falla el reemplazo).
    public static void AtomicWriteBytes(string target, byte[] bytes, bool backup)
    {
        string tmp = target + ".tmp";
        string bak = target + ".bak";
        File.WriteAllBytes(tmp, bytes);
        if (File.Exists(target))
        {
            if (backup && File.Exists(bak))
            {
                try { File.SetAttributes(bak, FileAttributes.Normal); } catch { }
            }
            File.Replace(tmp, target, backup ? bak : null, true);
            if (backup && File.Exists(bak))
            {
                try { File.SetAttributes(bak, FileAttributes.Normal); } catch { }
            }
        }
        else
        {
            File.Move(tmp, target);
        }
    }
}

// Lee (solo lectura) gameDir, dataDir y cacheDir dentro del bloque "paths" de
// launcher-config.json junto al cargador para compartir partidas y caché de NoHope.
static class NoHopePaths
{
    static string UnescapeJson(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                char next = raw[++i];
                if (next == 'u' && i + 4 < raw.Length)
                {
                    int code;
                    if (int.TryParse(raw.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                    {
                        sb.Append((char)code);
                        i += 4;
                        continue;
                    }
                }
                if (next == 'n') sb.Append('\n');
                else if (next == 'r') sb.Append('\r');
                else if (next == 't') sb.Append('\t');
                else sb.Append(next);
            }
            else sb.Append(raw[i]);
        }
        return sb.ToString();
    }

    static string ReadField(string key)
    {
        string cfg = Path.Combine(Program.Here, "launcher-config.json");
        if (!File.Exists(cfg)) return null;
        try
        {
            string json = File.ReadAllText(cfg, Encoding.UTF8);
            Match block = Regex.Match(json, "\"paths\"\\s*:\\s*\\{([^}]*)\\}");
            if (!block.Success) return null;
            Match m = Regex.Match(block.Groups[1].Value, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            string raw = UnescapeJson(m.Groups[1].Value).Trim().TrimEnd('\\');
            return raw.Length > 0 ? raw : null;
        }
        catch { return null; }
    }

    public static string GameDir() { return ReadField("gameDir"); }
    public static string DataDir() { return ReadField("dataDir"); }
    public static string CacheDir() { return ReadField("cacheDir"); }
}

// Herramientas de Windows de NoHope (100 % offline): Plan de energía Alto Rendimiento.
static class SystemTools
{
    public sealed class PowerPlanGuard : IDisposable
    {
        const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

        // El plan al que volver, en disco mientras se juega: si el cargador o el PC se
        // apagan antes, se devuelve al abrirlo de nuevo. vodka-launcher.exe usa el mismo archivo.
        static string Note { get { return Path.Combine(Program.Here, "power-plan-to-restore.txt"); } }

        static string RunPowerCfg(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("powercfg.exe", args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return null;
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(3000);
                    return p.HasExited && p.ExitCode == 0 ? output : null;
                }
            }
            catch { return null; }
        }

        static string ExtractGuid(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            Match m = Regex.Match(text, @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b");
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        // null si no se pudo leer, anotar o cambiar el plan: se queda como estaba.
        public static PowerPlanGuard Activate()
        {
            string previous = ExtractGuid(RunPowerCfg("/getactivescheme"));
            if (previous == null) return null;
            if (previous == HighPerfGuid) return new PowerPlanGuard();
            try { File.WriteAllText(Note, previous); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            if (RunPowerCfg("/setactive " + HighPerfGuid) != null) return new PowerPlanGuard();
            Forget();
            return null;
        }

        // Devuelve el plan anotado, si lo hay y no se ha elegido otro desde entonces.
        public static void Restore()
        {
            string previous;
            try
            {
                if (!File.Exists(Note)) return;
                previous = ExtractGuid(File.ReadAllText(Note));
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            string now = ExtractGuid(RunPowerCfg("/getactivescheme"));
            if (previous == null || now != null && now != HighPerfGuid || RunPowerCfg("/setactive " + previous) != null) Forget();
        }

        static void Forget()
        {
            try { File.Delete(Note); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose() { Restore(); }
    }
}

// loader.ini: lo propio del loader, clave=valor (UTF-8 sin BOM).
static class LoaderIni
{
    static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    static string IniPath { get { return Path.Combine(Program.Here, "loader.ini"); } }

    // Clave, valor de fábrica y valores admitidos.
    static readonly string[,] Table =
    {
        { "consola", "series-s", "^series-[xs]$" },
        { "saltar_intro", "1", "^[01]$" },
        { "usar_mfg", "1", "^[01]$" },
        { "stream_budget", "", "^([1-9][0-9]*)?$" },
        { "card_budget", "", "^([1-9][0-9]*)?$" },
        { "abrir_panel_al_iniciar", "1", "^[01]$" },
        { "cerrar_al_lanzar", "0", "^[01]$" },
        { "boost_prioridad", "0", "^[01]$" },
        { "plan_alto_rendimiento", "0", "^[01]$" },
        { "audio_estable", "0", "^[01]$" },
        { "rain_fix", "1", "^[01]$" },
        { "ultimate_edition", "0", "^[01]$" },
        { "vice_city_pack", "0", "^[01]$" },
        { "tema_overlay", "nohope-rojo", "^(nohope-rojo|leonida|auto)$" },
        { "tema_panel", "gta-vi", "^(gta-vi|leonida|nohope-rojo)$" },
        { "modo_log", "buffer", "^(buffer|completo|minimo)$" },
        { "perfil_activo", "Predeterminado", @"^[^\x00-\x1F\\/:*?""<>|]{1,40}$" },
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
        foreach (string raw in File.ReadAllLines(IniPath, Encoding.UTF8))
        {
            string line = raw.TrimStart('\uFEFF');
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
        var text = new StringBuilder("# NoHope Main Loader: ajustes propios. Las variables LARP_* van en ajustes.txt.\r\n");
        for (int i = 0; i < Table.GetLength(0); i++)
        {
            string key = Table[i, 0];
            string val = values.ContainsKey(key) ? values[key] : Table[i, 1];
            text.Append(key + "=" + val + "\r\n");
        }
        Program.AtomicWriteBytes(IniPath, Utf8NoBom.GetBytes(text.ToString()), false);
    }
}

// Perfiles nombrados de NoHope (perfiles\<nombre>.profile): guardan consola,
// tuning LARP_* y ajustes gráficos portables, manteniendo intactas las rutas y
// preferencias locales del PC. Crear un perfil nuevo siempre parte desde fábrica.
static class ProfileStore
{
    public const string DefaultName = "Predeterminado";
    static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    static readonly string[] Reserved =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static readonly HashSet<string> LocalKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ruta-juego.txt", "LARP_DATA_DIR", "LARP_CACHE_DIR", "LARP_MODS_DIR",
        "abrir_panel_al_iniciar", "cerrar_al_lanzar", "boost_prioridad", "plan_alto_rendimiento",
        "audio_estable", "ultimate_edition", "vice_city_pack",
        "tema_overlay", "tema_panel", "modo_log", "perfil_activo",
    };

    public static string Dir { get { return Path.Combine(Program.Here, "perfiles"); } }

    public static string ValidateName(string raw)
    {
        string name = (raw ?? "").Trim();
        if (name.Length == 0 || name.Length > 40) return "El nombre del perfil debe tener entre 1 y 40 caracteres.";
        if (name.Equals(DefaultName, StringComparison.OrdinalIgnoreCase) || name.Equals("Default", StringComparison.OrdinalIgnoreCase))
            return "«" + name + "» está reservado.";
        if (name.Any(c => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format))
            return "El nombre no puede contener caracteres de control ni invisibles.";
        if (name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '\r', '\n' }) >= 0)
            return "El nombre no puede contener caracteres inválidos de archivo (\\ / : * ? \" < > |).";
        if (name.EndsWith(".") || name.All(c => c == '.'))
            return "El nombre no puede terminar en punto.";
        string upper = name.ToUpperInvariant();
        if (Reserved.Contains(upper) || Reserved.Any(r => upper.StartsWith(r + ".")))
            return "Ese nombre está reservado por Windows.";
        return null;
    }

    static string FilePath(string name) { return Path.Combine(Dir, name + ".profile"); }

    public static List<string> ListNames()
    {
        var names = new List<string> { DefaultName };
        if (!Directory.Exists(Dir)) return names;
        var extra = new List<string>();
        foreach (string file in Directory.GetFiles(Dir, "*.profile"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!string.IsNullOrEmpty(name) && !name.Equals(DefaultName, StringComparison.OrdinalIgnoreCase))
                extra.Add(name);
        }
        extra.Sort(StringComparer.CurrentCultureIgnoreCase);
        names.AddRange(extra);
        return names;
    }

    public static bool Exists(string name)
    {
        if (string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase)) return true;
        return ListNames().Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
    }

    public static void Save(string name, IEnumerable<Field> fields)
    {
        if (string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(Dir);
        var sb = new StringBuilder("# Perfil NoHope: " + name + "\r\n");
        foreach (Field f in fields)
        {
            if (LocalKeys.Contains(f.Key) || f.Store == "ruta") continue;
            string v = f.Get();
            if (f.Default != null && v == f.Default) continue;
            sb.Append(f.Store + "|" + f.Key + "=" + v + "\r\n");
        }
        Program.AtomicWriteBytes(FilePath(name), Utf8NoBom.GetBytes(sb.ToString()), false);
    }

    public static Dictionary<string, string> Load(string name)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase)) return map;
        string path = FilePath(name);
        if (!File.Exists(path)) return map;
        foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            string line = raw.TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string left = line.Substring(0, eq).Trim();
            string val = line.Substring(eq + 1).Trim();
            int bar = left.IndexOf('|');
            string key = bar >= 0 ? left.Substring(bar + 1) : left;
            if (!LocalKeys.Contains(key)) map[bar >= 0 ? left : key] = val;
        }
        return map;
    }

    public static bool TryGet(Dictionary<string, string> map, Field f, out string value)
    {
        if (map.TryGetValue(f.Store + "|" + f.Key, out value)) return true;
        return map.TryGetValue(f.Key, out value);
    }

    // Si el perfil guardado ya tiene estos valores.
    public static bool Holds(string name, IEnumerable<Field> fields)
    {
        Dictionary<string, string> map = Load(name);
        string v;
        return fields.All(f => LocalKeys.Contains(f.Key) || f.Store == "ruta" || f.Get() == (TryGet(map, f, out v) ? v : f.Default));
    }

    public static void Rename(string oldName, string newName)
    {
        string src = FilePath(oldName), dst = FilePath(newName);
        if (!File.Exists(src)) return;
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
        {
            string tmp = src + ".renametmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            File.Move(src, tmp);
            File.Move(tmp, dst);
        }
        else
        {
            File.Move(src, dst);
        }
    }

    public static void Delete(string name)
    {
        string path = FilePath(name);
        if (File.Exists(path)) File.Delete(path);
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
        Program.AtomicWriteBytes(FilePath, Bytes.GetBytes(string.Concat(Lines)), backup);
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

// Una opción de settings.ini con lo que dicen sus dos comentarios (o el catálogo oficial):
//   ; Nombre. Descripción
//   ; Values: default, off, on. Takes effect at once. LARP_X wins over it.
class IniOption
{
    public string Section, Group = "", Key, Label, Help, Effect, WinsVar, Value;
    public List<string> Values = new List<string>();
    public int Line = -1;        // su línea "clave = valor" (-1 si aún no está escrita en settings.ini)
}

class SettingsIni : TextFile
{
    public readonly List<IniOption> Options = new List<IniOption>();

    class CatalogDef
    {
        public string Group, Key, Label, Help, Effect, WinsVar;
        public string[] Values;
    }

    static CatalogDef Pic(string group, string key, string label, string help, string effect, string winsVar, params string[] values)
    {
        return new CatalogDef { Group = group, Key = key, Label = label, Help = help, Effect = effect, WinsVar = winsVar, Values = values };
    }

    static string[] Range(int from, int to, int step = 1)
    {
        var list = new List<string> { "default" };
        for (int n = from; n <= to; n += step) list.Add(n.ToString());
        return list.ToArray();
    }

    static readonly string[] SwitchVals = { "default", "off", "on" };
    static readonly string[] DrawScaleVals = { "default", "20%", "30%", "40%", "50%", "60%", "70%", "80%", "90%", "100%", "125%", "150%" };
    static readonly string[] DensityVals = { "default", "0%", "10%", "25%", "40%", "50%", "65%", "75%", "85%", "100%", "125%", "150%" };
    static readonly string[] HdrPeakVals = { "default", "400", "500", "600", "700", "800", "900", "1000", "1100", "1200", "1300", "1400", "1500", "1600", "1700", "1800", "1900", "2000", "2500", "3000", "4000" };
    static readonly string[] HdrPaperVals = { "default", "80", "100", "120", "150", "180", "203", "250", "300", "400", "500" };
    static readonly string[] PanelKeyVals = { "default", "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f11", "f12", "insert", "home", "end", "pageup", "pagedown", "pause", "scrolllock", "printscreen", "off" };
    static readonly string[] StickScaleVals = { "default", "25%", "50%", "60%", "70%", "80%", "90%", "100%", "110%", "120%", "130%", "140%", "150%", "175%", "200%" };
    static readonly string[] StickCurveVals = { "default", "linear", "quadratic" };

    // Catálogo completo de [picture] de crates/larp-game/src/settings.rs (igual que vodka-launcher.exe),
    // para que Gráficos muestre siempre todas las opciones incluso con un settings.ini mínimo.
    static readonly CatalogDef[] PictureCatalog =
    {
        // Calidad de imagen
        Pic("Calidad de imagen", "upscaler", "Reescalador (Upscaler)", "Default (TAAU) usa el reescalador del juego. Elige DLSS, FSR o XeSS para controlar la escala de renderizado.", "al momento (rehace los gráficos)", "LARP_UPSCALER", "default", "off", "dlss", "fsr", "xess"),
        Pic("Calidad de imagen", "upscaler_mode", "Modo de reescalado", "Series S usa Calidad por defecto (720p→1080p) y Series X usa Rendimiento. Native aplica DLAA.", "al momento (rehace los gráficos)", "LARP_UPSCALER_SCALE", "default", "native", "ultra quality", "quality", "balanced", "performance", "ultra performance"),
        Pic("Calidad de imagen", "upscaler_sharpener", "Filtro de nitidez", "RCAS (por defecto) o NIS con DLSS y FSR; CAS requiere DLSS.", "al momento", "LARP_SHARPENER", "default", "rcas", "cas", "nis"),
        Pic("Calidad de imagen", "upscaler_sharpening", "Intensidad de nitidez", "Fuerza del filtro de nitidez sobre la imagen reescalada (off a 1.0; por defecto 0.2).", "al momento", "LARP_SHARPENING", "default", "off", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7", "0.8", "0.9", "1"),
        Pic("Calidad de imagen", "ray_reconstruction", "Ray Reconstruction (DLSS RR)", "Usa DLSS para reconstruir reflejos y sombras con trazado de rayos (necesita dlss\\nvngx_dlssd.dll).", "al momento", "LARP_RR", SwitchVals),
        Pic("Calidad de imagen", "raw_reflections", "Reflejos sin filtrar (Raw Reflections)", "Reflejos más nítidos limpiados por Ray Reconstruction. Cuesta tiempo de GPU; requiere DLSS + RR al iniciar.", "al reiniciar el juego", "LARP_RR_RAW", SwitchVals),

        // Generación de fotogramas
        Pic("Generación de fotogramas", "frame_generation", "Generación de fotogramas", "Cuadros generados entre fotogramas reales (2x a 4x; FSR es 2x; XeSS 2x en NVIDIA/AMD). Requiere DLSS, FSR o XeSS.", "al momento", "LARP_FRAME_GENERATION", "default", "off", "2x", "3x", "4x"),
        Pic("Generación de fotogramas", "frame_generator", "Generador de fotogramas", "Motor de generación: NVIDIA DLSS (RTX 40/50 o MFG-Unlocker), AMD FSR o Intel XeSS.", "al momento", "LARP_FRAME_GENERATOR", "default", "dlss", "fsr", "xess"),

        // Latencia de entrada
        Pic("Latencia de entrada", "reflex", "NVIDIA Reflex", "Reduce la latencia de entrada sincronizando CPU y GPU. Boost mantiene la GPU en frecuencias altas.", "al momento", "LARP_REFLEX", "default", "off", "on", "boost"),
        Pic("Latencia de entrada", "frame_warp", "Reflex 2 Frame Warp", "Experimental: reproyecta la cámara 3D a tu apuntado (RTX + nvngx_latewarp.dll + upscaler).", "al momento", null, SwitchVals),
        Pic("Latencia de entrada", "frame_warp_reach", "Alcance de Frame Warp (grados)", "Máximo giro que aplica Frame Warp por cuadro (1.9 es el núcleo más limpio de NGX).", "al momento", "LARP_FRAME_WARP_MAX_DEG", "default", "1.0", "1.5", "1.9", "2.5", "3.0", "4.0"),

        // Detalle y densidad
        Pic("Detalle y densidad", "texture_detail", "Detalle de texturas", "Baja 1 o 2 niveles de resolución de texturas en streaming para ahorrar VRAM si tu gráfica se llena.", "al momento", "LARP_TEXTURE_DETAIL", "default", "full", "1 level down", "2 levels down"),
        Pic("Detalle y densidad", "texture_sharpness", "Nitidez de texturas", "Sharp conserva el sesgo fino al reescalar; Soft suaviza rejillas/telas con parpadeo; Off lo desactiva.", "al reiniciar el juego", "LARP_SECONDARY_MIP_BIAS", "default", "sharp", "soft", "off"),
        Pic("Detalle y densidad", "anisotropic_filtering", "Filtrado anisotrópico 16x", "Mantiene carreteras, suelos y paredes nítidos en ángulo bajo (activado por defecto).", "al reiniciar el juego", "LARP_ANISO_16", SwitchVals),
        Pic("Detalle y densidad", "full_reflections", "Reflejos a detalle completo", "Traza reflejos ray-traced en malla completa como en Ultra. Tiene coste de GPU.", "al reiniciar el juego", "LARP_FULL_REFLECTIONS", SwitchVals),
        Pic("Detalle y densidad", "draw_scale", "Escala de distancia de dibujado", "Escala la distancia de LODs y vegetación para bajar llamadas de CPU en vivo.", "al momento", "LARP_DRAW_SCALE", DrawScaleVals),
        Pic("Detalle y densidad", "crowd_density", "Densidad de peatones", "Multiplica la densidad de peatones en vivo (0 % a 150 %) para ajustar carga de CPU.", "al momento", "LARP_CROWD_DENSITY", DensityVals),
        Pic("Detalle y densidad", "traffic_density", "Densidad de tráfico", "Multiplica la densidad de vehículos en vivo (0 % a 150 %) para ajustar carga de CPU.", "al momento", "LARP_TRAFFIC_DENSITY", DensityVals),

        // Efectos visuales
        Pic("Efectos visuales", "motion_blur", "Desenfoque de movimiento (Motion Blur)", "Desenfoque de movimiento del motor del juego.", "al momento (rehace los gráficos)", null, SwitchVals),
        Pic("Efectos visuales", "motion_blur_limit", "Límite de Motion Blur", "Longitud máxima del desenfoque de movimiento (por defecto 16).", "al momento", null, "default", "4", "8", "12", "16", "24", "32"),
        Pic("Efectos visuales", "motion_blur_scale", "Intensidad de Motion Blur", "Factor de fuerza del desenfoque de movimiento (por defecto 1).", "al momento", null, "default", "0.25", "0.5", "0.75", "1", "1.5", "2"),
        Pic("Efectos visuales", "depth_of_field", "Profundidad de campo (DoF)", "Off quita el desenfoque de profundidad de campo y deja toda la imagen enfocada.", "al reiniciar el juego", "LARP_DEPTH_OF_FIELD", SwitchVals),
        Pic("Efectos visuales", "color_filter", "Filtro de color (reducción amarillo)", "Reduce el tinte amarillento de la imagen en vivo (0 % sin cambios; 100 % corrección máxima).", "al momento", "LARP_COLOR_FILTER", "default", "0%", "25%", "50%", "75%", "100%"),
        Pic("Efectos visuales", "vignette", "Viñeta", "Off quita el oscurecimiento de las esquinas de la pantalla.", "al reiniciar el juego", "LARP_VIGNETTE", SwitchVals),
        Pic("Efectos visuales", "aim_vignette", "Viñeta al apuntar y alta velocidad", "Off quita la viñeta oscura al apuntar o conducir rápido (build 1.0.2.1).", "al reiniciar el juego", "LARP_AIM_VIGNETTE", SwitchVals),
        Pic("Efectos visuales", "dark_edges", "Bordes oscuros de pantalla", "Experimental: Off evita oscurecer los bordes superior, inferior y laterales.", "al reiniciar el juego", "LARP_DARK_EDGES", SwitchVals),
        Pic("Efectos visuales", "heat_haze", "Distorsión de calor (Heat Haze)", "Off elimina la distorsión de aire caliente conservando cielo y atmósfera.", "al reiniciar el juego", "LARP_HEAT_HAZE", SwitchVals),

        // Pantalla, FPS y HDR
        Pic("Pantalla, FPS y HDR", "display_mode", "Modo de ventana", "Borderless llena el monitor con Direct Flip y Alt+Tab instantáneo; Windowed abre ventana normal.", "al momento", "LARP_DISPLAY_MODE", "default", "borderless", "windowed"),
        Pic("Pantalla, FPS y HDR", "frame_rate", "Límite de FPS", "FPS objetivo del motor del juego (en consola es 30; sube a 60 o 120 para jugar fluido).", "al momento", "LARP_FRAME_RATE", "default", "20", "30", "40", "60", "120"),
        Pic("Pantalla, FPS y HDR", "frame_pacing", "Ritmo de fotogramas suave (Frame Pacing)", "Mantiene los fotogramas espaciados de forma uniforme por debajo del tope. Puede añadir algo de latencia.", "al momento", "LARP_FRAME_PACING", SwitchVals),
        Pic("Pantalla, FPS y HDR", "gamma", "Gamma", "Curva gamma de la imagen (por defecto 15 = 2.4).", "al momento", null, Range(0, 30)),
        Pic("Pantalla, FPS y HDR", "hdr", "HDR10", "Salida HDR10 (BT.2020 PQ). Requiere HDR activo en Windows.", "al reiniciar el juego", "LARP_HDR", SwitchVals),
        Pic("Pantalla, FPS y HDR", "hdr_peak_brightness", "Brillo pico HDR (nits)", "Brillo máximo de reflejos en HDR (por defecto 1000).", "al momento", null, HdrPeakVals),
        Pic("Pantalla, FPS y HDR", "hdr_paper_white", "Brillo del HUD en HDR (nits)", "Brillo de menús y HUD en HDR (por defecto 150).", "al momento", "LARP_HDR_PAPER_WHITE", HdrPaperVals),
        Pic("Pantalla, FPS y HDR", "hdr_black_level", "Nivel de negros HDR", "Profundidad de sombras en HDR (0–100; por defecto 50).", "al momento", null, Range(0, 100, 5)),
        Pic("Pantalla, FPS y HDR", "hdr_brightness", "Brillo general HDR", "Brillo global en HDR sin pasar del pico (0–100; por defecto 50).", "al momento", null, Range(0, 100, 5)),
        Pic("Pantalla, FPS y HDR", "scaling_mode", "Escala interna del juego (sin DLSS/FSR)", "Escala de renderizado propia del juego cuando no usas DLSS ni FSR.", "al momento (rehace los gráficos)", null, "default", "1/1", "1/2", "2/3", "3/4", "4/5", "5/6", "7/8", "9/10", "11/12", "14/15", "29/30"),
        Pic("Pantalla, FPS y HDR", "taa", "Antialiasing temporal (TAA)", "TAA propio del motor: 0 apagado, 1 por defecto, 2 alto.", "al momento (rehace los gráficos)", null, "default", "0", "1", "2"),
        Pic("Pantalla, FPS y HDR", "sync_interval", "Intervalo de sincronización", "Refrescos por fotograma cuando el límite de FPS es 0.", "al momento (rehace los gráficos)", null, "default", "1", "2", "3", "4"),

        // Overlay y cámara
        Pic("Overlay y cámara", "perf_overlay", "Overlay de rendimiento (F9)", "Muestra FPS simples o estadísticas completas de CPU, GPU y VRAM en pantalla.", "al momento", "LARP_PERF_OVERLAY", "default", "off", "simple", "full"),
        Pic("Overlay y cámara", "panel_scale", "Tamaño del overlay F9", "Escala visual del panel de rendimiento en pantalla.", "al momento", "LARP_PANEL_SCALE", "default", "75%", "100%", "125%", "150%", "200%"),
        Pic("Overlay y cámara", "panel_key", "Tecla del overlay F9", "Tecla para alternar el overlay entre Off, Simple y Full.", "al momento", "LARP_PANEL_KEY", PanelKeyVals),
        Pic("Overlay y cámara", "perf_alerts", "Alertas de rendimiento", "Auto avisa si falta VRAM/CPU o compila shaders; Always muestra siempre el limitador arriba.", "al momento", null, "default", "auto", "always", "off"),
        Pic("Overlay y cámara", "menu_key", "Tecla del menú de ajustes (F10)", "Tecla para abrir el menú interno del juego.", "al momento", null, "default", "f1", "f2", "f3", "f4", "f10"),
        Pic("Overlay y cámara", "first_person", "Cámara en primera persona", "Activa la vista en primera persona a pie y conduciendo (build 1.0.2.1).", "al momento", "LARP_FIRST_PERSON", SwitchVals),
        Pic("Overlay y cámara", "first_person_fov", "Campo de visión (FOV) 1ª persona", "Campo de visión horizontal base a 16:9 (70–120).", "al momento", null, Range(70, 120)),
        Pic("Overlay y cámara", "first_person_key", "Tecla de primera persona (F7)", "Elige Off si quieres dejar libre F7.", "al momento", null, "default", "f7", "off"),
        Pic("Overlay y cámara", "rain_fix", "Anulación Rain Fix en vivo (F10)", "Default sigue al lanzador; On/Off lo fuerza al momento en modo libre.", "al momento", null, SwitchVals),

        // Mando (sticks)
        Pic("Mando (sticks)", "left_stick_sensitivity", "Sensibilidad del stick izquierdo", "Escala de sensibilidad del stick izquierdo (25 % a 200 %; por defecto 100 %).", "al momento", null, StickScaleVals),
        Pic("Mando (sticks)", "left_stick_curve", "Curva del stick izquierdo", "Linear responde directo; Quadratic suaviza movimientos pequeños del stick izquierdo.", "al momento", null, StickCurveVals),
        Pic("Mando (sticks)", "right_stick_sensitivity", "Sensibilidad del stick derecho", "Escala de sensibilidad de cámara del stick derecho (25 % a 200 %; por defecto 100 %).", "al momento", null, StickScaleVals),
        Pic("Mando (sticks)", "right_stick_curve", "Curva del stick derecho", "Linear responde directo; Quadratic da más precisión fina al apuntar con el stick derecho.", "al momento", null, StickCurveVals),

        // Experimental (DLSS 5 Neural Rendering)
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering", "Neural Rendering (DLSS 5)", "Experimental (apagado por defecto). Requiere Windows nativo + upscaler y runtime openNR/NGX.", "al momento", null, SwitchVals),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_scale", "Resolución Neural Rendering", "Escala interna del modelo DLSS 5 sin cambiar la resolución de pantalla.", "al momento", null, "default", "100%", "75%", "50%", "25%"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_passes", "Pasadas Neural Rendering", "Pasadas apiladas por fotograma (tarjetas de 8 GB se mantienen en 1x).", "al momento", null, "default", "1x", "2x", "3x"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_style", "Estilo Neural Rendering", "Natural mantiene la exposición original; Standard y Cinematic aumentan contraste.", "al momento", null, "default", "natural", "standard", "cinematic"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_strength", "Intensidad Neural Rendering", "Mezcla entre la imagen neural y la iluminación original del juego.", "al momento", null, "default", "100%", "80%", "60%", "40%", "20%"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_detail", "Detalle Neural Rendering", "Micro-contraste y detalle superficial añadido por DLSS 5.", "al momento", null, "default", "100%", "75%", "50%", "25%", "0%"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_local_tone", "Tono local Neural Rendering", "Contraste local y mapeo tonal aplicado en vivo (por defecto 0 %).", "al momento", null, "default", "0%", "25%", "50%", "75%", "100%"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_skin_detail", "Detalle de piel Neural Rendering", "Fuerza de detalle sobre piel de personajes (Auto sigue al modelo).", "al momento", null, "default", "auto", "0%", "25%", "50%", "75%", "100%"),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_auto_mask", "Máscara automática Neural Rendering", "Enmascara personajes y primer plano automáticamente (activado por defecto).", "al momento", null, SwitchVals),
        Pic("Experimental (DLSS 5 Neural Rendering)", "neural_rendering_preset", "Preset de modelo Neural Rendering", "Auto deja elegir al driver; A es el modelo principal y B el más ligero.", "al momento", null, "default", "auto", "A", "B"),
    };

    public SettingsIni(string path) : base(path)
    {
        var parsed = new List<IniOption>();
        string section = "";
        for (int i = 0; i < Lines.Count; i++)
        {
            string text = Show(Lines[i]).Trim();
            if (text.StartsWith("[")) { section = text.Trim('[', ']'); continue; }
            if (text.Length == 0 || text[0] == ';' || text[0] == '#' || text.IndexOf('=') <= 0) continue;
            string key = text.Substring(0, text.IndexOf('=')).Trim();
            IniOption option = parsed.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (option == null)
            {
                option = Describe(i);
                option.Section = section;
                option.Key = key;
                if (option.Label == "") option.Label = key;
                parsed.Add(option);
            }
            option.Line = i;
            option.Value = text.Substring(text.IndexOf('=') + 1).Split(';', '#')[0].Trim();
        }

        // Primero añadimos el catálogo completo de [picture] en orden limpio y agrupado,
        // enlazando cualquier valor ya guardado en settings.ini.
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CatalogDef def in PictureCatalog)
        {
            IniOption existing = parsed.FirstOrDefault(o => o.Key.Equals(def.Key, StringComparison.OrdinalIgnoreCase));
            var opt = new IniOption
            {
                Section = "picture",
                Group = def.Group,
                Key = def.Key,
                Label = def.Label,
                Help = def.Help,
                Effect = def.Effect,
                WinsVar = def.WinsVar,
                Value = existing != null ? existing.Value : "default",
                Line = existing != null ? existing.Line : -1,
            };
            opt.Values.AddRange(def.Values);
            if (existing != null)
            {
                foreach (string v in existing.Values) if (!opt.Values.Contains(v)) opt.Values.Add(v);
                if (!opt.Values.Contains(opt.Value)) opt.Values.Add(opt.Value);
            }
            Options.Add(opt);
            usedKeys.Add(def.Key);
        }

        // Luego conservamos cualquier otra opción presente en settings.ini ([picture] extra, [controller], [untested], etc.).
        foreach (IniOption extra in parsed)
            if (!usedKeys.Contains(extra.Key)) Options.Add(extra);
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
        IniOption option = Options.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        return option == null ? "" : option.Value;
    }

    public bool Has(string key) { return Options.Any(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase)); }

    // Cambia solo el valor de "clave = valor", con sus espacios y su comentario.
    public void Set(string key, string value)
    {
        IniOption option = Options.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (option == null || option.Line < 0)
        {
            if (value == "default") return;
            Add(key, value, option == null ? null : option.Section);
            return;
        }
        string line = Body(Lines[option.Line]);
        int eq = line.IndexOf('=');
        string after = line.Substring(eq + 1);
        int start = after.Length - after.TrimStart().Length;
        int end = after.IndexOfAny(new[] { ';', '#' });
        if (end < start) end = after.Length;
        int length = after.Substring(start, end - start).TrimEnd().Length;
        Lines[option.Line] = line.Substring(0, eq + 1) + after.Substring(0, start) + Raw(value)
            + after.Substring(start + length) + Ending(Lines[option.Line]);
        option.Value = value;
    }

    // Una clave que el archivo no tiene: al final de su sección, como la añade el menú F10.
    void Add(string key, string value, string knownSection)
    {
        string nl = Newline;
        string section = !string.IsNullOrEmpty(knownSection) ? knownSection : Preset.Section(key);
        if (Lines.Count > 0 && Ending(Lines[Lines.Count - 1]) == "") Lines[Lines.Count - 1] += nl;
        int header = Lines.FindIndex(l => Body(l).Trim().Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase));
        if (header < 0)
        {
            if (Lines.Count > 0) Lines.Add(nl);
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
        IniOption existing = Options.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { existing.Line = at + 1; existing.Value = value; }
        else Options.Add(new IniOption { Section = section, Key = key, Value = value, Line = at + 1 });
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

// Lo que pone cada preset de 1 clic en un PC con esos hilos, esa RAM y esa VRAM (en GB,
// 0 si no se saben). Lo demás de PanelForm.NoHopeTuningKeys queda de fábrica.
// La misma tabla que launcher/src/perf-presets.ts, que no tiene LARP_CARD_HEAP_MB.
static class NoHopePreset
{
    public static Dictionary<string, string> Tuning(string id, int threads, double ramGb, double vramGb)
    {
        var values = new Dictionary<string, string>();
        if (id == "vram-save")
        {
            values["LARP_CARD_HEAP_MB"] = "32";
            values["LARP_RESIDENCY_IDLE_LOW"] = "1";
            values["LARP_RR_MENU_PLAIN"] = "1";
        }
        if (id != "vram-12gb-opt" && id != "cpu-disk-opt" && id != "fast-drive-07") return values;

        // En Auto a propósito: LARP_DSTORAGE_CACHE_GB (0 borra lo guardado: PanelForm lo pone solo
        // si la caché está en un HDD), LARP_PIPELINE_WORKERS («medium» es la mitad de los hilos sin
        // mirar la memoria, y puede ser más que Auto) y LARP_SUBRENDER_WORKERS (ya son 8 con 16 hilos).
        values["LARP_STREAM_SPEED_RULE"] = "soft";
        if (threads >= 14 && threads <= 16)
        {
            // Con más hilos estos límites se los quitarían al juego.
            values["LARP_THIN_CAP_16T"] = "1";
            values["LARP_IN_WORLD_PIPELINE_WORKERS"] = "1";
            values["LARP_DSTORAGE_TOPOLOGY_V2"] = "1";
        }
        if (ramGb >= 23) values["LARP_INFLATE_CACHE_MB"] = "2048";   // 24 GB: Windows da algo menos

        if (id == "fast-drive-07")
        {
            values["LARP_DSTORAGE_BARRIER_PRIO"] = "0";
            values["LARP_DSTORAGE_SHIELD"] = "0";
            return values;
        }
        values["LARP_QUEUE_COALESCE"] = "1";
        if (id == "cpu-disk-opt") return values;

        // Para 12 GB o más: lo comprueba quien lo pone. Los bloques de texturas, los mips, la reserva de
        // copias y slReflexSleep, en Auto: medido en VIrage, +FPS, -1.4 GB de VRAM y sin esperas de 16,7 ms.
        if (vramGb < 15) values["LARP_CARD_HEAP_MB"] = "32";
        foreach (string key in new[] { "LARP_TEXTURE_ASYNC_UPLOAD", "LARP_UPLOAD_TAILS", "LARP_SUBRENDER_WAVE_BOOST", "LARP_SUBRENDER_TARGETED_WAKE",
            "LARP_CARRIERS", "LARP_BUNDLE_RECORD_CACHE", "LARP_ASYNC_CLOSE" }) values[key] = "1";
        return values;
    }
}

// Una opción del panel que no está en settings.ini: una variable LARP_* de
// ajustes.txt, o una opción del propio loader (loader.ini). Valores y textos
// sacados del código de vodka v0.9.2.
class Opt
{
    public string Tab, Group = "", Name, Label, Help, Pattern;   // Pattern: validación del valor guardado
    public string[] Choices;                                      // "valor=texto"; valor vacío = sin poner
    public string Ini;                                            // la opción de settings.ini que la sustituye, si el archivo la tiene
    public bool IsFolder;                                         // selector de carpeta (no desplegable editable)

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

    Opt In(string group) { Group = group; return this; }
    Opt NowIn(string ini) { Ini = ini; return this; }
    Opt Folder() { IsFolder = true; return this; }

    public static readonly List<Opt> All = new List<Opt>
    {
        // ---- Rendimiento: GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual) ----
        O("Rendimiento", "LARP_CARD_HEAP_MB", "Tamaño de heap de buffers GPU (Card Heap)",
            "Tamaño de los heaps de buffers en VRAM. 32 MiB (validado en VIrage) reduce VRAM varada en GPUs de 12 GB junto a Auto en bloques de texturas y mips.",
            null, "=Auto", "32=32 MiB (recomendado 12 GB)", "64=64 MiB", "128=128 MiB").In("GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual)"),
        O("Rendimiento", "LARP_TEX_BLOCK_MB", "Tamaño de bloque de heaps de texturas (D3D12MA)",
            "Auto elige 64 MiB en 12 GB (y baja a 32 MiB si quedan < 4 GiB libres) o 128 MiB en > 12 GB útiles. Forzar 128 MiB en 12 GB desperdicia VRAM varada.",
            null, "=Auto (recomendado)", "64=64 MiB", "128=128 MiB (16 GB+ VRAM)", "256=256 MiB (24 GB+ VRAM)").In("GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual)"),
        O("Rendimiento", "LARP_KEPT_MIPS_MB", "Caché de mips de texturas en VRAM (MiB)",
            "Auto (hasta 512 MiB) ahorra ~1 GB de VRAM frente a 1536 MiB y evita spill a RAM con MFG 4x/6x, Series X o 1440p.",
            @"^[1-9]\d*$", "=Auto (512 MiB recomendado)", "512=512 MiB", "1024=1024 MiB", "1536=1536 MiB", "2048=2048 MiB (16 GB+)").In("GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual)"),
        O("Rendimiento", "LARP_COPY_ADMIT_RESERVE_MB", "Reserva de copias en VRAM vs PCIe",
            "Auto calcula la reserva dinámica según DLSS FG/RR/NR (768 MiB con MFG 4x/6x, hasta 2304 MiB apilado). Fijar cualquier valor manual anula esa reserva dinámica y puede causar spill a RAM.",
            null, "=Auto (recomendado)", "256=256 MiB (anula reserva)", "0=0 MiB (solo 16 GB+)").In("GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual)"),
        O("Rendimiento", "LARP_TEXTURE_ASYNC_UPLOAD", "Subidas asíncronas de texturas privadas",
            "0 % pérdida visual: solapa lotes de subida de texturas privadas con menos barreras COPY_SOURCE redundantes al conducir.",
            null, No, Yes).In("GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual)"),
        O("Rendimiento", "LARP_UPLOAD_TAILS", "Reutilizar espacio residual en arenas de subida",
            "0 % pérdida visual: aprovecha el espacio final libre de arenas ya creadas para subidas pequeñas y reduce asignaciones D3D12 en CPU.",
            null, No, Yes).In("GPU 12 GB+ VRAM (Fase 1 · 0 % pérdida visual)"),

        // ---- Rendimiento: Aceleración interna D3D12 (0 % pérdida visual) ----
        O("Rendimiento", "LARP_CARRIERS", "Listas D3D12 compartidas (Carriers)",
            "0 % pérdida visual: comparte listas de comandos D3D12 nativas en un mismo envío para reducir llamadas Reset/Close en CPU cada fotograma (requiere listas diferidas activas).",
            null, No, Yes).In("Aceleración interna D3D12 (0 % pérdida visual)"),
        O("Rendimiento", "LARP_BUNDLE_RECORD_CACHE", "Caché de bundles de descriptores",
            "0 % pérdida visual: cachea en RAM resoluciones repetidas de descriptores por fotograma para bajar carga de CPU en zonas densas.",
            null, No, Yes).In("Aceleración interna D3D12 (0 % pérdida visual)"),
        O("Rendimiento", "LARP_ASYNC_CLOSE", "Cierre asíncrono de listas D3D12",
            "0 % pérdida visual: mueve el cierre Close() de listas D3D12 fuera de los hilos de traducción hacia un hilo dedicado (validado en VIrage).",
            null, No, Yes).In("Aceleración interna D3D12 (0 % pérdida visual)"),
        O("Rendimiento", "LARP_PRELUDE_UPLOADS", "Subidas rápidas en cola gráfica (Prelude = 1)",
            "Experimental: activa el modo ligero «1» (solo copias < 2 MiB en cola gráfica). El modo «all» rindió −9 % en VIrage; déjalo en No salvo pruebas A/B.",
            null, No, Yes).In("Aceleración interna D3D12 (0 % pérdida visual)"),

        // ---- Rendimiento: CPU, hilos y sincronización ----
        O("Rendimiento", "LARP_DEFER_LISTS", "Listas de comandos diferidas (Defer Lists)",
            "Activado (1) por defecto: habilita traductores paralelos y Carriers. Desactivarlo (0) apaga Carriers y bajó −11 % a −14 % los FPS reales en VIrage sobre 5700X3D.",
            null, "=Por defecto (1)", "0=Desactivado (−11 a −14 % FPS)", "auto=Auto").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_THIN_CAP_16T", "Limitar traductores de listas en 16 hilos",
            "Limita los hilos traductores a 6 en CPUs de 14–16 hilos (como Ryzen 7 5700X3D) para dejar margen a los 8 hilos de grabación sin saturar la CPU.",
            null, No, Yes).In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_SUBRENDER_WORKERS", "Hilos de grabación (Subrender)",
            "Número de hilos de grabación de comandos. 8 coincide con el valor nativo del motor en 8C/16T (validado en VIrage; cualquier valor > 5 desactiva el async compute interno del título).",
            null, "=Por defecto (Auto)", "5=5", "6=6", "7=7", "8=8 (recomendado 8C/16T)").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_PIPELINE_WORKERS", "Hilos de shaders al arranque",
            "Hilos que compilan shaders al iniciar. En Auto se ajustan a la memoria del PC; Bajo, Medio y Alto son un cuarto, la mitad y tres cuartos de los hilos, que pueden ser más.",
            null, "=Auto", "low=Bajo", "medium=Medio", "high=Alto", "max=Máximo").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_IN_WORLD_PIPELINE_WORKERS", "Hilos de shaders en partida",
            "Tope de hilos compilando shaders mientras juegas (1 evita tirones al conducir).",
            @"^[1-8]$", "=Por defecto", "1=1 (menos tirones)", "2=2", "3=3", "4=4", "6=6", "8=8").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_QUEUE_COALESCE", "Agrupar envíos de cola GPU (Coalesce)",
            "Agrupa envíos consecutivos a la cola D3D12 para reducir overhead de CPU.",
            null, No, Yes).In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_SUBRENDER_WAVE_BOOST", "Impulso en oleada (Wave Boost)",
            "Mantiene prioridad +1 en los hilos de subrender durante oleadas críticas de dibujado para suavizar los mínimos (1% / 0.1% low).",
            null, No, Yes).In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_SUBRENDER_TARGETED_WAKE", "Despertar dirigido en subrender",
            "Despierta solo los hilos de iluminación necesarios en subrender, reduciendo bloqueos de CPU.",
            null, No, Yes).In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_SUBRENDER_SKIP_YIELD", "Omitir Sleep(0) en subrender",
            "Quita pausas Sleep(0) entre tareas de grabación; puede reducir latencia pero sube uso de CPU.",
            null, No, Yes).In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_THIN_ADAPTIVE_SHED", "Cesión adaptativa de traductores",
            "Cede tiempo de los traductores bajo presión fuerte de streaming al conducir.",
            null, No, Yes).In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_THIN_SPIN_US", "Espera activa de traductores (µs)",
            "Microsegundos de giro activo antes de dormir (0–200 µs; el motor acota a 200). Valores bajos ahorran CPU y calor.",
            @"^(0|[1-9]\d?|1\d{2}|200)$", "=Por defecto", "0=0 µs", "10=10 µs", "25=25 µs", "50=50 µs", "100=100 µs", "200=200 µs").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_SL_REFLEX_SLEEP", "Streamline Reflex Sleep (con DLSS FG)",
            "Auto omite slReflexSleep cuando MFG-Unlocker está activo (evitó bloqueos de 16.7 ms en VIrage). Usa «1» solo si pruebas DLSS FG nativo sin unlocker.",
            null, "=Auto (recomendado con MFG)", "1=Forzar (solo FG nativo)", "0=Desactivado").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_REFLEX_CPU_SLEEP", "Modo de espera CPU de Reflex",
            "Controla cuándo duerme la CPU en el bucle de Reflex.",
            null, "=Auto", "never=Nunca", "always=Siempre").In("CPU, hilos y sincronización"),
        O("Rendimiento", "LARP_PRESENT_GATE", "Present Gate (ritmo de cuadros)",
            "Divide la espera del limitador entre flip y Present para un frametime más plano (activado por defecto en 0.9.2).",
            null, "=Por defecto (Activado)", "1=Activado", "0=Desactivado").In("CPU, hilos y sincronización"),

        // ---- Rendimiento: Disco, DirectStorage y streaming ----
        O("Rendimiento", "LARP_DSTORAGE_TOPOLOGY_V2", "Topología DirectStorage V2",
            "Limita los lectores primarios de DirectStorage en CPUs de 14–16 hilos para reducir contención con el render.",
            null, No, Yes).In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_DSTORAGE_CACHE_GB", "Caché BCPack de DirectStorage en disco (GB)",
            "Auto (16 GB) es óptimo en SSD y persiste entre sesiones (deja siempre espacio libre en el disco). Usa 0 si tu caché está en HDD para evitar tirones de I/O (aviso: arrancar con 0 vacía data.bin).",
            Integer, "=Auto (16 GB · óptimo SSD)", "0=0 GB (recomendado en HDD)", "2=2 GB", "4=4 GB", "8=8 GB", "16=16 GB").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_DSTORAGE_WORKERS", "Hilos lectores de DirectStorage",
            "Número explícito de hilos de lectura DirectStorage (1–16).",
            @"^([1-9]|1[0-6])$", "=Por defecto", "1=1", "2=2", "4=4", "6=6", "8=8").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_INFLATE_CACHE_MB", "Caché RAM de descompresión Zlib (MiB)",
            "Caché en RAM para bloques zlib descomprimidos (0–2048 MiB; 2048 es ideal con 32 GB de RAM y evita recargas al conducir).",
            @"^(0|[1-9]\d{0,2}|1\d{3}|20[0-3]\d|204[0-8])$", "=Por defecto", "0=0 MiB", "256=256 MiB", "512=512 MiB", "1024=1024 MiB", "1536=1536 MiB", "2048=2048 MiB (32 GB RAM)").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_STREAM_SPEED_RULE", "Regla de velocidad de streaming al conducir",
            "«Suave» (soft) prioriza cargar carreteras y LODs sin atascar la CPU al conducir rápido.",
            null, "=Del juego (title)", "soft=Suave (recomendado)", "off=Desactivada").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_ADAPTIVE_MIP_LIMITS", "Límites adaptativos de mips",
            "Permite hasta 4x peticiones de texturas tras un fotograma lento.",
            null, No, Yes).In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_DSTORAGE_STORE_ZLIB", "Guardar Zlib en DirectStorage",
            "Controla si DirectStorage almacena bloques zlib en su caché.",
            null, "=Por defecto", "0=No", "1=Sí").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_DSTORAGE_BARRIER_PRIO", "Prioridad de barreras FIFO DirectStorage",
            "Orden de prioridad en barreras de lectura DirectStorage (0 restaura el comportamiento 0.7/0.8).",
            null, "=Por defecto", "1=Activado", "0=Desactivado (orden 0.7/0.8)").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_DSTORAGE_SHIELD", "Escudo DirectStorage",
            "Protección de colas de lectura DirectStorage (0 restaura el comportamiento 0.7/0.8).",
            null, "=Por defecto", "1=Activado", "0=Desactivado (orden 0.7/0.8)").In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_RESIDENCY_IDLE_LOW", "Bajar prioridad WDDM a texturas inactivas",
            "Ayuda en GPUs de 8 GB de VRAM a desalojar texturas viejas antes; en 12 GB+ déjalo en No.",
            null, No, Yes).In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_RR_MENU_PLAIN", "Ahorrar ~650 MB SR en menús con RR",
            "Omite el respaldo Super Resolution en menús cuando usas Ray Reconstruction (útil en 8 GB de VRAM).",
            null, No, Yes).In("Disco, DirectStorage y streaming"),
        O("Rendimiento", "LARP_D3D12_BG_MODE", "Modo D3D12 en segundo plano",
            "«Sin trabajo» (no-work) ayuda a evitar cierres al usar Alt+Tab en drivers NVIDIA 621.47.",
            null, "=Por defecto", "no-work=Sin trabajo (fix Alt+Tab)").In("Disco, DirectStorage y streaming"),

        // ---- General ----
        O("General", "consola", "Consola", "Series S pide menos VRAM: la recomendada con 10 GB o menos. Series X añade detalle. "
            + "PS5 Pro es el perfil de máxima calidad de vodka 0.9.2 (12 GB de VRAM o más): el juego arranca como Series X, con 48 ajustes gráficos de settings.ini puestos por ti; "
            + "en NVIDIA activa también Ray Reconstruction (necesita dlss\\nvngx_dlssd.dll) y Reflex en boost. Al volver a otra consola, el panel deshace esos ajustes.", null,
            "series-s=Series S", "series-x=Series X", Ps5Pro.Id + "=PS5 Pro"),
        O("General", "LARP_RESOLUTION", "Resolución de salida", "Tamaño de la imagen, al arrancar. En la lista, las de tus monitores y las demás que admite vodka.",
            @"^\d+x\d+$", "=Por defecto (la del juego)").In("Juego y pantalla"),
        O("General", "saltar_intro", "Saltar vídeos de inicio", "Pasa -skipToIIS al juego: va directo a la pantalla de título.", null, "0=No", "1=Sí").In("Juego y pantalla"),
        O("General", "LARP_GAME_LANGUAGE", "Idioma del juego", "Idioma de textos y subtítulos.", null,
            "=El de Windows", "es-ES=Español (España)", "es-MX=Español (Latinoamérica)", "en-US=English", "fr-FR=Français", "de-DE=Deutsch",
            "it-IT=Italiano", "pt-BR=Português (Brasil)", "pt-PT=Português (Portugal)", "ru-RU=Русский", "pl-PL=Polski", "ko-KR=한국어",
            "zh-CN=简体中文", "zh-TW=繁體中文").In("Juego y pantalla"),
        O("General", "LARP_DLSS_PRESET", "Preset de DLSS", "Modelo de DLSS Super Resolution. Automático elige según el modo de escalado. vodka 0.9.2 ya no admite los presets de la A a la E.", null,
            "=Automático", "M=M", "L=L", "K=K", "J=J").In("Juego y pantalla"),
        O("General", "usar_mfg", "Usar MFG-Unlocker si está", "Generación de fotogramas DLSS de 2x a 4x en RTX 20/30/40 con mfg\\MFGUnlocker.dll. Las RTX 50 no lo necesitan.", null,
            "1=Sí", "0=No").In("Juego y pantalla"),
        O("General", "LARP_PERF_OVERLAY", "Overlay de rendimiento", "FPS, tiempo de fotograma y VRAM en pantalla. F9 lo cambia durante la partida.", null,
            No, "mini=Simple", "1=Completo").In("Juego y pantalla").NowIn("perf_overlay"),
        O("General", "LARP_HIDE_PIPELINE_BANNER", "Ocultar la barra «Compiling pipelines»", "Oculta la barra de progreso; la compilación sigue en segundo plano.", null, No, Yes).In("Juego y pantalla"),
        O("General", "LARP_ULTRAWIDE", "Ultrawide (VI-Ultrawide)", "Juega a la resolución propia del monitor (21:9, 32:9) con el HUD ajustado. Sus opciones están en ultrawide\\uw-options.ini.", null, No, Yes).In("Juego y pantalla"),
        O("General", "LARP_NO_TEARING", "Sin tearing", "vodka presenta con tearing (menos latencia, G-SYNC/FreeSync). Actívalo si ves una línea de corte horizontal.", null, No, Yes).In("Juego y pantalla"),
        O("General", "LARP_VSYNC", "VSync", "Sincroniza cada imagen con el refresco de la pantalla.", null, No, Yes).In("Juego y pantalla"),
        O("General", "LARP_DISPLAY", "Pantalla del juego", "En qué monitor se abre el juego.", null, "=La última que usó", "primary=La principal").In("Juego y pantalla"),
        O("General", "LARP_NO_LETTERBOX", "Quitar las bandas negras", "Quita las bandas negras de las escenas. Solo con el ejecutable 1.0.2.1 del juego.", null, No, Yes).In("Juego y pantalla"),

        O("General", "audio_estable", "Sonido más estable",
            "Activa búfer de audio de 150 ms y prioridad MMCSS (LARP_AUDIO_BUFFER_MS=150 + LARP_AUDIO_MMCSS=1). Elimina el sonido robótico del altavoz del DualSense bajo carga de CPU sin coste de FPS.",
            null, "0=No", "1=Sí (recomendado)").In("Correcciones"),
        O("General", "LARP_WEATHER_FIX", "Corrección del clima dinámico",
            "Corrige climas atascados y el avance del clima dinámico (LARP_WEATHER_FIX=1). Experimental.",
            null, No, Yes).In("Correcciones"),
        O("General", "rain_fix", "Corrección de lluvia",
            "Restaura la lluvia en modo libre (LARP_RAIN_FIX=1). Activado por defecto en NoHope.",
            null, "1=Sí", "0=No").In("Correcciones"),

        O("General", "ultimate_edition", "Ultimate Edition",
            "Habilita el contenido adicional de Ultimate Edition (LARP_OWNED: 9PN4LLBR8RCH) si lo tienes adquirido en tu cuenta.",
            null, "0=No", "1=Sí").In("Contenido adquirido"),
        O("General", "vice_city_pack", "Vice City Pack",
            "Habilita el contenido adicional de Vice City Pack (LARP_OWNED: 9PLVSSH8849X) si lo tienes adquirido en tu cuenta.",
            null, "0=No", "1=Sí").In("Contenido adquirido"),

        O("General", "abrir_panel_al_iniciar", "Abrir este panel al ejecutar el cargador",
            "Sí: al abrir vodka-loader.exe verás primero este panel. No: lanza el juego directo (útil para Steam; siempre puedes forzar el panel con Shift o --ajustes).",
            null, "1=Sí (recomendado)", "0=No (lanzar directo)").In("Comportamiento de NoHope"),
        O("General", "cerrar_al_lanzar", "Cerrar cargador al lanzar el juego",
            "Lanza vodka.exe independiente y cierra el cargador al instante para consumir 0 % de CPU y RAM mientras juegas.",
            null, "0=No (esperar al juego)", "1=Sí (0 % overhead)").In("Comportamiento de NoHope"),
        O("General", "boost_prioridad", "Prioridad alta de CPU para vodka.exe",
            "Sube la prioridad de vodka.exe a Por encima de lo normal (AboveNormal) al arrancar para reducir tirones causados por apps en segundo plano.",
            null, "0=No", "1=Sí (AboveNormal)").In("Comportamiento de NoHope"),
        O("General", "plan_alto_rendimiento", "Plan de energía Alto Rendimiento (Windows)",
            "Cambia Windows a Alto Rendimiento mientras juegas y restaura tu plan al cerrar el juego (cuando está activo, el cargador espera en segundo plano aunque «Cerrar al lanzar» esté en Sí). Pros: evita bajadas bruscas de frecuencia del CPU. Contras: algo más de consumo/temperatura; desactivado por defecto.",
            null, "0=No (apagado por defecto)", "1=Sí (Alto Rendimiento)").In("Comportamiento de NoHope"),
        O("General", "tema_overlay", "Tema del overlay F9 / F10 dentro del juego",
            "Colores del menú F9/F10 en partida (LARP_OVERLAY_THEME). «NoHope Rojo» aplica la paleta negro + rojo carmesí #dc142c.",
            null, "nohope-rojo=NoHope Rojo (Negro + Carmesí)", "leonida=Leonida", "auto=Por defecto de vodka").In("Comportamiento de NoHope"),
        O("General", "tema_panel", "Tema visual de este panel (reinicia el panel)",
            "«Menú GTA VI» aplica el oscuro obsidiana + acento carmesí del menú del juego con títulos dorados. «Leonida» y «NoHope Rojo» siguen disponibles al reabrir el cargador.",
            null, "gta-vi=Menú GTA VI (por defecto)", "leonida=Leonida", "nohope-rojo=NoHope Rojo").In("Comportamiento de NoHope"),
        O("General", "modo_log", "Registro logs\\steam.log",
            "«Búfer 32 KB» evita cientos de escrituras pequeñas por segundo al SSD mientras juegas. Si el cargador se cierra al lanzar, el juego escribe logs\\juego.log, siempre completo.",
            null, "buffer=Búfer 32 KB (recomendado)", "minimo=Solo avisos y errores", "completo=Completo (auto-flush)").In("Comportamiento de NoHope"),

        // ---- Mando y teclado ----
        O("Mando", "LARP_DUALSENSE", "Lectura del DualSense", "Lee los mandos PlayStation directamente (gatillos, luz, hápticos).", null,
            "=Automática", "1=Siempre, junto a los Xbox", "native=Nativa (prefiere el lector de vodka a SDL)", "0=Nunca"),
        O("Mando", "LARP_DS_TRIGGERS", "Gatillos adaptativos", "Los efectos de gatillo de PS5 en L2/R2 (resistencia de las armas, el acelerador).", null,
            "=Automáticos (con mando PlayStation)", "0=Desactivados", "1=Forzados (curva PS5 también en mandos Xbox)"),
        O("Mando", "LARP_DS_TRIGGER_STRENGTH", "Dureza de los gatillos", "", null, "=Fuerte (PS5)", "medium=Media", "weak=Suave", "off=Sin resistencia").NowIn("controller_trigger_strength"),
        O("Mando", "LARP_DS_HAPTICS", "Vibración háptica", "Los efectos hápticos de PS5 en el mando.", null,
            "=Automática", "0=Desactivada"),
        O("Mando", "LARP_DS_LIGHTBAR", "Barra de luz", "Dinámica: la pone el juego (las luces de policía, etc.).", @"^#?[0-9A-Fa-f]{6}$",
            "=Dinámica (el juego)", "off=Apagada", "blue=Azul", "red=Roja", "amber=Ámbar", "magenta=Magenta", "white=Blanca").NowIn("controller_light_bar_color"),
        O("Mando", "LARP_MNK", "Ratón y teclado", "Las teclas están en bindings.ini, junto a vodka.exe (o en el menú F10 › Controls).", null,
            "=Activados", "0=Desactivados"),
        O("Mando", "LARP_PROMPTS", "Iconos de botones", "Los iconos de botones en pantalla. Por defecto, lo que diga Prompts en bindings.ini.", null,
            "=Según bindings.ini", "auto=Automático", "keys=Teclado", "playstation=PlayStation", "xbox=Xbox"),
        O("Mando", "LARP_HIDE_PAD_CURSOR", "Ocultar el puntero con el mando", "Oculta el puntero del ratón mientras usas el mando.", null, No, Yes),

        // ---- Avanzado ----
        O("Avanzado", "LARP_DATA_DIR", "Carpeta de partidas y settings.ini (override)",
            "Automática usa launcher-config.json (si existe junto al cargador) o data\\ local. Usa «Elegir» solo si quieres forzar otra carpeta.",
            null, "=Automática (NoHope / data\\)").Folder(),
        O("Avanzado", "LARP_CACHE_DIR", "Carpeta de caché y shaders (override)",
            "Automática usa launcher-config.json (si existe junto al cargador) o cache\\ local. Usa «Elegir» solo si quieres forzar otra carpeta.",
            null, "=Automática (NoHope / cache\\)").Folder(),
        O("Avanzado", "stream_budget", "Presupuesto de streaming (MB)", "--stream-budget: baja los presupuestos de texturas y geometría que el juego carga.", @"^[1-9]\d*$",
            "=No pasar", "2048=2048 MB", "3072=3072 MB", "4096=4096 MB", "6144=6144 MB", "8192=8192 MB"),
        O("Avanzado", "card_budget", "VRAM para vodka (MB)", "--card-budget: la VRAM que vodka cree tener, si es menor que la real.", @"^[1-9]\d*$",
            "=No pasar", "4096=4096 MB", "6144=6144 MB", "8192=8192 MB", "10240=10240 MB", "12288=12288 MB"),
        O("Avanzado", "LARP_DLSS_INT8", "DLSS INT8 (solo RTX 20/30)", "Acelerador INT8 para DLSS en RTX 20/30. Necesita la carpeta dlss-int8\\.", null,
            "=Desactivado", "auto-precision=Automático, precisión", "auto-performance=Automático, rendimiento", "m-int8=Preset M, precisión",
            "m-perf=Preset M, rendimiento", "l-int8=Preset L, precisión", "l-perf=Preset L, rendimiento"),
        O("Avanzado", "LARP_RR_PRESET", "Preset de Ray Reconstruction", "Automático usa el F, o el E si el driver de NVIDIA es anterior al 580. vodka 0.9.2 solo admite D, E y F.", null,
            "=Automático (F)", "e=E", "d=D", "default=El de NVIDIA"),
        O("Avanzado", "LARP_DLSS_KEEP_SR", "Mantener Super Resolution con RR", "No: libera Super Resolution mientras Ray Reconstruction está activo (menos VRAM; los cambios tardan más). Automático decide según la VRAM libre.", null,
            "=Automático", "1=Sí", "0=No"),
        O("Avanzado", "LARP_RR_PREWARM_SR", "Preparar el escalador de reserva", "No: no lo crea por adelantado (menos VRAM).", null, "=Sí", "0=No"),
        O("Avanzado", "LARP_ASYNC_COMPUTE", "Cómputo asíncrono", "La cola de cómputo asíncrono de la gráfica.", null, "=Activado", "0=Desactivado"),
        O("Avanzado", "LARP_LAZY_PIPELINES", "Pipelines perezosos", "No prepara la lista completa de pipelines al arrancar: arranca antes, con más tirones la primera vez.", null, No, Yes),
        O("Avanzado", "LARP_KEEP_GRAPHICS_PIPELINES", "Pipelines en RAM", "Guarda más pipelines en RAM: arranque más lento y más memoria.", null,
            "=Selectivo", "base=Base", "all=Todos (con variantes)"),
        O("Avanzado", "LARP_MIP_BIAS", "Sesgo de mips", "Se suma al del juego. Automático: el consejo de NVIDIA para DLSS (solo con DLSS/FSR). Negativo = más nítido; positivo = más suave.", Number,
            "=Por defecto", "auto=Automático", "auto-soft=Automático suave", "off=Desactivado", "-1.0=-1.0 (más nítido)", "-0.5=-0.5", "0.5=+0.5", "1.0=+1.0"),
        O("Avanzado", "LARP_DS_TOUCHPAD", "Panel táctil del DualSense", "", null, "=Completo", "map=Solo el mapa", "swipes=Solo los gestos", "split=Dividido", "off=Desactivado").NowIn("controller_touchpad"),
        O("Avanzado", "LARP_HAPTICS_GAIN_DB", "Ganancia háptica (dB)", "De -24 a +24 dB sobre la del juego. Sin poner, 0.", Number,
            "=Por defecto (0 dB)", "-12=-12 dB", "-6=-6 dB", "-3=-3 dB", "3=+3 dB", "6=+6 dB", "12=+12 dB"),
        O("Avanzado", "LARP_MOUSE_RAW_THREAD", "Hilo de ratón raw", "", null, "=Activado", "0=Desactivado"),
        O("Avanzado", "LARP_PIPELINE_BANNER", "Barra de pipelines", "", null, "=Siempre", "startup=Solo al arrancar"),
        O("Avanzado", "LARP_HDR_PAPER_WHITE", "HDR: brillo del HUD (nits)", "De 80 a 500. Sin poner, 150. Solo con HDR.", Integer,
            "=Por defecto (150)", "100=100 nits", "150=150 nits", "200=200 nits", "250=250 nits", "300=300 nits", "400=400 nits").NowIn("hdr_paper_white"),
        O("Avanzado", "LARP_HDR_MAX_NITS", "HDR: brillo máximo (nits)", "De 200 a 10000. Sin poner, el que dice el monitor. Solo con HDR.", Integer,
            "=Por defecto", "400=400 nits", "600=600 nits", "800=800 nits", "1000=1000 nits", "1500=1500 nits", "2000=2000 nits"),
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

    public static void PrimaryMode(out int width, out int height, out int hz)
    {
        width = 1920; height = 1080; hz = 60;
        try
        {
            Screen primary = Screen.PrimaryScreen;
            if (primary == null) return;
            var mode = new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) };
            if (EnumDisplaySettings(primary.DeviceName, -1, ref mode))
            {
                if (mode.PelsWidth > 0) width = mode.PelsWidth;
                if (mode.PelsHeight > 0) height = mode.PelsHeight;
                if (mode.DisplayFrequency > 0) hz = mode.DisplayFrequency;
            }
            else
            {
                width = primary.Bounds.Width;
                height = primary.Bounds.Height;
            }
        }
        catch { }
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

// Colores del menú de GTA VI («gta-vi» por defecto), «leonida» y «nohope-rojo»,
// letras y medidas. Todo se mide en píxeles a 100 % y S() lo pasa a la escala de Windows.
static class Look
{
    public static Color Bg = Rgb(0x0D0C0F), Raised = Rgb(0x151418), Surface = Rgb(0x1E1D22), Hover = Rgb(0x2A262E),
        Border = Rgb(0x322931), Strong = Rgb(0x5B2836), Ink = Rgb(0xF7F5F8), Muted = Rgb(0xB9B1BC), Faint = Rgb(0x7D7582),
        Dim = Rgb(0x4C4752), Accent = Rgb(0xE11D3F), OnAccent = Rgb(0xFFFFFF), Pink = Rgb(0xFF4D8D),
        HeaderInk = Rgb(0xFFA84C), GradA = Rgb(0xFF9442), GradB = Rgb(0xFF4D8D), OnGrad = Rgb(0x1A0A04),
        Ok = Rgb(0x4ADE80), Warn = Rgb(0xFBBF24), Danger = Rgb(0xFF6B7A);
    public static string ThemeId = "gta-vi";

    public static float K = 1;
    public static Font Body, Bold, Small, OptFont, Head, Title, Icons, TagFont;

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string app, string ids);

    // Antes de crear la primera ventana: sin esto Windows estira el panel (borroso)
    // en pantallas al 125 % o 150 %. Solo se llama si se abre el panel.
    public static void Start(float scale = 0, string theme = "gta-vi")
    {
        ThemeId = theme == "leonida" ? "leonida" : theme == "nohope-rojo" ? "nohope-rojo" : "gta-vi";
        if (ThemeId == "leonida")
        {
            Bg = Rgb(0x120A0D); Raised = Rgb(0x1C1015); Surface = Rgb(0x28171E); Hover = Rgb(0x362029);
            Border = Rgb(0x472A36); Strong = Rgb(0x754356); Ink = Rgb(0xFFF5EE); Muted = Rgb(0xD1AEB9); Faint = Rgb(0xA57F8B);
            Dim = Rgb(0x5C4650); Accent = Rgb(0xFF9442); OnAccent = Rgb(0x1A0A04); Pink = Rgb(0xFF4D8D);
            HeaderInk = Rgb(0xFF9442); GradA = Rgb(0xFF9442); GradB = Rgb(0xFF4D8D); OnGrad = Rgb(0x1A0A04);
            Ok = Rgb(0x34E0B8); Warn = Rgb(0xFFD166); Danger = Rgb(0xFF6A8C);
        }
        else if (ThemeId == "nohope-rojo")
        {
            Bg = Rgb(0x09090A); Raised = Rgb(0x121113); Surface = Rgb(0x1C1A1E); Hover = Rgb(0x2A2226);
            Border = Rgb(0x3A1C24); Strong = Rgb(0x6E2634); Ink = Rgb(0xF7F5F6); Muted = Rgb(0xB8AEB2); Faint = Rgb(0x7E757A);
            Dim = Rgb(0x4A444A); Accent = Rgb(0xDC142C); OnAccent = Rgb(0xFFFFFF); Pink = Rgb(0xFF3355);
            HeaderInk = Rgb(0xDC142C); GradA = Rgb(0xDC142C); GradB = Rgb(0xFF3355); OnGrad = Rgb(0xFFFFFF);
            Ok = Rgb(0x4ADE80); Warn = Rgb(0xFBBF24); Danger = Rgb(0xFF6B7A);
        }
        else
        {
            // Menú GTA VI: fondo obsidiana neutro-oscuro, acento carmesí F10, títulos dorados y degradado sunset en botones principales.
            Bg = Rgb(0x0D0C0F); Raised = Rgb(0x151418); Surface = Rgb(0x1E1D22); Hover = Rgb(0x2A262E);
            Border = Rgb(0x322931); Strong = Rgb(0x5B2836); Ink = Rgb(0xF7F5F8); Muted = Rgb(0xB9B1BC); Faint = Rgb(0x7D7582);
            Dim = Rgb(0x4C4752); Accent = Rgb(0xE11D3F); OnAccent = Rgb(0xFFFFFF); Pink = Rgb(0xFF4D8D);
            HeaderInk = Rgb(0xFFA84C); GradA = Rgb(0xFF9442); GradB = Rgb(0xFF4D8D); OnGrad = Rgb(0x1A0A04);
            Ok = Rgb(0x4ADE80); Warn = Rgb(0xFBBF24); Danger = Rgb(0xFF6B7A);
        }
        if (scale == 0)
        {
            SetProcessDPIAware();
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96;
        }
        Application.SetCompatibleTextRenderingDefault(false);   // las etiquetas miden el texto igual que Look.Height
        K = scale;
        Body = Letter(13, FontStyle.Regular, "Segoe UI");
        Bold = Letter(14.5f, FontStyle.Regular, "Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI Semibold");
        OptFont = Letter(15, FontStyle.Regular, "Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI Semibold");
        Small = Letter(12, FontStyle.Regular, "Segoe UI");
        TagFont = Letter(11, FontStyle.Bold, "Bahnschrift SemiBold", "Segoe UI Semibold");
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

// Un botón corriente; Main: Jugar o preset activo (degradado sunset). On: hay algo que guardar.
class LeoButton : Pressable
{
    public bool Main;

    protected override void Draw(Graphics g)
    {
        var r = new Rectangle(0, 0, Width, Height);
        if (Main)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color a = Look.GradA, b = Look.GradB;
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
        if (Ringed) Look.Box(g, RectangleF.Inflate(r, -3 * Look.K, -3 * Look.K), Look.S(5), Color.Transparent, Main ? Look.OnGrad : Look.Accent, 2 * Look.K);
        Font font = Main && Height >= Look.S(40) ? Look.Head : Look.OptFont;
        Look.Line(g, Text, font, Main ? Look.OnGrad : Enabled ? Look.Ink : Look.Faint, r, TextFormatFlags.HorizontalCenter);
    }
}

// Una entrada del menú de la izquierda.
class NavButton : Pressable
{
    public string Icon = "";

    protected override void Draw(Graphics g)
    {
        if (On || Hot || Ringed)
        {
            Color fill = On ? Look.Mix(Look.Accent, Look.Raised, .80) : Look.Surface;
            Look.Box(g, new RectangleF(Look.S(10), Look.S(1), Width - Look.S(20), Height - Look.S(2)), Look.S(6), fill, Ringed ? Look.Accent : (On ? Look.Strong : Color.Transparent), Ringed ? 2 * Look.K : 1);
            if (On)
                using (var bar = new SolidBrush(Look.Accent))
                    g.FillRectangle(bar, Look.S(10), Look.S(7), Math.Max(3, Look.S(3)), Height - Look.S(14));
        }
        Color ink = On ? Look.Ink : Look.Muted;
        if (Look.Icons.Name == "Segoe MDL2 Assets")
            Look.Line(g, Icon, Look.Icons, On ? Look.Accent : Look.Faint, new Rectangle(Look.S(22), Look.S(1), Look.S(26), Height), TextFormatFlags.NoPadding);
        Look.Line(g, Text, Look.OptFont, ink, new Rectangle(Look.S(50), 0, Width - Look.S(64), Height));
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (small != null) { small.Dispose(); small = null; }
            if (big != null) { big.Dispose(); big = null; }
            if (tiny != null) { tiny.Dispose(); tiny = null; }
        }
        base.Dispose(disposing);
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
            if (script != null) script.Dispose();
            if (from != null) from.Dispose();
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (art != null) { art.Dispose(); art = null; }
            if (script != null) { script.Dispose(); script = null; }
            if (from != null) { from.Dispose(); from = null; }
        }
        base.Dispose(disposing);
    }
}

// Interruptor deslizante estilo menú de GTA VI (encendido / apagado).
class ToggleSwitch : Pressable
{
    public string OffValue = "0", OnValue = "1";
    public bool DefaultIsOn;
    public event EventHandler Changed;
    string rawValue = "";

    public ToggleSwitch()
    {
        Size = new Size(Look.S(50), Look.S(26));
        AccessibleRole = AccessibleRole.CheckButton;
    }

    bool IsCheckedValue(string val)
    {
        string v = (val ?? "").Trim();
        if (string.Equals(v, OnValue, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(v, OffValue, StringComparison.OrdinalIgnoreCase)) return false;
        if (v.Equals("on", StringComparison.OrdinalIgnoreCase) || v == "1") return true;
        if (v.Equals("off", StringComparison.OrdinalIgnoreCase) || v == "0") return false;
        return DefaultIsOn;
    }

    public bool Checked { get { return IsCheckedValue(rawValue); } }

    public string Value
    {
        get { return rawValue; }
        set
        {
            string want = value ?? "";
            if (string.Equals(rawValue, want, StringComparison.Ordinal)) return;
            rawValue = want;
            On = Checked;
            Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    public void SetInitial(string val)
    {
        rawValue = val ?? "";
        On = Checked;
        Invalidate();
    }

    protected override string Said { get { return Checked ? "Activado" : "Desactivado"; } }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (!Enabled) return;
        Value = Checked ? OffValue : OnValue;
    }

    protected override bool IsInputKey(Keys key)
    {
        Keys code = key & Keys.KeyCode;
        return code == Keys.Left || code == Keys.Right || base.IsInputKey(key);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.Left) { Value = OffValue; e.Handled = true; }
        else if (e.KeyCode == Keys.Right) { Value = OnValue; e.Handled = true; }
    }

    protected override void Draw(Graphics g)
    {
        var list = Parent as RowList;
        if (list != null && list.Current != null && list.Current.Control == this) g.Clear(Look.Raised);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool on = Checked;
        var track = new RectangleF(Look.S(2), Look.S(2), Width - Look.S(4), Height - Look.S(4));
        float rad = track.Height / 2f;
        Color fill = !Enabled ? Look.Mix(Look.Bg, Look.Surface, .42)
            : on ? (Hot ? Look.Mix(Look.Accent, Color.White, .14) : Look.Accent)
            : (Hot ? Look.Hover : Look.Surface);
        Color line = !Enabled ? Look.Mix(Look.Border, Look.Bg, .45)
            : Focused ? Look.Accent : (on ? Look.Accent : Look.Strong);
        Look.Box(g, track, rad, fill, line, Focused ? 2 * Look.K : 1.2f * Look.K);
        float pad = Look.S(3), d = track.Height - pad * 2;
        float kx = on ? track.Right - pad - d : track.X + pad;
        Color knob = !Enabled ? Look.Dim : (on ? Color.White : Look.Ink);
        using (var brush = new SolidBrush(knob)) g.FillEllipse(brush, kx, track.Y + pad, d, d);
    }
}

// Selector estilo GTA VI: flechas izquierda/derecha (< valor >), barritas indicadoras
// y desplegable limpio al hacer clic en el centro (nunca texto editable/borrable).
class Picker : Pressable
{
    public readonly List<string> Items = new List<string>();
    public bool ShowArrows = true;
    public event EventHandler Changed;
    int index = -1, closedAt = Environment.TickCount - 1000;   // TickCount es negativo tras 25 días encendido
    int hoverZone = -2, clickZone = 0;
    bool mouseClick;
    string typed = "";
    int typedAt;

    public Picker()
    {
        Size = new Size(Look.S(262), Look.S(32));
        AccessibleRole = AccessibleRole.ComboBox;
    }

    int ZoneAt(int x)
    {
        if (!ShowArrows) return 0;
        int arrowW = Look.S(28);
        if (x < arrowW) return -1;
        if (x >= Width - arrowW) return 1;
        return 0;
    }

    // Un valor que no está en la lista se añade: se muestra y se conserva.
    public string Value
    {
        get { return index < 0 || index >= Items.Count ? "" : Items[index]; }
        set
        {
            string want = value ?? "";
            int at = Items.IndexOf(want);
            if (at < 0) { Items.Add(want); at = Items.Count - 1; }
            Choose(at);
        }
    }

    // Reemplaza la lista completa y fuerza el repintado incluso si el índice coincide (ej. al renombrar perfiles).
    public void SetItems(IEnumerable<string> items, string selected)
    {
        Items.Clear();
        if (items != null) Items.AddRange(items);
        index = -1;
        string want = selected ?? "";
        int at = Items.IndexOf(want);
        if (at < 0 && want.Length > 0) { Items.Add(want); at = Items.Count - 1; }
        if (at < 0 && Items.Count > 0) at = 0;
        index = at;
        Invalidate();
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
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

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int z = ZoneAt(e.X);
        if (z != hoverZone) { hoverZone = z; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hoverZone = -2;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        mouseClick = e.Button == MouseButtons.Left;
        clickZone = ZoneAt(e.X);
        base.OnMouseDown(e);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        bool wasMouse = mouseClick;
        int zone = clickZone;
        mouseClick = false;
        if (!Enabled) return;
        if (ShowArrows && wasMouse && zone == -1) { Choose(Math.Max(0, index - 1)); return; }
        if (ShowArrows && wasMouse && zone == 1) { Choose(Math.Min(Items.Count - 1, index + 1)); return; }
        if (Environment.TickCount - closedAt > 200) Drop();   // si no, este clic es el que la cerró
    }

    protected override bool IsInputKey(Keys key)
    {
        Keys code = key & Keys.KeyCode;
        return code == Keys.Up || code == Keys.Down || code == Keys.Left || code == Keys.Right || base.IsInputKey(key);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.F4 || e.Alt && (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)) Drop();
        else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Left) Choose(Math.Max(0, index - 1));
        else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Right) Choose(Math.Min(Items.Count - 1, index + 1));
        else if (e.KeyCode == Keys.Home) Choose(0);
        else if (e.KeyCode == Keys.End) Choose(Items.Count - 1);
        else return;
        e.Handled = true;
    }

    // Escribir salta al valor que empieza así.
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (!Enabled || e.KeyChar <= ' ') return;
        typed = (Environment.TickCount - typedAt > 900 ? "" : typed) + e.KeyChar;
        typedAt = Environment.TickCount;
        Choose(Items.FindIndex(t => t.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)));
    }

    void Drop()
    {
        if (!Enabled || Items.Count == 0) return;
        Color popBg = Look.Mix(Look.Bg, Look.Raised, .55);
        var list = new ListBox { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, BackColor = popBg, ForeColor = Look.Ink, Font = Look.OptFont, ItemHeight = Look.S(30), IntegralHeight = false, AccessibleName = AccessibleName };
        list.Items.AddRange(Items.ToArray());
        list.SelectedIndex = index;
        int widest = Items.Max(t => TextRenderer.MeasureText(t, Look.OptFont).Width) + Look.S(46);
        var size = new Size(Math.Max(Width - 2, Math.Min(widest, Look.S(420))), Math.Min(Items.Count, 12) * list.ItemHeight);
        Look.DarkScroll(list);
        list.DrawItem += (s, e) =>
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool active = e.Index == index;
            using (var bg = new SolidBrush(popBg)) e.Graphics.FillRectangle(bg, e.Bounds);
            if (selected || active)
            {
                var pill = RectangleF.Inflate(new RectangleF(e.Bounds.X, e.Bounds.Y, e.Bounds.Width, e.Bounds.Height), -Look.S(4), -Look.S(2));
                Color fill = selected ? Look.Mix(Look.Accent, Look.Bg, .62) : Look.Mix(Look.Accent, Look.Bg, .78);
                Look.Box(e.Graphics, pill, Look.S(5), fill, selected ? Look.Accent : Look.Strong, 1.1f * Look.K);
            }
            Look.Line(e.Graphics, (string)list.Items[e.Index], Look.OptFont, active || selected ? Look.Ink : Look.Muted, new Rectangle(e.Bounds.X + Look.S(12), e.Bounds.Y, e.Bounds.Width - Look.S(34), e.Bounds.Height));
            if (active)
                Look.Line(e.Graphics, "\u2713", Look.Bold, Look.Accent, new Rectangle(e.Bounds.Right - Look.S(26), e.Bounds.Y, Look.S(20), e.Bounds.Height), TextFormatFlags.HorizontalCenter);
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
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color fill = !Enabled ? Look.Mix(Look.Bg, Look.Surface, .35) : (Hot && hoverZone == 0 ? Look.Hover : Look.Surface);
        Color border = !Enabled ? Look.Mix(Look.Border, Look.Bg, .45) : (Focused ? Look.Accent : Look.Border);
        Look.Box(g, new RectangleF(0, 0, Width, Height), Look.S(6), fill, border, Focused ? 2 * Look.K : 1);

        if (!ShowArrows)
        {
            Look.Line(g, Value, Look.OptFont, Enabled ? Look.Ink : Look.Dim, new Rectangle(Look.S(8), 0, Width - Look.S(30), Height));
            Look.Arrow(g, Width, Height);
            return;
        }

        int arrowW = Look.S(28);
        bool canLeft = Enabled && index > 0;
        bool canRight = Enabled && index >= 0 && index < Items.Count - 1;
        if (canLeft && Hot && hoverZone == -1)
            using (var hb = new SolidBrush(Look.Hover)) g.FillRectangle(hb, Look.S(2), Look.S(2), arrowW - Look.S(2), Height - Look.S(4));
        if (canRight && Hot && hoverZone == 1)
            using (var hb = new SolidBrush(Look.Hover)) g.FillRectangle(hb, Width - arrowW, Look.S(2), arrowW - Look.S(2), Height - Look.S(4));

        Color div = !Enabled ? Look.Mix(Look.Border, Look.Bg, .55) : Look.Border;
        using (var sep = new Pen(div, 1))
        {
            g.DrawLine(sep, arrowW, Look.S(4), arrowW, Height - Look.S(4));
            g.DrawLine(sep, Width - arrowW, Look.S(4), Width - arrowW, Height - Look.S(4));
        }

        float cy = Height / 2f, d = 3.5f * Look.K;
        Color leftInk = canLeft ? (Hot && hoverZone == -1 ? Look.Ink : Look.Muted) : Look.Dim;
        Color rightInk = canRight ? (Hot && hoverZone == 1 ? Look.Ink : Look.Muted) : Look.Dim;
        using (var lp = new Pen(leftInk, 1.6f * Look.K) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(lp, new[] { new PointF(arrowW / 2f + d / 2f, cy - d), new PointF(arrowW / 2f - d / 2f, cy), new PointF(arrowW / 2f + d / 2f, cy + d) });
        using (var rp = new Pen(rightInk, 1.6f * Look.K) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(rp, new[] { new PointF(Width - arrowW / 2f - d / 2f, cy - d), new PointF(Width - arrowW / 2f + d / 2f, cy), new PointF(Width - arrowW / 2f - d / 2f, cy + d) });

        int n = Items.Count;
        bool dashes = n >= 2 && n <= 10;
        var textRect = new Rectangle(arrowW + Look.S(4), dashes ? Look.S(1) : 0, Width - arrowW * 2 - Look.S(8), dashes ? Height - Look.S(9) : Height);
        Look.Line(g, Value, Look.OptFont, Enabled ? Look.Ink : Look.Dim, textRect, TextFormatFlags.HorizontalCenter);

        if (dashes)
        {
            int avail = Width - arrowW * 2 - Look.S(20);
            int gap = Look.S(3);
            int dashW = Math.Max(Look.S(5), Math.Min(Look.S(14), (avail - gap * (n - 1)) / n));
            int totalW = dashW * n + gap * (n - 1);
            int x0 = (Width - totalW) / 2;
            int y0 = Height - Look.S(6);
            int dashH = Math.Max(2, Look.S(2.5f));
            Color actCol = Enabled ? Look.Accent : Look.Mix(Look.Accent, Look.Bg, .68);
            Color offCol = Enabled ? Look.Strong : Look.Mix(Look.Border, Look.Bg, .55);
            using (var ab = new SolidBrush(actCol))
            using (var ob = new SolidBrush(offCol))
                for (int i = 0; i < n; i++)
                    g.FillRectangle(i == index ? ab : ob, x0 + i * (dashW + gap), y0, dashW, dashH);
        }
    }
}

// Barra deslizante horizontal estilo GTA VI para nitidez, FOV, densidad, gamma y HDR.
class SlideBar : Pressable
{
    public readonly List<string> Values = new List<string>();
    public Func<string, string> FormatLabel;
    public event EventHandler Changed;
    int index;
    bool dragging;

    public SlideBar()
    {
        Size = new Size(Look.S(262), Look.S(30));
        AccessibleRole = AccessibleRole.Slider;
    }

    public string Value
    {
        get { return index < 0 || index >= Values.Count ? "" : Values[index]; }
        set
        {
            string want = value ?? "";
            int at = Values.FindIndex(v => v.Equals(want, StringComparison.OrdinalIgnoreCase));
            if (at < 0) { Values.Add(want); at = Values.Count - 1; }
            Choose(at);
        }
    }

    void Choose(int at)
    {
        if (at < 0 || at >= Values.Count || at == index) return;
        index = at;
        Invalidate();
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        if (Changed != null) Changed(this, EventArgs.Empty);
    }

    string DisplayValue()
    {
        string v = Value;
        if (FormatLabel != null) return FormatLabel(v);
        return v.Equals("default", StringComparison.OrdinalIgnoreCase) ? "Auto" : v;
    }

    protected override string Said { get { return DisplayValue(); } }

    int IndexFromX(int x)
    {
        if (Values.Count <= 1) return 0;
        int left = Look.S(10), right = Width - Look.S(82);
        float t = Math.Max(0f, Math.Min(1f, (x - left) / (float)Math.Max(1, right - left)));
        return (int)Math.Round(t * (Values.Count - 1));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left) return;
        dragging = true;
        Capture = true;
        Choose(IndexFromX(e.X));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging && Enabled) Choose(IndexFromX(e.X));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragging = false;
        Capture = false;
        base.OnMouseUp(e);
    }

    protected override bool IsInputKey(Keys key)
    {
        Keys code = key & Keys.KeyCode;
        return code == Keys.Left || code == Keys.Right || code == Keys.Up || code == Keys.Down || base.IsInputKey(key);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Choose(Math.Max(0, index - 1));
        else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Choose(Math.Min(Values.Count - 1, index + 1));
        else if (e.KeyCode == Keys.Home) Choose(0);
        else if (e.KeyCode == Keys.End) Choose(Values.Count - 1);
        else return;
        e.Handled = true;
    }

    protected override void Draw(Graphics g)
    {
        var list = Parent as RowList;
        if (list != null && list.Current != null && list.Current.Control == this) g.Clear(Look.Raised);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int left = Look.S(10), right = Width - Look.S(82);
        float cy = Height / 2f;
        float trackH = Math.Max(4f, Look.S(4));
        float pct = Values.Count <= 1 ? 0f : index / (float)(Values.Count - 1);
        float thumbX = left + pct * (right - left);

        Color baseTrack = !Enabled ? Look.Mix(Look.Border, Look.Bg, .55) : Look.Border;
        Color fillTrack = !Enabled ? Look.Mix(Look.Accent, Look.Bg, .68) : Look.Accent;
        Look.Box(g, new RectangleF(left, cy - trackH / 2f, right - left, trackH), trackH / 2f, baseTrack, Color.Transparent, 0);
        if (thumbX > left + 1)
            Look.Box(g, new RectangleF(left, cy - trackH / 2f, Math.Max(trackH, thumbX - left), trackH), trackH / 2f, fillTrack, Color.Transparent, 0);

        float d = Look.S(dragging || Hot ? 14 : 12);
        Color knob = !Enabled ? Look.Dim : Color.White;
        if (Enabled && (dragging || Hot || Focused))
            using (var ring = new SolidBrush(Color.FromArgb(80, Look.Accent)))
                g.FillEllipse(ring, thumbX - d * .75f, cy - d * .75f, d * 1.5f, d * 1.5f);
        using (var kb = new SolidBrush(knob)) g.FillEllipse(kb, thumbX - d / 2f, cy - d / 2f, d, d);

        Look.Line(g, DisplayValue(), Look.OptFont, Enabled ? Look.Ink : Look.Dim, new Rectangle(right + Look.S(8), 0, Width - right - Look.S(10), Height), TextFormatFlags.Right);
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
            int bgRgb = Look.Bg.ToArgb() & 0xFFFFFF;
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
            Blend(g, new RectangleF(0, sea, w, h - sea), new[] { 0f, .3f, 1f }, 0xD85B6E, 0x5F2350, bgRgb);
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
                shade.InterpolationColors = new ColorBlend { Positions = new[] { 0f, .55f, 1f }, Colors = new[] { C(bgRgb, 220), C(bgRgb, 130), C(bgRgb, 0) } };
                g.FillRectangle(shade, 0, 0, w * .66f, h);
            }
            using (var fade = new LinearGradientBrush(new RectangleF(0, h * .82f - 1, w, h * .18f + 2), C(bgRgb, 0), C(bgRgb), 90f)) g.FillRectangle(fade, 0, h * .82f, w, h * .18f + 1);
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

// Tira de controles que salta a una segunda línea automáticamente si la ventana se estrecha.
class WrapPanel : Panel
{
    public int GapX = Look.S(8), GapY = Look.S(8);
    public WrapPanel() { BackColor = Look.Bg; }
    public void Reflow(int maxWidth)
    {
        int x = 0, y = 0, rowH = 0, limit = Math.Max(Look.S(220), maxWidth);
        foreach (Control c in Controls)
        {
            if (x > 0 && x + c.Width > limit) { x = 0; y += rowH + GapY; rowH = 0; }
            int dy = c is Picker ? Look.S(2) : 0;
            c.Location = new Point(x, y + dy);
            x += c.Width + GapX;
            if (c.Height + dy > rowH) rowH = c.Height + dy;
        }
        Width = limit;
        Height = Math.Max(Look.S(32), y + rowH);
    }
}

// Una fila de una página: una opción (nombre y control), un párrafo o un control suelto.
class Row
{
    public string Name = "", Text = "", Group = "", Key = "", Help = "", Where = "", Warn = "", Wins = "";   // Wins: la variable que manda sobre ella
    public string DimReason = "", Badge = "";
    public Color Ink = Look.Muted;
    public Control Control;
    public Field Field;
    public bool Fill;         // ocupa lo que quede de alto
    public bool Shown, Dimmed;
    public Rectangle Box;     // sin contar el desplazamiento
}

// Las filas de una página. Los nombres se pintan aquí: con 200 opciones, una
// etiqueta de Windows por cada una haría lenta la página. Soporta grupos plegables y atenuado.
class RowList : Panel
{
    class GroupBanner
    {
        public string Name;
        public Rectangle Box;
        public bool Collapsible, Collapsed;
        public int Count;
        public List<Row> GroupRows;
    }

    public readonly List<Row> Rows = new List<Row>();
    public readonly HashSet<string> CollapsibleGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> CollapsedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public Action<Row> Picked;   // la fila que está bajo el ratón o tiene el foco
    public Row Current;
    readonly List<GroupBanner> banners = new List<GroupBanner>();
    string filter = "", hotBanner = "";

    public RowList()
    {
        DoubleBuffered = true;
        AutoScroll = true;
        Dock = DockStyle.Fill;
        BackColor = Look.Bg;
        Look.DarkScroll(this);
    }

    public string Filter { set { filter = value.Trim(); AutoScrollPosition = Point.Empty; Arrange(); } }

    public void MakeCollapsible(string group, bool collapsedByDefault)
    {
        CollapsibleGroups.Add(group);
        if (collapsedByDefault) CollapsedGroups.Add(group);
    }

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
        if (Current != null)
        {
            if (Current.Control is Panel) Current.Control.BackColor = Look.Bg;
            Current.Control.Invalidate(true);
        }
        Current = row;
        if (row.Control is Panel) row.Control.BackColor = Look.Raised;
        row.Control.Invalidate(true);
        Invalidate();
        if (Picked != null) Picked(row);
    }

    bool Matches(Row row)
    {
        return filter == "" || new[] { row.Group, row.Name, row.Key, row.Help }.Any(t =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(t ?? "", filter, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
    }

    public void Arrange()
    {
        SuspendLayout();
        banners.Clear();
        // Siempre con el hueco de la barra vertical: así no baila al aparecer.
        int width = Math.Max(Look.S(300), Width - SystemInformation.VerticalScrollBarWidth), pad = Look.S(28), y = Look.S(6), scroll = AutoScrollPosition.Y;
        string lastGroup = null;
        int i = 0;
        while (i < Rows.Count)
        {
            string grp = Rows[i].Group ?? "";
            int j = i;
            while (j < Rows.Count && (Rows[j].Group ?? "") == grp) j++;
            var matched = new List<Row>();
            for (int k = i; k < j; k++)
            {
                if (Matches(Rows[k])) matched.Add(Rows[k]);
                else { Rows[k].Shown = false; Rows[k].Control.Visible = false; }
            }
            if (matched.Count > 0)
            {
                bool collapsible = grp != "" && CollapsibleGroups.Contains(grp);
                bool collapsed = collapsible && filter == "" && CollapsedGroups.Contains(grp);
                if (grp != "" && grp != lastGroup)
                {
                    if (y > Look.S(10)) y += Look.S(8);
                    int optionCnt = matched.Count(r => r.Name != "");
                    banners.Add(new GroupBanner
                    {
                        Name = grp, Collapsible = collapsible, Collapsed = collapsed,
                        Count = optionCnt > 0 ? optionCnt : matched.Count, GroupRows = matched,
                        Box = new Rectangle(pad - Look.S(12), y, width - (pad - Look.S(12)) * 2, Look.S(collapsible ? 34 : 30)),
                    });
                    y += Look.S(collapsible ? 40 : 34);
                }
                lastGroup = grp;
                foreach (Row row in matched)
                {
                    if (collapsed)
                    {
                        row.Shown = false;
                        row.Control.Visible = false;
                        continue;
                    }
                    row.Shown = true;
                    row.Control.Visible = true;
                    if (row.Name == "" && row.Control is WrapPanel) ((WrapPanel)row.Control).Reflow(width - pad * 2);
                    int height = row.Text != "" ? Look.Height(row.Text, Look.Body, width - pad * 2) + Look.S(14)
                        : row.Fill ? Math.Max(Look.S(180), ClientSize.Height - y - Look.S(16))
                        : row.Name == "" ? row.Control.Height + Look.S(14) : Look.S(row.Warn == "" ? 42 : 58);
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
                        else row.Control.Location = new Point(row.Name == "" ? pad : row.Box.Right - Look.S(12) - row.Control.Width, y + scroll + (row.Name == "" ? 0 : (Look.S(42) - row.Control.Height) / 2));
                    }
                    y += height;
                }
            }
            i = j;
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
        int py = e.Y - AutoScrollPosition.Y;
        GroupBanner b = banners.FirstOrDefault(x => x.Collapsible && x.Box.Contains(e.X, py));
        string nextHot = b == null ? "" : b.Name;
        if (nextHot != hotBanner)
        {
            hotBanner = nextHot;
            Cursor = hotBanner != "" ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        Row row = Rows.FirstOrDefault(r => r.Shown && r.Box.Contains(e.X, py));
        if (row != null) Pick(row);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (hotBanner != "") { hotBanner = ""; Cursor = Cursors.Default; Invalidate(); }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int py = e.Y - AutoScrollPosition.Y;
        GroupBanner b = banners.FirstOrDefault(x => x.Collapsible && x.Box.Contains(e.X, py));
        if (b != null)
        {
            if (CollapsedGroups.Contains(b.Name)) CollapsedGroups.Remove(b.Name);
            else CollapsedGroups.Add(b.Name);
            Arrange();
            if (Current != null && !Current.Shown)
            {
                if (Current.Control is Panel) Current.Control.BackColor = Look.Bg;
                Current.Control.Invalidate(true);
                Current = null;
                Row next = Rows.FirstOrDefault(r => r.Shown && r.Name != "");
                if (next != null) Pick(next);
                else if (Picked != null) Picked(null);
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        int pad = Look.S(28);
        foreach (GroupBanner b in banners)
        {
            Rectangle br = b.Box;
            br.Offset(0, AutoScrollPosition.Y);
            if (br.Bottom < e.ClipRectangle.Top || br.Top > e.ClipRectangle.Bottom) continue;
            if (b.Collapsible)
            {
                bool hot = b.Name == hotBanner;
                Look.Box(g, br, Look.S(6), hot ? Look.Hover : Look.Raised, hot ? Look.Strong : Look.Border, 1);
                string arrow = b.Collapsed ? "\u25B8 " : "\u25BE ";
                Look.Line(g, arrow + b.Name, Look.Head, Look.HeaderInk, new Rectangle(br.X + Look.S(12), br.Y, br.Width - Look.S(160), br.Height));
                int chg = b.GroupRows == null ? 0 : b.GroupRows.Count(r => r.Field != null && r.Field.Default != null && r.Field.Get() != r.Field.Default);
                string meta = b.Count + (b.Count == 1 ? " opción" : " opciones") + (chg > 0 ? " · " + chg + " cambiada" + (chg == 1 ? "" : "s") : "");
                Look.Line(g, meta, Look.Small, chg > 0 ? Look.Accent : Look.Faint, new Rectangle(br.Right - Look.S(165), br.Y, Look.S(152), br.Height), TextFormatFlags.Right);
            }
            else
            {
                Look.Line(g, b.Name, Look.Head, Look.HeaderInk, new Rectangle(pad, br.Y, br.Width - Look.S(12), br.Height));
            }
        }
        foreach (Row row in Rows)
        {
            if (!row.Shown) continue;
            Rectangle r = row.Box;
            r.Offset(0, AutoScrollPosition.Y);
            if (r.Bottom < e.ClipRectangle.Top || r.Top > e.ClipRectangle.Bottom) continue;
            if (row.Name == "") continue;
            if (row == Current) Look.Box(g, r, Look.S(6), Look.Raised, row.Dimmed ? Look.Border : Color.Transparent);
            // Un punto: la opción no está en su valor de fábrica.
            bool changed = row.Field != null && row.Field.Default != null && row.Field.Get() != row.Field.Default;
            if (changed)
                using (var dot = new SolidBrush(row.Dimmed ? Look.Mix(Look.Accent, Look.Bg, .65) : Look.Accent))
                    g.FillEllipse(dot, r.Left + Look.S(4), r.Top + Look.S(18), 6 * Look.K, 6 * Look.K);
            int left = pad, room = row.Control.Left - left - Look.S(10);
            Color titleInk = row.Dimmed ? Look.Dim : (row == Current || changed ? Look.Ink : Look.Muted);
            if (row.Badge != "")
            {
                int nameW = Math.Min(room - Look.S(62), TextRenderer.MeasureText(row.Name, Look.OptFont).Width + Look.S(2));
                Look.Line(g, row.Name, Look.OptFont, titleInk, new Rectangle(left, r.Top, Math.Max(Look.S(40), nameW), Look.S(42)));
                int tagW = TextRenderer.MeasureText(row.Badge, Look.TagFont).Width + Look.S(12);
                var tagR = new RectangleF(left + Math.Max(Look.S(40), nameW) + Look.S(6), r.Top + Look.S(11), tagW, Look.S(20));
                if (tagR.Right < row.Control.Left - Look.S(6))
                {
                    Look.Box(g, tagR, Look.S(4), row.Dimmed ? Look.Bg : Look.Surface, row.Dimmed ? Look.Mix(Look.Border, Look.Bg, .5) : Look.Border, 1);
                    Look.Line(g, row.Badge, Look.TagFont, row.Dimmed ? Look.Dim : Look.Muted, Rectangle.Round(tagR), TextFormatFlags.HorizontalCenter);
                }
            }
            else
            {
                Look.Line(g, row.Name, Look.OptFont, titleInk, new Rectangle(left, r.Top, room, Look.S(42)));
            }
            if (row.Warn != "") Look.Line(g, row.Warn, Look.Small, Look.Danger, new Rectangle(left, r.Top + Look.S(37), r.Right - left - Look.S(12), Look.S(18)), TextFormatFlags.Right);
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
        y = Look.Paragraph(g, row.Name, Look.Head, row.Dimmed ? Look.Muted : Look.Ink, x, y, width) + Look.S(10);
        if (row.Dimmed && row.DimReason != "") y = Look.Paragraph(g, row.DimReason, Look.Body, Look.Warn, x, y, width) + Look.S(10);
        if (row.Warn != "") y = Look.Paragraph(g, row.Warn, Look.Body, Look.Danger, x, y, width) + Look.S(10);
        if (row.Help != "") y = Look.Paragraph(g, row.Help, Look.Body, Look.Muted, x, y, width) + Look.S(14);
        Look.Paragraph(g, row.Where, Look.Small, Look.Faint, x, y, width);
    }
}

// El emblema y el nombre, sobre el menú.
class Brand : Control
{
    readonly Bitmap badge = Art.Badge(Look.S(40));
    readonly Font name = Look.Letter(24, FontStyle.Regular, "Bahnschrift SemiBold SemiConden", "Bahnschrift", "Segoe UI Semibold");

    public Brand() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Text = "NoHope"; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.DrawImageUnscaled(badge, Look.S(20), Look.S(20));
        Look.Line(e.Graphics, "NoHope", name, Look.Ink, new Rectangle(Look.S(67), Look.S(16), Width - Look.S(70), Look.S(28)));
        string sub = "v" + Program.AppVersion + " · " + (Look.ThemeId == "leonida" ? "Leonida" : Look.ThemeId == "nohope-rojo" ? "NoHope Rojo" : "Menú GTA VI");
        Look.Line(e.Graphics, sub, Look.Small, Look.HeaderInk, new Rectangle(Look.S(68), Look.S(43), Width - Look.S(70), Look.S(18)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (badge != null) badge.Dispose();
            if (name != null) name.Dispose();
        }
        base.Dispose(disposing);
    }
}

// Ventana de progreso con estética Leonida/NoHope para precompilar shaders sin bloquear el panel.
class ShaderPrepForm : Form
{
    readonly TextBox output;
    readonly LeoButton cancelBtn;
    readonly Label titleLbl;
    Process proc;
    bool cancelled;

    public ShaderPrepForm(string gameDir, string console, string mode, Dictionary<string, string> env)
    {
        Text = "Precompilar shaders — NoHope v" + Program.AppVersion;
        Font = Look.Body;
        ClientSize = new Size(Look.S(760), Look.S(440));
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Look.Bg;
        ForeColor = Look.Ink;
        AutoScaleMode = AutoScaleMode.None;

        var strip = new Panel { Dock = DockStyle.Top, Height = Look.S(3), BackColor = Look.Accent };
        titleLbl = new Label
        {
            Text = "Ejecutando: vodka.exe prepare-shaders --console " + console + " --prepare-mode " + mode
                + "  (caché: " + (env.ContainsKey("LARP_CACHE_DIR") ? env["LARP_CACHE_DIR"] : "") + ")",
            Location = new Point(Look.S(16), Look.S(12)), Size = new Size(Look.S(728), Look.S(38)),
            ForeColor = Look.Ink, UseMnemonic = false,
        };
        output = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Font = Look.Letter(12, FontStyle.Regular, "Consolas", "Courier New"),
            Location = new Point(Look.S(16), Look.S(54)), Size = new Size(Look.S(728), Look.S(330)),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Look.Surface, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle,
        };
        cancelBtn = new LeoButton
        {
            Text = "Cancelar", Location = new Point(Look.S(634), Look.S(396)), Size = new Size(Look.S(110), Look.S(32)),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
        };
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

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Look.DarkTitle(this); }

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
            if (proc == null) { Append("No se pudo iniciar vodka.exe."); cancelBtn.Text = "Cerrar"; return; }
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

    protected override void Dispose(bool disposing)
    {
        if (disposing && proc != null) { try { proc.Dispose(); } catch { } proc = null; }
        base.Dispose(disposing);
    }
}

// Test de PC (BETA): analiza hardware real + micro-test sintético de CPU y disco (100 % offline)
// y propone una configuración recomendada lista para aplicar con 1 clic.
static class PcAnalyzer
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    struct StoragePropertyQuery { public int PropertyId; public int QueryType; public byte AdditionalParameters; }

    [StructLayout(LayoutKind.Sequential)]
    struct DeviceSeekPenaltyDescriptor { public uint Version; public uint Size; [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr h, uint code, ref StoragePropertyQuery inp, int inSize, out DeviceSeekPenaltyDescriptor outp, int outSize, out int ret, IntPtr ov);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);

    public static bool? TryDetectHdd(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return null;
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':' || !char.IsLetter(root[0])) return null;
            IntPtr h = CreateFile(@"\\.\" + char.ToUpperInvariant(root[0]) + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return null;
            try
            {
                var q = new StoragePropertyQuery { PropertyId = 7, QueryType = 0, AdditionalParameters = 0 };
                DeviceSeekPenaltyDescriptor d;
                int ret;
                bool ok = DeviceIoControl(h, 0x2D1400u, ref q, Marshal.SizeOf(typeof(StoragePropertyQuery)), out d, Marshal.SizeOf(typeof(DeviceSeekPenaltyDescriptor)), out ret, IntPtr.Zero);
                if (ok && ret >= 9 && d.Version > 0 && d.Size >= 9) return d.IncursSeekPenalty;
            }
            finally { CloseHandle(h); }
        }
        catch { }
        return null;
    }

    public class Report
    {
        public string CpuName = "Desconocido", CpuTier = "Medio";
        public int CpuThreads;
        public double CpuSingleScore, CpuMultiScore;
        public string GpuName = "No detectada", GpuArch = "";
        public double VramGb;
        public bool Nvidia;
        public double RamTotalGb, RamAvailGb;
        public string DiskTier = "SSD", DiskDetail = "";
        public double DiskReadMbSec;
        public string GameDriveLabel = "", GameStorage = "unknown", GameFreeBucket = "healthy";
        public double GameFreeGb;
        public string CacheDiskTier = "", CacheDriveLabel = "", CacheStorage = "unknown", CacheFreeBucket = "healthy";
        public double CacheFreeGb;
        public bool CacheDiskKnown, CacheOnHdd;
        public int ScreenW, ScreenH, ScreenHz;

        // Recomendación generada según el perfil de consola elegido
        public string TargetConsole = "series-s";
        public string Summary = "";
        public bool VramWarning;
        public string RecConsole = "series-s";
        public string RecPresetId = "factory-perf";
        public string RecPresetLabel = "Estándar 0.9.2";
        public string RecDstorageCacheGb = null;
        public string RecUpscaler = "default";
        public string RecUpscalerMode = "quality";
        public string RecFrameGen = "2x";
        public string RecFrameGenEngine = "default";
        public string RecUseMfg = "1";
        public string RecDlssInt8 = "";
        public string RecReflex = "default";
        public string RecRayReconstruction = "default";
        public string RecTextureDetail = "full";
        public string RecDrawScale = "default";
        public string RecCrowdDensity = "default";
        public string RecTrafficDensity = "default";
        public string RecFrameRate = "60";
        public string RecSteadierSound = "0";
        public string RecCloseOnLaunch = "1";
        public string RecBoostPriority = "1";
        public BenchDb.MatchResult BestMatch;
        public readonly List<string> Notes = new List<string>();
    }

    public static double FreeGbOf(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return 0;
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return 0;
            return new DriveInfo(root).AvailableFreeSpace / 1073741824.0;
        }
        catch { return 0; }
    }

    public static string FreeBucket(double freeGb)
    {
        if (freeGb <= 0) return "healthy";
        if (freeGb < 15.0) return "critical";
        if (freeGb < 35.0) return "tight";
        return "healthy";
    }

    public static string FreeBucketLabel(string bucket)
    {
        if (bucket == "critical") return "Crítico (<15 GB)";
        if (bucket == "tight") return "Justo (15–35 GB)";
        return "Holgado";
    }

    public static Report QuickSnapshot(string gameDir, string cacheDir, List<Gpu.Adapter> gpus, string targetConsole)
    {
        var r = new Report { CpuThreads = Environment.ProcessorCount };
        r.CpuName = ReadCpuName();
        ReadRam(out r.RamTotalGb, out r.RamAvailGb);
        Gpu.PrimaryMode(out r.ScreenW, out r.ScreenH, out r.ScreenHz);
        Gpu.Adapter best = gpus == null ? null : gpus.OrderByDescending(a => a.VramGb).FirstOrDefault();
        if (best != null)
        {
            r.GpuName = best.Name;
            r.VramGb = best.VramGb;
            r.Nvidia = best.Nvidia;
            r.GpuArch = best.Nvidia ? Gpu.Architecture(best.Name) : "";
        }
        FillStorageInfo(r, gameDir, cacheDir);
        BuildRecommendation(r, targetConsole);
        return r;
    }

    static void FillStorageInfo(Report r, string gameDir, string cacheDir)
    {
        string gameProbePath = !string.IsNullOrEmpty(gameDir) ? gameDir : (!string.IsNullOrEmpty(cacheDir) ? cacheDir : Program.Here);
        try { r.GameDriveLabel = (Path.GetPathRoot(gameProbePath) ?? "").TrimEnd('\\'); } catch { r.GameDriveLabel = ""; }
        r.GameFreeGb = FreeGbOf(gameProbePath);
        r.GameFreeBucket = FreeBucket(r.GameFreeGb);
        bool? gameHdd = TryDetectHdd(gameProbePath);
        if (gameHdd == true) { r.DiskTier = "Disco mecánico / HDD"; r.GameStorage = "hdd"; }
        else if (gameHdd == false) { r.DiskTier = r.DiskReadMbSec >= 900 ? "NVMe / SSD rápido" : "SSD SATA / NVMe"; r.GameStorage = "ssd"; }
        else if (r.DiskReadMbSec >= 900) { r.DiskTier = "NVMe / SSD rápido"; r.GameStorage = "ssd"; }
        else if (r.DiskReadMbSec >= 240) { r.DiskTier = "SSD SATA / NVMe"; r.GameStorage = "ssd"; }
        else if (r.DiskReadMbSec > 0) { r.DiskTier = "Disco lento / HDD"; r.GameStorage = "hdd"; }
        else { r.DiskTier = "No medido"; r.GameStorage = "unknown"; }

        string cachePath = !string.IsNullOrEmpty(cacheDir) ? cacheDir : Program.Here;
        try { r.CacheDriveLabel = (Path.GetPathRoot(cachePath) ?? "").TrimEnd('\\'); } catch { r.CacheDriveLabel = ""; }
        r.CacheFreeGb = FreeGbOf(cachePath);
        r.CacheFreeBucket = FreeBucket(r.CacheFreeGb);
        bool? cacheHdd = TryDetectHdd(cachePath);
        if (cacheHdd.HasValue)
        {
            r.CacheDiskKnown = true;
            r.CacheOnHdd = cacheHdd.Value;
            r.CacheStorage = cacheHdd.Value ? "hdd" : "ssd";
            r.CacheDiskTier = cacheHdd.Value ? "HDD (mecánico)" : "SSD";
        }
        else if (r.CacheDriveLabel != "" && r.DiskDetail.StartsWith(r.CacheDriveLabel, StringComparison.OrdinalIgnoreCase) && r.DiskReadMbSec > 0 && r.DiskReadMbSec < 220)
        {
            r.CacheOnHdd = true;
            r.CacheStorage = "hdd";
            r.CacheDiskTier = "Disco lento / HDD";
        }
        else
        {
            r.CacheStorage = r.GameDriveLabel != "" && r.GameDriveLabel.Equals(r.CacheDriveLabel, StringComparison.OrdinalIgnoreCase) ? r.GameStorage : "unknown";
        }
    }

    public static string ConsoleLabel(string id)
    {
        if (id == Ps5Pro.Id) return "PS5 Pro";
        if (id == "series-x") return "Series X";
        return "Series S";
    }

    public static string ReadCpuNamePublic() { return ReadCpuName(); }

    static string ReadCpuName()
    {
        try
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                if (key != null)
                {
                    object val = key.GetValue("ProcessorNameString");
                    if (val != null) return Regex.Replace(val.ToString().Trim(), @"\s+", " ");
                }
            }
        }
        catch { }
        return "CPU (" + Environment.ProcessorCount + " hilos)";
    }

    static void ReadRam(out double totalGb, out double availGb)
    {
        totalGb = 0; availGb = 0;
        try
        {
            var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
            if (GlobalMemoryStatusEx(ref mem))
            {
                totalGb = mem.TotalPhys / 1073741824.0;
                availGb = mem.AvailPhys / 1073741824.0;
            }
        }
        catch { }
    }

    public static double ReadRamTotalGb()
    {
        double total, avail;
        ReadRam(out total, out avail);
        return total;
    }

    static int diskProbePass;

    static double RunCpuKernel(int durationMs, Func<bool> isCancelled)
    {
        var sw = Stopwatch.StartNew();
        long iters = 0;
        double acc = 1.0001;
        uint x = 2463534242u;
        while (sw.ElapsedMilliseconds < durationMs)
        {
            if (isCancelled != null && isCancelled()) break;
            for (int i = 0; i < 4096; i++)
            {
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                acc = acc * 1.0000003 + (x & 1023) * 0.000001;
                if (acc > 1e6) acc *= 1e-6;
            }
            iters++;
        }
        if (acc < 0) iters++;   // evita que el JIT elimine el cálculo
        return iters / Math.Max(0.05, sw.Elapsed.TotalSeconds);
    }

    static double RunDiskProbe(string gameDir, string cacheDir, Func<bool> isCancelled, out string detail)
    {
        detail = "";
        try
        {
            if (isCancelled != null && isCancelled()) return 0;
            string probeFile = "";
            if (!string.IsNullOrEmpty(gameDir))
            {
                string rpf = Path.Combine(gameDir, "appdata0.rpf");
                if (File.Exists(rpf)) probeFile = rpf;
            }

            const int MaxRead = 24 * 1024 * 1024;
            byte[] buf = new byte[1024 * 1024];
            long totalRead = 0;
            string actualPath = probeFile;
            var sw = Stopwatch.StartNew();
            if (probeFile != "")
            {
                int pass = Interlocked.Increment(ref diskProbePass) - 1;
                using (var fs = new FileStream(probeFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, buf.Length, FileOptions.SequentialScan))
                {
                    if (fs.Length > MaxRead * 2L)
                    {
                        long maxOffset = fs.Length - MaxRead;
                        long offset = ((long)(pass % 8) * MaxRead) % Math.Max(1L, maxOffset);
                        fs.Seek(offset, SeekOrigin.Begin);
                    }
                    int n;
                    while (totalRead < MaxRead && (isCancelled == null || !isCancelled()) && (n = fs.Read(buf, 0, buf.Length)) > 0) totalRead += n;
                }
            }
            else
            {
                string baseDir = !string.IsNullOrEmpty(cacheDir) && Directory.Exists(cacheDir) ? cacheDir
                    : Directory.Exists(Program.Here) ? Program.Here : Path.GetTempPath();
                string fileName = "nohope_disk_probe_" + Process.GetCurrentProcess().Id + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                string tmp = Path.Combine(baseDir, fileName);
                try
                {
                    for (int i = 0; i < buf.Length; i++) buf[i] = (byte)(i * 31);
                    try
                    {
                        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, buf.Length, FileOptions.WriteThrough))
                            for (int m = 0; m < 8 && (isCancelled == null || !isCancelled()); m++) fs.Write(buf, 0, buf.Length);
                    }
                    catch
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        tmp = Path.Combine(Path.GetTempPath(), fileName);
                        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, buf.Length, FileOptions.WriteThrough))
                            for (int m = 0; m < 8 && (isCancelled == null || !isCancelled()); m++) fs.Write(buf, 0, buf.Length);
                    }
                    actualPath = tmp;
                    sw.Restart();
                    using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length, FileOptions.SequentialScan))
                    {
                        int n;
                        while ((isCancelled == null || !isCancelled()) && (n = fs.Read(buf, 0, buf.Length)) > 0) totalRead += n;
                    }
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
            sw.Stop();
            string root = !string.IsNullOrEmpty(actualPath) ? Path.GetPathRoot(actualPath) : Path.GetPathRoot(Program.Here);
            double freeGb = 0;
            if (!string.IsNullOrEmpty(root))
            {
                try { freeGb = new DriveInfo(root).AvailableFreeSpace / 1073741824.0; }
                catch { }
            }
            double mbSec = totalRead <= 0 ? 0 : (totalRead / 1048576.0) / Math.Max(0.005, sw.Elapsed.TotalSeconds);
            detail = (root ?? "").TrimEnd('\\') + (freeGb > 0 ? " · " + freeGb.ToString("0.0") + " GB libres" : "");
            return mbSec;
        }
        catch { return 0; }
    }

    public static Report Run(string gameDir, string cacheDir, List<Gpu.Adapter> gpus, string targetConsole, Func<bool> isCancelled, Action<int, string> progress)
    {
        var r = new Report { CpuThreads = Environment.ProcessorCount };
        progress(10, "Leyendo procesador, memoria y monitor…");
        r.CpuName = ReadCpuName();
        ReadRam(out r.RamTotalGb, out r.RamAvailGb);
        Gpu.PrimaryMode(out r.ScreenW, out r.ScreenH, out r.ScreenHz);

        Gpu.Adapter best = gpus == null ? null : gpus.OrderByDescending(a => a.VramGb).FirstOrDefault();
        if (best != null)
        {
            r.GpuName = best.Name;
            r.VramGb = best.VramGb;
            r.Nvidia = best.Nvidia;
            r.GpuArch = best.Nvidia ? Gpu.Architecture(best.Name) : "";
        }

        if (isCancelled != null && isCancelled()) return r;
        progress(32, "Ejecutando micro-test de CPU (1 hilo)…");
        r.CpuSingleScore = RunCpuKernel(320, isCancelled);

        if (isCancelled != null && isCancelled()) return r;
        progress(58, "Ejecutando micro-test de CPU (" + r.CpuThreads + " hilos)…");
        int workers = Math.Max(1, Math.Min(r.CpuThreads, 32));
        double[] scores = new double[workers];
        var threads = new Thread[workers];
        for (int i = 0; i < workers; i++)
        {
            int idx = i;
            threads[i] = new Thread(() => { scores[idx] = RunCpuKernel(340, isCancelled); }) { IsBackground = true };
            threads[i].Start();
        }
        for (int i = 0; i < workers; i++) threads[i].Join();
        r.CpuMultiScore = scores.Sum();

        if (r.CpuThreads >= 16 && r.CpuSingleScore >= 36000) r.CpuTier = "Muy alto";
        else if (r.CpuThreads >= 12 && r.CpuSingleScore >= 24000) r.CpuTier = "Alto";
        else if (r.CpuThreads >= 8) r.CpuTier = "Medio";
        else r.CpuTier = "Básico";

        if (isCancelled != null && isCancelled()) return r;
        progress(82, "Probando velocidad y tipo de disco (juego y caché)…");
        r.DiskReadMbSec = RunDiskProbe(gameDir, cacheDir, isCancelled, out r.DiskDetail);
        FillStorageInfo(r, gameDir, cacheDir);

        if (isCancelled != null && isCancelled()) return r;
        progress(95, "Calculando configuración para " + ConsoleLabel(targetConsole) + "…");
        BuildRecommendation(r, targetConsole);
        progress(100, "Análisis completado.");
        return r;
    }

    public static void BuildRecommendation(Report r, string targetConsole)
    {
        r.Notes.Clear();
        r.VramWarning = false;
        string target = targetConsole == Ps5Pro.Id ? Ps5Pro.Id : targetConsole == "series-x" ? "series-x" : "series-s";
        r.TargetConsole = target;
        r.RecConsole = target;
        r.RecDstorageCacheGb = null;
        r.RecDrawScale = "default";
        r.RecCrowdDensity = "default";
        r.RecTrafficDensity = "default";
        r.RecRayReconstruction = "default";

        bool isPro = target == Ps5Pro.Id;
        bool isX = target == "series-x";
        bool streamline = Program.Exists(@"streamline\sl.interposer.dll");
        bool hasMfg = Program.Exists(@"mfg\MFGUnlocker.dll");
        bool hasInt8 = Program.Exists(@"dlss-int8\dlssg_sm86.dll");
        bool hasFsr = Program.Exists(@"fsr\amd_fidelityfx_loader_dx12.dll");
        bool hasDlssd = Program.Exists(@"dlss\nvngx_dlssd.dll");
        bool adaOrNewer = r.GpuArch == "ada" || r.GpuArch == "blackwell";
        bool oldRtx = r.GpuArch == "turing" || r.GpuArch == "ampere";

        // 1. Evaluar viabilidad de VRAM y elegir preset de rendimiento NoHope según la consola elegida
        if (isPro && r.VramGb > 0 && r.VramGb < 11.5)
        {
            r.VramWarning = true;
            r.Notes.Add("AVISO VRAM: PS5 Pro exige al menos 12 GB de VRAM y tu GPU tiene " + r.VramGb.ToString("0.0") + " GB. Se ajustaron texturas y ahorro de VRAM; si notas cierres, prueba Series X o Series S.");
        }
        else if (isX && r.VramGb > 0 && r.VramGb < 10.5)
        {
            r.VramWarning = true;
            r.Notes.Add("AVISO VRAM: Series X consume ~2–3 GB más que Series S (tu GPU tiene " + r.VramGb.ToString("0.0") + " GB). Se recortan texturas y reescalado para mantener estabilidad.");
        }

        if (r.VramGb >= 11.5 && r.RamTotalGb >= 23.0)   // 24 GB instalados
        {
            r.RecPresetId = "vram-12gb-opt";
            string diskTag = r.CacheOnHdd ? "HDD" : "SSD";
            r.RecPresetLabel = (r.VramGb >= 15.0 ? "GPU 16 GB+ VRAM" : "GPU 12 GB+ VRAM") + " · " + diskTag + " (0 % pérdida)";
            r.RecSteadierSound = "1";
            string heapNote = r.VramGb >= 15.0 ? "heaps Auto" : "heaps 32 MiB";
            if (isPro)
                r.Notes.Add("PS5 Pro + Fase 1 optimizada (" + heapNote + ", reserva/mips/Reflex Auto): ahorra ~1.4 GB de VRAM sin pérdida visual.");
            else if (isX)
                r.Notes.Add("Series X + Fase 1 optimizada: mayor detalle visual con " + heapNote + ", reserva dinámica Auto y audio estable DualSense.");
            else
                r.Notes.Add("Series S + Fase 1 optimizada: combinación ganadora en VIrage (+FPS reales, −1.4 GB VRAM, 0 % pérdida visual).");
            if (r.CpuThreads <= 16 && (isX || isPro))
                r.Notes.Add("Con " + r.CpuThreads + " hilos de CPU, " + ConsoleLabel(target) + " exige más a la CPU en conducción rápida que Series S; Fase 1 ayuda a suavizar los mínimos.");
        }
        else if (r.VramGb >= (isPro || isX ? 9.5 : 8.5) && r.CpuThreads >= 12)
        {
            r.RecPresetId = "cpu-disk-opt";
            r.RecPresetLabel = "Menos CPU + Disco";
            r.RecSteadierSound = "1";
            r.Notes.Add("VRAM intermedia (" + r.VramGb.ToString("0.0") + " GB) para " + ConsoleLabel(target) + ": se recomienda Menos CPU + Disco para contener CPU y memoria.");
        }
        else if (r.VramGb > 0)
        {
            r.RecPresetId = "vram-save";
            r.RecPresetLabel = "Ahorro VRAM (8 GB)";
            r.RecSteadierSound = r.CpuThreads <= 16 ? "1" : "0";
            r.Notes.Add("VRAM ajustada (" + r.VramGb.ToString("0.0") + " GB): se activa Ahorro VRAM (desalojo rápido de texturas inactivas y ahorro en menús).");
        }
        else
        {
            r.RecPresetId = "cpu-disk-opt";
            r.RecPresetLabel = "Menos CPU + Disco";
            r.RecSteadierSound = "1";
            r.Notes.Add("No se pudo leer la VRAM dedicada exacta; se sugiere perfil conservador Menos CPU + Disco.");
        }

        // 2. Reescalador, modo y Ray Reconstruction según consola + resolución + VRAM
        r.RecUpscaler = r.Nvidia ? "dlss" : "fsr";
        if (isPro)
        {
            if (r.ScreenH >= 2160) r.RecUpscalerMode = r.VramGb >= 15.5 ? "balanced" : "performance";
            else if (r.ScreenH >= 1440) r.RecUpscalerMode = r.VramGb >= 15.0 ? "quality" : (r.VramGb >= 11.5 ? "balanced" : "performance");
            else r.RecUpscalerMode = r.VramGb <= 0 || r.VramGb >= 11.5 ? "quality" : "balanced";

            if (r.Nvidia && hasDlssd && (r.VramGb <= 0 || r.VramGb >= 10.5))
            {
                r.RecRayReconstruction = "on";
                r.Notes.Add("PS5 Pro en NVIDIA: Ray Reconstruction activado (dlss\\nvngx_dlssd.dll detectada).");
            }
            else if (r.Nvidia && !hasDlssd)
            {
                r.RecRayReconstruction = "default";
                r.Notes.Add("Falta dlss\\nvngx_dlssd.dll: PS5 Pro funcionará sin Ray Reconstruction hasta que añadas esa DLL.");
            }
            else
            {
                r.RecRayReconstruction = "off";
            }
        }
        else if (isX)
        {
            if (r.ScreenH >= 2160) r.RecUpscalerMode = r.VramGb >= 15.5 ? "balanced" : "performance";
            else if (r.ScreenH >= 1440) r.RecUpscalerMode = r.VramGb >= 15.0 ? "quality" : (r.VramGb >= 10.0 ? "balanced" : "performance");
            else r.RecUpscalerMode = r.VramGb <= 0 || r.VramGb >= 10.0 ? "quality" : "balanced";
        }
        else
        {
            if (r.ScreenH >= 2160) r.RecUpscalerMode = r.VramGb >= 15.0 ? "balanced" : "performance";
            else if (r.ScreenH >= 1440) r.RecUpscalerMode = r.VramGb >= 10.0 ? "quality" : "balanced";
            else r.RecUpscalerMode = r.VramGb <= 0 || r.VramGb >= 7.0 ? "quality" : "balanced";
        }

        // 3. Generación de fotogramas y Reflex (cuidando el techo de VRAM en PS5 Pro / Series X)
        bool tightVramForMfg = (isPro || isX) && r.VramGb > 0 && r.VramGb < 10.5;
        if (r.Nvidia && streamline && adaOrNewer)
        {
            r.RecFrameGenEngine = "dlss";
            if (!tightVramForMfg && r.ScreenHz >= 144 && (r.GpuArch == "blackwell" || hasMfg)) { r.RecFrameGen = "4x"; r.RecUseMfg = r.GpuArch == "ada" ? "1" : "0"; }
            else if (!tightVramForMfg && r.ScreenHz >= 100 && (r.GpuArch == "blackwell" || hasMfg)) { r.RecFrameGen = "3x"; r.RecUseMfg = r.GpuArch == "ada" ? "1" : "0"; }
            else { r.RecFrameGen = "2x"; r.RecUseMfg = "0"; }
            r.RecDlssInt8 = "";
            r.RecReflex = isPro ? "boost" : "on";
            r.Notes.Add("RTX " + (r.GpuArch == "blackwell" ? "50" : "40") + " + monitor " + r.ScreenHz + " Hz: DLSS FG " + r.RecFrameGen + " + Reflex " + (isPro ? "Boost." : "On."));
        }
        else if (r.Nvidia && streamline && oldRtx && (hasMfg || hasInt8))
        {
            r.RecFrameGenEngine = "dlss";
            r.RecFrameGen = "2x";
            r.RecReflex = isPro ? "boost" : "on";
            if (hasInt8 && !hasMfg) { r.RecDlssInt8 = "auto-precision"; r.RecUseMfg = "0"; }
            else { r.RecDlssInt8 = ""; r.RecUseMfg = "1"; }
            r.Notes.Add("RTX 20/30 con acelerador local: DLSS FG 2x + Reflex " + (isPro ? "Boost." : "On."));
        }
        else if (hasFsr)
        {
            r.RecFrameGenEngine = "fsr";
            r.RecFrameGen = (isPro && r.VramGb > 0 && r.VramGb < 7.5) ? "off" : "2x";
            r.RecUseMfg = "0";
            r.RecDlssInt8 = "";
            r.RecReflex = r.Nvidia ? (isPro ? "boost" : "on") : "default";
            if (r.RecFrameGen == "2x") r.Notes.Add("Se recomienda FSR FG 2x para mayor fluidez visual.");
            else r.Notes.Add("Con < 7.5 GB de VRAM en PS5 Pro se desactiva FG para evitar desbordamiento.");
        }
        else
        {
            r.RecFrameGenEngine = "default";
            r.RecFrameGen = "off";
            r.RecUseMfg = "0";
            r.RecDlssInt8 = "";
            r.RecReflex = r.Nvidia ? (isPro ? "boost" : "on") : "default";
            r.Notes.Add("No se encontraron DLLs locales de Streamline ni FSR: Frame Generation desactivado por seguridad.");
        }

        // 4. Texturas, densidad de mundo y tope de FPS
        if (isPro)
            r.RecTextureDetail = r.VramGb <= 0 || r.VramGb >= 11.5 ? "full" : (r.VramGb >= 8.5 ? "1 level down" : "2 levels down");
        else if (isX)
            r.RecTextureDetail = r.VramGb <= 0 || r.VramGb >= 11.0 ? "full" : (r.VramGb >= 8.0 ? "1 level down" : "2 levels down");
        else
            r.RecTextureDetail = r.VramGb <= 0 || r.VramGb >= 8.0 ? "full" : (r.VramGb >= 6.0 ? "1 level down" : "2 levels down");

        if (r.CpuThreads < 8 || ((isX || isPro) && r.CpuThreads < 12))
        {
            r.RecDrawScale = "80%";
            r.RecCrowdDensity = "75%";
            r.RecTrafficDensity = "75%";
            r.Notes.Add("CPU con " + r.CpuThreads + " hilos en " + ConsoleLabel(target) + ": bajar dibujado (80 %) y densidad (75 %) evita tirones en la ciudad.");
        }

        r.RecFrameRate = r.ScreenHz >= 100 ? "120" : "60";

        if (r.CacheOnHdd)
        {
            r.RecDstorageCacheGb = "0";
            r.Notes.Add("Caché en HDD detectada (" + r.CacheDriveLabel + "): se fija LARP_DSTORAGE_CACHE_GB=0 para evitar tirones de lectura/escritura al conducir.");
        }
        else if (r.RecPresetId == "vram-12gb-opt")
        {
            r.RecDstorageCacheGb = "";
            if (r.CacheDiskKnown)
                r.Notes.Add("Caché en SSD (" + r.CacheDriveLabel + "): BCPack en disco queda en Auto (16 GB) para acelerar cargas entre sesiones.");
        }
        if (r.GameFreeBucket == "critical" || r.CacheFreeBucket == "critical")
        {
            string lowDrive = r.GameFreeBucket == "critical" ? r.GameDriveLabel : r.CacheDriveLabel;
            double lowGb = r.GameFreeBucket == "critical" ? r.GameFreeGb : r.CacheFreeGb;
            r.Notes.Add("ALERTA ESPACIO LIBRE (" + lowDrive + " · " + lowGb.ToString("0.0") + " GB libres < 15 GB): en pruebas reales un disco casi lleno provocó cinemáticas borrosas, texturas plastilina y CPU al 100 %. Mueve la caché/shaders a otro disco en Avanzado (si es HDD, deja LARP_DSTORAGE_CACHE_GB=0).");
        }
        if (r.DiskReadMbSec > 0 && r.DiskReadMbSec < 240 && !r.CacheOnHdd)
            r.Notes.Add("Lectura de disco moderada/lenta: evita mover la carpeta del juego a un HDD y mantén caché Zlib en RAM.");

        r.BestMatch = BenchDb.FindBestMatch(r);

        r.Summary = (r.VramWarning ? "⚠ " : "") + ConsoleLabel(target)
            + " · " + r.RecPresetLabel
            + " · " + r.RecUpscaler.ToUpperInvariant() + " " + Preset.ModeName(r.RecUpscalerMode)
            + " · FG " + r.RecFrameGen;
    }
}

// Catálogo local 100 % offline de PCs probados (benchmarks-db.json), motor de
// similitud con compuertas de seguridad, generador anónimo opt-in y curador.
static class BenchDb
{
    public const string RepoNewIssueUrl = "https://github.com/FR4NK1ECS/NoHope/issues/new";
    static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    static readonly Regex PathLeakRx = new Regex(@"([A-Za-z]:[\\/]|[\\/]Users[\\/]|/home/|\\\\[A-Za-z0-9_.-]+\\)", RegexOptions.IgnoreCase);

    public class Entry
    {
        public string Id = "", VodkaVersion = "0.9.2", Source = "manual_f9", DateUtc = "";
        public int RunsCount = 1;
        public string CpuLabel = "", CpuFamily = "", GpuVendor = "", GpuArch = "", GpuLabel = "";
        public int CpuCores;
        public double CpuSingleScore, VramGb;
        public int RamGb;
        public string GameStorage = "unknown", CacheStorage = "unknown";
        public string GameFreeBucket = "healthy", CacheFreeBucket = "healthy";
        public string Console = "series-s", OutputRes = "1920x1080", Upscaler = "dlss", UpscalerMode = "quality", FgEffective = "off";
        public string PresetId = "vram-12gb-opt", CacheOverride = "";
        public double AvgFps, Low1PctFps, WorstMs, ReflexStallsMs;
        public int Hitches50Ms, VramPeakMb, RamPeakMb;
        public string Stutter = "ninguno";
        public readonly List<string> Notes = new List<string>();
    }

    public class MatchResult
    {
        public Entry Entry;
        public int Score;
        public string TierLabel = "Sin referencia cercana", TierKind = "low";
        public bool CanApply, VramGateBlocked, VendorDiff, StorageDiff;
        public readonly List<string> DiffLines = new List<string>();
        public int DbCount;
    }

    public static string DbPath { get { return Path.Combine(Program.Here, "benchmarks-db.json"); } }

    public static string DevDbPath
    {
        get
        {
            try
            {
                string parent = Path.GetFullPath(Path.Combine(Program.Here, ".."));
                string p = Path.Combine(parent, "main-loader", "benchmarks-db.json");
                return File.Exists(p) ? p : null;
            }
            catch { return null; }
        }
    }

    public static int Count() { return Load().Count; }

    static string Str(IDictionary<string, object> d, string k, string def = "")
    {
        object v;
        return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture).Trim() : def;
    }

    static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }

    static double Num(IDictionary<string, object> d, string k, double def = 0)
    {
        object v;
        if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        double parsed;
        if (!double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return def;
        return Finite(parsed) ? parsed : def;
    }

    static int IntVal(IDictionary<string, object> d, string k, int def = 0)
    {
        return (int)Math.Round(Num(d, k, def));
    }

    public static bool ContainsPersonalPath(string s)
    {
        return !string.IsNullOrEmpty(s) && PathLeakRx.IsMatch(s);
    }

    public static string DetectCpuFamily(string cpuName)
    {
        string s = (cpuName ?? "").ToLowerInvariant();
        if (s.Contains("x3d")) return "amd_x3d";
        if (s.Contains("ryzen") || s.Contains("amd")) return "amd";
        if (s.Contains("intel") || s.Contains("core")) return "intel";
        return "other";
    }

    public static string DetectGpuVendor(string gpuName, bool nvidiaHint)
    {
        string s = (gpuName ?? "").ToLowerInvariant();
        if (nvidiaHint || s.Contains("nvidia") || s.Contains("geforce") || s.Contains("rtx") || s.Contains("gtx")) return "nvidia";
        if (s.Contains("radeon") || s.Contains("amd") || s.Contains("rx ")) return "amd";
        if (s.Contains("intel") || s.Contains("arc")) return "intel";
        return "other";
    }

    public static string CleanHwLabel(string raw, int maxLen)
    {
        string s = Regex.Replace((raw ?? "").Trim(), @"\s+", " ");
        s = Regex.Replace(s, @"(NVIDIA GeForce |AMD |Intel\(R\) |Core\(TM\) |Processor|\(R\)|\(TM\))", "", RegexOptions.IgnoreCase).Trim();
        s = Regex.Replace(s, @"\s+", " ");
        if (s.Length > maxLen) s = s.Substring(0, maxLen).Trim();
        return s;
    }

    public static bool ValidateEntry(Entry e, out List<string> errors)
    {
        errors = new List<string>();
        if (e == null) { errors.Add("Entrada vacía."); return false; }
        if (string.IsNullOrEmpty(e.CpuLabel)) errors.Add("Falta modelo de CPU.");
        if (string.IsNullOrEmpty(e.GpuLabel)) errors.Add("Falta modelo de GPU.");
        if (e.CpuCores < 1 || e.CpuCores > 256) errors.Add("Hilos de CPU fuera de rango (1–256): " + e.CpuCores);
        if (!Finite(e.CpuSingleScore) || e.CpuSingleScore < 0) errors.Add("Score de CPU inválido.");
        if (!Finite(e.VramGb) || e.VramGb < 2.0 || e.VramGb > 64.0) errors.Add("VRAM fuera de rango físico (2–64 GB): " + e.VramGb.ToString("0.0", CultureInfo.InvariantCulture));
        if (e.RamGb < 4 || e.RamGb > 512) errors.Add("RAM fuera de rango físico (4–512 GB): " + e.RamGb);
        if (!Finite(e.AvgFps) || (e.AvgFps != 0 && (e.AvgFps < 5.0 || e.AvgFps > 300.0))) errors.Add("FPS promedio fuera de rango físico (5–300): " + e.AvgFps.ToString("0.0", CultureInfo.InvariantCulture));
        if (!Finite(e.Low1PctFps) || e.Low1PctFps < 0 || (e.Low1PctFps > 0 && (e.Low1PctFps < 1.0 || e.Low1PctFps > 300.0))) errors.Add("1% low fuera de rango (1–300).");
        if (!Finite(e.WorstMs) || e.WorstMs < 0 || e.WorstMs > 5000.0) errors.Add("Peor cuadro (ms) fuera de rango.");
        if (!Finite(e.ReflexStallsMs) || e.ReflexStallsMs < -1.0 || e.ReflexStallsMs > 5000.0) errors.Add("Reflex stalls fuera de rango.");
        if (e.Hitches50Ms < 0 || e.RamPeakMb < 0) errors.Add("Contadores negativos no permitidos.");
        if (e.VramPeakMb < 0 || (e.VramPeakMb > 0 && (e.VramPeakMb < 1000 || e.VramPeakMb > 65536))) errors.Add("VRAM pico fuera de rango (1–64 GB).");
        if (e.PresetId == "vram-12gb-opt" && e.VramGb < 11.5) errors.Add("Incoherencia: preset vram-12gb-opt requiere al menos 11.5 GB de VRAM.");
        if (ContainsPersonalPath(e.CpuLabel) || ContainsPersonalPath(e.GpuLabel) || ContainsPersonalPath(e.Id)
            || e.Notes.Any(n => ContainsPersonalPath(n)))
            errors.Add("Se detectó una ruta local o dato personal no permitido.");
        return errors.Count == 0;
    }

    static Entry FromDict(IDictionary<string, object> d)
    {
        var e = new Entry
        {
            Id = Str(d, "id"),
            VodkaVersion = Str(d, "vodka_version", "0.9.2"),
            Source = Str(d, "source", "manual_f9"),
            RunsCount = Math.Max(1, IntVal(d, "runs_count", 1)),
            DateUtc = Str(d, "date_utc", DateTime.UtcNow.ToString("yyyy-MM-dd")),
            CpuLabel = Str(d, "cpu_label"),
            CpuFamily = Str(d, "cpu_family"),
            CpuCores = IntVal(d, "cpu_cores", 0),
            CpuSingleScore = Num(d, "cpu_single_score", 0),
            GpuVendor = Str(d, "gpu_vendor"),
            GpuArch = Str(d, "gpu_arch"),
            GpuLabel = Str(d, "gpu_label"),
            VramGb = Num(d, "vram_gb", 0),
            RamGb = IntVal(d, "ram_gb", 0),
            GameStorage = Str(d, "game_storage", "unknown").ToLowerInvariant(),
            CacheStorage = Str(d, "cache_storage", "unknown").ToLowerInvariant(),
            GameFreeBucket = Str(d, "game_free_bucket", "healthy").ToLowerInvariant(),
            CacheFreeBucket = Str(d, "cache_free_bucket", "healthy").ToLowerInvariant(),
            Console = Str(d, "console", "series-s").ToLowerInvariant(),
            OutputRes = Str(d, "output_res", "1920x1080"),
            Upscaler = Str(d, "upscaler", "dlss").ToLowerInvariant(),
            UpscalerMode = Str(d, "upscaler_mode", "quality").ToLowerInvariant(),
            FgEffective = Str(d, "fg_effective", "off").ToLowerInvariant(),
            PresetId = Str(d, "preset_id", "vram-12gb-opt"),
            CacheOverride = Str(d, "cache_override", ""),
            AvgFps = Num(d, "avg_fps", 0),
            Low1PctFps = Num(d, "low_1pct_fps", 0),
            WorstMs = Num(d, "worst_ms", 0),
            Hitches50Ms = IntVal(d, "hitches_50ms", 0),
            VramPeakMb = IntVal(d, "vram_peak_mb", 0),
            RamPeakMb = IntVal(d, "ram_peak_mb", 0),
            ReflexStallsMs = Num(d, "reflex_stalls_ms", 0),
            Stutter = Str(d, "stutter", "ninguno").ToLowerInvariant(),
        };
        if (e.CpuFamily == "") e.CpuFamily = DetectCpuFamily(e.CpuLabel);
        if (e.GpuVendor == "") e.GpuVendor = DetectGpuVendor(e.GpuLabel, false);
        object notesObj;
        if (d.TryGetValue("notes", out notesObj) && notesObj is IEnumerable && !(notesObj is string))
        {
            foreach (object n in (IEnumerable)notesObj)
            {
                string line = n == null ? "" : n.ToString().Trim();
                if (line != "") e.Notes.Add(line);
            }
        }
        return e;
    }

    static string Js(string s)
    {
        if (s == null) return "\"\"";
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            if (c == '\\') sb.Append("\\\\");
            else if (c == '"') sb.Append("\\\"");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\t') sb.Append("\\t");
            else if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
            else sb.Append(c);
        }
        sb.Append("\"");
        return sb.ToString();
    }

    static string Jn(double v, string fmt) { return v.ToString(fmt, CultureInfo.InvariantCulture); }

    public static string SerializeEntry(Entry e, string indent)
    {
        string i1 = indent, i2 = indent + "  ";
        var sb = new StringBuilder();
        sb.AppendLine(i1 + "{");
        sb.AppendLine(i2 + "\"id\": " + Js(e.Id) + ",");
        sb.AppendLine(i2 + "\"vodka_version\": " + Js(e.VodkaVersion) + ",");
        sb.AppendLine(i2 + "\"source\": " + Js(e.Source) + ",");
        sb.AppendLine(i2 + "\"runs_count\": " + e.RunsCount + ",");
        sb.AppendLine(i2 + "\"date_utc\": " + Js(e.DateUtc) + ",");
        sb.AppendLine(i2 + "\"cpu_label\": " + Js(e.CpuLabel) + ",");
        sb.AppendLine(i2 + "\"cpu_family\": " + Js(e.CpuFamily) + ",");
        sb.AppendLine(i2 + "\"cpu_cores\": " + e.CpuCores + ",");
        sb.AppendLine(i2 + "\"cpu_single_score\": " + Jn(Math.Round(e.CpuSingleScore), "0") + ",");
        sb.AppendLine(i2 + "\"gpu_vendor\": " + Js(e.GpuVendor) + ",");
        sb.AppendLine(i2 + "\"gpu_arch\": " + Js(e.GpuArch) + ",");
        sb.AppendLine(i2 + "\"gpu_label\": " + Js(e.GpuLabel) + ",");
        sb.AppendLine(i2 + "\"vram_gb\": " + Jn(e.VramGb, "0.0") + ",");
        sb.AppendLine(i2 + "\"ram_gb\": " + e.RamGb + ",");
        sb.AppendLine(i2 + "\"game_storage\": " + Js(e.GameStorage) + ",");
        sb.AppendLine(i2 + "\"cache_storage\": " + Js(e.CacheStorage) + ",");
        sb.AppendLine(i2 + "\"game_free_bucket\": " + Js(e.GameFreeBucket) + ",");
        sb.AppendLine(i2 + "\"cache_free_bucket\": " + Js(e.CacheFreeBucket) + ",");
        sb.AppendLine(i2 + "\"console\": " + Js(e.Console) + ",");
        sb.AppendLine(i2 + "\"output_res\": " + Js(e.OutputRes) + ",");
        sb.AppendLine(i2 + "\"upscaler\": " + Js(e.Upscaler) + ",");
        sb.AppendLine(i2 + "\"upscaler_mode\": " + Js(e.UpscalerMode) + ",");
        sb.AppendLine(i2 + "\"fg_effective\": " + Js(e.FgEffective) + ",");
        sb.AppendLine(i2 + "\"preset_id\": " + Js(e.PresetId) + ",");
        sb.AppendLine(i2 + "\"cache_override\": " + Js(e.CacheOverride) + ",");
        sb.AppendLine(i2 + "\"avg_fps\": " + Jn(e.AvgFps, "0.00") + ",");
        sb.AppendLine(i2 + "\"low_1pct_fps\": " + Jn(e.Low1PctFps, "0.00") + ",");
        sb.AppendLine(i2 + "\"worst_ms\": " + Jn(e.WorstMs, "0.00") + ",");
        sb.AppendLine(i2 + "\"hitches_50ms\": " + e.Hitches50Ms + ",");
        sb.AppendLine(i2 + "\"vram_peak_mb\": " + e.VramPeakMb + ",");
        sb.AppendLine(i2 + "\"ram_peak_mb\": " + e.RamPeakMb + ",");
        sb.AppendLine(i2 + "\"reflex_stalls_ms\": " + Jn(e.ReflexStallsMs, "0.0") + ",");
        sb.AppendLine(i2 + "\"stutter\": " + Js(e.Stutter) + ",");
        if (e.Notes.Count == 0)
            sb.AppendLine(i2 + "\"notes\": []");
        else
        {
            sb.AppendLine(i2 + "\"notes\": [");
            for (int k = 0; k < e.Notes.Count; k++)
                sb.AppendLine(i2 + "  " + Js(e.Notes[k]) + (k + 1 < e.Notes.Count ? "," : ""));
            sb.AppendLine(i2 + "]");
        }
        sb.Append(i1 + "}");
        return sb.ToString();
    }

    public static List<Entry> Load()
    {
        string path = File.Exists(DbPath) ? DbPath : DevDbPath;
        return LoadFrom(path);
    }

    public static List<Entry> LoadStrict(string path)
    {
        var list = new List<Entry>();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return list;
        string raw = File.ReadAllText(path, Encoding.UTF8);
        var ser = new JavaScriptSerializer();
        var root = ser.DeserializeObject(raw) as IDictionary<string, object>;
        if (root == null) throw new InvalidDataException("El archivo benchmarks-db.json no contiene un objeto JSON válido.");
        object arrObj;
        if (!root.TryGetValue("entries", out arrObj) || !(arrObj is IEnumerable))
            throw new InvalidDataException("Falta el arreglo «entries» en benchmarks-db.json.");
        foreach (object item in (IEnumerable)arrObj)
        {
            var d = item as IDictionary<string, object>;
            if (d == null) continue;
            Entry e = FromDict(d);
            List<string> errs;
            if (ValidateEntry(e, out errs)) list.Add(e);
        }
        return list;
    }

    public static List<Entry> LoadFrom(string path)
    {
        try { return LoadStrict(path); }
        catch { return new List<Entry>(); }
    }

    public static void SaveAll(List<Entry> entries, bool alsoSyncDev)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"schema_version\": 1,");
        sb.AppendLine("  \"updated_utc\": " + Js(DateTime.UtcNow.ToString("yyyy-MM-dd")) + ",");
        sb.AppendLine("  \"entries\": [");
        for (int i = 0; i < entries.Count; i++)
            sb.AppendLine(SerializeEntry(entries[i], "    ") + (i + 1 < entries.Count ? "," : ""));
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        byte[] bytes = Utf8NoBom.GetBytes(sb.ToString());
        Program.AtomicWriteBytes(DbPath, bytes, false);
        if (alsoSyncDev && !string.IsNullOrEmpty(DevDbPath) && !string.Equals(DevDbPath, DbPath, StringComparison.OrdinalIgnoreCase))
            Program.AtomicWriteBytes(DevDbPath, bytes, false);
    }

    static int VramTier(double gb)
    {
        if (gb <= 0) return -1;
        if (gb < 6.0) return 0;      // 4 GB
        if (gb < 9.5) return 1;      // 6–8 GB
        if (gb < 11.5) return 2;     // 10 GB
        if (gb < 15.0) return 3;     // 12 GB
        return 4;                    // 16 GB+
    }

    static int RamTier(double gb)
    {
        if (gb <= 0) return -1;
        if (gb < 23.0) return 0;     // <= 16 GB
        if (gb < 46.0) return 1;     // 24–32 GB
        return 2;                    // 48 GB+
    }

    static int ThreadTier(int t)
    {
        if (t <= 8) return 0;
        if (t <= 12) return 1;
        if (t <= 16) return 2;
        return 3;
    }

    public static MatchResult FindBestMatch(PcAnalyzer.Report r)
    {
        List<Entry> db = Load();
        if (db.Count == 0 || r == null) return new MatchResult { DbCount = db.Count };

        string myVendor = DetectGpuVendor(r.GpuName, r.Nvidia);
        string myFamily = DetectCpuFamily(r.CpuName);
        int myVramTier = VramTier(r.VramGb);
        int myRamTier = RamTier(r.RamTotalGb);
        int myThrTier = ThreadTier(r.CpuThreads);

        MatchResult best = null;
        foreach (Entry e in db)
        {
            double pts = 0;

            // 1. VRAM (30 pts)
            int eVramTier = VramTier(e.VramGb);
            if (myVramTier >= 0 && eVramTier >= 0)
            {
                if (myVramTier == eVramTier) pts += 30;
                else if (Math.Abs(r.VramGb - e.VramGb) <= 1.5) pts += 26;
                else if (Math.Abs(myVramTier - eVramTier) == 1) pts += 12;
            }

            // 2. CPU (20 pts: 10 hilos/familia + 10 single-thread score)
            int eThrTier = ThreadTier(e.CpuCores);
            double cpuPts = myThrTier == eThrTier ? 8 : (Math.Abs(myThrTier - eThrTier) == 1 ? 4 : 0);
            if (myFamily == e.CpuFamily && myFamily != "other") cpuPts += 2;
            if (r.CpuSingleScore > 0 && e.CpuSingleScore > 0)
            {
                double diff = Math.Abs(r.CpuSingleScore - e.CpuSingleScore) / Math.Max(r.CpuSingleScore, e.CpuSingleScore);
                cpuPts += 10.0 * Math.Max(0.0, 1.0 - diff);
            }
            else if (myThrTier == eThrTier) cpuPts += 6.0;
            pts += Math.Min(20.0, cpuPts);

            // 3. GPU vendor + arquitectura + modelo (18 pts)
            bool vendorDiff = myVendor != "other" && e.GpuVendor != "other" && myVendor != e.GpuVendor;
            if (!vendorDiff)
            {
                pts += 8;
                if (r.GpuArch != "" && e.GpuArch != "" && r.GpuArch.Equals(e.GpuArch, StringComparison.OrdinalIgnoreCase)) pts += 6;
                if (CleanHwLabel(r.GpuName, 40).Equals(CleanHwLabel(e.GpuLabel, 40), StringComparison.OrdinalIgnoreCase)) pts += 4;
            }

            // 4. Almacenamiento: caché (9 pts) + juego (5 pts) = 14 pts
            bool cacheDiff = r.CacheStorage != "unknown" && e.CacheStorage != "unknown" && r.CacheStorage != e.CacheStorage;
            if (r.CacheStorage != "unknown" && r.CacheStorage == e.CacheStorage) pts += 9;
            else if (r.CacheStorage == "unknown" || e.CacheStorage == "unknown") pts += 4;
            if (r.GameStorage != "unknown" && r.GameStorage == e.GameStorage) pts += 5;
            else if (r.GameStorage == "unknown" || e.GameStorage == "unknown") pts += 2;

            // 5. RAM (10 pts)
            int eRamTier = RamTier(e.RamGb);
            if (myRamTier >= 0 && eRamTier >= 0)
            {
                if (myRamTier == eRamTier) pts += 10;
                else if (myRamTier >= 1 && eRamTier >= 1) pts += 8;
                else pts += 3;
            }

            // 6. Espacio libre en disco (8 pts)
            if (r.GameFreeBucket == e.GameFreeBucket) pts += 4;
            if (r.CacheFreeBucket == e.CacheFreeBucket) pts += 4;

            // Compuertas duras de seguridad
            if (vendorDiff) pts = Math.Max(0, pts - 15.0);
            bool vramBlocked = myVramTier >= 0 && eVramTier >= 0 && myVramTier < eVramTier;
            int score = Math.Max(0, Math.Min(100, (int)Math.Round(pts)));
            if (vramBlocked && score > 55) score = 55;

            var m = new MatchResult
            {
                Entry = e,
                Score = score,
                VramGateBlocked = vramBlocked,
                VendorDiff = vendorDiff,
                StorageDiff = cacheDiff,
                DbCount = db.Count,
            };
            if (vramBlocked)
            {
                m.TierKind = "warn";
                m.TierLabel = "Compuerta VRAM activa (tope 55 %)";
                m.CanApply = false;
                m.DiffLines.Add("COMPUERTA VRAM: tu GPU tiene " + r.VramGb.ToString("0.0") + " GB y esta referencia usó " + e.VramGb.ToString("0.0") + " GB.");
                m.DiffLines.Add("Se bloquea «Aplicar variante probada» para evitar cierres; usa la recomendación local segura.");
            }
            else if (score >= 88)
            {
                m.TierKind = "high";
                m.TierLabel = cacheDiff ? "PC casi idéntico (ajuste " + r.CacheStorage.ToUpperInvariant() + ")" : "PC casi idéntico probado";
                m.CanApply = true;
            }
            else if (score >= 72)
            {
                m.TierKind = "mid";
                m.TierLabel = "PC muy similar";
                m.CanApply = true;
            }
            else if (score >= 55)
            {
                m.TierKind = "mid";
                m.TierLabel = "Referencia orientativa";
                m.CanApply = false;
            }
            else
            {
                m.TierKind = "low";
                m.TierLabel = "Sin referencia cercana aún";
                m.CanApply = false;
            }

            if (!vramBlocked)
            {
                if (cacheDiff)
                {
                    m.DiffLines.Add("Compuerta SSD/HDD: tu caché está en " + r.CacheStorage.ToUpperInvariant()
                        + " (la referencia usó " + e.CacheStorage.ToUpperInvariant() + "). Se respeta tu disco local: LARP_DSTORAGE_CACHE_GB="
                        + (r.CacheOnHdd ? "0." : "Auto (16 GB)."));
                }
                else if (score >= 88)
                {
                    m.DiffLines.Add("Coincidencia muy alta de VRAM (" + r.VramGb.ToString("0.0") + " GB), CPU (" + r.CpuThreads + "T), RAM ("
                        + Math.Round(r.RamTotalGb) + " GB) y caché en " + r.CacheStorage.ToUpperInvariant() + ".");
                }
                if (vendorDiff)
                    m.DiffLines.Add("Distinta marca de GPU (" + myVendor.ToUpperInvariant() + " vs " + e.GpuVendor.ToUpperInvariant() + "): nunca se copian ajustes DLSS/MFG/Reflex.");
                if (r.GameFreeBucket == "critical" || r.CacheFreeBucket == "critical")
                    m.DiffLines.Add("ALERTA ESPACIO (< 15 GB libres): mueve caché/shaders a otro disco para evitar cinemáticas borrosas y texturas plastilina.");
                if (m.DiffLines.Count == 0)
                    m.DiffLines.Add("Referencia útil para comparar expectativas; revisa los ajustes recomendados arriba antes de guardar.");
            }

            if (best == null || IsBetterMatch(m, best)) best = m;
        }
        return best ?? new MatchResult { DbCount = db.Count };
    }

    static bool IsBetterMatch(MatchResult a, MatchResult b)
    {
        if (a.Score != b.Score) return a.Score > b.Score;
        bool aVir = a.Entry.Source == "virage", bVir = b.Entry.Source == "virage";
        if (aVir != bVir) return aVir;
        bool aVer = a.Entry.VodkaVersion == "0.9.2", bVer = b.Entry.VodkaVersion == "0.9.2";
        if (aVer != bVer) return aVer;
        return a.Entry.RunsCount > b.Entry.RunsCount;
    }

    public static Entry BuildUserEntry(PcAnalyzer.Report r, string presetId, double fpsF9, double vramF9, string stutter)
    {
        string gpuShort = CleanHwLabel(r.GpuName, 36);
        string cpuShort = CleanHwLabel(r.CpuName, 36);
        string slug = Regex.Replace((cpuShort + "-" + gpuShort).ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 28) slug = slug.Substring(0, 28).TrimEnd('-');
        var e = new Entry
        {
            Id = "comm-" + (slug == "" ? "pc" : slug) + "-" + Math.Round(r.VramGb) + "g-" + (r.CacheStorage == "hdd" ? "hdd" : "ssd"),
            VodkaVersion = "0.9.2",
            Source = "manual_f9",
            RunsCount = 1,
            DateUtc = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            CpuLabel = cpuShort == "" ? "CPU " + r.CpuThreads + "T" : cpuShort,
            CpuFamily = DetectCpuFamily(r.CpuName),
            CpuCores = r.CpuThreads,
            CpuSingleScore = Math.Round(r.CpuSingleScore),
            GpuVendor = DetectGpuVendor(r.GpuName, r.Nvidia),
            GpuArch = r.GpuArch,
            GpuLabel = gpuShort == "" ? "GPU" : gpuShort,
            VramGb = Math.Round(r.VramGb, 1),
            RamGb = Math.Max(4, (int)Math.Round(r.RamTotalGb)),
            GameStorage = r.GameStorage,
            CacheStorage = r.CacheStorage,
            GameFreeBucket = r.GameFreeBucket,
            CacheFreeBucket = r.CacheFreeBucket,
            Console = r.TargetConsole,
            OutputRes = (r.ScreenW > 0 && r.ScreenH > 0) ? (r.ScreenW + "x" + r.ScreenH) : "1920x1080",
            Upscaler = r.RecUpscaler,
            UpscalerMode = r.RecUpscalerMode,
            FgEffective = r.RecFrameGen,
            PresetId = string.IsNullOrEmpty(presetId) ? r.RecPresetId : presetId,
            CacheOverride = r.CacheOnHdd ? "0" : "",
            AvgFps = fpsF9 > 0 ? Math.Round(fpsF9, 1) : 0,
            VramPeakMb = vramF9 > 0 ? (int)Math.Round(vramF9 * 1024.0) : 0,
            Stutter = string.IsNullOrEmpty(stutter) ? "ninguno" : stutter,
        };
        if (e.CacheStorage == "hdd")
            e.Notes.Add("Caché en HDD con LARP_DSTORAGE_CACHE_GB=0.");
        return e;
    }

    public static string BuildSnippet(Entry e)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[NOHOPE-BENCH-V1]");
        sb.AppendLine("CPU: " + e.CpuLabel + " (" + e.CpuCores + "T" + (e.CpuSingleScore > 0 ? " · score " + e.CpuSingleScore.ToString("0", CultureInfo.InvariantCulture) : "") + ")");
        sb.AppendLine("GPU: " + e.GpuLabel + " " + e.VramGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB (" + (e.GpuArch != "" ? e.GpuArch : e.GpuVendor) + ") | RAM: " + e.RamGb + " GB");
        sb.AppendLine("Discos: Juego=" + e.GameStorage.ToUpperInvariant() + " (" + e.GameFreeBucket + ") | Caché=" + e.CacheStorage.ToUpperInvariant() + " (" + e.CacheFreeBucket + ")");
        sb.AppendLine("Perfil: " + e.Console + " · " + e.OutputRes + " · " + e.Upscaler + " " + e.UpscalerMode + " · FG=" + e.FgEffective + " · Preset=" + e.PresetId);
        string fpsTxt = e.AvgFps > 0 ? e.AvgFps.ToString("0.0", CultureInfo.InvariantCulture) + " FPS reales" : "sin medir";
        string vramTxt = e.VramPeakMb > 0 ? (e.VramPeakMb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB VRAM" : "sin medir";
        sb.AppendLine("Resultado F9: " + fpsTxt + " · " + vramTxt + " · Tirones=" + e.Stutter);
        sb.AppendLine("VODKA: " + e.VodkaVersion + " | Fuente: " + e.Source + " | Privacidad: 0 rutas / 0 usuario");
        sb.Append("[/NOHOPE-BENCH-V1]");
        return sb.ToString();
    }

    public static string BuildGitHubIssueUrl(Entry e, string snippet)
    {
        string title = "[Benchmark PC] " + e.GpuLabel + " (" + e.VramGb.ToString("0", CultureInfo.InvariantCulture) + " GB) + " + e.CpuLabel;
        string body = "Ficha anónima generada desde NoHope Main Loader (sin usuario ni rutas):\n\n```text\n" + snippet + "\n```\n";
        return RepoNewIssueUrl + "?title=" + Uri.EscapeDataString(title) + "&body=" + Uri.EscapeDataString(body);
    }

    public static bool ParseCuratorText(string raw, out Entry entry, out List<string> checks)
    {
        entry = null;
        checks = new List<string>();
        string text = (raw ?? "").Trim();
        if (text == "") { checks.Add("✕ Pega un bloque [NOHOPE-BENCH-V1] o un archivo .json."); return false; }

        bool strippedPath = false;
        if (ContainsPersonalPath(text))
        {
            if (text.StartsWith("{"))
            {
                checks.Add("✕ JSON rechazado por contener ruta local o dato personal.");
                return false;
            }
            strippedPath = true;
        }

        int extraEntries = 0;
        if (text.StartsWith("{"))
        {
            try
            {
                var ser = new JavaScriptSerializer();
                var dict = ser.DeserializeObject(text) as IDictionary<string, object>;
                if (dict == null) { checks.Add("✕ JSON inválido."); return false; }
                object arrObj;
                if (dict.TryGetValue("entries", out arrObj) && arrObj is IEnumerable)
                {
                    IDictionary<string, object> first = null;
                    int cnt = 0;
                    foreach (object item in (IEnumerable)arrObj)
                    {
                        var d = item as IDictionary<string, object>;
                        if (d != null) { if (first == null) first = d; cnt++; }
                    }
                    if (first != null) { dict = first; extraEntries = Math.Max(0, cnt - 1); }
                }
                entry = FromDict(dict);
            }
            catch (Exception ex) { checks.Add("✕ Error al leer JSON: " + ex.Message); return false; }
        }
        else
        {
            entry = ParseSnippetLines(text);
        }

        if (entry == null) { checks.Add("✕ No se pudo reconocer el formato de ficha."); return false; }
        if (string.IsNullOrEmpty(entry.Id))
        {
            string slug = Regex.Replace((entry.CpuLabel + "-" + entry.GpuLabel).ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
            if (slug.Length > 28) slug = slug.Substring(0, 28).TrimEnd('-');
            entry.Id = "comm-" + (slug == "" ? "pc" : slug) + "-" + Math.Round(entry.VramGb) + "g-" + (entry.CacheStorage == "hdd" ? "hdd" : "ssd");
        }
        List<string> errs;
        bool ok = ValidateEntry(entry, out errs);
        if (!ok)
        {
            if (strippedPath) checks.Add("⚠ Se descartó una línea con ruta local antes de validar.");
            foreach (string err in errs) checks.Add("✕ " + err);
            return false;
        }
        if (strippedPath) checks.Add("⚠ Línea con ruta local descartada automáticamente por privacidad.");
        if (extraEntries > 0) checks.Add("• Aviso: el archivo traía " + (extraEntries + 1) + " entradas; se validó solo la primera.");
        checks.Add("✓ Formato válido · 0 rutas locales / 0 datos personales.");
        checks.Add("✓ Rangos físicos OK (" + entry.CpuCores + "T, " + entry.VramGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB VRAM, " + entry.RamGb + " GB RAM"
            + (entry.AvgFps > 0 ? ", " + entry.AvgFps.ToString("0.0", CultureInfo.InvariantCulture) + " FPS" : "") + ").");
        checks.Add("• Fuente: " + entry.Source + " · ID: " + entry.Id);
        return true;
    }

    static Entry ParseSnippetLines(string text)
    {
        var e = new Entry { DateUtc = DateTime.UtcNow.ToString("yyyy-MM-dd"), Source = "manual_f9", RunsCount = 1, VodkaVersion = "0.9.2" };
        bool any = false;
        foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("[") || ContainsPersonalPath(line)) continue;
            if (line.StartsWith("CPU:", StringComparison.OrdinalIgnoreCase))
            {
                any = true;
                string body = line.Substring(4).Trim();
                Match mT = Regex.Match(body, @"(\d+)\s*T\b", RegexOptions.IgnoreCase);
                if (mT.Success) e.CpuCores = int.Parse(mT.Groups[1].Value, CultureInfo.InvariantCulture);
                Match mS = Regex.Match(body, @"score\s+(\d+)", RegexOptions.IgnoreCase);
                if (mS.Success) e.CpuSingleScore = double.Parse(mS.Groups[1].Value, CultureInfo.InvariantCulture);
                int paren = body.IndexOf('(');
                e.CpuLabel = CleanHwLabel(paren > 0 ? body.Substring(0, paren) : body, 36);
                e.CpuFamily = DetectCpuFamily(e.CpuLabel);
            }
            else if (line.StartsWith("GPU:", StringComparison.OrdinalIgnoreCase))
            {
                any = true;
                string body = line.Substring(4).Trim();
                Match mRam = Regex.Match(body, @"RAM:\s*(\d+)\s*GB", RegexOptions.IgnoreCase);
                if (mRam.Success) e.RamGb = int.Parse(mRam.Groups[1].Value, CultureInfo.InvariantCulture);
                string gpuPart = body.Split('|')[0].Trim();
                Match mV = Regex.Match(gpuPart, @"(\d+(?:\.\d+)?)\s*GB", RegexOptions.IgnoreCase);
                if (mV.Success)
                {
                    e.VramGb = double.Parse(mV.Groups[1].Value, CultureInfo.InvariantCulture);
                    e.GpuLabel = CleanHwLabel(gpuPart.Substring(0, mV.Index), 36);
                }
                else e.GpuLabel = CleanHwLabel(gpuPart, 36);
                e.GpuVendor = DetectGpuVendor(e.GpuLabel, false);
                e.GpuArch = e.GpuVendor == "nvidia" ? Gpu.Architecture(e.GpuLabel) : "";
            }
            else if (line.StartsWith("Discos:", StringComparison.OrdinalIgnoreCase))
            {
                Match mG = Regex.Match(line, @"Juego=(SSD|HDD|UNKNOWN)\s*(?:\((critical|tight|healthy)\))?", RegexOptions.IgnoreCase);
                if (mG.Success)
                {
                    e.GameStorage = mG.Groups[1].Value.ToLowerInvariant();
                    if (mG.Groups[2].Success) e.GameFreeBucket = mG.Groups[2].Value.ToLowerInvariant();
                }
                Match mC = Regex.Match(line, @"Cach[eé]=(SSD|HDD|UNKNOWN)\s*(?:\((critical|tight|healthy)\))?", RegexOptions.IgnoreCase);
                if (mC.Success)
                {
                    e.CacheStorage = mC.Groups[1].Value.ToLowerInvariant();
                    if (mC.Groups[2].Success) e.CacheFreeBucket = mC.Groups[2].Value.ToLowerInvariant();
                    if (e.CacheStorage == "hdd") e.CacheOverride = "0";
                }
            }
            else if (line.StartsWith("Perfil:", StringComparison.OrdinalIgnoreCase))
            {
                Match mP = Regex.Match(line, @"Preset=([a-z0-9_-]+)", RegexOptions.IgnoreCase);
                if (mP.Success) e.PresetId = mP.Groups[1].Value;
                Match mR = Regex.Match(line, @"(\d{3,4}x\d{3,4})", RegexOptions.IgnoreCase);
                if (mR.Success) e.OutputRes = mR.Groups[1].Value;
                if (line.IndexOf("series-x", StringComparison.OrdinalIgnoreCase) >= 0) e.Console = "series-x";
                else if (line.IndexOf("ps5-pro", StringComparison.OrdinalIgnoreCase) >= 0) e.Console = Ps5Pro.Id;
                Match mUp = Regex.Match(line, @"\b(dlss|fsr|xess|default)\s+(dlaa|quality|balanced|performance|ultra_performance|ultra-performance|default)\b", RegexOptions.IgnoreCase);
                if (mUp.Success)
                {
                    e.Upscaler = mUp.Groups[1].Value.ToLowerInvariant();
                    e.UpscalerMode = mUp.Groups[2].Value.ToLowerInvariant().Replace('-', '_');
                }
                Match mFg = Regex.Match(line, @"FG=([a-z0-9]+)", RegexOptions.IgnoreCase);
                if (mFg.Success) e.FgEffective = mFg.Groups[1].Value.ToLowerInvariant();
            }
            else if (line.StartsWith("Resultado F9:", StringComparison.OrdinalIgnoreCase))
            {
                Match mF = Regex.Match(line, @"(\d+(?:\.\d+)?)\s*FPS", RegexOptions.IgnoreCase);
                if (mF.Success) e.AvgFps = double.Parse(mF.Groups[1].Value, CultureInfo.InvariantCulture);
                Match mV = Regex.Match(line, @"(\d+(?:\.\d+)?)\s*GB\s*VRAM", RegexOptions.IgnoreCase);
                if (mV.Success) e.VramPeakMb = (int)Math.Round(double.Parse(mV.Groups[1].Value, CultureInfo.InvariantCulture) * 1024.0);
                Match mSt = Regex.Match(line, @"Tirones=([a-z]+)", RegexOptions.IgnoreCase);
                if (mSt.Success) e.Stutter = mSt.Groups[1].Value.ToLowerInvariant();
            }
            else if (line.StartsWith("VODKA:", StringComparison.OrdinalIgnoreCase))
            {
                Match mVer = Regex.Match(line, @"VODKA:\s*([0-9.]+)", RegexOptions.IgnoreCase);
                if (mVer.Success) e.VodkaVersion = mVer.Groups[1].Value;
                Match mSrc = Regex.Match(line, @"Fuente:\s*([a-z0-9_]+)", RegexOptions.IgnoreCase);
                if (mSrc.Success) e.Source = mSrc.Groups[1].Value.ToLowerInvariant();
            }
        }
        return any ? e : null;
    }

    public static bool ImportVirageFolder(string folder, out Entry entry, out List<string> checks)
    {
        entry = null;
        checks = new List<string>();
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                checks.Add("✕ Carpeta de corrida VIrage no encontrada.");
                return false;
            }
            string runJson = Directory.GetFiles(folder, "run.json", SearchOption.AllDirectories).FirstOrDefault();
            if (runJson == null)
            {
                checks.Add("✕ No se encontró run.json dentro de esa carpeta de VIrage.");
                return false;
            }
            string runRoot = Path.GetDirectoryName(runJson);
            var ser = new JavaScriptSerializer();
            var root = ser.DeserializeObject(File.ReadAllText(runJson, Encoding.UTF8)) as IDictionary<string, object>;
            if (root == null) { checks.Add("✕ run.json ilegible."); return false; }

            var e = new Entry { Source = "virage", RunsCount = 1, DateUtc = DateTime.UtcNow.ToString("yyyy-MM-dd"), VodkaVersion = "0.9.2", PresetId = "vram-12gb-opt", ReflexStallsMs = -1.0 };
            var summary = root.ContainsKey("summary") ? root["summary"] as IDictionary<string, object> : null;
            if (summary != null) e.AvgFps = Math.Round(Num(summary, "fps_mean", 0), 2);

            double maxP999 = 0;
            if (root.ContainsKey("passes") && root["passes"] is IEnumerable)
            {
                double minLow1 = 999;
                int totalH50 = 0;
                foreach (object pObj in (IEnumerable)root["passes"])
                {
                    var pd = pObj as IDictionary<string, object>;
                    var ps = pd != null && pd.ContainsKey("summary") ? pd["summary"] as IDictionary<string, object> : null;
                    if (ps == null) continue;
                    double l1 = Num(ps, "low_1pct_avg_fps", 0);
                    if (l1 > 0 && l1 < minLow1) minLow1 = l1;
                    double p999 = Num(ps, "p99_9_ms", 0);
                    if (p999 > maxP999) maxP999 = p999;
                    totalH50 += IntVal(ps, "hitches_50ms", 0);
                }
                if (minLow1 < 999) e.Low1PctFps = Math.Round(minLow1, 2);
                e.Hitches50Ms = totalH50;
            }

            // Leer todos los run_01.json (pass_01 / pass_02) para CPU/RAM/GPU y picos reales
            double maxWorstRaw = 0;
            foreach (string passJson in Directory.GetFiles(runRoot, "run_01.json", SearchOption.AllDirectories))
            {
                var pRoot = ser.DeserializeObject(File.ReadAllText(passJson, Encoding.UTF8)) as IDictionary<string, object>;
                if (pRoot == null) continue;
                var sys = pRoot.ContainsKey("system") ? pRoot["system"] as IDictionary<string, object> : null;
                if (sys != null && e.CpuLabel == "")
                {
                    e.CpuLabel = CleanHwLabel(Str(sys, "cpu"), 36);
                    e.CpuFamily = DetectCpuFamily(e.CpuLabel);
                    e.CpuCores = IntVal(sys, "logical_cores", 0);
                    double ramMb = Num(sys, "ram_mb", 0);
                    if (ramMb > 0) e.RamGb = (int)Math.Round(ramMb / 1024.0);
                    if (sys.ContainsKey("gpus") && sys["gpus"] is IEnumerable)
                    {
                        foreach (object gObj in (IEnumerable)sys["gpus"])
                        {
                            var gd = gObj as IDictionary<string, object>;
                            if (gd == null) continue;
                            string gn = Str(gd, "name");
                            double vmb = Num(gd, "dedicated_vram_mb", Num(gd, "vram_mb", 0));
                            if (vmb / 1024.0 > e.VramGb)
                            {
                                e.VramGb = Math.Round(vmb / 1024.0, 1);
                                e.GpuLabel = CleanHwLabel(gn, 36);
                                e.GpuVendor = DetectGpuVendor(gn, false);
                                e.GpuArch = e.GpuVendor == "nvidia" ? Gpu.Architecture(gn) : "";
                            }
                        }
                    }
                }
                double ramPeak = Num(pRoot, "process_ram_peak_mb", 0);
                if (ramPeak > e.RamPeakMb) e.RamPeakMb = (int)Math.Round(ramPeak);
                double worst = Num(pRoot, "worst_ms", 0);
                if (worst > maxWorstRaw) maxWorstRaw = worst;
                double vp = Num(pRoot, "vram_peak_mb", 0);
                if (vp > e.VramPeakMb) e.VramPeakMb = (int)Math.Round(vp);
            }
            e.WorstMs = Math.Round(maxWorstRaw > 0 ? maxWorstRaw : maxP999, 2);

            // Leer vram-observed.json
            string vramJson = Directory.GetFiles(runRoot, "vram-observed.json", SearchOption.AllDirectories).FirstOrDefault();
            if (vramJson != null)
            {
                var vr = ser.DeserializeObject(File.ReadAllText(vramJson, Encoding.UTF8)) as IDictionary<string, object>;
                if (vr != null)
                {
                    e.VramPeakMb = IntVal(vr, "peakUsedMb", e.VramPeakMb);
                    string con = Str(vr, "console"); if (con != "") e.Console = con;
                    string res = Str(vr, "resolution"); if (res != "") e.OutputRes = res;
                    string up = Str(vr, "upscaler"); if (up != "") e.Upscaler = up;
                    string um = Str(vr, "upscalerMode"); if (um != "") e.UpscalerMode = um;
                    if (e.GpuLabel == "")
                    {
                        string gn = Str(vr, "gpu");
                        e.GpuLabel = CleanHwLabel(gn, 36);
                        e.GpuVendor = DetectGpuVendor(gn, false);
                        e.GpuArch = e.GpuVendor == "nvidia" ? Gpu.Architecture(gn) : "";
                    }
                }
            }

            // Leer victory.log para fg_effective real (máximo presented_each=N en partida) y bcpack_cap_gb
            string vlog = Directory.GetFiles(runRoot, "victory.log", SearchOption.AllDirectories).FirstOrDefault();
            if (vlog != null)
            {
                string logTxt = File.ReadAllText(vlog, Encoding.UTF8);
                int maxPresented = 0;
                foreach (Match mFg in Regex.Matches(logTxt, @"presented_each=(\d+)"))
                {
                    int val;
                    if (int.TryParse(mFg.Groups[1].Value, out val) && val > maxPresented) maxPresented = val;
                }
                if (maxPresented >= 2) e.FgEffective = maxPresented + "x";
                Match mBc = Regex.Match(logTxt, @"bcpack_cap_gb=(\d+)");
                if (mBc.Success)
                {
                    bool zero = mBc.Groups[1].Value == "0";
                    e.CacheOverride = zero ? "0" : "";
                    e.CacheStorage = zero ? "hdd" : "ssd";
                }
                e.GameStorage = "ssd";
                if (e.VramGb > 0 && e.VramGb < 11.5) e.PresetId = e.VramGb < 8.5 ? "vram-save" : "cpu-disk-opt";
                checks.Add("✓ victory.log leído: fg_effective=" + e.FgEffective + ", bcpack_cap_gb=" + (e.CacheOverride == "0" ? "0" : "Auto"));
                checks.Add("• Nota: game_storage/cache_storage estimados desde bcpack_cap_gb; puedes ajustarlos en el JSON antes de guardar.");
            }

            if (e.CpuLabel == "") e.CpuLabel = CleanHwLabel(PcAnalyzer.ReadCpuNamePublic(), 36);
            if (e.CpuCores <= 0) e.CpuCores = Environment.ProcessorCount;
            if (e.RamGb <= 0) e.RamGb = (int)Math.Round(PcAnalyzer.ReadRamTotalGb());
            string slug = Regex.Replace((e.CpuLabel + "-" + e.GpuLabel).ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
            if (slug.Length > 28) slug = slug.Substring(0, 28).TrimEnd('-');
            e.Id = "virage-" + (slug == "" ? "pc" : slug) + "-" + Math.Round(e.VramGb) + "g-" + (e.CacheStorage == "hdd" ? "hdd" : "ssd");
            e.Notes.Add("Importada de corrida verificada de VIrage (sin rutas locales ni usuario).");

            List<string> errs;
            if (!ValidateEntry(e, out errs))
            {
                foreach (string err in errs) checks.Add("✕ " + err);
                return false;
            }
            entry = e;
            checks.Add("✓ Corrida VIrage validada: " + e.AvgFps.ToString("0.00", CultureInfo.InvariantCulture) + " FPS · VRAM pico " + e.VramPeakMb + " MiB.");
            return true;
        }
        catch (Exception ex)
        {
            checks.Add("✕ Error al importar corrida VIrage: " + ex.Message);
            return false;
        }
    }
}

// Panel visual Menú GTA VI para Test de PC: Hardware detectado | Recomendación calculada + Referencia de PCs probados.
class BenchCardsView : Control
{
    public PcAnalyzer.Report Report;

    public BenchCardsView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Look.Bg;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var bg = new SolidBrush(Look.Bg)) g.FillRectangle(bg, ClientRectangle);

        int gap = Look.S(12);
        int topH = Look.S(142);
        int halfW = (Width - gap) / 2;

        // 1. Tarjeta izquierda: HARDWARE DETECTADO EN ESTE PC
        var leftRect = new RectangleF(0, 0, halfW, topH);
        Look.Box(g, leftRect, Look.S(10), Look.Raised, Look.Border, 1);
        PaintHeader(g, "HARDWARE DETECTADO EN ESTE PC", leftRect);

        // 2. Tarjeta derecha: RECOMENDACIÓN CALCULADA
        var rightRect = new RectangleF(halfW + gap, 0, Width - halfW - gap, topH);
        Look.Box(g, rightRect, Look.S(10), Look.Raised, Look.Border, 1);
        PaintHeader(g, "RECOMENDACIÓN CALCULADA", rightRect);

        if (Report == null)
        {
            using (var mf = Look.Letter(12f, FontStyle.Regular, "Segoe UI"))
            {
                Look.Line(g, "Pulsa «Iniciar test de PC» para medir tu CPU, GPU, RAM y discos.", mf, Look.Muted, new Rectangle((int)leftRect.X + Look.S(14), (int)leftRect.Y + Look.S(38), (int)leftRect.Width - Look.S(28), Look.S(40)));
                Look.Line(g, "Aquí verás tu preset óptimo según la consola objetivo elegida arriba.", mf, Look.Muted, new Rectangle((int)rightRect.X + Look.S(14), (int)rightRect.Y + Look.S(38), (int)rightRect.Width - Look.S(28), Look.S(40)));
            }
        }
        else
        {
            using (var mono = Look.Letter(11.5f, FontStyle.Regular, "Consolas", "Segoe UI"))
            using (var monoBold = Look.Letter(11.5f, FontStyle.Bold, "Consolas", "Segoe UI"))
            {
                int pad = Look.S(14), rowH = Look.S(20), y = Look.S(36);
                string cpuLine = BenchDb.CleanHwLabel(Report.CpuName, 28) + " (" + Report.CpuThreads + "T · " + Report.CpuSingleScore.ToString("0") + " it/s)";
                string gpuLine = BenchDb.CleanHwLabel(Report.GpuName, 26) + " (" + Report.VramGb.ToString("0.0") + " GB" + (Report.GpuArch != "" ? " · " + Report.GpuArch : "") + ")";
                string ramLine = Report.RamTotalGb.ToString("0.0") + " GB (" + Report.RamAvailGb.ToString("0.0") + " GB disp.) · " + Report.ScreenW + "×" + Report.ScreenH + " @" + Report.ScreenHz + "Hz";
                string gameDiskShort = Report.GameStorage == "hdd" ? "HDD" : (Report.DiskReadMbSec >= 900 ? "SSD NVMe" : (Report.GameStorage == "ssd" ? "SSD" : Report.DiskTier));
                string cacheDiskShort = Report.CacheStorage == "hdd" ? "HDD" : (Report.CacheStorage == "ssd" ? "SSD" : gameDiskShort);
                string gameLine = gameDiskShort + " [" + Report.GameDriveLabel + (Report.GameFreeGb > 0 ? " · " + Report.GameFreeGb.ToString("0") + " GB · " + PcAnalyzer.FreeBucketLabel(Report.GameFreeBucket) : "") + "]";
                string cacheLine = cacheDiskShort + " [" + Report.CacheDriveLabel + (Report.CacheFreeGb > 0 ? " · " + Report.CacheFreeGb.ToString("0") + " GB · " + PcAnalyzer.FreeBucketLabel(Report.CacheFreeBucket) : "") + "]";

                DrawKv(g, mono, monoBold, leftRect, pad, y + rowH * 0, "CPU:   ", cpuLine, Look.Ink);
                DrawKv(g, mono, monoBold, leftRect, pad, y + rowH * 1, "GPU:   ", gpuLine, Look.Ink);
                DrawKv(g, mono, monoBold, leftRect, pad, y + rowH * 2, "RAM:   ", ramLine, Look.Ink);
                DrawKv(g, mono, monoBold, leftRect, pad, y + rowH * 3, "Juego: ", gameLine, Report.GameFreeBucket == "critical" ? Look.Warn : Look.Ink);
                DrawKv(g, mono, monoBold, leftRect, pad, y + rowH * 4, "Caché: ", cacheLine, Report.CacheFreeBucket == "critical" ? Look.Warn : Look.Ink);

                string bcLine = Report.RecDstorageCacheGb == "0" ? "LARP_DSTORAGE_CACHE_GB=0 (anti-tirones HDD)"
                    : Report.RecPresetId == "vram-12gb-opt" ? "LARP_DSTORAGE_CACHE_GB=Auto (16 GB SSD)" : "Según preset";
                string fgLine = Report.RecUpscaler.ToUpperInvariant() + " " + Preset.ModeName(Report.RecUpscalerMode)
                    + " · FG " + Report.RecFrameGen + " · Reflex " + Report.RecReflex;
                string extraLine = "Texturas: " + Report.RecTextureDetail + " · Tope " + Report.RecFrameRate + " FPS · Audio " + (Report.RecSteadierSound == "1" ? "estable" : "base");

                DrawKv(g, mono, monoBold, rightRect, pad, y + rowH * 0, "Consola: ", PcAnalyzer.ConsoleLabel(Report.RecConsole), Look.Ink);
                DrawKv(g, mono, monoBold, rightRect, pad, y + rowH * 1, "Preset:  ", Report.RecPresetLabel, Look.HeaderInk);
                DrawKv(g, mono, monoBold, rightRect, pad, y + rowH * 2, "Disco:   ", bcLine, Look.Ink);
                DrawKv(g, mono, monoBold, rightRect, pad, y + rowH * 3, "Imagen:  ", fgLine, Look.Ink);
                DrawKv(g, mono, monoBold, rightRect, pad, y + rowH * 4, "Extras:  ", extraLine, Look.Muted);
            }
        }

        // 3. Tarjeta inferior: REFERENCIA DE PCS PROBADOS
        int botY = topH + gap;
        int botH = Height - botY - Look.S(2);
        var botRect = new RectangleF(0, botY, Width, botH);
        Look.Box(g, botRect, Look.S(10), Look.Raised, Look.Border, 1);

        BenchDb.MatchResult m = Report != null ? Report.BestMatch : null;
        Color accent = m == null || m.Entry == null ? Look.Faint
            : m.TierKind == "high" ? Look.Ok
            : m.TierKind == "warn" ? Look.Danger
            : Look.HeaderInk;

        // Barra izquierda de estado
        using (var stripe = new SolidBrush(accent))
            g.FillRectangle(stripe, botRect.X + 1, botRect.Y + Look.S(10), Look.S(4), botRect.Height - Look.S(20));

        int bx = (int)botRect.X + Look.S(16), by = (int)botRect.Y + Look.S(12), bw = (int)botRect.Width - Look.S(32);
        using (var hdr = Look.Letter(11.5f, FontStyle.Bold, "Bahnschrift SemiBold", "Segoe UI Semibold"))
        using (var sub = Look.Letter(12.5f, FontStyle.Bold, "Segoe UI Semibold", "Segoe UI"))
        using (var pctF = Look.Letter(20f, FontStyle.Bold, "Bahnschrift SemiBold", "Segoe UI"))
        using (var tiny = Look.Letter(10.5f, FontStyle.Regular, "Segoe UI"))
        using (var metricVal = Look.Letter(13f, FontStyle.Bold, "Bahnschrift SemiBold", "Segoe UI"))
        {
            Look.Line(g, "REFERENCIA DE PCS PROBADOS", hdr, Look.HeaderInk, new Rectangle(bx, by, Look.S(205), Look.S(20)));

            if (m == null || m.Entry == null)
            {
                int dbCnt = BenchDb.Count();
                Look.Line(g, "Catálogo local listo (" + dbCnt + " PCs verificados · 100 % offline). Ejecuta el test para comparar tu hardware.", sub, Look.Muted, new Rectangle(bx, by + Look.S(28), bw, Look.S(26)));
                return;
            }

            // Píldora de nivel y origen
            int pillX = bx + Look.S(204);
            pillX = DrawPill(g, tiny, m.TierLabel, pillX, by + Look.S(1), accent) + Look.S(8);
            string srcTxt = (m.Entry.Source == "virage" ? "VIrage verificado" : "Reporte F9") + " · n=" + m.Entry.RunsCount + " · VODKA " + m.Entry.VodkaVersion;
            DrawPill(g, tiny, srcTxt, pillX, by + Look.S(1), Look.Muted);

            // Porcentaje grande a la derecha
            using (var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near })
            using (var pBr = new SolidBrush(accent))
            using (var fBr = new SolidBrush(Look.Faint))
            {
                g.DrawString(m.Score + "%", pctF, pBr, new RectangleF(bx, by - Look.S(4), bw, Look.S(28)), rightFmt);
                g.DrawString("similitud", tiny, fBr, new RectangleF(bx, by + Look.S(22), bw, Look.S(16)), rightFmt);
            }

            // Título de referencia
            string refTitle = "Referencia: " + m.Entry.CpuLabel + " + " + m.Entry.GpuLabel + " " + m.Entry.VramGb.ToString("0") + " GB (caché " + m.Entry.CacheStorage.ToUpperInvariant() + ")";
            Look.Line(g, refTitle, sub, Look.Ink, new Rectangle(bx, by + Look.S(22), bw - Look.S(80), Look.S(22)));

            // Barra de similitud con degradado sunset
            int barY = by + Look.S(48), barH = Look.S(8);
            Look.Box(g, new RectangleF(bx, barY, bw, barH), Look.S(4), Look.Surface, Look.Border, 1);
            int fillW = (int)(bw * Math.Max(0, Math.Min(100, m.Score)) / 100.0);
            if (fillW > Look.S(6))
            {
                using (GraphicsPath bp = Look.Round(new RectangleF(bx, barY, fillW, barH), Look.S(4)))
                using (var br = m.TierKind == "high"
                    ? (Brush)new LinearGradientBrush(new Rectangle(bx, barY, Math.Max(10, bw), barH), Look.GradA, Look.GradB, 0f)
                    : new SolidBrush(accent))
                    g.FillPath(br, bp);
            }

            // 4 tarjetas de métricas reales
            int mY = barY + Look.S(16), mH = Look.S(58), mGap = Look.S(8);
            int mW = (bw - mGap * 3) / 4;
            string[,] tiles =
            {
                { "FPS reales", m.Entry.AvgFps > 0 ? m.Entry.AvgFps.ToString("0.0") + " FPS" : "N/D", m.Entry.FgEffective != "off" ? "FG efectivo: " + m.Entry.FgEffective : m.Entry.OutputRes },
                { "1% low / Peor", m.Entry.Low1PctFps > 0 ? m.Entry.Low1PctFps.ToString("0.0") + " FPS" : "N/D", m.Entry.WorstMs > 0 ? "Peor: " + m.Entry.WorstMs.ToString("0.0") + " ms · h50=" + m.Entry.Hitches50Ms : "Tirones: " + m.Entry.Stutter },
                { "VRAM pico", m.Entry.VramPeakMb > 0 ? (m.Entry.VramPeakMb / 1024.0).ToString("0.00") + " GB" : "N/D", m.Entry.RamPeakMb > 0 ? "RAM pico: " + (m.Entry.RamPeakMb / 1024.0).ToString("0.1") + " GB" : "RAM ref: " + m.Entry.RamGb + " GB" },
                { "Reflex / Estado", m.Entry.Source == "virage" ? (m.Entry.ReflexStallsMs >= 0 ? m.Entry.ReflexStallsMs.ToString("0.0") + " ms" : "N/D") : m.Entry.Stutter, m.CanApply ? "Apto para aplicar" : "Solo referencia" },
            };
            for (int i = 0; i < 4; i++)
            {
                int tx = bx + i * (mW + mGap);
                Look.Box(g, new RectangleF(tx, mY, mW, mH), Look.S(7), Look.Surface, Look.Border, 1);
                Look.Line(g, tiles[i, 0], tiny, Look.Faint, new Rectangle(tx + Look.S(8), mY + Look.S(6), mW - Look.S(16), Look.S(15)));
                Look.Line(g, tiles[i, 1], metricVal, Look.Ink, new Rectangle(tx + Look.S(8), mY + Look.S(21), mW - Look.S(16), Look.S(19)));
                Look.Line(g, tiles[i, 2], tiny, Look.Muted, new Rectangle(tx + Look.S(8), mY + Look.S(40), mW - Look.S(16), Look.S(15)));
            }

            // Caja de compuertas / diferencias
            int dY = mY + mH + Look.S(10), dH = Look.S(42);
            Color boxBg = m.TierKind == "warn" ? Color.FromArgb(46, 22, 28)
                : m.StorageDiff ? Color.FromArgb(26, 24, 42)
                : Color.FromArgb(18, 36, 26);
            Color boxBorder = m.TierKind == "warn" ? Look.Danger : m.StorageDiff ? Look.HeaderInk : Look.Ok;
            Look.Box(g, new RectangleF(bx, dY, bw, dH), Look.S(7), boxBg, boxBorder, 1);
            string diff1 = m.DiffLines.Count > 0 ? m.DiffLines[0] : "";
            string diff2 = m.DiffLines.Count > 1 ? m.DiffLines[1] : (m.Entry.Notes.Count > 0 ? "• " + m.Entry.Notes[0] : "");
            Look.Line(g, diff1, tiny, Look.Ink, new Rectangle(bx + Look.S(10), dY + Look.S(5), bw - Look.S(20), Look.S(16)));
            if (diff2 != "")
                Look.Line(g, diff2, tiny, Look.Muted, new Rectangle(bx + Look.S(10), dY + Look.S(22), bw - Look.S(20), Look.S(16)));

            // Nota de campo adicional abajo
            int nY = dY + dH + Look.S(5);
            if (nY + Look.S(16) <= botRect.Bottom && m.Entry.Notes.Count > 0)
            {
                string extraNote = m.DiffLines.Count > 1 ? "• " + m.Entry.Notes[0] : (m.Entry.Notes.Count > 1 ? "• " + m.Entry.Notes[1] : "");
                if (extraNote != "")
                    Look.Line(g, extraNote, tiny, Look.Muted, new Rectangle(bx, nY, bw, Look.S(16)));
            }
        }
    }

    static void PaintHeader(Graphics g, string text, RectangleF card)
    {
        using (var f = Look.Letter(11.5f, FontStyle.Bold, "Bahnschrift SemiBold", "Segoe UI Semibold"))
            Look.Line(g, text, f, Look.HeaderInk, new Rectangle((int)card.X + Look.S(14), (int)card.Y + Look.S(11), (int)card.Width - Look.S(28), Look.S(20)));
    }

    static void DrawKv(Graphics g, Font f, Font fb, RectangleF card, int pad, int y, string k, string v, Color valColor)
    {
        int kw = Look.S(66);
        Look.Line(g, k, fb, Look.Faint, new Rectangle((int)card.X + pad, (int)card.Y + y, kw, Look.S(18)));
        Look.Line(g, v, f, valColor, new Rectangle((int)card.X + pad + kw, (int)card.Y + y, (int)card.Width - pad * 2 - kw, Look.S(18)));
    }

    static int DrawPill(Graphics g, Font f, string text, int x, int y, Color color)
    {
        int w = TextRenderer.MeasureText(text, f).Width + Look.S(14);
        int h = Look.S(18);
        Look.Box(g, new RectangleF(x, y, w, h), Look.S(9), Color.FromArgb(30, color), color, 1);
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        using (var br = new SolidBrush(color))
            g.DrawString(text, f, br, new RectangleF(x, y, w, h), sf);
        return x + w;
    }
}

class PcTestForm : Form
{
    public PcAnalyzer.Report Applied;
    public bool ApplyMatchedVariant;
    readonly string gameDir, cacheDir, currentPresetId;
    readonly List<Gpu.Adapter> gpus;
    readonly Panel progTrack;
    readonly Label statusLbl, dbLbl;
    readonly BenchCardsView cardsView;
    readonly TextBox detailsBox;
    readonly LeoButton runBtn, applyBtn, applyRefBtn, shareBtn, closeBtn;
    readonly Dictionary<string, LeoButton> consoleBtns = new Dictionary<string, LeoButton>();
    string selectedConsole;
    public PcAnalyzer.Report LastReport;
    int progressPct;
    bool running;
    volatile bool cancelled;

    public PcTestForm(string gameDir, string cacheDir, List<Gpu.Adapter> gpus, string initialConsole, string currentPresetId)
    {
        this.gameDir = gameDir;
        this.cacheDir = cacheDir;
        this.gpus = gpus;
        this.currentPresetId = currentPresetId ?? "";
        selectedConsole = initialConsole == Ps5Pro.Id ? Ps5Pro.Id : initialConsole == "series-x" ? "series-x" : "series-s";

        Text = "NoHope — Test de PC (BETA)";
        Font = Look.Body;
        BackColor = Look.Bg;
        ForeColor = Look.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int wantW = Look.S(860), wantH = Look.S(700);
        ClientSize = new Size(Math.Min(wantW, Math.Max(Look.S(520), area.Width - Look.S(36))), Math.Min(wantH, Math.Max(Look.S(440), area.Height - Look.S(56))));
        if (ClientSize.Width < wantW || ClientSize.Height < wantH) { AutoScroll = true; AutoScrollMinSize = new Size(wantW, wantH); Look.DarkScroll(this); }

        int pad = Look.S(20), innerW = Look.S(820);
        var title = new Label
        {
            Text = "Test de PC  [BETA]", Font = Look.Title, ForeColor = Look.HeaderInk,
            Bounds = new Rectangle(pad, Look.S(10), Look.S(360), Look.S(34)), UseMnemonic = false,
        };
        dbLbl = new Label
        {
            Text = "Catálogo local: " + BenchDb.Count() + " PCs probados · 100 % offline",
            Font = Look.Small, ForeColor = Look.Muted, TextAlign = ContentAlignment.MiddleRight,
            Bounds = new Rectangle(pad + Look.S(380), Look.S(16), innerW - Look.S(380), Look.S(22)), UseMnemonic = false,
        };

        int y = Look.S(48);
        LeoButton bS = MakeConsoleBtn("series-s", "Series S  (más FPS)", pad, y, Look.S(264));
        LeoButton bX = MakeConsoleBtn("series-x", "Series X  (más detalle)", pad + Look.S(278), y, Look.S(264));
        LeoButton bPro = MakeConsoleBtn(Ps5Pro.Id, "PS5 Pro  (máx. calidad)", pad + Look.S(556), y, Look.S(264));

        y += Look.S(40);
        statusLbl = new Label
        {
            Text = "Listo para analizar tu PC con el perfil «" + PcAnalyzer.ConsoleLabel(selectedConsole) + "». Pulsa «Iniciar test de PC».",
            Font = Look.OptFont, ForeColor = Look.Ink,
            Bounds = new Rectangle(pad, y, innerW, Look.S(22)), UseMnemonic = false,
        };
        y += Look.S(26);
        progTrack = new Panel { Bounds = new Rectangle(pad, y, innerW, Look.S(8)), BackColor = Look.Bg };
        progTrack.Paint += (s, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Look.Box(e.Graphics, new RectangleF(0, 0, progTrack.Width, progTrack.Height), Look.S(4), Look.Surface, Look.Border, 1);
            int w = (int)(progTrack.Width * Math.Max(0, Math.Min(100, progressPct)) / 100.0);
            if (w > 4)
            {
                using (GraphicsPath path = Look.Round(new RectangleF(0, 0, w, progTrack.Height), Look.S(4)))
                using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(10, progTrack.Width), progTrack.Height), Look.GradA, Look.GradB, 0f))
                    e.Graphics.FillPath(brush, path);
            }
        };

        y += Look.S(16);
        cardsView = new BenchCardsView { Bounds = new Rectangle(pad, y, innerW, Look.S(382)) };

        y = cardsView.Bottom + Look.S(8);
        var diagLbl = new Label
        {
            Text = "DATOS TOMADOS Y DIAGNÓSTICO DETALLADO", Font = Look.Small, ForeColor = Look.HeaderInk,
            Bounds = new Rectangle(pad, y, Look.S(420), Look.S(16)), UseMnemonic = false,
        };
        y += Look.S(18);
        detailsBox = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            BackColor = Look.Raised, ForeColor = Look.Muted, Font = Look.Letter(11f, FontStyle.Regular, "Consolas", "Segoe UI"),
            Bounds = new Rectangle(pad, y, innerW, Look.S(94)),
            Text = "Selecciona arriba tu consola objetivo (Series S, Series X o PS5 Pro) y pulsa «Iniciar test de PC» (~2 s, 100 % offline).\r\n"
                 + "Al finalizar podrás cambiar de consola para comparar al instante, revisar las referencias locales de PCs similares y exportar tu ficha anónima si lo deseas.",
        };
        Look.DarkScroll(detailsBox);

        int btnY = detailsBox.Bottom + Look.S(12);
        runBtn = new LeoButton { Text = "Iniciar test de PC", Main = true, Bounds = new Rectangle(pad, btnY, Look.S(154), Look.S(34)) };
        applyBtn = new LeoButton { Text = "Aplicar recomendación", Enabled = false, Bounds = new Rectangle(pad + Look.S(164), btnY, Look.S(182), Look.S(34)) };
        applyRefBtn = new LeoButton { Text = "Aplicar variante probada", Enabled = false, Bounds = new Rectangle(pad + Look.S(356), btnY, Look.S(190), Look.S(34)) };
        shareBtn = new LeoButton { Text = "Aportar mi ficha…", Bounds = new Rectangle(pad + Look.S(556), btnY, Look.S(156), Look.S(34)) };
        closeBtn = new LeoButton { Text = "Cerrar", Bounds = new Rectangle(pad + innerW - Look.S(96), btnY, Look.S(96), Look.S(34)) };

        runBtn.Click += delegate { if (!running) StartAnalysis(); };
        applyBtn.Click += delegate { if (LastReport != null) { Applied = LastReport; ApplyMatchedVariant = false; DialogResult = DialogResult.OK; Close(); } };
        applyRefBtn.Click += delegate { if (LastReport != null && LastReport.BestMatch != null && LastReport.BestMatch.CanApply) { Applied = LastReport; ApplyMatchedVariant = true; DialogResult = DialogResult.OK; Close(); } };
        shareBtn.Click += delegate
        {
            PcAnalyzer.Report snap = LastReport ?? PcAnalyzer.QuickSnapshot(gameDir, cacheDir, gpus, selectedConsole);
            using (var sf = new ShareBenchForm(snap, currentPresetId)) sf.ShowDialog(this);
        };
        closeBtn.Click += delegate { Close(); };

        Controls.AddRange(new Control[] { title, dbLbl, bS, bX, bPro, statusLbl, progTrack, cardsView, diagLbl, detailsBox, runBtn, applyBtn, applyRefBtn, shareBtn, closeBtn });
        RefreshConsoleButtons();
        FormClosing += delegate { cancelled = true; };
    }

    LeoButton MakeConsoleBtn(string id, string label, int x, int y, int w)
    {
        var btn = new LeoButton { Text = label, Bounds = new Rectangle(x, y, w, Look.S(30)) };
        btn.Click += delegate
        {
            if (running || selectedConsole == id) return;
            selectedConsole = id;
            RefreshConsoleButtons();
            if (LastReport != null)
            {
                PcAnalyzer.BuildRecommendation(LastReport, selectedConsole);
                RenderReport(LastReport);
                statusLbl.Text = "Recomendación recalculada al instante para «" + PcAnalyzer.ConsoleLabel(selectedConsole) + "».";
            }
            else
            {
                statusLbl.Text = "Listo para analizar tu PC con el perfil «" + PcAnalyzer.ConsoleLabel(selectedConsole) + "». Pulsa «Iniciar test de PC».";
            }
        };
        consoleBtns[id] = btn;
        return btn;
    }

    void RefreshConsoleButtons()
    {
        foreach (KeyValuePair<string, LeoButton> kv in consoleBtns)
        {
            kv.Value.Main = kv.Key == selectedConsole;
            kv.Value.Enabled = !running;
            kv.Value.Invalidate();
        }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Look.DarkTitle(this); }

    void UpdateProgress(int pct, string text)
    {
        if (cancelled || IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(new Action<int, string>(UpdateProgress), pct, text); } catch { } return; }
        progressPct = pct;
        statusLbl.Text = text;
        progTrack.Invalidate();
    }

    void RenderReport(PcAnalyzer.Report report)
    {
        cardsView.Report = report;
        cardsView.Invalidate();
        dbLbl.Text = "Catálogo local: " + (report.BestMatch != null ? report.BestMatch.DbCount : BenchDb.Count()) + " PCs probados · 100 % offline";

        bool canRef = report.BestMatch != null && report.BestMatch.CanApply;
        applyRefBtn.Enabled = canRef;
        applyRefBtn.On = canRef;
        applyRefBtn.Invalidate();

        var sb = new StringBuilder();
        sb.AppendLine("Resumen: " + report.Summary);
        sb.AppendLine("Medición: CPU 1 hilo " + report.CpuSingleScore.ToString("0") + " it/s · multi " + report.CpuMultiScore.ToString("0") + " it/s"
            + (report.DiskReadMbSec > 0 ? " · lectura disco ~" + report.DiskReadMbSec.ToString("0") + " MB/s" : "")
            + (report.GameFreeGb > 0 ? " · libre juego " + report.GameFreeGb.ToString("0.0") + " GB" : "")
            + (report.CacheFreeGb > 0 ? " · libre caché " + report.CacheFreeGb.ToString("0.0") + " GB" : ""));
        foreach (string note in report.Notes) sb.AppendLine("  • " + note);
        if (report.BestMatch != null && report.BestMatch.Entry != null)
        {
            sb.AppendLine("Referencia aplicada al comparar: [" + report.BestMatch.Entry.Id + "] (" + report.BestMatch.Score + " %, " + report.BestMatch.TierLabel + ")");
            foreach (string dl in report.BestMatch.DiffLines) sb.AppendLine("  • " + dl);
        }
        detailsBox.Text = sb.ToString();
    }

    void StartAnalysis()
    {
        running = true;
        cancelled = false;
        LastReport = null;
        string target = selectedConsole;
        RefreshConsoleButtons();
        runBtn.Enabled = false;
        applyBtn.Enabled = false;
        applyBtn.Main = false;
        applyBtn.Invalidate();
        applyRefBtn.Enabled = false;
        applyRefBtn.On = false;
        applyRefBtn.Invalidate();
        cardsView.Report = null;
        cardsView.Invalidate();
        detailsBox.Text = "Ejecutando pruebas rápidas de CPU, memoria, discos y comparación local para «" + PcAnalyzer.ConsoleLabel(target) + "»…\r\n";
        var t = new Thread(() =>
        {
            PcAnalyzer.Report report = null;
            string error = null;
            try { report = PcAnalyzer.Run(gameDir, cacheDir, gpus, target, () => cancelled, UpdateProgress); }
            catch (Exception ex) { error = ex.Message; }
            if (!cancelled && !IsDisposed)
            {
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        running = false;
                        RefreshConsoleButtons();
                        runBtn.Enabled = true;
                        if (cancelled || IsDisposed) return;
                        if (error != null || report == null)
                        {
                            statusLbl.Text = "Error en el análisis: " + (error ?? "desconocido");
                            return;
                        }
                        LastReport = report;
                        runBtn.Text = "Repetir test";
                        runBtn.Main = false;
                        runBtn.Invalidate();
                        applyBtn.Enabled = true;
                        applyBtn.Main = true;
                        applyBtn.Invalidate();
                        RenderReport(report);
                    }));
                }
                catch { }
            }
        }) { IsBackground = true };
        t.Start();
    }
}

// Modal Opt-in: compartir ficha 100 % anónima (Discord/WhatsApp, Escritorio .json o GitHub Issue).
class ShareBenchForm : Form
{
    readonly PcAnalyzer.Report report;
    readonly string presetId;
    readonly TextBox fpsBox, vramBox, previewBox;
    readonly Picker stutterBox;
    readonly CheckBox consentChk;
    readonly LeoButton copyBtn, saveBtn, issueBtn;
    readonly Label toastLbl;
    BenchDb.Entry currentEntry;
    string currentSnippet = "";
    bool sanitizing, metricsValid;

    public ShareBenchForm(PcAnalyzer.Report report, string presetId)
    {
        this.report = report;
        this.presetId = presetId ?? "";

        Text = "NoHope — Aportar mi ficha anónima (Opt-in)";
        Font = Look.Body;
        BackColor = Look.Bg;
        ForeColor = Look.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int wantW = Look.S(760), wantH = Look.S(586);
        ClientSize = new Size(Math.Min(wantW, Math.Max(Look.S(500), area.Width - Look.S(40))), Math.Min(wantH, Math.Max(Look.S(420), area.Height - Look.S(60))));
        if (ClientSize.Width < wantW || ClientSize.Height < wantH) { AutoScroll = true; AutoScrollMinSize = new Size(wantW, wantH); Look.DarkScroll(this); }

        int pad = Look.S(20), innerW = Look.S(720);
        var title = new Label
        {
            Text = "Aportar mi ficha anónima (Opt-in)", Font = Look.Title, ForeColor = Look.HeaderInk,
            Bounds = new Rectangle(pad, Look.S(12), innerW, Look.S(34)), UseMnemonic = false,
        };
        var sub = new Label
        {
            Text = "100 % voluntario y sin envíos ocultos. Revisa tu ficha antes de copiarla, guardarla o abrir GitHub.",
            Font = Look.Body, ForeColor = Look.Muted,
            Bounds = new Rectangle(pad, Look.S(48), innerW, Look.S(22)), UseMnemonic = false,
        };

        // Paneles de privacidad (Sí / Nunca)
        var privPanel = new Panel { Bounds = new Rectangle(pad, Look.S(76), innerW, Look.S(84)), BackColor = Look.Bg };
        privPanel.Paint += (s, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int gGap = Look.S(10), hw = (privPanel.Width - gGap) / 2;
            var rOk = new RectangleF(0, 0, hw, privPanel.Height - 1);
            var rNo = new RectangleF(hw + gGap, 0, privPanel.Width - hw - gGap, privPanel.Height - 1);
            Look.Box(e.Graphics, rOk, Look.S(8), Color.FromArgb(18, 34, 25), Look.Ok, 1);
            Look.Box(e.Graphics, rNo, Look.S(8), Color.FromArgb(40, 19, 25), Look.Danger, 1);
            using (var hb = Look.Letter(11f, FontStyle.Bold, "Segoe UI Semibold"))
            using (var tx = Look.Letter(10.5f, FontStyle.Regular, "Segoe UI"))
            {
                int ox = (int)rOk.X + Look.S(10), ow = (int)rOk.Width - Look.S(20);
                int nx = (int)rNo.X + Look.S(10), nw = (int)rNo.Width - Look.S(20);
                Look.Line(e.Graphics, "SÍ SE INCLUYE (solo hardware y métricas)", hb, Look.Ok, new Rectangle(ox, Look.S(8), ow, Look.S(18)));
                Look.Line(e.Graphics, "• CPU, hilos, score 1T, GPU, VRAM y RAM total", tx, Look.Ink, new Rectangle(ox, Look.S(28), ow, Look.S(16)));
                Look.Line(e.Graphics, "• Tipo SSD/HDD, rango espacio libre y preset", tx, Look.Ink, new Rectangle(ox, Look.S(45), ow, Look.S(16)));
                Look.Line(e.Graphics, "• FPS reales y VRAM (GB) vistos en el overlay F9", tx, Look.Muted, new Rectangle(ox, Look.S(62), ow, Look.S(16)));

                Look.Line(e.Graphics, "NUNCA SE INCLUYE (bloqueado por diseño)", hb, Look.Danger, new Rectangle(nx, Look.S(8), nw, Look.S(18)));
                Look.Line(e.Graphics, "• Ni tu usuario de Windows ni nombre del PC", tx, Look.Ink, new Rectangle(nx, Look.S(28), nw, Look.S(16)));
                Look.Line(e.Graphics, "• Ni rutas (C:\\Users\\...), IP ni series de disco", tx, Look.Ink, new Rectangle(nx, Look.S(45), nw, Look.S(16)));
                Look.Line(e.Graphics, "• Ni partidas guardadas ni conexiones ocultas", tx, Look.Muted, new Rectangle(nx, Look.S(62), nw, Look.S(16)));
            }
        };

        // Fila obligatoria de resultados F9 (solo números, no en blanco, desplegable estilizado Picker)
        int y = privPanel.Bottom + Look.S(14);
        var f9Lbl = new Label { Text = "Datos F9 (obligatorio):", Font = Look.OptFont, ForeColor = Look.HeaderInk, Bounds = new Rectangle(pad, y + Look.S(3), Look.S(180), Look.S(22)), UseMnemonic = false };
        var lFps = new Label { Text = "FPS reales:", Font = Look.Small, ForeColor = Look.Muted, Bounds = new Rectangle(pad + Look.S(184), y + Look.S(4), Look.S(72), Look.S(20)), UseMnemonic = false };
        fpsBox = new TextBox { Text = "", MaxLength = 6, BackColor = Look.Surface, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(pad + Look.S(258), y + Look.S(1), Look.S(64), Look.S(24)) };
        var lVram = new Label { Text = "VRAM (GB):", Font = Look.Small, ForeColor = Look.Muted, Bounds = new Rectangle(pad + Look.S(334), y + Look.S(4), Look.S(76), Look.S(20)), UseMnemonic = false };
        vramBox = new TextBox { Text = "", MaxLength = 5, BackColor = Look.Surface, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(pad + Look.S(412), y + Look.S(1), Look.S(60), Look.S(24)) };
        var lStut = new Label { Text = "Tirones:", Font = Look.Small, ForeColor = Look.Muted, Bounds = new Rectangle(pad + Look.S(484), y + Look.S(4), Look.S(58), Look.S(20)), UseMnemonic = false };
        stutterBox = new Picker { Bounds = new Rectangle(pad + Look.S(544), y - Look.S(2), Look.S(176), Look.S(28)), ShowArrows = true };
        stutterBox.SetItems(new[] { "ninguno", "leves", "fuertes" }, "ninguno");

        fpsBox.KeyPress += (s, e) => FilterNumericKey(fpsBox, e);
        vramBox.KeyPress += (s, e) => FilterNumericKey(vramBox, e);
        fpsBox.TextChanged += delegate { SanitizeNumericText(fpsBox); RefreshPreview(); };
        vramBox.TextChanged += delegate { SanitizeNumericText(vramBox); RefreshPreview(); };
        stutterBox.Changed += delegate { RefreshPreview(); };

        y += Look.S(36);
        var prevLbl = new Label { Text = "VISTA PREVIA LITERAL DE TU FICHA ANÓNIMA", Font = Look.Small, ForeColor = Look.HeaderInk, Bounds = new Rectangle(pad, y, innerW, Look.S(16)), UseMnemonic = false };
        y += Look.S(18);
        previewBox = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            BackColor = Look.Raised, ForeColor = Look.Ink, Font = Look.Letter(11.5f, FontStyle.Regular, "Consolas", "Segoe UI"),
            Bounds = new Rectangle(pad, y, innerW, Look.S(164)),
        };
        Look.DarkScroll(previewBox);

        y = previewBox.Bottom + Look.S(10);
        consentChk = new CheckBox
        {
            Text = "Revisé la vista previa de arriba: no contiene mi usuario, rutas ni datos privados y quiero exportarla voluntariamente.",
            Font = Look.Body, ForeColor = Look.Ink, BackColor = Look.Bg,
            Bounds = new Rectangle(pad, y, innerW, Look.S(26)),
        };
        consentChk.CheckedChanged += delegate { UpdateButtons(); };

        y += Look.S(34);
        copyBtn = new LeoButton { Text = "Copiar para Discord / WhatsApp", Enabled = false, Bounds = new Rectangle(pad, y, Look.S(230), Look.S(34)) };
        saveBtn = new LeoButton { Text = "Guardar en Escritorio (.json)", Enabled = false, Bounds = new Rectangle(pad + Look.S(240), y, Look.S(212), Look.S(34)) };
        issueBtn = new LeoButton { Text = "Abrir Issue en GitHub", Enabled = false, Bounds = new Rectangle(pad + Look.S(462), y, Look.S(162), Look.S(34)) };
        var closeBtn = new LeoButton { Text = "Cerrar", Bounds = new Rectangle(pad + innerW - Look.S(86), y, Look.S(86), Look.S(34)) };

        copyBtn.Click += delegate
        {
            if (!metricsValid) { ShowToast("Completa FPS reales (5–300) y VRAM (2–64 GB) con solo números.", Look.Warn); return; }
            try
            {
                Clipboard.SetText(currentSnippet);
                ShowToast("¡Copiado! Solo haz Ctrl+V en tu grupo de Discord o WhatsApp.", Look.Ok);
            }
            catch (Exception ex) { ShowToast("No se pudo copiar al portapapeles: " + ex.Message, Look.Danger); }
        };
        saveBtn.Click += delegate
        {
            if (!metricsValid) { ShowToast("Completa FPS reales (5–300) y VRAM (2–64 GB) con solo números.", Look.Warn); return; }
            try
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string slug = Regex.Replace((currentEntry.GpuLabel ?? "pc").ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
                if (slug == "") slug = "pc";
                string path = Path.Combine(desk, "nohope-ficha-" + slug + ".json");
                string json = BenchDb.SerializeEntry(currentEntry, "");
                Program.AtomicWriteBytes(path, new UTF8Encoding(false).GetBytes(json + "\r\n"), false);
                ShowToast("Guardado en Escritorio: " + Path.GetFileName(path), Look.Ok);
                try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
            }
            catch (Exception ex) { ShowToast("No se pudo guardar en Escritorio: " + ex.Message, Look.Danger); }
        };
        issueBtn.Click += delegate
        {
            if (!metricsValid) { ShowToast("Completa FPS reales (5–300) y VRAM (2–64 GB) con solo números.", Look.Warn); return; }
            try
            {
                string url = BenchDb.BuildGitHubIssueUrl(currentEntry, currentSnippet);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                ShowToast("Issue prellenado abierto en tu navegador (solo se publica si pulsas Submit).", Look.Ok);
            }
            catch (Exception ex) { ShowToast("No se pudo abrir el navegador: " + ex.Message, Look.Danger); }
        };
        closeBtn.Click += delegate { Close(); };

        toastLbl = new Label { Text = "", Font = Look.Small, ForeColor = Look.Warn, Bounds = new Rectangle(pad, y + Look.S(40), innerW, Look.S(22)), UseMnemonic = false };

        Controls.AddRange(new Control[] { title, sub, privPanel, f9Lbl, lFps, fpsBox, lVram, vramBox, lStut, stutterBox, prevLbl, previewBox, consentChk, copyBtn, saveBtn, issueBtn, closeBtn, toastLbl });
        RefreshPreview();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Look.DarkTitle(this); }

    static void FilterNumericKey(TextBox box, KeyPressEventArgs e)
    {
        if (char.IsControl(e.KeyChar) || char.IsDigit(e.KeyChar)) return;
        if (e.KeyChar == '.' || e.KeyChar == ',')
        {
            string remaining = box.Text.Remove(box.SelectionStart, box.SelectionLength);
            if (remaining.IndexOf('.') < 0 && remaining.IndexOf(',') < 0 && remaining.Length > 0) return;
        }
        e.Handled = true;
    }

    void SanitizeNumericText(TextBox box)
    {
        if (sanitizing) return;
        string raw = box.Text ?? "";
        var sb = new StringBuilder(raw.Length);
        bool hasSep = false;
        foreach (char c in raw)
        {
            if (char.IsDigit(c)) sb.Append(c);
            else if ((c == '.' || c == ',') && !hasSep && sb.Length > 0) { sb.Append('.'); hasSep = true; }
        }
        string clean = sb.ToString();
        if (clean == raw) return;
        sanitizing = true;
        int pos = Math.Min(box.SelectionStart, clean.Length);
        box.Text = clean;
        box.SelectionStart = pos;
        sanitizing = false;
    }

    void RefreshPreview()
    {
        double fps = 0, vram = 0;
        string fpsRaw = (fpsBox.Text ?? "").Trim().Replace(',', '.');
        string vramRaw = (vramBox.Text ?? "").Trim().Replace(',', '.');
        bool fpsOk = fpsRaw != "" && double.TryParse(fpsRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out fps) && !double.IsNaN(fps) && !double.IsInfinity(fps) && fps >= 5 && fps <= 300;
        bool vramOk = vramRaw != "" && double.TryParse(vramRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out vram) && !double.IsNaN(vram) && !double.IsInfinity(vram) && vram >= 2 && vram <= 64;
        if (!fpsOk) fps = 0;
        if (!vramOk) vram = 0;
        metricsValid = fpsOk && vramOk;

        Color badBg = Color.FromArgb(46, 20, 28);
        fpsBox.BackColor = fpsOk ? Look.Surface : badBg;
        vramBox.BackColor = vramOk ? Look.Surface : badBg;

        if (!metricsValid)
            ShowToast("Obligatorio (solo números): ingresa FPS reales (5–300) y VRAM usada en GB (2–64).", Look.Warn);
        else if (toastLbl.ForeColor == Look.Warn)
            toastLbl.Text = "";

        string stut = string.IsNullOrEmpty(stutterBox.Value) ? "ninguno" : stutterBox.Value;
        currentEntry = BenchDb.BuildUserEntry(report, presetId, fps, vram, stut);
        currentSnippet = BenchDb.BuildSnippet(currentEntry);
        previewBox.Text = currentSnippet;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        bool ok = consentChk.Checked && metricsValid;
        copyBtn.Enabled = ok; copyBtn.Main = ok; copyBtn.Invalidate();
        saveBtn.Enabled = ok; saveBtn.On = ok; saveBtn.Invalidate();
        issueBtn.Enabled = ok; issueBtn.Invalidate();
    }

    void ShowToast(string msg, Color color) { toastLbl.ForeColor = color; toastLbl.Text = msg; }
}

// Flujo de curación para FR4NK1E y AndyRCC: valida aportes de Discord, .json o VIrage y los integra en benchmarks-db.json.
class CuratorForm : Form
{
    readonly TextBox inputBox, resultBox;
    readonly ListBox dbList;
    readonly CheckBox syncDevChk;
    readonly LeoButton addBtn, delBtn;
    readonly Label statusLbl;
    BenchDb.Entry validated;
    List<BenchDb.Entry> entries = new List<BenchDb.Entry>();

    public CuratorForm()
    {
        Text = "NoHope — Curador de catálogo (benchmarks-db.json)";
        Font = Look.Body;
        BackColor = Look.Bg;
        ForeColor = Look.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int wantW = Look.S(860), wantH = Look.S(660);
        ClientSize = new Size(Math.Min(wantW, Math.Max(Look.S(520), area.Width - Look.S(36))), Math.Min(wantH, Math.Max(Look.S(440), area.Height - Look.S(56))));
        if (ClientSize.Width < wantW || ClientSize.Height < wantH) { AutoScroll = true; AutoScrollMinSize = new Size(wantW, wantH); Look.DarkScroll(this); }

        int pad = Look.S(20), innerW = Look.S(820);
        var title = new Label
        {
            Text = "Curador del catálogo de PCs probados", Font = Look.Title, ForeColor = Look.HeaderInk,
            Bounds = new Rectangle(pad, Look.S(10), innerW, Look.S(34)), UseMnemonic = false,
        };
        var sub = new Label
        {
            Text = "Pega un bloque [NOHOPE-BENCH-V1] de Discord/WhatsApp, carga un archivo .json o importa una corrida completa de VIrage para validar e integrar.",
            Font = Look.Body, ForeColor = Look.Muted, Bounds = new Rectangle(pad, Look.S(46), innerW, Look.S(22)), UseMnemonic = false,
        };

        int y = Look.S(76);
        var pasteBtn = new LeoButton { Text = "Pegar portapapeles", Bounds = new Rectangle(pad, y, Look.S(152), Look.S(30)) };
        var loadJsonBtn = new LeoButton { Text = "Cargar .json…", Bounds = new Rectangle(pad + Look.S(160), y, Look.S(126), Look.S(30)) };
        var virageBtn = new LeoButton { Text = "Importar carpeta VIrage…", Bounds = new Rectangle(pad + Look.S(294), y, Look.S(198), Look.S(30)) };
        var clearBtn = new LeoButton { Text = "Limpiar", Bounds = new Rectangle(pad + Look.S(500), y, Look.S(84), Look.S(30)) };
        var valBtn = new LeoButton { Text = "Validar y previsualizar", Main = true, Bounds = new Rectangle(pad + innerW - Look.S(190), y, Look.S(190), Look.S(30)) };

        y += Look.S(38);
        int halfW = (innerW - Look.S(12)) / 2;
        var inLbl = new Label { Text = "ENTRADA RECIBIDA (Discord / JSON)", Font = Look.Small, ForeColor = Look.HeaderInk, Bounds = new Rectangle(pad, y, halfW, Look.S(16)), UseMnemonic = false };
        var outLbl = new Label { Text = "RESULTADO DEL VALIDADOR → benchmarks-db.json", Font = Look.Small, ForeColor = Look.HeaderInk, Bounds = new Rectangle(pad + halfW + Look.S(12), y, halfW, Look.S(16)), UseMnemonic = false };

        y += Look.S(18);
        inputBox = new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Look.Raised, ForeColor = Look.Ink, Font = Look.Letter(11f, FontStyle.Regular, "Consolas", "Segoe UI"),
            Bounds = new Rectangle(pad, y, halfW, Look.S(230)),
        };
        resultBox = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Look.Raised, ForeColor = Look.Muted, Font = Look.Letter(11f, FontStyle.Regular, "Consolas", "Segoe UI"),
            Bounds = new Rectangle(pad + halfW + Look.S(12), y, halfW, Look.S(230)),
            Text = "Pulsa «Validar y previsualizar» o «Importar carpeta VIrage…» para verificar rangos físicos y privacidad antes de agregar.",
        };
        Look.DarkScroll(inputBox);
        Look.DarkScroll(resultBox);

        y = inputBox.Bottom + Look.S(10);
        addBtn = new LeoButton { Text = "Agregar a benchmarks-db.json", Enabled = false, Bounds = new Rectangle(pad, y, Look.S(232), Look.S(34)) };
        syncDevChk = new CheckBox
        {
            Text = "Sincronizar también con main-loader\\benchmarks-db.json (repo)",
            Font = Look.Small, ForeColor = Look.Muted, BackColor = Look.Bg,
            Checked = BenchDb.DevDbPath != null, Visible = BenchDb.DevDbPath != null,
            Bounds = new Rectangle(pad + Look.S(244), y + Look.S(6), Look.S(430), Look.S(22)),
        };

        y += Look.S(44);
        var listLbl = new Label { Text = "ENTRADAS ACTUALES EN benchmarks-db.json", Font = Look.Small, ForeColor = Look.HeaderInk, Bounds = new Rectangle(pad, y, Look.S(420), Look.S(16)), UseMnemonic = false };
        y += Look.S(18);
        dbList = new ListBox
        {
            BackColor = Look.Raised, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle,
            Font = Look.Letter(11f, FontStyle.Regular, "Consolas", "Segoe UI"),
            Bounds = new Rectangle(pad, y, innerW, Look.S(110)),
        };

        int botY = dbList.Bottom + Look.S(10);
        delBtn = new LeoButton { Text = "Eliminar seleccionada", Bounds = new Rectangle(pad, botY, Look.S(172), Look.S(32)) };
        statusLbl = new Label { Text = "", Font = Look.Small, ForeColor = Look.Ok, Bounds = new Rectangle(pad + Look.S(184), botY + Look.S(6), innerW - Look.S(290), Look.S(22)), UseMnemonic = false };
        var closeBtn = new LeoButton { Text = "Cerrar", Bounds = new Rectangle(pad + innerW - Look.S(96), botY, Look.S(96), Look.S(32)) };

        pasteBtn.Click += delegate
        {
            try { if (Clipboard.ContainsText()) { inputBox.Text = Clipboard.GetText(); RunValidate(); } }
            catch { }
        };
        loadJsonBtn.Click += delegate
        {
            using (var dlg = new OpenFileDialog { Filter = "Fichas JSON (*.json)|*.json|Todos (*.*)|*.*", Title = "Cargar ficha anónima" })
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try { inputBox.Text = File.ReadAllText(dlg.FileName, Encoding.UTF8); RunValidate(); }
                    catch (Exception ex) { SetStatus("No se pudo leer el archivo: " + ex.Message, Look.Danger); }
                }
        };
        virageBtn.Click += delegate
        {
            using (var dlg = new FolderBrowserDialog { Description = "Elige la carpeta de una corrida de VIrage (con run.json y victory.log)" })
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    BenchDb.Entry imp;
                    List<string> chks;
                    bool ok = BenchDb.ImportVirageFolder(dlg.SelectedPath, out imp, out chks);
                    ShowValidation(ok, imp, chks);
                    if (ok && imp != null) inputBox.Text = BenchDb.SerializeEntry(imp, "");
                }
        };
        clearBtn.Click += delegate
        {
            inputBox.Text = "";
            validated = null;
            addBtn.Enabled = false; addBtn.On = false; addBtn.Invalidate();
            resultBox.Text = "";
            SetStatus("", Look.Muted);
        };
        valBtn.Click += delegate { RunValidate(); };
        addBtn.Click += delegate
        {
            if (validated == null) return;
            try
            {
                string targetPath = File.Exists(BenchDb.DbPath) ? BenchDb.DbPath : BenchDb.DevDbPath;
                entries = BenchDb.LoadStrict(targetPath);
                int idx = entries.FindIndex(x => x.Id.Equals(validated.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (MessageBox.Show("Ya existe la entrada «" + validated.Id + "» (" + entries[idx].Source + "). ¿Reemplazarla?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    entries[idx] = validated;
                }
                else entries.Add(validated);
                BenchDb.SaveAll(entries, syncDevChk.Visible && syncDevChk.Checked);
                ReloadList();
                SetStatus("Entrada «" + validated.Id + "» guardada (" + entries.Count + " total en catálogo).", Look.Ok);
            }
            catch (Exception ex)
            {
                SetStatus("Operación cancelada para proteger benchmarks-db.json: " + ex.Message, Look.Danger);
                MessageBox.Show("No se modificó benchmarks-db.json porque el archivo actual tiene un error de lectura/JSON:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        delBtn.Click += delegate
        {
            int idx = dbList.SelectedIndex;
            if (idx < 0 || idx >= entries.Count) return;
            string id = entries[idx].Id;
            if (MessageBox.Show("¿Eliminar la entrada «" + id + "» del catálogo?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                string targetPath = File.Exists(BenchDb.DbPath) ? BenchDb.DbPath : BenchDb.DevDbPath;
                entries = BenchDb.LoadStrict(targetPath);
                int realIdx = entries.FindIndex(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (realIdx < 0) { ReloadList(); return; }
                entries.RemoveAt(realIdx);
                BenchDb.SaveAll(entries, syncDevChk.Visible && syncDevChk.Checked);
                ReloadList();
                SetStatus("Entrada «" + id + "» eliminada.", Look.Warn);
            }
            catch (Exception ex)
            {
                SetStatus("Operación cancelada para proteger benchmarks-db.json: " + ex.Message, Look.Danger);
                MessageBox.Show("No se modificó benchmarks-db.json porque el archivo actual tiene un error de lectura/JSON:\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        closeBtn.Click += delegate { Close(); };

        Controls.AddRange(new Control[] { title, sub, pasteBtn, loadJsonBtn, virageBtn, clearBtn, valBtn, inLbl, outLbl, inputBox, resultBox, addBtn, syncDevChk, listLbl, dbList, delBtn, statusLbl, closeBtn });
        ReloadList();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Look.DarkTitle(this); }

    void RunValidate()
    {
        BenchDb.Entry parsed;
        List<string> chks;
        bool ok = BenchDb.ParseCuratorText(inputBox.Text, out parsed, out chks);
        ShowValidation(ok, parsed, chks);
    }

    void ShowValidation(bool ok, BenchDb.Entry entry, List<string> checks)
    {
        validated = ok ? entry : null;
        addBtn.Enabled = ok;
        addBtn.On = ok;
        addBtn.Invalidate();
        var sb = new StringBuilder();
        foreach (string c in checks) sb.AppendLine(c);
        if (ok && entry != null)
        {
            sb.AppendLine();
            sb.AppendLine(BenchDb.SerializeEntry(entry, ""));
            SetStatus("Validación correcta. Pulsa «Agregar a benchmarks-db.json».", Look.Ok);
        }
        else
        {
            SetStatus("Rechazado por el validador. Revisa los avisos.", Look.Danger);
        }
        resultBox.Text = sb.ToString();
    }

    void ReloadList()
    {
        dbList.Items.Clear();
        try
        {
            string targetPath = File.Exists(BenchDb.DbPath) ? BenchDb.DbPath : BenchDb.DevDbPath;
            entries = BenchDb.LoadStrict(targetPath);
        }
        catch (Exception ex)
        {
            entries = new List<BenchDb.Entry>();
            SetStatus("AVISO: benchmarks-db.json tiene error de JSON (" + ex.Message + "). Corrígelo antes de guardar.", Look.Danger);
        }
        foreach (BenchDb.Entry e in entries)
            dbList.Items.Add("[" + e.Source + "] " + e.Id + " — " + e.CpuLabel + " + " + e.GpuLabel + " (" + e.VramGb.ToString("0") + " GB · " + e.CacheStorage.ToUpperInvariant() + ") · " + e.AvgFps.ToString("0.0") + " FPS");
        delBtn.Enabled = entries.Count > 0;
    }

    void SetStatus(string msg, Color c) { statusLbl.ForeColor = c; statusLbl.Text = msg; }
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (art != null) art.Dispose();
            if (big != null) big.Dispose();
        }
        base.Dispose(disposing);
    }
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
    readonly List<Row> optionRows = new List<Row>();
    readonly List<Page> pages = new List<Page>();
    readonly Dictionary<string, string> loader = LoaderIni.Load();
    readonly SettingsIni settings = new SettingsIni(Program.SettingsPath());
    readonly List<Gpu.Adapter> gpus = Gpu.Adapters();
    AjustesTxt ajustes = new AjustesTxt();

    readonly Panel side = new Panel { Dock = DockStyle.Left, Width = Look.S(200), BackColor = Look.Raised };
    readonly Panel host = new Panel { Dock = DockStyle.Fill, BackColor = Look.Bg };
    readonly InfoPanel info = new InfoPanel { Visible = false };
    readonly Label banner = new Label { Dock = DockStyle.Top, BackColor = Look.ThemeId == "leonida" ? Look.Rgb(0x3A2610) : Look.Rgb(0x2D1318), ForeColor = Look.Warn, Padding = new Padding(Look.S(28), Look.S(8), Look.S(28), Look.S(8)), UseMnemonic = false };
    readonly Label status = new Label { ForeColor = Look.Ink, AutoEllipsis = true, UseMnemonic = false };
    readonly Label summary = new Label { ForeColor = Look.Faint, AutoEllipsis = true, UseMnemonic = false };
    LeoButton saveButton;
    Page current;
    bool busy = true;        // cambiando muchos controles a la vez

    static readonly string[] GameFiles = { "appdata0.rpf", @"data\ttdb\graphics\ttdb_graphics.ttpf" };   // pcsetup.rs

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);

    public PanelForm()
    {
        string themeLabel = Look.ThemeId == "leonida" ? "Leonida" : Look.ThemeId == "nohope-rojo" ? "NoHope Rojo" : "Menú GTA VI";
        Text = "NoHope v" + Program.AppVersion + " — " + themeLabel;
        Font = Look.Body;
        BackColor = Look.Bg;
        ForeColor = Look.Ink;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        using (Bitmap badge = Art.Badge(64))
        {
            IntPtr hIcon = badge.GetHicon();
            try { using (Icon tmp = Icon.FromHandle(hIcon)) Icon = (Icon)tmp.Clone(); }
            finally { DestroyIcon(hIcon); }
        }
        Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Look.S(1140), Look.S(720));
        MinimumSize = new Size(Math.Min(Look.S(980), screen.Width), Math.Min(Look.S(560), screen.Height));
        Size = new Size(Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
        StartPosition = FormStartPosition.CenterScreen;

        activeProfile = ProfileStore.Exists(loader["perfil_activo"]) ? loader["perfil_activo"] : ProfileStore.DefaultName;

        BuildHome();
        BuildPerformance();
        BuildOptions("General", "\uE713", "General");
        BuildIni("Gráficos", "\uE7F4", "picture", "Los ajustes de settings.ini, los mismos del menú F10 del juego. «default» deja el valor del juego.");
        BuildOptions("Mando y teclado", "\uE765", "Mando");
        BuildIni("DualSense", "\uE7FC", "controller", "Las opciones del mando de settings.ini, las mismas del menú F10: luz, altavoz, gatillos, panel táctil y qué pulsa cada botón. «default» deja el valor de vodka.");
        BuildMods();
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
        RefreshProfileUi();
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
        bool hasHelp = page.List != null && page.List.Rows.Any(r => r.Name != "");
        Row first = page.List == null ? null : (page.List.Current != null && page.List.Current.Shown ? page.List.Current : page.List.Rows.FirstOrDefault(r => r.Shown && r.Name != "") ?? page.List.Rows.FirstOrDefault(r => r.Name != ""));
        info.Visible = hasHelp;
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

    static WrapPanel Strip(params Control[] controls)
    {
        var strip = new WrapPanel { GapX = Look.S(10), GapY = Look.S(8) };
        strip.Controls.AddRange(controls);
        strip.Reflow(Look.S(600));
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
        LeoButton pcTestHomeBtn = Btn("Test de PC (BETA)", 148, delegate { RunPcTest(); });
        pcTestHomeBtn.On = true;
        var consoleTitle = new Label { Text = "Consola", Font = Look.Head, ForeColor = Look.HeaderInk, AutoSize = true };
        var presetTitle = new Label { Text = "Calidad gráfica", Font = Look.Head, ForeColor = Look.HeaderInk, AutoSize = true };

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

        home.Controls.AddRange(new Control[] { browse, pcTestHomeBtn, folder, found, consoleTitle, presetTitle, consoleNote, recommended, presetNote });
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
            pcTestHomeBtn.Location = new Point(browse.Left - Look.S(10) - pcTestHomeBtn.Width, top + Look.S(4));
            folder.SetBounds(pad, top + Look.S(2), pcTestHomeBtn.Left - pad - Look.S(12), Look.S(18));
            found.SetBounds(pad, top + Look.S(21), pcTestHomeBtn.Left - pad - Look.S(12), Look.S(18));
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
        found.Text = gameDir == "" ? "" : error ?? (missing.Length > 0 ? "Faltan archivos del juego: " + string.Join(", ", missing) + ". Vuelve a copiarlo." : "Juego encontrado · Base local: " + BenchDb.Count() + " PCs probados.");
        browse.Text = gameDir == "" ? "Elegir carpeta" : "Cambiar carpeta";
        browse.On = error != null;
        found.ForeColor = error == null && missing.Length == 0 ? Look.Ok : Look.Danger;

        foreach (Plate plate in plates) plate.On = plate.Name == consoleNow;
        bool pro = consoleNow == Ps5Pro.Id, small = best != null && best.VramGb > 0 && best.VramGb < Ps5Pro.MinVramGb;
        consoleNote.Text = pro
            ? (small ? "Pide 12 GB de VRAM y tu gráfica tiene " + best.VramGb.ToString("0.#") + "." : "Arranca como Series X, con 48 ajustes gráficos puestos por ti.")
                + (HasNvidia && !Program.Exists(@"dlss\nvngx_dlssd.dll") ? " Falta dlss\\nvngx_dlssd.dll: sin ella no hay Ray Reconstruction." : "")
            : consoleNow == "series-x" ? "Más detalle que Series S, y más VRAM." : "Ahorra VRAM.";
        consoleNote.ForeColor = pro && small ? Look.Danger : Look.Muted;
        Recommend(out console, out texture);
        // Con menos de 7 GB la recomendación también baja las texturas.
        if (!pro && console == consoleNow && texture != null) consoleNote.Text += " Con tu VRAM conviene bajar también «Detalle de texturas».";
        recommended.Visible = console != null && (consoleNow != console || texture != null && FieldOf("texture_detail") != null && FieldOf("texture_detail").Get() != texture);

        string now = PresetNow();
        foreach (Postcard card in cards)
        {
            card.On = card.Id == now;
            card.Enabled = card.Id != "custom" || now == "custom" || beforePreset != null;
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
        if (consoleNow == "series-x" && Ps5Pro.IsOn(k => FieldOf(k).Get())) consoleNow = Ps5Pro.Id;
        console.Original = consoleNow;
    }

    // Al entrar en PS5 Pro pone sus valores en el panel; al salir devuelve los que
    // había (o «default»), pero solo en los que siguen como los dejó PS5 Pro.
    void SetConsole(string id)
    {
        string old = consoleNow, said = "";
        if (id == old) return;
        consoleNow = id;
        if (id == Ps5Pro.Id || old == Ps5Pro.Id)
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
        Field nrField = FieldOf("neural_rendering");
        bool neural = nrField != null && nrField.Get() == "on";
        bool int8Fg = old && streamline && fast && Program.Exists(@"dlss-int8\dlssg_sm86.dll");
        unlock = old && streamline && !fast && !neural && Program.Exists(@"mfg\MFGUnlocker.dll");
        return streamline && (arch == "ada" || arch == "blackwell") || int8Fg || unlock ? "dlss" : "fsr";
    }

    // El preajuste que coincide con el panel, sin mirar la generación de fotogramas
    // (matchesPreset), o "custom".
    string PresetNow()
    {
        Preset now = Preset.All.FirstOrDefault(p => p.Values(HasNvidia, "").All(v => v.Key.StartsWith("frame_") || (FieldOf(v.Key) != null && FieldOf(v.Key).Get() == v.Value)));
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
        IniOption option = settings.Options.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        string variable = option == null || option.WinsVar == null ? "" : ajustes.Get(option.WinsVar).ToLowerInvariant();
        if (variable != "") return variable;
        Field f = FieldOf(key);
        return f == null ? "default" : f.Get();
    }

    Field FieldOf(string key) { return fields.FirstOrDefault(f => f.Key.Equals(key, StringComparison.OrdinalIgnoreCase)); }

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
        summary.Text = "Perfil: " + activeProfile + " · "
            + (consoleNow == Ps5Pro.Id ? "PS5 Pro" : consoleNow == "series-x" ? "Series X" : "Series S") + ", "
            + (up == "off" ? "TAAU" : up.ToUpperInvariant() + " " + Preset.ModeName(mode)) + ", " + (size == "" ? "resolución del juego" : size);
        PaintHome();
        RefreshNoHopePresetButtons();
        RefreshDependencies();
        if (current != null && current.List != null) current.List.Invalidate();
        if (info != null) info.Invalidate();
    }

    // ---- Rendimiento NoHope: perfiles nombrados, presets 1-clic, herramientas y controles ----

    string activeProfile = ProfileStore.DefaultName;
    Picker profilePicker;
    LeoButton profileRenameBtn, profileDeleteBtn;
    bool switchingProfile;
    readonly Dictionary<string, LeoButton> noHopePresetBtns = new Dictionary<string, LeoButton>();

    static readonly string[] NoHopeTuningKeys =
    {
        "LARP_CARD_HEAP_MB", "LARP_TEX_BLOCK_MB", "LARP_KEPT_MIPS_MB", "LARP_COPY_ADMIT_RESERVE_MB", "LARP_TEXTURE_ASYNC_UPLOAD", "LARP_UPLOAD_TAILS",
        "LARP_CARRIERS", "LARP_BUNDLE_RECORD_CACHE", "LARP_ASYNC_CLOSE", "LARP_PRELUDE_UPLOADS",
        "LARP_DEFER_LISTS", "LARP_THIN_CAP_16T", "LARP_SUBRENDER_WORKERS", "LARP_PIPELINE_WORKERS", "LARP_IN_WORLD_PIPELINE_WORKERS",
        "LARP_QUEUE_COALESCE", "LARP_SUBRENDER_WAVE_BOOST", "LARP_SUBRENDER_TARGETED_WAKE", "LARP_SUBRENDER_SKIP_YIELD",
        "LARP_THIN_ADAPTIVE_SHED", "LARP_THIN_SPIN_US", "LARP_SL_REFLEX_SLEEP", "LARP_REFLEX_CPU_SLEEP", "LARP_PRESENT_GATE",
        "LARP_DSTORAGE_TOPOLOGY_V2", "LARP_DSTORAGE_CACHE_GB", "LARP_DSTORAGE_WORKERS", "LARP_INFLATE_CACHE_MB",
        "LARP_STREAM_SPEED_RULE", "LARP_ADAPTIVE_MIP_LIMITS", "LARP_DSTORAGE_STORE_ZLIB", "LARP_DSTORAGE_BARRIER_PRIO",
        "LARP_DSTORAGE_SHIELD", "LARP_RESIDENCY_IDLE_LOW", "LARP_RR_MENU_PLAIN", "LARP_D3D12_BG_MODE",
    };

    void BuildPerformance()
    {
        const string intro = "Perfiles nombrados, presets de 1 clic validados en VIrage (Fase 1 GPU 12 GB+ VRAM), Test de PC (BETA), precompilación de shaders y secciones plegables de ajustes internos.";
        Page page = AddPage("Rendimiento", "\uE945", intro);

        // Fila 1: Perfiles nombrados (envuelve limpiamente si la ventana se estrecha a 980px)
        profilePicker = new Picker { Width = Look.S(190), Height = Look.S(28), ShowArrows = false };
        profilePicker.Changed += delegate { if (!switchingProfile && !busy) SelectProfile(profilePicker.Value); };
        LeoButton newBtn = Btn("Nuevo perfil", 110, delegate { CreateProfile(); });
        profileRenameBtn = Btn("Renombrar", 94, delegate { RenameProfile(); });
        profileDeleteBtn = Btn("Eliminar", 84, delegate { DeleteProfile(); });
        var profStrip = new WrapPanel { GapX = Look.S(6), GapY = Look.S(6) };
        profStrip.Controls.AddRange(new Control[] { profilePicker, newBtn, profileRenameBtn, profileDeleteBtn });
        profStrip.Reflow(Look.S(600));
        page.List.Add(new Row { Group = "Perfiles de configuración", Control = profStrip });
        page.List.Add(new Row
        {
            Group = "Perfiles de configuración",
            Text = "Crear un perfil nuevo parte siempre desde valores de fábrica limpios, conservando tus rutas locales (juego, partidas y caché). «Predeterminado» también: lo que cambies en él se guarda aparte, como «Perfil 1», al pasar a otro.",
            Ink = Look.Faint,
        });

        // Fila 2: Presets de 1 clic NoHope (el seleccionado se resalta con degradado naranja-rosa)
        LeoButton p12gb = Btn("GPU 12 GB+ VRAM (SSD · 0 % pérdida)", 278, delegate { ApplyNoHopePreset("vram-12gb-opt"); });
        LeoButton pCpu = Btn("Menos CPU + Disco", 160, delegate { ApplyNoHopePreset("cpu-disk-opt"); });
        LeoButton pFast = Btn("Conducción rápida (0.7 / 0.8)", 216, delegate { ApplyNoHopePreset("fast-drive-07"); });
        LeoButton pVram8 = Btn("Ahorro VRAM (8 GB)", 152, delegate { ApplyNoHopePreset("vram-save"); });
        LeoButton pReset = Btn("Restablecer tuning 0.9.2", 190, delegate { ApplyNoHopePreset("factory-perf"); });
        noHopePresetBtns["vram-12gb-opt"] = p12gb;
        noHopePresetBtns["cpu-disk-opt"] = pCpu;
        noHopePresetBtns["fast-drive-07"] = pFast;
        noHopePresetBtns["vram-save"] = pVram8;
        noHopePresetBtns["factory-perf"] = pReset;
        page.List.Add(new Row { Group = "Presets de 1 clic (NoHope)", Control = Strip(p12gb, pCpu) });
        page.List.Add(new Row { Group = "Presets de 1 clic (NoHope)", Control = Strip(pFast, pVram8, pReset) });

        // Fila 3: Test de PC (BETA), Banco Opt-in y Precompilar Shaders
        LeoButton pcTestBtn = Btn("Test de PC (BETA)", 172, delegate { RunPcTest(); });
        pcTestBtn.On = true;
        LeoButton sharePcBtn = Btn("Aportar mi PC (opt-in)", 186, delegate { RunSharePc(); });
        LeoButton curateBtn = Btn("Curar catálogo", 136, delegate { RunCurator(); });
        LeoButton prepFullBtn = Btn("Precompilar shaders (completo)", 226, delegate { RunShaderPrep("full"); });
        LeoButton prepFastBtn = Btn("Precompilar shaders (rápido)", 212, delegate { RunShaderPrep("fast"); });
        page.List.Add(new Row { Group = "Diagnóstico y shaders", Control = Strip(pcTestBtn, sharePcBtn, curateBtn) });
        page.List.Add(new Row { Group = "Diagnóstico y shaders", Control = Strip(prepFullBtn, prepFastBtn) });

        // Controles individuales categorizados en secciones plegables para no saturar la pantalla
        var tuningGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Opt option in Opt.All.Where(o => o.Tab == "Rendimiento"))
        {
            AddOption(page.List, option);
            if (!string.IsNullOrEmpty(option.Group)) tuningGroups.Add(option.Group);
        }
        foreach (string grp in tuningGroups) page.List.MakeCollapsible(grp, true);
        Finish(page, intro);
    }

    string FieldVal(string key)
    {
        Field f = FieldOf(key);
        return f == null ? "" : f.Get();
    }

    bool MatchesPresetMap(Dictionary<string, string> expected)
    {
        foreach (string key in NoHopeTuningKeys)
        {
            string want;
            if (!expected.TryGetValue(key, out want)) want = "";
            if (FieldVal(key) != want) return false;
        }
        foreach (KeyValuePair<string, string> kv in expected)
            if (FieldVal(kv.Key) != kv.Value) return false;
        return true;
    }

    readonly Dictionary<string, bool> hddByRoot = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    bool CacheOnHdd()
    {
        string custom = FieldVal("LARP_CACHE_DIR").Trim();
        string path = custom != "" ? custom : Program.CacheDir();
        string root = "";
        try { root = Path.GetPathRoot(path) ?? ""; } catch { }
        if (root == "") return false;
        bool isHdd;
        if (!hddByRoot.TryGetValue(root, out isHdd))
        {
            isHdd = PcAnalyzer.TryDetectHdd(path) == true;
            hddByRoot[root] = isHdd;
        }
        return isHdd;
    }

    Dictionary<string, string> PresetTuning(string id)
    {
        Dictionary<string, string> values = NoHopePreset.Tuning(id, Environment.ProcessorCount, PcAnalyzer.ReadRamTotalGb(), Best == null ? 0 : Best.VramGb);
        if (CacheOnHdd() && id != "factory-perf") values["LARP_DSTORAGE_CACHE_GB"] = "0";   // como el Test de PC: en un HDD da tirones
        return values;
    }

    string DetectNoHopePreset() { return noHopePresetBtns.Keys.FirstOrDefault(id => MatchesPresetMap(PresetTuning(id))) ?? ""; }

    void RefreshNoHopePresetButtons()
    {
        if (noHopePresetBtns.Count == 0) return;
        LeoButton p12;
        if (noHopePresetBtns.TryGetValue("vram-12gb-opt", out p12))
        {
            string wantText = CacheOnHdd() ? "GPU 12 GB+ VRAM (HDD · 0 % pérdida)" : "GPU 12 GB+ VRAM (SSD · 0 % pérdida)";
            if (p12.Text != wantText) { p12.Text = wantText; p12.Invalidate(); }
        }
        string active = DetectNoHopePreset();
        foreach (KeyValuePair<string, LeoButton> kv in noHopePresetBtns)
        {
            bool isSelected = kv.Key == active;
            if (kv.Value.Main != isSelected)
            {
                kv.Value.Main = isSelected;
                kv.Value.Invalidate();
            }
        }
    }

    void RefreshProfileUi()
    {
        if (profilePicker == null) return;
        switchingProfile = true;
        profilePicker.SetItems(ProfileStore.ListNames(), activeProfile);
        bool isDef = string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase);
        profileRenameBtn.Enabled = !isDef;
        profileDeleteBtn.Enabled = !isDef;
        switchingProfile = false;
    }

    void PersistActiveProfileKey()
    {
        loader["perfil_activo"] = activeProfile;
        try { LoaderIni.Save(loader); } catch { }
    }

    string PromptProfileName(string title, string initial)
    {
        using (var dlg = new Form
        {
            Text = title, Font = Look.Body, BackColor = Look.Bg, ForeColor = Look.Ink,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.None,
            ClientSize = new Size(Look.S(420), Look.S(148)),
        })
        {
            dlg.HandleCreated += delegate { Look.DarkTitle(dlg); };
            var lbl = new Label { Text = "Nombre del perfil (1–40 caracteres):", Location = new Point(Look.S(18), Look.S(16)), AutoSize = true, ForeColor = Look.Muted };
            var box = new TextBox
            {
                Text = initial ?? "", MaxLength = 40, Location = new Point(Look.S(18), Look.S(44)), Width = Look.S(384),
                BackColor = Look.Surface, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle, Font = Look.Body,
            };
            var ok = Btn("Aceptar", 104, delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); });
            ok.Main = true;
            ok.Location = new Point(Look.S(186), Look.S(96));
            var cancel = Btn("Cancelar", 104, delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); });
            cancel.Location = new Point(Look.S(298), Look.S(96));
            dlg.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
            dlg.Shown += delegate { box.Focus(); box.SelectAll(); };
            dlg.KeyPreview = true;
            dlg.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; dlg.DialogResult = DialogResult.OK; dlg.Close(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; dlg.DialogResult = DialogResult.Cancel; dlg.Close(); }
            };
            return dlg.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
        }
    }

    void ApplyProfileValues(Dictionary<string, string> profileMap)
    {
        busy = true;
        beforePro.Clear();
        beforePreset = null;
        string savedConsole;
        bool hasConsole = (profileMap.TryGetValue("loader|consola", out savedConsole) || profileMap.TryGetValue("consola", out savedConsole))
            && !string.IsNullOrEmpty(savedConsole);
        consoleNow = hasConsole ? savedConsole : LoaderIni.Default("consola");
        foreach (Field f in fields)
        {
            if (f.Key == "consola" || ProfileStore.LocalKeys.Contains(f.Key) || f.Store == "ruta") continue;
            string val;
            if (ProfileStore.TryGet(profileMap, f, out val)) f.Set(val);
            else if (f.Default != null) f.Set(f.Default);
        }
        busy = false;
    }

    static Dictionary<string, string> SafeLoadProfile(string name)
    {
        try { return ProfileStore.Load(name); }
        catch { return null; }
    }

    // «Predeterminado» es siempre el de fábrica: lo que se cambió en él se guarda como «Perfil 1»,
    // «Perfil 2»… antes de pasar a next, salvo que otro perfil ya lo tenga. Como en vodka-launcher.exe.
    // Devuelve dónde está; "" si no había nada que guardar, y null si no se pudo.
    string KeepEditedDefault(string next)
    {
        if (!string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase)) return "";
        if (!fields.Any(f => f.Default != null && !ProfileStore.LocalKeys.Contains(f.Key) && f.Store != "ruta" && f.Get() != f.Default)) return "";
        int n = 1;
        try
        {
            foreach (string p in ProfileStore.ListNames().Skip(1))
            {
                try { if (ProfileStore.Holds(p, fields)) return p; }
                catch { }
            }
            while (ProfileStore.Exists("Perfil " + n) || next.Equals("Perfil " + n, StringComparison.OrdinalIgnoreCase)) n++;
            ProfileStore.Save("Perfil " + n, fields);
        }
        catch (Exception e)
        {
            MessageBox.Show("No se cambia de perfil: no se pudo guardar lo que hay en «" + ProfileStore.DefaultName + "». " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        return "Perfil " + n;
    }

    static string KeptNote(string kept) { return kept == "" ? "" : "Lo que tenías está en «" + kept + "». "; }

    void CreateProfile()
    {
        if (Program.VodkaRunning())
        {
            MessageBox.Show("Cierra vodka.exe antes de crear un perfil para no desincronizar settings.ini.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string name = PromptProfileName("Nuevo perfil", "");
        if (name == null) return;
        string err = ProfileStore.ValidateName(name);
        if (err != null) { MessageBox.Show(err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (ProfileStore.Exists(name)) { MessageBox.Show("Ya existe un perfil llamado «" + name + "».", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        string kept = KeepEditedDefault(name);
        if (kept == null) return;
        if (!string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase))
        {
            if (!Save()) return;
            try { ProfileStore.Save(activeProfile, fields); }
            catch (Exception e)
            {
                MessageBox.Show("No se pudo guardar el perfil actual «" + activeProfile + "»: " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        string prev = activeProfile;
        activeProfile = name;
        ApplyProfileValues(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        if (!Save())
        {
            activeProfile = kept != "" ? kept : prev;
            Dictionary<string, string> back = SafeLoadProfile(activeProfile);
            if (back != null) ApplyProfileValues(back);
            if (kept != "") PersistActiveProfileKey();
            RefreshProfileUi();
            return;
        }
        PersistActiveProfileKey();
        RefreshProfileUi();
        Touched(KeptNote(kept) + "Nuevo perfil «" + activeProfile + "» de fábrica.");
    }

    void SelectProfile(string target)
    {
        if (string.IsNullOrEmpty(target) || string.Equals(target, activeProfile, StringComparison.OrdinalIgnoreCase)) return;
        if (Program.VodkaRunning())
        {
            MessageBox.Show("Cierra vodka.exe antes de cambiar de perfil para no corromper settings.ini.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RefreshProfileUi();
            return;
        }
        Dictionary<string, string> targetMap;
        try { targetMap = ProfileStore.Load(target); }
        catch (Exception e)
        {
            MessageBox.Show("No se pudo leer el perfil «" + target + "»: " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            RefreshProfileUi();
            return;
        }
        string kept = KeepEditedDefault(target);
        if (kept == null) { RefreshProfileUi(); return; }
        if (!string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase))
        {
            if (!Save()) { RefreshProfileUi(); return; }
            try { ProfileStore.Save(activeProfile, fields); }
            catch (Exception e)
            {
                MessageBox.Show("No se pudo guardar el perfil actual «" + activeProfile + "»: " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                RefreshProfileUi();
                return;
            }
        }
        string prev = activeProfile;
        activeProfile = target;
        ApplyProfileValues(targetMap);
        if (!Save())
        {
            activeProfile = kept != "" ? kept : prev;
            Dictionary<string, string> back = SafeLoadProfile(activeProfile);
            if (back != null) ApplyProfileValues(back);
            if (kept != "") PersistActiveProfileKey();
            RefreshProfileUi();
            return;
        }
        PersistActiveProfileKey();
        RefreshProfileUi();
        Touched(KeptNote(kept) + "Cambiado al perfil: " + activeProfile + ".");
    }

    void RenameProfile()
    {
        if (string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase)) return;
        string name = PromptProfileName("Renombrar perfil «" + activeProfile + "»", activeProfile);
        if (name == null || string.Equals(name, activeProfile, StringComparison.Ordinal)) return;
        string err = ProfileStore.ValidateName(name);
        if (err != null) { MessageBox.Show(err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (ProfileStore.Exists(name) && !string.Equals(name, activeProfile, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Ya existe un perfil llamado «" + name + "».", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            ProfileStore.Save(activeProfile, fields);
            ProfileStore.Rename(activeProfile, name);
            activeProfile = name;
            PersistActiveProfileKey();
            RefreshProfileUi();
            Touched("Perfil renombrado a «" + activeProfile + "».");
        }
        catch (Exception ex) { MessageBox.Show("No se pudo renombrar el perfil: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    void DeleteProfile()
    {
        if (string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase)) return;
        if (Program.VodkaRunning())
        {
            MessageBox.Show("Cierra vodka.exe antes de eliminar un perfil.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show("¿Eliminar el perfil «" + activeProfile + "»?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            string victim = activeProfile;
            activeProfile = ProfileStore.DefaultName;
            ApplyProfileValues(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            if (!Save())
            {
                activeProfile = victim;
                Dictionary<string, string> back = SafeLoadProfile(victim);
                if (back != null) ApplyProfileValues(back);
                RefreshProfileUi();
                return;
            }
            ProfileStore.Delete(victim);
            PersistActiveProfileKey();
            RefreshProfileUi();
            Touched("Perfil «" + victim + "» eliminado.");
        }
        catch (Exception ex) { MessageBox.Show("No se pudo eliminar el perfil: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    void SetFieldIfExists(string key, string value)
    {
        Field f = FieldOf(key);
        if (f != null) f.Set(value);
    }

    bool ApplyNoHopePreset(string id)
    {
        Gpu.Adapter best = Best;
        double vramGb = best != null && best.VramGb > 0 ? best.VramGb : -1;
        if (id == "vram-12gb-opt")
        {
            if (vramGb <= 0)
            {
                MessageBox.Show("Perfil GPU 12 GB+ omitido: no se pudo detectar la VRAM de tu GPU. Configura los valores manualmente si tienes 12 GB+.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (vramGb < 11.5)
            {
                MessageBox.Show("Perfil GPU 12 GB+ omitido: se detectaron ~" + vramGb.ToString("0.0") + " GB de VRAM. Usa «Ahorro VRAM (8 GB)» en su lugar.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        busy = true;
        // Restablece primero todas las claves de tuning de NoHope para evitar fugas entre presets.
        SetConsole("series-s");
        foreach (string key in NoHopeTuningKeys) SetFieldIfExists(key, "");
        foreach (KeyValuePair<string, string> kv in PresetTuning(id)) SetFieldIfExists(kv.Key, kv.Value);
        string launch = id == "vram-12gb-opt" || id == "cpu-disk-opt" ? "1" : "0";
        SetFieldIfExists("audio_estable", id == "vram-12gb-opt" ? "1" : "0");
        SetFieldIfExists("cerrar_al_lanzar", launch);
        SetFieldIfExists("boost_prioridad", launch);

        string diskTag = CacheOnHdd() ? "HDD" : "SSD";
        string msg = id == "vram-12gb-opt" ? "Perfil GPU 12 GB+ VRAM (" + diskTag + ") puesto según tu PC, con audio estable."
            : id == "cpu-disk-opt" ? "Perfil Menos CPU + Disco puesto según tu PC."
            : id == "fast-drive-07" ? "Perfil Conducción rápida (orden 0.7/0.8) puesto."
            : id == "vram-save" ? "Perfil Ahorro VRAM (8 GB) puesto."
            : "Ajustes de rendimiento restablecidos a 0.9.2.";
        busy = false;
        Touched(msg);
        return true;
    }

    PcAnalyzer.Report lastPcReport;

    void RunPcTest()
    {
        string liveCache = FieldVal("LARP_CACHE_DIR").Trim();
        if (liveCache == "") liveCache = Program.CacheDir();
        using (var dlg = new PcTestForm(gameDir, liveCache, gpus, consoleNow, DetectNoHopePreset()))
        {
            DialogResult res = dlg.ShowDialog(this);
            if (dlg.LastReport != null) lastPcReport = dlg.LastReport;
            if (res == DialogResult.OK && dlg.Applied != null)
            {
                if (dlg.ApplyMatchedVariant) ApplyPcReference(dlg.Applied);
                else ApplyPcRecommendation(dlg.Applied);
            }
        }
    }

    void RunSharePc()
    {
        string liveCache = FieldVal("LARP_CACHE_DIR").Trim();
        if (liveCache == "") liveCache = Program.CacheDir();
        PcAnalyzer.Report snap = lastPcReport ?? PcAnalyzer.QuickSnapshot(gameDir, liveCache, gpus, consoleNow);
        using (var dlg = new ShareBenchForm(snap, DetectNoHopePreset()))
            dlg.ShowDialog(this);
    }

    void RunCurator()
    {
        using (var dlg = new CuratorForm())
            dlg.ShowDialog(this);
        PaintHome();
    }

    void ApplyPcReference(PcAnalyzer.Report rec)
    {
        if (rec == null || rec.BestMatch == null || !rec.BestMatch.CanApply || rec.BestMatch.Entry == null)
        {
            ApplyPcRecommendation(rec);
            return;
        }
        BenchDb.Entry e = rec.BestMatch.Entry;
        string targetPreset = noHopePresetBtns.ContainsKey(e.PresetId) ? e.PresetId : rec.RecPresetId;
        if (targetPreset == "vram-12gb-opt" && rec.VramGb < 11.5) targetPreset = rec.RecPresetId;
        if (!ApplyNoHopePreset(targetPreset)) return;
        busy = true;
        // Compuerta SSD/HDD: manda siempre la detección real de la unidad de caché local.
        SetFieldIfExists("LARP_DSTORAGE_CACHE_GB", rec.CacheOnHdd ? "0" : "");
        SetConsole(rec.RecConsole);
        SetFieldIfExists("upscaler", rec.RecUpscaler);
        SetFieldIfExists("upscaler_mode", rec.RecUpscalerMode);
        SetFieldIfExists("frame_generation", rec.RecFrameGen);
        SetFieldIfExists("frame_generator", rec.RecFrameGenEngine);
        SetFieldIfExists("usar_mfg", rec.RecUseMfg);
        SetFieldIfExists("LARP_DLSS_INT8", rec.RecDlssInt8);
        SetFieldIfExists("reflex", rec.RecReflex);
        SetFieldIfExists("ray_reconstruction", rec.RecRayReconstruction);
        SetFieldIfExists("texture_detail", rec.RecTextureDetail);
        SetFieldIfExists("draw_scale", rec.RecDrawScale);
        SetFieldIfExists("crowd_density", rec.RecCrowdDensity);
        SetFieldIfExists("traffic_density", rec.RecTrafficDensity);
        SetFieldIfExists("frame_rate", rec.RecFrameRate);
        SetFieldIfExists("audio_estable", rec.RecSteadierSound);
        SetFieldIfExists("cerrar_al_lanzar", rec.RecCloseOnLaunch);
        SetFieldIfExists("boost_prioridad", rec.RecBoostPriority);
        busy = false;
        Touched("Variante probada [" + e.Id + " · " + rec.BestMatch.Score + " %] aplicada respetando tu disco "
            + (rec.CacheOnHdd ? "HDD" : "SSD") + ". Revisa y pulsa «Guardar».");
    }

    void ApplyPcRecommendation(PcAnalyzer.Report rec)
    {
        ApplyNoHopePreset(rec.RecPresetId);
        busy = true;
        if (rec.RecDstorageCacheGb != null) SetFieldIfExists("LARP_DSTORAGE_CACHE_GB", rec.RecDstorageCacheGb);
        SetConsole(rec.RecConsole);
        SetFieldIfExists("upscaler", rec.RecUpscaler);
        SetFieldIfExists("upscaler_mode", rec.RecUpscalerMode);
        SetFieldIfExists("frame_generation", rec.RecFrameGen);
        SetFieldIfExists("frame_generator", rec.RecFrameGenEngine);
        SetFieldIfExists("usar_mfg", rec.RecUseMfg);
        SetFieldIfExists("LARP_DLSS_INT8", rec.RecDlssInt8);
        SetFieldIfExists("reflex", rec.RecReflex);
        SetFieldIfExists("ray_reconstruction", rec.RecRayReconstruction);
        SetFieldIfExists("texture_detail", rec.RecTextureDetail);
        SetFieldIfExists("draw_scale", rec.RecDrawScale);
        SetFieldIfExists("crowd_density", rec.RecCrowdDensity);
        SetFieldIfExists("traffic_density", rec.RecTrafficDensity);
        SetFieldIfExists("frame_rate", rec.RecFrameRate);
        SetFieldIfExists("audio_estable", rec.RecSteadierSound);
        SetFieldIfExists("cerrar_al_lanzar", rec.RecCloseOnLaunch);
        SetFieldIfExists("boost_prioridad", rec.RecBoostPriority);
        busy = false;
        Touched("Test de PC (BETA) [" + PcAnalyzer.ConsoleLabel(rec.RecConsole) + "]: recomendación cargada. Revisa y pulsa «Guardar».");
    }

    void RunShaderPrep(string mode)
    {
        if (Program.VodkaRunning()) { MessageBox.Show("Cierra vodka.exe antes de precompilar shaders.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (!Save()) return;
        string game = FieldOf("ruta-juego.txt").Get();
        string error = Program.GameError(game);
        if (error != null) { Open(pages[0]); MessageBox.Show(error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        bool mfg;
        Dictionary<string, string> env = Program.BuildRuntimeEnv(LoaderIni.Load(), out mfg);
        string console = consoleNow == Ps5Pro.Id ? "series-x" : consoleNow;
        using (var form = new ShaderPrepForm(game, console, mode, env)) form.ShowDialog(this);
    }

    // ---- Mods: gestión local de .dll y .asi ----

    void BuildMods()
    {
        const string intro = "Activa o desactiva archivos .dll y .asi en mods\\ (renombra a .disabled sin borrar nada).";
        Page page = AddPage("Mods", "\uE74C", intro);
        var list = new ListView
        {
            View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None,
            BackColor = Look.Raised, ForeColor = Look.Ink, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            AccessibleName = "Lista de mods",
        };
        list.Columns.Add("Estado", Look.S(110));
        list.Columns.Add("Archivo", Look.S(280));
        list.Columns.Add("Carpeta", Look.S(320));
        list.OwnerDraw = true;
        list.DrawColumnHeader += (s, e) =>
        {
            using (var brush = new SolidBrush(Look.Surface)) e.Graphics.FillRectangle(brush, e.Bounds);
            Look.Line(e.Graphics, e.Header.Text, Look.Bold, Look.Muted, Rectangle.Inflate(e.Bounds, -Look.S(6), 0));
        };
        list.DrawSubItem += (s, e) =>
        {
            Color bg = e.Item.Selected ? Look.Hover : (e.ItemIndex % 2 == 0 ? Look.Raised : Look.Bg);
            using (var brush = new SolidBrush(bg)) e.Graphics.FillRectangle(brush, e.Bounds);
            Color ink = e.ColumnIndex == 0 ? e.Item.ForeColor : (e.ColumnIndex == 2 ? Look.Muted : Look.Ink);
            Look.Line(e.Graphics, e.SubItem.Text, Look.Body, ink, Rectangle.Inflate(e.Bounds, -Look.S(6), 0));
        };

        Action refreshMods = () =>
        {
            list.Items.Clear();
            var dirs = new List<string>();
            string extra = ajustes.Get("LARP_MODS_DIR");
            if (extra != "") dirs.Add(extra);
            dirs.Add(Path.Combine(Program.Here, "mods"));
            foreach (string d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(d)) continue;
                foreach (string f in Directory.GetFiles(d))
                {
                    string name = Path.GetFileName(f), lower = name.ToLowerInvariant();
                    bool enabled = lower.EndsWith(".dll") || lower.EndsWith(".asi");
                    bool disabled = lower.EndsWith(".dll.disabled") || lower.EndsWith(".asi.disabled");
                    if (!enabled && !disabled) continue;
                    var item = new ListViewItem(new[] { enabled ? "Activo" : "Desactivado", name, d }) { Tag = f, ForeColor = enabled ? Look.Ok : Look.Faint };
                    list.Items.Add(item);
                }
            }
            if (list.Items.Count == 0)
                list.Items.Add(new ListViewItem(new[] { "—", "No se encontraron .dll ni .asi", Path.Combine(Program.Here, "mods") }) { ForeColor = Look.Muted });
        };

        LeoButton refreshBtn = Btn("Actualizar lista", 136, delegate { refreshMods(); });
        LeoButton toggleBtn = Btn("Activar / Desactivar", 156, delegate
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
            catch (Exception ex) { MessageBox.Show("No se pudo cambiar el mod: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        });
        LeoButton openBtn = Btn("Abrir carpeta mods", 156, delegate { Program.OpenFolder(Path.Combine(Program.Here, "mods")); });

        page.List.Add(new Row { Control = Strip(refreshBtn, toggleBtn, openBtn) });
        page.List.Add(new Row { Control = list, Fill = true });
        page.Opened = refreshMods;
        Finish(page, intro);
    }

    // ---- Páginas de opciones ----

    static bool TryGetOptSwitch(Opt option, out string offVal, out string onVal, out bool defaultOn)
    {
        offVal = "0"; onVal = "1"; defaultOn = false;
        if (option.Choices == null || option.Choices.Length != 2) return false;
        string v0 = Opt.Value(option.Choices[0]), v1 = Opt.Value(option.Choices[1]);
        if (option.InLoaderIni)
        {
            if ((v0 == "0" && v1 == "1") || (v0 == "1" && v1 == "0"))
            {
                offVal = "0"; onVal = "1";
                defaultOn = LoaderIni.Default(option.Name) == "1";
                return true;
            }
            return false;
        }
        if (option.Name == "LARP_NO_MODS")
        {
            offVal = "1"; onVal = ""; defaultOn = true;
            return true;
        }
        if (v0 == "" && v1 == "1") { offVal = ""; onVal = "1"; defaultOn = false; return true; }
        if (v0 == "" && v1 == "0") { offVal = "0"; onVal = ""; defaultOn = true; return true; }
        return false;
    }

    static readonly HashSet<string> IniSwitchOffByDefault = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ray_reconstruction", "raw_reflections", "frame_warp", "full_reflections",
        "frame_pacing", "hdr", "first_person", "neural_rendering",
    };

    static readonly HashSet<string> IniSwitchOnByDefault = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "anisotropic_filtering", "motion_blur", "depth_of_field", "vignette",
        "aim_vignette", "dark_edges", "heat_haze", "neural_rendering_auto_mask",
    };

    static readonly HashSet<string> IniSliderKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "upscaler_sharpening", "draw_scale", "crowd_density", "traffic_density", "color_filter",
        "gamma", "hdr_peak_brightness", "hdr_paper_white", "hdr_black_level", "hdr_brightness",
        "first_person_fov", "left_stick_sensitivity", "right_stick_sensitivity",
    };

    static string BadgeForKey(string key)
    {
        if (key.Equals("neural_rendering", StringComparison.OrdinalIgnoreCase)) return "DLSS 5";
        if (key.Equals("ray_reconstruction", StringComparison.OrdinalIgnoreCase)
            || key.Equals("frame_warp", StringComparison.OrdinalIgnoreCase)
            || key.Equals("LARP_WEATHER_FIX", StringComparison.OrdinalIgnoreCase)
            || key.Equals("rain_fix", StringComparison.OrdinalIgnoreCase)) return "Beta";
        return "";
    }

    void BuildOptions(string title, string icon, string tab)
    {
        const string intro = "Se aplican al arrancar el juego. Pasa el ratón por una opción para ver qué hace. El punto rojo marca las que has cambiado.";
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

        if (option.IsFolder)
        {
            string currentVal = ajustes.Get(option.Name);
            var holder = new Panel { Size = new Size(Look.S(262), Look.S(30)), BackColor = Look.Bg };
            var pickBtn = Btn("", 188, null);
            pickBtn.Height = Look.S(28);
            pickBtn.Location = new Point(0, Look.S(1));
            var clearBtn = Btn("Auto", 68, null);
            clearBtn.Height = Look.S(28);
            clearBtn.Location = new Point(pickBtn.Right + Look.S(6), Look.S(1));
            Action<string> updateBtn = v =>
            {
                currentVal = (v ?? "").Trim().TrimEnd('\\');
                pickBtn.Text = currentVal == "" ? "Automática (Elegir…)" : currentVal;
                clearBtn.Enabled = currentVal != "";
            };
            var folderField = new Field
            {
                Store = "ajustes", Key = option.Name, Original = currentVal, Default = "",
                Get = () => currentVal, Set = v => { updateBtn(v); Touched(""); },
            };
            pickBtn.Click += delegate
            {
                string startDir = currentVal != "" ? currentVal : (option.Name == "LARP_DATA_DIR" ? Program.DataDir() : Program.CacheDir());
                using (var dlg = new FolderBrowserDialog { Description = option.Label, SelectedPath = startDir })
                    if (dlg.ShowDialog(this) == DialogResult.OK) { updateBtn(dlg.SelectedPath); Touched(""); }
            };
            clearBtn.Click += delegate { updateBtn(""); Touched(""); };
            updateBtn(currentVal);
            string baseAcc = (option.Group == "" ? "" : option.Group + ": ") + option.Label;
            pickBtn.AccessibleName = baseAcc + " — Elegir carpeta";
            pickBtn.AccessibleDescription = option.Help;
            clearBtn.AccessibleName = baseAcc + " — Restablecer a automática";
            clearBtn.AccessibleDescription = option.Help;
            holder.Controls.AddRange(new Control[] { pickBtn, clearBtn });
            var folderRow = new Row
            {
                Group = option.Group, Name = option.Label, Key = option.Name, Help = option.Help, Control = holder, Field = folderField,
                Where = "Se aplica al arrancar el juego.\nSe guarda en ajustes.txt como " + option.Name + ".",
            };
            pickBtn.MouseEnter += delegate { list.Pick(folderRow); };
            pickBtn.Enter += delegate { list.Pick(folderRow); };
            clearBtn.MouseEnter += delegate { list.Pick(folderRow); };
            clearBtn.Enter += delegate { list.Pick(folderRow); };
            fields.Add(folderField);
            optionRows.Add(folderRow);
            list.Add(folderRow);
            return;
        }

        string initialVal = inLoader ? loader[option.Name] : ajustes.Get(option.Name);
        string offVal, onVal;
        bool defOn;
        Control ctrl;
        Field field;
        Action<EventHandler> bindChanged;
        if (TryGetOptSwitch(option, out offVal, out onVal, out defOn))
        {
            var sw = new ToggleSwitch { OffValue = offVal, OnValue = onVal, DefaultIsOn = defOn };
            sw.SetInitial(initialVal);
            ctrl = sw;
            field = new Field
            {
                Store = inLoader ? "loader" : "ajustes", Key = option.Name, Original = sw.Value,
                Default = inLoader ? LoaderIni.Default(option.Name) : "",
                Get = () => sw.Value, Set = v => sw.Value = v,
            };
            bindChanged = h => sw.Changed += h;
        }
        else
        {
            var picker = new Picker();
            picker.Items.AddRange(option.Choices.Select(c => Opt.Text(c)));
            SetCombo(picker, option, initialVal);
            ctrl = picker;
            field = new Field
            {
                Store = inLoader ? "loader" : "ajustes", Key = option.Name, Original = GetCombo(picker, option),
                Default = inLoader ? LoaderIni.Default(option.Name) : "",
                Get = () => GetCombo(picker, option), Set = v => SetCombo(picker, option, v),
                Check = v => option.Pattern == null || v == "" || option.Choices.Any(c => Opt.Value(c) == v) || Regex.IsMatch(v, option.Pattern)
                    ? null : option.Label + ": «" + v + "» no es un valor válido.",
            };
            bindChanged = h => picker.Changed += h;
        }

        var row = new Row
        {
            Group = option.Group, Name = option.Label, Key = option.Name, Help = option.Help, Control = ctrl, Field = field,
            Badge = BadgeForKey(option.Name),
            Where = "Se aplica al arrancar el juego.\nSe guarda en " + (inLoader ? "loader.ini" : "ajustes.txt") + " como " + option.Name + ".",
        };
        EventHandler changed = delegate
        {
            string v = field.Get();
            if (moved) Warn(list, row, v == "" ? "" : "vodka 0.9.2 la tiene en settings.ini (" + option.Ini + "): quítala de aquí y cámbiala allí.");
            if (option.Name == "LARP_RESOLUTION") Warn(list, row, v == "" || Opt.VodkaSizes.Contains(v) ? "" : "vodka no admite " + v + ": la ignorará.");
            Touched("");
        };
        bindChanged(changed);
        fields.Add(field);
        optionRows.Add(row);
        list.Add(row);
        changed(null, null);
    }

    static void SetCombo(Picker box, Opt option, string value)
    {
        string known = option.Choices.FirstOrDefault(c => Opt.Value(c) == value), text = known == null ? value : Opt.Text(known);
        box.Value = text;
    }

    static string GetCombo(Picker box, Opt option)
    {
        string text = box.Value;
        foreach (string choice in option.Choices) if (Opt.Text(choice) == text) return Opt.Value(choice);
        return text;
    }

    void BuildIni(string title, string icon, string section, string intro)
    {
        Page page = AddPage(title, icon, intro);
        List<IniOption> options = settings.Options.Where(o => o.Section.Equals(section, StringComparison.OrdinalIgnoreCase)).ToList();
        if (section != "picture" && !settings.Exists)
            page.List.Add(new Row { Ink = Look.Warn, Text = "No existe " + settings.FilePath + ".\nvodka lo crea la primera vez que arranca: abre el juego una vez, ciérralo y vuelve a abrir este panel." });
        else if (options.Count == 0)
            page.List.Add(new Row { Ink = Look.Warn, Text = "Tu settings.ini no tiene opciones en [" + section + "] todavía.\n\n"
                + "Puedes cambiarlas en el menú F10 del juego. Para ver todas las opciones internas aquí, renombra " + settings.FilePath + ", abre el juego una vez y ciérralo (tus partidas no se tocan)." });
        foreach (IniOption option in options) AddIni(page.List, option);
        if (section == "picture")
        {
            // Secciones secundarias plegadas por defecto para mantener Gráficos despejado (1 clic o búsqueda las despliega).
            page.List.MakeCollapsible("Efectos visuales", true);
            page.List.MakeCollapsible("Overlay y cámara", true);
            page.List.MakeCollapsible("Mando (sticks)", true);
            page.List.MakeCollapsible("Experimental (DLSS 5 Neural Rendering)", true);
        }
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

    // Switch, Slider o Stepper+Desplegable estilo menú de GTA VI según el tipo de ajuste.
    void AddIni(RowList list, IniOption option)
    {
        Control ctrl;
        Field field;
        if (IniSwitchOffByDefault.Contains(option.Key) || IniSwitchOnByDefault.Contains(option.Key))
        {
            bool defOn = IniSwitchOnByDefault.Contains(option.Key);
            var sw = new ToggleSwitch
            {
                OffValue = defOn ? "off" : "default",
                OnValue = defOn ? "default" : "on",
                DefaultIsOn = defOn,
            };
            sw.SetInitial(option.Value);
            ctrl = sw;
            field = new Field { Store = "settings", Key = option.Key, Original = option.Value, Default = "default", Get = () => sw.Value, Set = v => sw.Value = v };
            sw.Changed += delegate { Touched(""); };
        }
        else if (IniSliderKeys.Contains(option.Key) && option.Values.Count >= 4)
        {
            var bar = new SlideBar();
            bar.Values.AddRange(option.Values);
            if (option.Key.Equals("first_person_fov", StringComparison.OrdinalIgnoreCase))
                bar.FormatLabel = v => v.Equals("default", StringComparison.OrdinalIgnoreCase) ? "Auto" : v + "°";
            else if (option.Key.Equals("hdr_peak_brightness", StringComparison.OrdinalIgnoreCase) || option.Key.Equals("hdr_paper_white", StringComparison.OrdinalIgnoreCase))
                bar.FormatLabel = v => v.Equals("default", StringComparison.OrdinalIgnoreCase) ? "Auto" : v + " nits";
            bar.Value = option.Value;
            ctrl = bar;
            field = new Field { Store = "settings", Key = option.Key, Original = option.Value, Default = "default", Get = () => bar.Value, Set = v => bar.Value = v };
            bar.Changed += delegate { Touched(""); };
        }
        else
        {
            var box = new Picker();
            box.Items.AddRange(option.Values);
            box.Value = option.Value;
            ctrl = box;
            field = new Field { Store = "settings", Key = option.Key, Original = option.Value, Default = "default", Get = () => box.Value, Set = v => box.Value = v };
            box.Changed += delegate { Touched(""); };
        }
        fields.Add(field);
        var row = new Row
        {
            Name = option.Label, Group = !string.IsNullOrEmpty(option.Group) ? option.Group : Group(option.Key), Key = option.Key, Help = option.Help, Control = ctrl, Field = field,
            Badge = BadgeForKey(option.Key),
            Where = (option.Effect == "" ? "" : "Se aplica " + option.Effect + ".\n") + "Se guarda en settings.ini como " + option.Key + "."
                + (option.WinsVar != null ? "\nSi ajustes.txt tiene " + option.WinsVar + ", manda esa variable." : ""),
            Wins = option.WinsVar ?? "", Warn = Winner(option.WinsVar),
        };
        optionRows.Add(row);
        list.Add(row);
    }

    // Oscurece y desactiva opciones dependientes cuando su opción principal está en OFF (como en el menú de GTA VI).
    string GetDimReason(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        string k = key.ToLowerInvariant();
        string up = InEffect("upscaler").ToLowerInvariant();
        string fg = InEffect("frame_generation").ToLowerInvariant();
        bool fgOff = fg == "" || fg == "default" || fg == "off" || fg == "0";
        string gen = InEffect("frame_generator").ToLowerInvariant();
        bool nrOn = FieldVal("neural_rendering").Equals("on", StringComparison.OrdinalIgnoreCase);
        string rrEff = InEffect("ray_reconstruction");
        bool rrOn = rrEff.Equals("on", StringComparison.OrdinalIgnoreCase) || rrEff == "1";
        bool fwOn = FieldVal("frame_warp").Equals("on", StringComparison.OrdinalIgnoreCase);
        string hdrEff = InEffect("hdr");
        bool hdrOn = hdrEff.Equals("on", StringComparison.OrdinalIgnoreCase) || hdrEff == "1";
        string fpEff = InEffect("first_person");
        bool fpOn = fpEff.Equals("on", StringComparison.OrdinalIgnoreCase) || fpEff == "1";
        string ovEff = InEffect("perf_overlay");
        bool ovOff = ovEff.Equals("off", StringComparison.OrdinalIgnoreCase) || ovEff == "0";

        if (k.StartsWith("neural_rendering_") && !nrOn)
            return "Activa primero «Neural Rendering (DLSS 5)» para usar esta opción.";
        if (k == "neural_rendering" && !HasNvidia && !nrOn)
            return "DLSS 5 Neural Rendering requiere una tarjeta NVIDIA RTX.";
        if (k == "neural_rendering" && up == "off" && !nrOn)
            return "Elige DLSS, FSR o XeSS en «Reescalador» para activar Neural Rendering.";

        if ((k == "upscaler_mode" || k == "upscaler_sharpening" || k == "frame_generation") && up == "off")
            return "Elige DLSS, FSR o XeSS en «Reescalador» para ajustar esta opción.";
        if (k == "upscaler_sharpener")
        {
            if (up == "off" || up == "xess") return "Solo aplica con Reescalador en DLSS, FSR o Auto.";
            if (InEffect("upscaler_sharpening").Equals("off", StringComparison.OrdinalIgnoreCase))
                return "Activa primero «Intensidad de nitidez».";
        }

        if (!HasNvidia && (k == "ray_reconstruction" || k == "raw_reflections" || k == "reflex" || k == "frame_warp" || k == "frame_warp_reach"
            || k == "larp_dlss_preset" || k == "larp_rr_preset" || k == "larp_dlss_int8" || k == "usar_mfg"))
            return "Requiere una gráfica NVIDIA RTX.";

        if ((k == "ray_reconstruction" || k == "raw_reflections" || k == "larp_dlss_preset" || k == "larp_rr_preset") && (up == "off" || up == "fsr" || up == "xess"))
            return "Solo disponible cuando el Reescalador está en DLSS o Auto.";
        if ((k == "raw_reflections" || k == "larp_rr_preset" || k == "larp_dlss_keep_sr" || k == "larp_rr_prewarm_sr") && !rrOn)
            return "Activa primero «Ray Reconstruction (DLSS RR)».";
        if (k == "larp_dlss_preset" && rrOn)
            return "Ray Reconstruction usa su propio preset (LARP_RR_PRESET).";

        if (k == "frame_generator" && (fgOff || up == "off"))
            return "Activa primero «Generación de fotogramas» arriba para elegir motor.";
        if (k == "frame_warp" && up == "off" && !fwOn)
            return "Elige DLSS, FSR o XeSS en «Reescalador» para activar Frame Warp.";
        if (k == "frame_warp_reach" && !fwOn)
            return "Activa primero «Reflex 2 Frame Warp».";

        if ((k == "motion_blur_limit" || k == "motion_blur_scale") && FieldVal("motion_blur").Equals("off", StringComparison.OrdinalIgnoreCase))
            return "Activa primero «Desenfoque de movimiento (Motion Blur)».";
        if ((k == "hdr_peak_brightness" || k == "hdr_paper_white" || k == "hdr_black_level" || k == "hdr_brightness"
            || k == "larp_hdr_paper_white" || k == "larp_hdr_max_nits") && !hdrOn)
            return "Activa primero «HDR10» para ajustar los niveles de brillo HDR.";
        if ((k == "first_person_fov" || k == "first_person_key") && !fpOn)
            return "Activa primero «Cámara en primera persona».";
        if ((k == "panel_scale" || k == "panel_key") && ovOff)
            return "Activa primero «Overlay de rendimiento (F9)».";

        if (k == "larp_no_tearing" && FieldVal("LARP_VSYNC") == "1")
            return "Sin efecto mientras VSync está activado.";
        if (FieldVal("LARP_DEFER_LISTS") == "0" && (k == "larp_carriers" || k == "larp_thin_cap_16t" || k == "larp_thin_adaptive_shed" || k == "larp_thin_spin_us"))
            return "Sin efecto mientras «Listas de comandos diferidas» está desactivado (0).";
        if (k == "larp_ultrawide" && FieldVal("LARP_RESOLUTION") != "")
            return "Una resolución de salida fija anula Ultrawide.";

        string ds = FieldVal("LARP_DUALSENSE");
        if (ds == "0" && (k == "larp_ds_triggers" || k == "larp_ds_trigger_strength" || k == "larp_ds_haptics"
            || k == "larp_ds_lightbar" || k == "larp_ds_touchpad" || k == "larp_haptics_gain_db"))
            return "Activa primero «Lectura del DualSense».";
        if (k == "larp_ds_trigger_strength" && FieldVal("LARP_DS_TRIGGERS") == "0")
            return "Activa primero «Gatillos adaptativos».";
        if (k == "larp_haptics_gain_db" && FieldVal("LARP_DS_HAPTICS") == "0")
            return "Activa primero «Vibración háptica».";

        if (k == "usar_mfg" && !fgOff && (gen == "fsr" || gen == "xess"))
            return "MFG-Unlocker solo se usa con generación de fotogramas DLSS.";

        return "";
    }

    void RefreshDependencies()
    {
        foreach (Row row in optionRows)
        {
            if (row.Control == null || row.Control is Panel) continue;
            string reason = GetDimReason(row.Key);
            bool dim = reason != "";
            // Si la opción ya tiene un valor distinto de fábrica (ej. perfil importado de otra GPU),
            // se muestra atenuada con el aviso pero sigue interactiva para poder apagarla/restablecerla.
            bool hasCustomVal = row.Field != null && row.Field.Default != null
                && !string.Equals(row.Field.Get(), row.Field.Default, StringComparison.OrdinalIgnoreCase);
            bool enable = !dim || hasCustomVal;
            if (row.Dimmed != dim || row.DimReason != reason || row.Control.Enabled != enable)
            {
                row.Dimmed = dim;
                row.DimReason = reason;
                row.Control.Enabled = enable;
                row.Control.Invalidate();
            }
        }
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
        string intro = "La salida de vodka queda en logs\\steam.log, o en juego.log si el cargador se cerró al lanzar (las anteriores, en *.previous.log), y sus cierres en " + crashes + ".";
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
        bool settingsSkipped = false;
        if (changed.Any(f => f.Store == "settings") && Program.VodkaRunning())
        {
            // Entrar o salir de PS5 Pro es cambiar la consola y settings.ini: o los dos o ninguno.
            Field console = FieldOf("consola");
            bool pro = changed.Contains(console) && (console.Get() == Ps5Pro.Id || console.Original == Ps5Pro.Id);
            MessageBox.Show("vodka.exe está abierto y escribe settings.ini en vivo (menú F10): los cambios de settings.ini no se guardan"
                + (pro ? ", ni el de consola, que va con ellos" : "") + ". Cierra el juego y vuelve a guardar.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            changed.RemoveAll(f => f.Store == "settings" || pro && f == console);
            settingsSkipped = true;
        }
        bool pathsChanged = changed.Any(f => f.Key == "LARP_DATA_DIR" || f.Key == "LARP_CACHE_DIR");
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
                string dir = Path.GetDirectoryName(settings.FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var file = new SettingsIni(settings.FilePath);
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
                values["perfil_activo"] = activeProfile;
                LoaderIni.Save(values);
                foreach (Field field in group) loader[field.Key] = values[field.Key];
                loader["perfil_activo"] = activeProfile;
            });
            if (!settingsSkipped && !string.Equals(activeProfile, ProfileStore.DefaultName, StringComparison.OrdinalIgnoreCase))
                ProfileStore.Save(activeProfile, fields);
        }
        catch (Exception e) { failed = e.Message; }
        string note = saved.Count == 0 ? "" : "Guardado a las " + DateTime.Now.ToString("HH:mm") + ": " + string.Join(", ", saved) + ".";
        if (pathsChanged && failed == null) note += " Reabre el panel para recargar settings.ini/registros desde la nueva ruta.";
        Touched(note);
        RefreshBanner();
        if (failed != null) MessageBox.Show("No se pudo guardar todo: " + failed, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        return failed == null && !settingsSkipped;
    }

    void Restore()
    {
        busy = true;
        foreach (Field field in fields)
            if (field.Default != null && !ProfileStore.LocalKeys.Contains(field.Key)) field.Set(field.Default);
        busy = false;
        Touched("Valores de fábrica puestos (rutas y comportamiento local conservados).");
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

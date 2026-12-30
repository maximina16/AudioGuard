// AudioGuard — Lightweight Native Windows Audio Stabilizer & P-Core Guard
// Prevents audio crackling/static on Windows 10/11 (especially Intel Hybrid P/E-Core CPUs
// and virtual audio engines like SteelSeries Sonar, Voicemeeter, Elgato Wave Link, etc.).
//
// Zero external dependencies. Compiles locally with built-in .NET Framework 4.8 (csc.exe).
// License: MIT

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioGuard
{
    static class Program
    {
        public const string Version = "1.0.0";
        public const string PipeName = "AudioGuardPipe_v1";
        public static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static readonly string ConfigPath = Path.Combine(BaseDir, "config.json");
        public static readonly string LogPath = Path.Combine(BaseDir, "AudioGuard.log");
        public static AppConfig Config = AppConfig.Load(ConfigPath);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AttachConsole(int dwProcessId);

        static void WriteCliOutput(string text)
        {
            try
            {
                if (!Console.IsOutputRedirected)
                {
                    AttachConsole(-1);
                    try { Console.OutputEncoding = Encoding.UTF8; } catch { }
                    Console.WriteLine(text);
                }
                else
                {
                    using (var sw = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
                    {
                        sw.WriteLine(text);
                        sw.Flush();
                    }
                }
            }
            catch { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            string mode = "--tray";
            foreach (string raw in args)
            {
                string a = (raw ?? "").Trim();
                if (a.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                {
                    Config.Language = a.Substring(7).Trim().ToLowerInvariant();
                }
                else if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    mode = a.ToLowerInvariant();
                }
            }

            Strings.Init(Config.Language);

            if (mode == "--guard")
            {
                return GuardService.Run();
            }
            if (mode == "--check")
            {
                WriteCliOutput(Diagnostics.GetFullReport());
                return 0;
            }
            if (mode == "--fix-now")
            {
                string resp = PipeClient.SendCommand("RESTART_AUDIO", 20000);
                if (resp != null && resp.StartsWith("OK"))
                {
                    AudioAppHelper.RestartTrackedAppsInUserSession();
                    PipeClient.SendCommand("APPLY", 5000);
                    WriteCliOutput("OK: " + Strings.T("Audio reset completed.", "Ses sıfırlama tamamlandı."));
                    return 0;
                }
                WriteCliOutput("ERR: " + (resp ?? Strings.T("Guard service is not running.", "Arka plan koruması çalışmıyor.")));
                return 1;
            }

            // Default: interactive system tray app
            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\AudioGuardTrayMutex_v1", out createdNew))
            {
                if (!createdNew) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayAppContext());
                return 0;
            }
        }

        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(BaseDir);
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 256 * 1024)
                {
                    string prev = LogPath + ".old";
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(LogPath, prev);
                }
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}{2}", DateTime.Now, message, Environment.NewLine);
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
            catch { }
        }
    }

    // -------------------------------------------------------------------------
    // Localization (Automatic English / Turkish based on OS UI language)
    // -------------------------------------------------------------------------
    static class Strings
    {
        public static bool IsTurkish { get; private set; }

        public static void Init(string langSetting)
        {
            string l = (langSetting ?? "auto").Trim().ToLowerInvariant();
            if (l == "tr") IsTurkish = true;
            else if (l == "en") IsTurkish = false;
            else IsTurkish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("tr", StringComparison.OrdinalIgnoreCase);
        }

        public static string T(string en, string tr)
        {
            return IsTurkish ? tr : en;
        }
    }

    // -------------------------------------------------------------------------
    // Optional JSON Configuration (Zero-config defaults work out of the box)
    // -------------------------------------------------------------------------
    class AppConfig
    {
        public string Language = "auto"; // "auto", "en", "tr"
        public int PollIntervalSeconds = 5;
        public int HighCpuAlertThresholdPct = 25;
        public bool EnableGlobalHotkey = true; // Ctrl + Alt + Shift + A
        public ulong? AudiodgAffinityMaskOverride = null;
        public ulong? CompanionAffinityMaskOverride = null;
        public List<string> CompanionProcesses = new List<string>
        {
            "SteelSeriesSonar",
            "voicemeeter",
            "voicemeeterpro",
            "voicemeeter8",
            "voicemeeter8x64",
            "WaveLink",
            "NVIDIA Broadcast"
        };
        // Processes whose parent supervisor automatically respawns them (e.g. SteelSeriesGGEZ)
        public List<string> AutoRespawnProcesses = new List<string>
        {
            "SteelSeriesSonar"
        };

        public static AppConfig Load(string path)
        {
            var cfg = new AppConfig();
            if (!File.Exists(path)) return cfg;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var dict = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (dict == null) return cfg;

                if (dict.ContainsKey("language") && dict["language"] != null)
                    cfg.Language = Convert.ToString(dict["language"]);

                if (dict.ContainsKey("pollIntervalSeconds") && dict["pollIntervalSeconds"] != null)
                    cfg.PollIntervalSeconds = Math.Max(2, Math.Min(60, Convert.ToInt32(dict["pollIntervalSeconds"])));

                if (dict.ContainsKey("highCpuAlertThresholdPct") && dict["highCpuAlertThresholdPct"] != null)
                    cfg.HighCpuAlertThresholdPct = Math.Max(5, Math.Min(95, Convert.ToInt32(dict["highCpuAlertThresholdPct"])));

                if (dict.ContainsKey("enableGlobalHotkey") && dict["enableGlobalHotkey"] != null)
                    cfg.EnableGlobalHotkey = Convert.ToBoolean(dict["enableGlobalHotkey"]);

                cfg.AudiodgAffinityMaskOverride = ParseHexOrUlong(dict, "audiodgAffinityMask");
                cfg.CompanionAffinityMaskOverride = ParseHexOrUlong(dict, "companionAffinityMask");

                if (dict.ContainsKey("companionProcesses") && dict["companionProcesses"] is IEnumerable)
                {
                    var list = new List<string>();
                    foreach (var item in (IEnumerable)dict["companionProcesses"])
                    {
                        string s = Convert.ToString(item ?? "").Trim();
                        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            s = s.Substring(0, s.Length - 4);
                        if (!string.IsNullOrEmpty(s)) list.Add(s);
                    }
                    if (list.Count > 0) cfg.CompanionProcesses = list;
                }
            }
            catch (Exception ex)
            {
                Program.Log("Config load warning (using defaults): " + ex.Message);
            }
            return cfg;
        }

        static ulong? ParseHexOrUlong(Dictionary<string, object> dict, string key)
        {
            if (!dict.ContainsKey(key) || dict[key] == null) return null;
            string s = Convert.ToString(dict[key]).Trim();
            if (string.IsNullOrEmpty(s)) return null;
            ulong val;
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (ulong.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val) && val > 0)
                    return val;
            }
            else if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out val) && val > 0)
            {
                return val;
            }
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Dynamic CPU P-Core / E-Core Topology Detection (Win32 API)
    // Works on Intel 12/13/14/Core Ultra Hybrid CPUs AND AMD Ryzen / uniform CPUs
    // -------------------------------------------------------------------------
    static class CpuTopology
    {
        const int RelationProcessorCore = 0;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int rel, IntPtr buf, ref uint len);

        public class CoreInfo
        {
            public int Index;
            public byte EfficiencyClass;
            public ulong Mask;
            public List<int> LogicalProcessors = new List<int>();
        }

        public static List<CoreInfo> GetCores()
        {
            var cores = new List<CoreInfo>();
            uint len = 0;
            GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
            if (len == 0) return cores;

            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len))
                    return cores;

                int offset = 0;
                int idx = 0;
                while (offset < len)
                {
                    int rel = Marshal.ReadInt32(buf, offset);
                    int size = Marshal.ReadInt32(buf, offset + 4);
                    if (rel == RelationProcessorCore)
                    {
                        byte effClass = Marshal.ReadByte(buf, offset + 9);
                        ulong mask = (ulong)Marshal.ReadInt64(buf, offset + 32);
                        var ci = new CoreInfo { Index = idx++, EfficiencyClass = effClass, Mask = mask };
                        for (int i = 0; i < 64; i++)
                        {
                            if ((mask & (1UL << i)) != 0) ci.LogicalProcessors.Add(i);
                        }
                        cores.Add(ci);
                    }
                    offset += size;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            return cores;
        }

        public static void PickAudioMasks(out ulong audiodgMask, out string audiodgLabel, out ulong compMask, out string compLabel, out bool isHybrid)
        {
            var cores = GetCores();
            if (cores.Count == 0)
            {
                isHybrid = false;
                audiodgMask = 0x04;
                audiodgLabel = "Core #2";
                compMask = 0x08;
                compLabel = "Core #3";
                return;
            }

            byte maxEff = cores.Max(c => c.EfficiencyClass);
            byte minEff = cores.Min(c => c.EfficiencyClass);
            isHybrid = maxEff > minEff;

            var perfCores = cores.Where(c => c.EfficiencyClass == maxEff).ToList();
            string prefix = isHybrid ? "P-Core" : "Core";

            // Skip Core 0 (system DPC/interrupts land heavily on LP 0).
            // Use dedicated physical Core #2 for audiodg.exe and Core #3 for virtual audio DSP apps.
            CoreInfo audioCore = perfCores.Count >= 3 ? perfCores[2] : (perfCores.Count >= 2 ? perfCores[1] : perfCores[0]);
            CoreInfo compCore = perfCores.Count >= 4 ? perfCores[3] : (perfCores.Count >= 2 ? perfCores[perfCores.Count - 1] : perfCores[0]);

            audiodgMask = Program.Config.AudiodgAffinityMaskOverride ?? audioCore.Mask;
            audiodgLabel = Program.Config.AudiodgAffinityMaskOverride.HasValue
                ? string.Format("Custom (0x{0:X})", audiodgMask)
                : string.Format("{0} #{1} (LP {2})", prefix, audioCore.Index, string.Join(",", audioCore.LogicalProcessors));

            compMask = Program.Config.CompanionAffinityMaskOverride ?? compCore.Mask;
            compLabel = Program.Config.CompanionAffinityMaskOverride.HasValue
                ? string.Format("Custom (0x{0:X})", compMask)
                : string.Format("{0} #{1} (LP {2})", prefix, compCore.Index, string.Join(",", compCore.LogicalProcessors));
        }
    }

    // -------------------------------------------------------------------------
    // CoreAudio Default Device Enumeration & Switching (IPolicyConfig)
    // -------------------------------------------------------------------------
    static class AudioDevices
    {
        public class EndpointInfo
        {
            public string Id;
            public string Name;
            public uint SampleRate;
            public ushort Bits;
            public ushort Channels;
            public bool IsVirtual;
        }

        static readonly string[] VirtualKeywords = new[]
        {
            "Sonar", "Voicemeeter", "VB-Audio", "Wave Link", "Virtual", "Steam Streaming",
            "Oculus", "NVIDIA Broadcast", "THX", "Cable Input", "VoiceMeeter"
        };

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int OpenPropertyStore(int stgmAccess, [MarshalAs(UnmanagedType.IUnknown)] out object ppProperties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            int GetState(out int pdwState);
        }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, [MarshalAs(UnmanagedType.IUnknown)] out object ppDevices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            int GetMixFormat(string pszDeviceName, out IntPtr ppFormat);
            int GetDeviceFormat(string pszDeviceName, int bDefault, out IntPtr ppFormat);
            int ResetDeviceFormat(string pszDeviceName);
            int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
            int GetProcessingPeriod(string pszDeviceName, int bDefault, out long pmftDefaultPeriod, out long pmftMinimumPeriod);
            int SetProcessingPeriod(string pszDeviceName, ref long pmftPeriod);
            int GetShareMode(string pszDeviceName, out IntPtr pMode);
            int SetShareMode(string pszDeviceName, IntPtr mode);
            int GetPropertyValue(string pszDeviceName, ref PropertyKey key, out IntPtr pv);
            int SetPropertyValue(string pszDeviceName, ref PropertyKey key, IntPtr pv);
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int eRole);
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int bVisible);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;
        }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        class PolicyConfigClient { }

        public static string GetDefaultRenderDeviceId()
        {
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(0, 0, out dev) == 0 && dev != null)
                {
                    string id;
                    dev.GetId(out id);
                    return id;
                }
            }
            catch { }
            return null;
        }

        public static bool SetDefaultRenderDevice(string fullEndpointId)
        {
            try
            {
                var pc = (IPolicyConfig)new PolicyConfigClient();
                int r0 = pc.SetDefaultEndpoint(fullEndpointId, 0); // eConsole
                int r1 = pc.SetDefaultEndpoint(fullEndpointId, 1); // eMultimedia
                return r0 == 0 || r1 == 0;
            }
            catch (Exception ex)
            {
                Program.Log("SetDefaultRenderDevice error: " + ex.Message);
                return false;
            }
        }

        public static List<EndpointInfo> ListActiveRenderEndpoints()
        {
            var list = new List<EndpointInfo>();
            try
            {
                using (var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render"))
                {
                    if (root == null) return list;
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        using (var devKey = root.OpenSubKey(sub))
                        {
                            if (devKey == null) continue;
                            object stObj = devKey.GetValue("DeviceState");
                            if (stObj == null || Convert.ToInt32(stObj) != 1) continue;

                            using (var props = devKey.OpenSubKey("Properties"))
                            {
                                if (props == null) continue;
                                string name = Convert.ToString(props.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") ?? "");
                                string desc = Convert.ToString(props.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") ?? "");
                                byte[] fmt = props.GetValue("{f19f064d-082c-4e27-bc73-6882a1bb8e4c},0") as byte[];
                                uint rate = 0; ushort bits = 0; ushort ch = 0;
                                if (fmt != null && fmt.Length >= 24)
                                {
                                    ch = BitConverter.ToUInt16(fmt, 10);
                                    rate = BitConverter.ToUInt32(fmt, 12);
                                    bits = BitConverter.ToUInt16(fmt, 22);
                                }
                                string fullName = string.IsNullOrEmpty(desc) ? name : string.Format("{0} ({1})", name, desc);
                                bool isVirt = VirtualKeywords.Any(k => fullName.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
                                list.Add(new EndpointInfo
                                {
                                    Id = "{0.0.0.00000000}." + sub.ToLowerInvariant(),
                                    Name = fullName,
                                    SampleRate = rate,
                                    Bits = bits,
                                    Channels = ch,
                                    IsVirtual = isVirt
                                });
                            }
                        }
                    }
                }
            }
            catch { }
            return list.OrderBy(e => e.IsVirtual ? 0 : 1).ThenBy(e => e.Name).ToList();
        }

        public static EndpointInfo GetDefaultRenderInfo()
        {
            string defId = GetDefaultRenderDeviceId();
            if (string.IsNullOrEmpty(defId)) return null;
            var all = ListActiveRenderEndpoints();
            return all.FirstOrDefault(x => string.Equals(x.Id, defId, StringComparison.OrdinalIgnoreCase));
        }

        public static string FormatShort(EndpointInfo ep)
        {
            if (ep == null) return Strings.T("Unknown", "Bilinmiyor");
            if (ep.SampleRate > 0)
                return string.Format("{0} ({1} Hz / {2}-bit / {3}ch)", ep.Name, ep.SampleRate, ep.Bits, ep.Channels);
            return ep.Name;
        }
    }

    // -------------------------------------------------------------------------
    // User-Session Companion Audio App Restart Helper
    // Safely restarts virtual audio engines (Sonar, Voicemeeter, WaveLink, etc.)
    // inside the user's desktop session (never from Session 0 SYSTEM).
    // -------------------------------------------------------------------------
    static class AudioAppHelper
    {
        class RestartTarget
        {
            public string Name;
            public string ExePath;
            public bool ExpectAutoRespawn;
        }

        public static void RestartTrackedAppsInUserSession()
        {
            var toRestart = new List<RestartTarget>();
            int mySession = Process.GetCurrentProcess().SessionId;

            foreach (string procName in Program.Config.CompanionProcesses)
            {
                var procs = Process.GetProcessesByName(procName);
                if (procs.Length == 0) continue;

                string exePath = null;
                bool matchedSession = false;
                foreach (var p in procs)
                {
                    try
                    {
                        if (p.SessionId != mySession) continue;
                        matchedSession = true;
                        try
                        {
                            if (p.MainModule != null && File.Exists(p.MainModule.FileName))
                                exePath = p.MainModule.FileName;
                        }
                        catch { }
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }

                if (matchedSession)
                {
                    bool autoRespawn = Program.Config.AutoRespawnProcesses.Any(
                        x => x.Equals(procName, StringComparison.OrdinalIgnoreCase));
                    toRestart.Add(new RestartTarget { Name = procName, ExePath = exePath, ExpectAutoRespawn = autoRespawn });
                }
            }

            foreach (var target in toRestart)
            {
                try
                {
                    if (target.ExpectAutoRespawn)
                    {
                        bool respawned = false;
                        for (int i = 0; i < 8; i++)
                        {
                            Thread.Sleep(500);
                            if (Process.GetProcessesByName(target.Name).Length > 0)
                            {
                                respawned = true;
                                Program.Log(target.Name + " auto-respawned cleanly.");
                                break;
                            }
                        }
                        if (respawned) continue;
                    }

                    if (!string.IsNullOrEmpty(target.ExePath) && File.Exists(target.ExePath))
                    {
                        var psi = new ProcessStartInfo(target.ExePath)
                        {
                            UseShellExecute = false,
                            WorkingDirectory = Path.GetDirectoryName(target.ExePath)
                        };
                        Process.Start(psi);
                        Program.Log(target.Name + " restarted cleanly in user session.");
                    }
                }
                catch (Exception ex)
                {
                    Program.Log("Restart error for " + target.Name + ": " + ex.Message);
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // Background SYSTEM Guard Daemon (--guard)
    // -------------------------------------------------------------------------
    static class GuardService
    {
        static ulong _audiodgMask;
        static string _audiodgLabel;
        static ulong _compMask;
        static string _compLabel;
        static bool _isHybrid;

        static int _lastAudiodgPid = -1;
        static TimeSpan _lastAudiodgCpu = TimeSpan.Zero;
        static DateTime _lastAudiodgSample = DateTime.MinValue;
        static double _liveAudiodgCpuPct = 0.0;
        static DateTime _lastRecovery = DateTime.MinValue;
        static int _recoveryCount = 0;
        static readonly object _lockObj = new object();

        public static int Run()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, @"Global\AudioGuardServiceMutex_v1", out createdNew))
            {
                if (!createdNew) return 0;

                CpuTopology.PickAudioMasks(out _audiodgMask, out _audiodgLabel, out _compMask, out _compLabel, out _isHybrid);
                Program.Log(string.Format("AudioGuard v{0} started (Hybrid={1}). audiodg={2} (0x{3:X}), Companions={4} (0x{5:X})",
                    Program.Version, _isHybrid, _audiodgLabel, _audiodgMask, _compLabel, _compMask));

                var pipeThread = new Thread(PipeServerLoop) { IsBackground = true };
                pipeThread.Start();

                int sleepMs = Program.Config.PollIntervalSeconds * 1000;
                while (true)
                {
                    try { ApplyProtection(false); }
                    catch (Exception ex) { Program.Log("Guard loop error: " + ex.Message); }
                    Thread.Sleep(sleepMs);
                }
            }
        }

        static void ApplyProtection(bool forceLog)
        {
            lock (_lockObj)
            {
                // 1. Protect Windows Audio Device Graph Isolation (audiodg.exe)
                foreach (var p in Process.GetProcessesByName("audiodg"))
                {
                    try
                    {
                        DateTime now = DateTime.UtcNow;
                        TimeSpan cpu = p.TotalProcessorTime;
                        if (p.Id == _lastAudiodgPid && _lastAudiodgSample != DateTime.MinValue)
                        {
                            double dt = (now - _lastAudiodgSample).TotalSeconds;
                            if (dt >= 0.5)
                                _liveAudiodgCpuPct = Math.Max(0.0, ((cpu - _lastAudiodgCpu).TotalSeconds / dt) * 100.0);
                        }
                        else
                        {
                            _liveAudiodgCpuPct = 0.0;
                        }
                        _lastAudiodgPid = p.Id;
                        _lastAudiodgCpu = cpu;
                        _lastAudiodgSample = now;

                        bool changed = false;
                        if (p.PriorityClass != ProcessPriorityClass.High)
                        {
                            p.PriorityClass = ProcessPriorityClass.High;
                            changed = true;
                        }
                        if ((ulong)p.ProcessorAffinity.ToInt64() != _audiodgMask)
                        {
                            p.ProcessorAffinity = new IntPtr((long)_audiodgMask);
                            changed = true;
                        }
                        if (changed || forceLog)
                        {
                            Program.Log(string.Format("Protected audiodg.exe (PID {0}): Priority=High, Affinity={1} (0x{2:X})",
                                p.Id, _audiodgLabel, _audiodgMask));
                        }
                    }
                    catch (Exception ex)
                    {
                        if (forceLog) Program.Log("audiodg protect error: " + ex.Message);
                    }
                    finally { p.Dispose(); }
                }

                // 2. Protect detected virtual audio / DSP companion apps
                foreach (string name in Program.Config.CompanionProcesses)
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        try
                        {
                            bool changed = false;
                            if (p.PriorityClass != ProcessPriorityClass.AboveNormal &&
                                p.PriorityClass != ProcessPriorityClass.High)
                            {
                                p.PriorityClass = ProcessPriorityClass.AboveNormal;
                                changed = true;
                            }
                            if ((ulong)p.ProcessorAffinity.ToInt64() != _compMask)
                            {
                                p.ProcessorAffinity = new IntPtr((long)_compMask);
                                changed = true;
                            }
                            if (changed || forceLog)
                            {
                                Program.Log(string.Format("Protected {0}.exe (PID {1}): Priority=AboveNormal, Affinity={2} (0x{3:X})",
                                    name, p.Id, _compLabel, _compMask));
                            }
                        }
                        catch (Exception ex)
                        {
                            if (forceLog) Program.Log(name + " protect error: " + ex.Message);
                        }
                        finally { p.Dispose(); }
                    }
                }
            }
        }

        static string RestartAudioService()
        {
            lock (_lockObj)
            {
                try
                {
                    Program.Log("RestartAudioService requested.");
                    using (var sc = new ServiceController("Audiosrv"))
                    {
                        if (sc.Status != ServiceControllerStatus.Stopped &&
                            sc.Status != ServiceControllerStatus.StopPending)
                        {
                            sc.Stop();
                        }
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                        Thread.Sleep(400);

                        foreach (var p in Process.GetProcessesByName("audiodg"))
                        {
                            try { p.Kill(); p.WaitForExit(2000); } catch { }
                            p.Dispose();
                        }

                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                    }

                    Thread.Sleep(800);
                    _lastAudiodgPid = -1;
                    _lastRecovery = DateTime.Now;
                    _recoveryCount++;
                    ApplyProtection(true);
                    Program.Log("RestartAudioService completed cleanly.");
                    return "OK|Audiosrv restarted.";
                }
                catch (Exception ex)
                {
                    Program.Log("RestartAudioService failed: " + ex.Message);
                    return "ERR|" + ex.Message;
                }
            }
        }

        static string BuildStatusResponse()
        {
            lock (_lockObj)
            {
                string audInfo = "None";
                string audPrio = "-";
                string audAff = "-";
                var ap = Process.GetProcessesByName("audiodg").FirstOrDefault();
                if (ap != null)
                {
                    try
                    {
                        audInfo = "PID " + ap.Id;
                        audPrio = ap.PriorityClass.ToString();
                        audAff = "0x" + ap.ProcessorAffinity.ToInt64().ToString("X");
                    }
                    catch { }
                    finally { ap.Dispose(); }
                }

                var activeCompanions = new List<string>();
                foreach (string name in Program.Config.CompanionProcesses)
                {
                    var cp = Process.GetProcessesByName(name).FirstOrDefault();
                    if (cp != null)
                    {
                        try { activeCompanions.Add(string.Format("{0} ({1})", name, cp.PriorityClass)); }
                        catch { activeCompanions.Add(name); }
                        finally { cp.Dispose(); }
                    }
                }
                string compSummary = activeCompanions.Count > 0 ? string.Join(", ", activeCompanions) : "None";

                string svcStatus = "Unknown";
                try
                {
                    using (var sc = new ServiceController("Audiosrv"))
                        svcStatus = sc.Status.ToString();
                }
                catch { }

                string lastRec = _lastRecovery == DateTime.MinValue ? "-" : _lastRecovery.ToString("HH:mm:ss");
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "OK|AUD_PID={0};AUD_PRIO={1};AUD_AFF={2};AUD_TARGET={3};AUD_CPU={4:F1};COMP={5};COMP_TARGET={6};SVC={7};REC_COUNT={8};LAST_REC={9};HYBRID={10}",
                    audInfo, audPrio, audAff, _audiodgLabel, _liveAudiodgCpuPct,
                    compSummary, _compLabel, svcStatus, _recoveryCount, lastRec, _isHybrid ? "1" : "0");
            }
        }

        static void PipeServerLoop()
        {
            while (true)
            {
                try
                {
                    // Hardened ACL: SYSTEM + Administrators + locally logged-in INTERACTIVE users only
                    var ps = new PipeSecurity();
                    ps.AddAccessRule(new PipeAccessRule(
                        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                        PipeAccessRights.FullControl, AccessControlType.Allow));
                    ps.AddAccessRule(new PipeAccessRule(
                        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                        PipeAccessRights.FullControl, AccessControlType.Allow));
                    ps.AddAccessRule(new PipeAccessRule(
                        new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
                        PipeAccessRights.ReadWrite, AccessControlType.Allow));

                    using (var server = new NamedPipeServerStream(
                        Program.PipeName,
                        PipeDirection.InOut,
                        4,
                        PipeTransmissionMode.Message,
                        PipeOptions.None,
                        4096,
                        4096,
                        ps))
                    {
                        server.WaitForConnection();
                        using (var reader = new StreamReader(server, Encoding.UTF8, false, 1024, true))
                        using (var writer = new StreamWriter(server, Encoding.UTF8, 1024, true))
                        {
                            string cmd = (reader.ReadLine() ?? "").Trim().ToUpperInvariant();
                            string reply;
                            if (cmd == "STATUS")
                                reply = BuildStatusResponse();
                            else if (cmd == "APPLY")
                            {
                                ApplyProtection(true);
                                reply = "OK|Applied.";
                            }
                            else if (cmd == "RESTART_AUDIO")
                            {
                                reply = RestartAudioService();
                            }
                            else
                            {
                                reply = "ERR|Invalid command.";
                            }
                            writer.WriteLine(reply);
                            writer.Flush();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Program.Log("PipeServerLoop error: " + ex.Message);
                    Thread.Sleep(500);
                }
            }
        }
    }

    static class PipeClient
    {
        public static string SendCommand(string command, int timeoutMs)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", Program.PipeName, PipeDirection.InOut))
                {
                    client.Connect(timeoutMs);
                    using (var writer = new StreamWriter(client, Encoding.UTF8, 1024, true))
                    using (var reader = new StreamReader(client, Encoding.UTF8, false, 1024, true))
                    {
                        writer.WriteLine(command);
                        writer.Flush();
                        return reader.ReadLine();
                    }
                }
            }
            catch { return null; }
        }

        public static Dictionary<string, string> ParseStatus(string raw)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(raw) || !raw.StartsWith("OK|")) return dict;
            foreach (var part in raw.Substring(3).Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) dict[part.Substring(0, eq)] = part.Substring(eq + 1);
            }
            return dict;
        }
    }

    static class Diagnostics
    {
        public static string GetFullReport()
        {
            var sb = new StringBuilder();
            ulong am, cm; string al, cl; bool hybrid;
            CpuTopology.PickAudioMasks(out am, out al, out cm, out cl, out hybrid);

            sb.AppendLine("=== AudioGuard v" + Program.Version + " " + Strings.T("Diagnostics", "Teşhis") + " ===");
            sb.AppendLine(Strings.T("CPU Topology   : ", "CPU Yapısı     : ") + (hybrid ? Strings.T("Hybrid (P-Core + E-Core)", "Hibrit (P-Core + E-Core)") : Strings.T("Uniform Multi-Core", "Standart Çok Çekirdek")));
            sb.AppendLine(Strings.T("audiodg Target : ", "audiodg Hedefi : ") + al + " (0x" + am.ToString("X") + ")");
            sb.AppendLine(Strings.T("DSP App Target : ", "DSP Uygulama   : ") + cl + " (0x" + cm.ToString("X") + ")");
            var def = AudioDevices.GetDefaultRenderInfo();
            sb.AppendLine(Strings.T("Default Output : ", "Aktif Çıkış    : ") + AudioDevices.FormatShort(def));

            var all = AudioDevices.ListActiveRenderEndpoints();
            sb.AppendLine(Strings.T("Active Outputs : ", "Aktif Cihazlar : ") + all.Count);
            foreach (var ep in all)
                sb.AppendLine("  - " + (ep.IsVirtual ? "[Virtual] " : "[Hardware] ") + AudioDevices.FormatShort(ep));

            string st = PipeClient.SendCommand("STATUS", 1200);
            sb.AppendLine(Strings.T("Guard Service  : ", "Koruma Hizmeti : ") + (st ?? Strings.T("Not running (run Install.bat)", "Çalışmıyor (Install.bat çalıştırın)")));
            return sb.ToString();
        }
    }

    // -------------------------------------------------------------------------
    // Global Hotkey Window (Ctrl + Alt + Shift + A -> Instant Audio Reset)
    // -------------------------------------------------------------------------
    class HotkeyWindow : NativeWindow
    {
        const int WM_HOTKEY = 0x0312;
        const int HOTKEY_ID = 0x4147;
        const uint MOD_ALT = 0x0001;
        const uint MOD_CONTROL = 0x0002;
        const uint MOD_SHIFT = 0x0004;
        const uint VK_A = 0x41;

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public event Action HotkeyPressed;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
            if (Program.Config.EnableGlobalHotkey)
                RegisterHotKey(Handle, HOTKEY_ID, MOD_CONTROL | MOD_ALT | MOD_SHIFT, VK_A);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (HotkeyPressed != null) HotkeyPressed();
            }
            base.WndProc(ref m);
        }

        public void DisposeHotkey()
        {
            try { UnregisterHotKey(Handle, HOTKEY_ID); } catch { }
            try { DestroyHandle(); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // Interactive System Tray App (--tray)
    // -------------------------------------------------------------------------
    class TrayAppContext : ApplicationContext
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr hIcon);

        NotifyIcon _tray;
        ToolStripMenuItem _statusItem;
        ToolStripMenuItem _outputsMenu;
        System.Windows.Forms.Timer _pollTimer;
        HotkeyWindow _hotkeyWin;
        StatusForm _statusForm;
        Icon _iconGreen, _iconAmber, _iconRed;
        IntPtr _hGreen, _hAmber, _hRed;
        bool _busy = false;
        int _highCpuStreak = 0;
        DateTime _lastWarnTime = DateTime.MinValue;

        public TrayAppContext()
        {
            _iconGreen = CreateStatusIcon(Color.FromArgb(46, 204, 113), out _hGreen);
            _iconAmber = CreateStatusIcon(Color.FromArgb(241, 196, 15), out _hAmber);
            _iconRed = CreateStatusIcon(Color.FromArgb(231, 76, 60), out _hRed);

            var menu = new ContextMenuStrip();
            _statusItem = new ToolStripMenuItem(Strings.T("Checking AudioGuard...", "AudioGuard kontrol ediliyor...")) { Enabled = false };
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());

            var fixItem = new ToolStripMenuItem(Strings.T(
                "Reset Audio Engine Now (Fix Crackling)   [Ctrl+Alt+Shift+A]",
                "Sesi Anında Sıfırla (Cızırtıyı Temizle)   [Ctrl+Alt+Shift+A]"));
            fixItem.Click += (s, e) => TriggerAudioReset();
            menu.Items.Add(fixItem);

            _outputsMenu = new ToolStripMenuItem(Strings.T("Switch Output Device", "Ses Çıkış Cihazını Değiştir"));
            _outputsMenu.DropDownOpening += (s, e) => PopulateOutputsMenu();
            menu.Items.Add(_outputsMenu);

            var applyItem = new ToolStripMenuItem(Strings.T("Re-apply P-Core Protection Now", "P-Core Korumasını Şimdi Uygula"));
            applyItem.Click += (s, e) => ApplyNow();
            menu.Items.Add(applyItem);

            menu.Items.Add(new ToolStripSeparator());

            var panelItem = new ToolStripMenuItem(Strings.T("Live Status & Diagnostics", "Canlı Durum ve Teşhis Paneli"));
            panelItem.Click += (s, e) => ShowStatusForm();
            menu.Items.Add(panelItem);

            var soundCplItem = new ToolStripMenuItem(Strings.T("Open Windows Sound Settings (Hz)", "Windows Ses Ayarlarını Aç (Hz)"));
            soundCplItem.Click += (s, e) => { try { Process.Start("mmsys.cpl"); } catch { } };
            menu.Items.Add(soundCplItem);

            var folderItem = new ToolStripMenuItem(Strings.T("Open Install Folder", "Kurulum Klasörünü Aç"));
            folderItem.Click += (s, e) => { try { Process.Start("explorer.exe", Program.BaseDir); } catch { } };
            menu.Items.Add(folderItem);

            menu.Items.Add(new ToolStripSeparator());

            var exitItem = new ToolStripMenuItem(Strings.T(
                "Close Tray Icon (Background Guard Keeps Running)",
                "Tepsi Simgesini Kapat (Arka Plan Koruması Sürer)"));
            exitItem.Click += (s, e) => ExitApp();
            menu.Items.Add(exitItem);

            _tray = new NotifyIcon
            {
                Icon = _iconGreen,
                Text = "AudioGuard",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (s, e) => ShowStatusForm();

            _hotkeyWin = new HotkeyWindow();
            _hotkeyWin.HotkeyPressed += () => TriggerAudioReset();

            _pollTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            _pollTimer.Tick += (s, e) => RefreshStatus();
            _pollTimer.Start();

            RefreshStatus();
        }

        static Icon CreateStatusIcon(Color fillColor, out IntPtr rawHandle)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var bg = new SolidBrush(Color.FromArgb(24, 28, 36)))
                    g.FillEllipse(bg, 1, 1, 30, 30);
                using (var pen = new Pen(fillColor, 2.5f))
                    g.DrawEllipse(pen, 2, 2, 27, 27);
                PointF[] spk = {
                    new PointF(9, 13), new PointF(13, 13), new PointF(18, 9),
                    new PointF(18, 23), new PointF(13, 19), new PointF(9, 19)
                };
                using (var br = new SolidBrush(fillColor))
                    g.FillPolygon(br, spk);
                using (var wPen = new Pen(fillColor, 2f))
                {
                    g.DrawArc(wPen, 18, 11, 6, 10, -50, 100);
                    g.DrawArc(wPen, 20, 8, 8, 16, -50, 100);
                }
                rawHandle = bmp.GetHicon();
                return (Icon)Icon.FromHandle(rawHandle).Clone();
            }
        }

        void PopulateOutputsMenu()
        {
            _outputsMenu.DropDownItems.Clear();
            string curId = AudioDevices.GetDefaultRenderDeviceId() ?? "";
            var all = AudioDevices.ListActiveRenderEndpoints();
            if (all.Count == 0)
            {
                _outputsMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.T("No active devices found", "Aktif cihaz bulunamadı")) { Enabled = false });
                return;
            }
            foreach (var ep in all)
            {
                var captured = ep;
                bool isCurrent = string.Equals(curId, ep.Id, StringComparison.OrdinalIgnoreCase);
                string tag = ep.IsVirtual ? "[Virtual] " : "";
                string hz = ep.SampleRate > 0 ? string.Format(" ({0} kHz)", ep.SampleRate / 1000) : "";
                var item = new ToolStripMenuItem(tag + ep.Name + hz) { Checked = isCurrent };
                item.Click += (s, e) =>
                {
                    if (AudioDevices.SetDefaultRenderDevice(captured.Id))
                    {
                        Program.Log("Switched default output -> " + captured.Name);
                        _tray.ShowBalloonTip(2500, "AudioGuard",
                            Strings.T("Output switched to: ", "Ses çıkışı değiştirildi: ") + captured.Name,
                            ToolTipIcon.Info);
                        RefreshStatus();
                    }
                };
                _outputsMenu.DropDownItems.Add(item);
            }
        }

        public void RefreshStatus()
        {
            string raw = PipeClient.SendCommand("STATUS", 800);
            var map = PipeClient.ParseStatus(raw);
            var def = AudioDevices.GetDefaultRenderInfo();

            if (map.Count == 0)
            {
                _tray.Icon = _iconRed;
                _statusItem.Text = Strings.T("Background Guard is NOT running", "Arka plan koruması çalışmıyor");
                _tray.Text = Strings.T("AudioGuard — Guard offline", "AudioGuard — Guard pasif");
                if (_statusForm != null && !_statusForm.IsDisposed) _statusForm.UpdateData(null, def);
                return;
            }

            double cpuVal = 0;
            double.TryParse((map.ContainsKey("AUD_CPU") ? map["AUD_CPU"] : "0").Replace(',', '.'),
                NumberStyles.Any, CultureInfo.InvariantCulture, out cpuVal);

            string prio = map.ContainsKey("AUD_PRIO") ? map["AUD_PRIO"] : "-";
            int threshold = Program.Config.HighCpuAlertThresholdPct;
            bool healthy = string.Equals(prio, "High", StringComparison.OrdinalIgnoreCase) && cpuVal < threshold;

            if (cpuVal >= threshold)
            {
                _highCpuStreak++;
                if (_highCpuStreak >= 8 && (DateTime.Now - _lastWarnTime).TotalMinutes >= 10)
                {
                    _lastWarnTime = DateTime.Now;
                    _tray.ShowBalloonTip(5000, Strings.T("AudioGuard Warning", "AudioGuard Uyarısı"),
                        Strings.T(
                            string.Format("audiodg.exe CPU usage is high ({0:F0}%). Press Ctrl+Alt+Shift+A if audio crackles.", cpuVal),
                            string.Format("Ses motoru yüksek CPU kullanıyor (%{0:F0}). Cızırtı varsa Ctrl+Alt+Shift+A ile sıfırla.", cpuVal)),
                        ToolTipIcon.Warning);
                }
            }
            else
            {
                _highCpuStreak = 0;
            }

            _tray.Icon = healthy ? _iconGreen : _iconAmber;
            _statusItem.Text = string.Format(
                Strings.T("Protected | audiodg: {0}, {1:F1}% CPU", "Koruma Aktif | audiodg: {0}, %{1:F1} CPU"),
                prio, cpuVal);
            string tip = string.Format("AudioGuard: {0} | audiodg {1:F1}%",
                healthy ? Strings.T("OK", "Aktif") : Strings.T("High Load", "Yüksek Yük"), cpuVal);
            _tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;

            if (_statusForm != null && !_statusForm.IsDisposed)
                _statusForm.UpdateData(map, def);
        }

        public void TriggerAudioReset()
        {
            if (_busy) return;
            _busy = true;
            var uiSync = SynchronizationContext.Current;
            _tray.ShowBalloonTip(2000, "AudioGuard",
                Strings.T("Resetting Windows Audio & virtual audio engines...", "Ses motoru ve sanal ses uygulamaları sıfırlanıyor..."),
                ToolTipIcon.Info);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = false;
                try
                {
                    string resp = PipeClient.SendCommand("RESTART_AUDIO", 20000);
                    if (resp != null && resp.StartsWith("OK"))
                    {
                        AudioAppHelper.RestartTrackedAppsInUserSession();
                        Thread.Sleep(500);
                        PipeClient.SendCommand("APPLY", 4000);
                        ok = true;
                    }
                }
                finally
                {
                    _busy = false;
                    Action doneUi = () =>
                    {
                        _tray.ShowBalloonTip(3500,
                            ok ? Strings.T("AudioGuard — Done", "AudioGuard — Tamam") : Strings.T("AudioGuard — Error", "AudioGuard — Hata"),
                            ok ? Strings.T("Audio engine reset cleanly and P-Core protection re-applied.", "Ses motoru temizce sıfırlandı ve P-Core koruması uygulandı.")
                               : Strings.T("Guard service did not respond. Please run Install.bat.", "Arka plan koruması yanıt vermedi. Install.bat ile kurun."),
                            ok ? ToolTipIcon.Info : ToolTipIcon.Error);
                        RefreshStatus();
                    };
                    if (uiSync != null) uiSync.Post(__ => doneUi(), null);
                    else doneUi();
                }
            });
        }

        public void ApplyNow()
        {
            string r = PipeClient.SendCommand("APPLY", 3000);
            _tray.ShowBalloonTip(2500, "AudioGuard",
                (r != null && r.StartsWith("OK"))
                    ? Strings.T("P-Core & High Priority protection applied.", "P-Core ve Yüksek Öncelik koruması uygulandı.")
                    : Strings.T("Guard service is offline.", "Arka plan korumasına ulaşılamadı."),
                ToolTipIcon.Info);
            RefreshStatus();
        }

        void ShowStatusForm()
        {
            if (_statusForm == null || _statusForm.IsDisposed)
                _statusForm = new StatusForm(this);
            _statusForm.Show();
            _statusForm.BringToFront();
            RefreshStatus();
        }

        void ExitApp()
        {
            _pollTimer.Stop();
            _hotkeyWin.DisposeHotkey();
            _tray.Visible = false;
            _tray.Dispose();
            _iconGreen.Dispose(); _iconAmber.Dispose(); _iconRed.Dispose();
            DestroyIcon(_hGreen); DestroyIcon(_hAmber); DestroyIcon(_hRed);
            Application.Exit();
        }
    }

    // -------------------------------------------------------------------------
    // Clean Dark Live Status & Diagnostics Window
    // -------------------------------------------------------------------------
    class StatusForm : Form
    {
        TrayAppContext _ctx;
        Label _lblGuard, _lblAud, _lblComp, _lblDev, _lblRec;

        public StatusForm(TrayAppContext ctx)
        {
            _ctx = ctx;
            Text = "AudioGuard v" + Program.Version + " — " + Strings.T("Live Audio Status", "Canlı Ses Durumu");
            Size = new Size(520, 345);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(20, 23, 30);
            ForeColor = Color.FromArgb(232, 236, 242);
            Font = new Font("Segoe UI", 9.5f);

            var title = new Label
            {
                Text = "AudioGuard — " + Strings.T("P-Core & Audio Engine Stabilizer", "P-Core ve Ses Motoru Koruyucu"),
                Font = new Font("Segoe UI Semibold", 11.5f),
                ForeColor = Color.FromArgb(120, 224, 143),
                Location = new Point(18, 14),
                AutoSize = true
            };
            Controls.Add(title);

            _lblGuard = AddInfoRow(50);
            _lblAud = AddInfoRow(82);
            _lblComp = AddInfoRow(114);
            _lblDev = AddInfoRow(146);
            _lblRec = AddInfoRow(178);

            var btnFix = MakeButton(Strings.T("Reset Audio Engine Now", "Sesi Anında Sıfırla"), 18, 222, 232, Color.FromArgb(39, 174, 96));
            btnFix.Click += (s, e) => _ctx.TriggerAudioReset();

            var btnApply = MakeButton(Strings.T("Re-apply P-Core Guard", "P-Core Korumasını Uygula"), 260, 222, 226, Color.FromArgb(52, 115, 195));
            btnApply.Click += (s, e) => _ctx.ApplyNow();

            var btnSound = MakeButton(Strings.T("Windows Sound Settings (Hz)", "Windows Ses Ayarları (Hz)"), 18, 266, 232, Color.FromArgb(58, 66, 82));
            btnSound.Click += (s, e) => { try { Process.Start("mmsys.cpl"); } catch { } };

            var btnLog = MakeButton(Strings.T("Open Log File", "Kayıt Dosyasını (Log) Aç"), 260, 266, 226, Color.FromArgb(58, 66, 82));
            btnLog.Click += (s, e) => { try { if (File.Exists(Program.LogPath)) Process.Start("notepad.exe", Program.LogPath); } catch { } };

            Controls.AddRange(new Control[] { btnFix, btnApply, btnSound, btnLog });
        }

        Label AddInfoRow(int y)
        {
            var lbl = new Label
            {
                Location = new Point(18, y),
                Size = new Size(475, 24),
                ForeColor = Color.FromArgb(215, 222, 232),
                Text = "..."
            };
            Controls.Add(lbl);
            return lbl;
        }

        Button MakeButton(string text, int x, int y, int w, Color bg)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        public void UpdateData(Dictionary<string, string> map, AudioDevices.EndpointInfo dev)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => UpdateData(map, dev)));
                return;
            }
            if (map == null || map.Count == 0)
            {
                _lblGuard.Text = Strings.T("Guard Service  : OFFLINE (run Install.bat)", "Koruma Hizmeti : PASİF (Install.bat çalıştırın)");
                _lblGuard.ForeColor = Color.FromArgb(231, 76, 60);
                _lblAud.Text = "audiodg.exe    : -";
                _lblComp.Text = Strings.T("DSP Apps       : -", "DSP Uygulama   : -");
                _lblRec.Text = Strings.T("Hotkey         : Ctrl + Alt + Shift + A", "Kısayol        : Ctrl + Alt + Shift + A");
            }
            else
            {
                _lblGuard.Text = Strings.T("Guard Service  : ACTIVE  |  Audiosrv: ", "Koruma Hizmeti : AKTİF   |  Audiosrv: ") + map["SVC"];
                _lblGuard.ForeColor = Color.FromArgb(120, 224, 143);
                _lblAud.Text = string.Format("audiodg.exe    : {0} | {1} | {2} | CPU: {3}%",
                    map["AUD_PID"], map["AUD_PRIO"], map["AUD_TARGET"], map["AUD_CPU"]);
                _lblComp.Text = string.Format(Strings.T("DSP Apps       : {0} | {1}", "DSP Uygulama   : {0} | {1}"),
                    map["COMP"], map["COMP_TARGET"]);
                _lblRec.Text = string.Format(
                    Strings.T("Resets         : {0} (Last: {1})  |  Hotkey: Ctrl+Alt+Shift+A", "Sıfırlama      : {0} kez (Son: {1})  |  Kısayol: Ctrl+Alt+Shift+A"),
                    map["REC_COUNT"], map["LAST_REC"]);
            }
            _lblDev.Text = Strings.T("Default Output : ", "Aktif Çıkış    : ") + AudioDevices.FormatShort(dev);
        }
    }
}

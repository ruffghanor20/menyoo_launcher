using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MenyooUniversalLauncher
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }

            // Headless hardware probe for automated verification (`--probe`)
            if (args != null && args.Length > 0 && args[0] == "--probe")
            {
                AttachConsole(-1);
                var hw = HardwareInfo.Detect();
                Console.WriteLine("GPU=" + hw.GpuName);
                Console.WriteLine("Vendor=" + hw.VendorTag + " (0x" + hw.VendorId.ToString("X4") + ")");
                Console.WriteLine("Arch=" + hw.GpuArch);
                Console.WriteLine("VRAM_GB=" + hw.VramGb.ToString("0.0"));
                Console.WriteLine("RAM_GB=" + hw.RamGb.ToString("0.0"));
                Console.WriteLine("Commit_GB=" + hw.CommitLimitGb.ToString("0.0"));
                Console.WriteLine("CPU_Threads=" + hw.CpuThreads);
                Console.WriteLine("MultiGPU=" + hw.IsHybridMultiGpu);
                Console.WriteLine("TDR_Delay=" + hw.TdrDelay);
                Console.WriteLine("Recommendation=" + hw.RecommendSummary());
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LauncherForm());
        }
    }

    internal sealed class HardwareInfo
    {
        public string GpuName = "Desconhecida";
        public uint VendorId;
        public string VendorTag = "GPU";
        public string GpuArch = "Generic";
        public double VramGb;
        public double RamGb;
        public double CommitLimitGb;
        public int CpuThreads = Environment.ProcessorCount;
        public bool IsAmd;
        public bool IsNvidia;
        public bool IsIntel;
        public bool IsAmdRdna4;
        public bool IsHybridMultiGpu;
        public int TdrDelay = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public long AdapterLuid;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateDXGIFactory1Fn(ref Guid riid, out IntPtr ppFactory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Fn(IntPtr factory, uint index, out IntPtr ppAdapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Fn(IntPtr adapter, out DXGI_ADAPTER_DESC1 pDesc);

        public static HardwareInfo Detect()
        {
            var info = new HardwareInfo();
            info.DetectMemory();
            info.DetectGpuViaDxgi();
            info.RefreshTdr();
            return info;
        }

        private void DetectMemory()
        {
            try
            {
                var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref ms))
                {
                    RamGb = Math.Round(ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 1);
                    CommitLimitGb = Math.Round(ms.ullTotalPageFile / (1024.0 * 1024.0 * 1024.0), 1);
                }
            }
            catch { }
        }

        private void DetectGpuViaDxgi()
        {
            // Explicitly load System32\dxgi.dll so we never trigger Menyoo's bin\dxgi.dll proxy
            IntPtr hDxgi = LoadLibraryW(Path.Combine(Environment.SystemDirectory, "dxgi.dll"));
            if (hDxgi == IntPtr.Zero) return;

            IntPtr pCreate = GetProcAddress(hDxgi, "CreateDXGIFactory1");
            if (pCreate == IntPtr.Zero) return;

            var createFactory = (CreateDXGIFactory1Fn)Marshal.GetDelegateForFunctionPointer(pCreate, typeof(CreateDXGIFactory1Fn));
            Guid iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            IntPtr factoryPtr;
            if (createFactory(ref iidFactory1, out factoryPtr) != 0 || factoryPtr == IntPtr.Zero) return;

            try
            {
                IntPtr factoryVtbl = Marshal.ReadIntPtr(factoryPtr);
                IntPtr pEnum = Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size); // IDXGIFactory1::EnumAdapters1
                var enumAdapters1 = (EnumAdapters1Fn)Marshal.GetDelegateForFunctionPointer(pEnum, typeof(EnumAdapters1Fn));

                var hwAdapters = new List<DXGI_ADAPTER_DESC1>();
                for (uint i = 0; i < 16; i++)
                {
                    IntPtr adapterPtr;
                    int hr = enumAdapters1(factoryPtr, i, out adapterPtr);
                    if (hr != 0 || adapterPtr == IntPtr.Zero) break;
                    try
                    {
                        IntPtr adapterVtbl = Marshal.ReadIntPtr(adapterPtr);
                        IntPtr pGetDesc1 = Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size); // IDXGIAdapter1::GetDesc1
                        var getDesc1 = (GetDesc1Fn)Marshal.GetDelegateForFunctionPointer(pGetDesc1, typeof(GetDesc1Fn));
                        DXGI_ADAPTER_DESC1 desc;
                        if (getDesc1(adapterPtr, out desc) == 0)
                        {
                            // Skip software renderer (DXGI_ADAPTER_FLAG_SOFTWARE = 2)
                            if ((desc.Flags & 2u) == 0) hwAdapters.Add(desc);
                        }
                    }
                    finally
                    {
                        Marshal.Release(adapterPtr);
                    }
                }

                if (hwAdapters.Count == 0) return;
                IsHybridMultiGpu = hwAdapters.Count >= 2;

                // Pick the adapter with highest DedicatedVideoMemory
                DXGI_ADAPTER_DESC1 best = hwAdapters[0];
                foreach (var a in hwAdapters)
                {
                    if (a.DedicatedVideoMemory.ToUInt64() > best.DedicatedVideoMemory.ToUInt64()) best = a;
                }

                GpuName = (best.Description ?? "GPU").Trim();
                VendorId = best.VendorId;
                VramGb = Math.Round(best.DedicatedVideoMemory.ToUInt64() / (1024.0 * 1024.0 * 1024.0), 1);

                if (VendorId == 0x1002)
                {
                    IsAmd = true;
                    VendorTag = "AMD";
                    string up = GpuName.ToUpperInvariant();
                    if (Regex.IsMatch(up, @"\b90[0-9]{2}\b|RDNA\s*4"))
                    {
                        IsAmdRdna4 = true;
                        GpuArch = "RDNA 4";
                    }
                    else if (Regex.IsMatch(up, @"\b7[0-9]{3}\b|RDNA\s*3"))
                    {
                        GpuArch = "RDNA 3";
                    }
                    else if (Regex.IsMatch(up, @"\b6[0-9]{3}\b|RDNA\s*2"))
                    {
                        GpuArch = "RDNA 2";
                    }
                    else
                    {
                        GpuArch = "Radeon";
                    }
                }
                else if (VendorId == 0x10DE)
                {
                    IsNvidia = true;
                    VendorTag = "NVIDIA";
                    string up = GpuName.ToUpperInvariant();
                    if (up.Contains("RTX 50")) GpuArch = "RTX 50";
                    else if (up.Contains("RTX 40")) GpuArch = "RTX 40";
                    else if (up.Contains("RTX 30")) GpuArch = "RTX 30";
                    else if (up.Contains("RTX 20")) GpuArch = "RTX 20";
                    else GpuArch = "GeForce";
                }
                else if (VendorId == 0x8086)
                {
                    IsIntel = true;
                    VendorTag = "Intel";
                    GpuArch = "Arc/Intel";
                }
            }
            finally
            {
                Marshal.Release(factoryPtr);
            }
        }

        public void RefreshTdr()
        {
            TdrDelay = -1;
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("TdrDelay");
                        if (val != null) TdrDelay = Convert.ToInt32(val);
                    }
                }
            }
            catch { }
        }

        public bool RecommendSeriesX()
        {
            return VramGb >= 12.0 && RamGb >= 24.0;
        }

        public int RecommendPreloadThreads()
        {
            if (CpuThreads >= 16) return 4;
            return 2;
        }

        public int RecommendDStorageWorkers()
        {
            if (CpuThreads >= 16) return 8;
            if (CpuThreads >= 12) return 6;
            return 4;
        }

        public int RecommendNvidiaHeapMb()
        {
            return VramGb <= 8.5 ? 1024 : 2048;
        }

        public string RecommendSummary()
        {
            string console = RecommendSeriesX() ? "Series X (4K)" : "Series S (1080p)";
            if (IsNvidia)
                return string.Format("Larp NVIDIA + DLSS | {0} | Heap {1} MB | {2} threads", console, RecommendNvidiaHeapMb(), RecommendPreloadThreads());
            if (IsAmd && IsAmdRdna4)
                return string.Format("Larp AMD (RDNA 4) + FSR 4 | {0} | {1} threads", console, RecommendPreloadThreads());
            if (IsAmd)
                return string.Format("Larp AMD ({0}) + Wave32 + FSR 3.1.6 | {1} | {2} threads", GpuArch, console, RecommendPreloadThreads());
            return string.Format("Larp Padrao | {0} | {1} threads", console, RecommendPreloadThreads());
        }
    }

    internal sealed class LauncherForm : Form
    {
        private readonly string _rootDir;
        private readonly string _binDir;
        private readonly string _larpAmdExe;
        private readonly string _larpNvidiaExe;
        private readonly string _larpFallbackExe;
        private readonly string _menyooConfigPath;
        private readonly string _gameDirFile;
        private readonly string _launcherIniPath;

        private readonly HardwareInfo _hw;

        private TextBox _txtGameDir;
        private Label _lblGameStatus;
        private Label _lblHardware;
        private Label _lblAutoSummary;
        private Label _lblTdrStatus;
        private ComboBox _cmbRuntime;
        private TextBox _txtCustomRuntime;
        private Button _btnBrowseRuntime;
        private ComboBox _cmbConsole;
        private ComboBox _cmbDisplay;
        private ComboBox _cmbThreads;
        private CheckBox _chkAmdWave32;
        private CheckBox _chkAmdFsr316;
        private CheckBox _chkAmdExposure;
        private CheckBox _chkMenyoo;
        private ComboBox _cmbLanguage;
        private ComboBox _cmbHotkey;
        private Label _lblShortcuts;
        private TextBox _txtLog;
        private Button _btnPlay;
        private Button _btnBrowse;
        private Button _btnAutoConfig;
        private Button _btnTdr;
        private Button _btnNvProfile;
        private Button _btnImportSave;
        private Button _btnLogs;
        private Button _btnClearCache;

        private Process _gameProcess;
        private StreamWriter _logWriter;
        private string _currentLogPath;
        private readonly object _logLock = new object();

        // Dark Neon palette
        private static readonly Color BgMain = Color.FromArgb(14, 16, 24);
        private static readonly Color BgCard = Color.FromArgb(23, 27, 38);
        private static readonly Color BgInput = Color.FromArgb(32, 37, 52);
        private static readonly Color BorderCard = Color.FromArgb(46, 54, 76);
        private static readonly Color TextPrimary = Color.FromArgb(240, 243, 250);
        private static readonly Color TextMuted = Color.FromArgb(156, 168, 194);
        private static readonly Color AccentPink = Color.FromArgb(255, 46, 159);
        private static readonly Color AccentCyan = Color.FromArgb(0, 212, 255);
        private static readonly Color AccentGreen = Color.FromArgb(46, 213, 115);
        private static readonly Color StatusAmber = Color.FromArgb(255, 177, 66);

        private static readonly Tuple<string, string>[] HotkeyItems =
        {
            Tuple.Create("F8 (Recomendado)", "119"),
            Tuple.Create("F4", "115"),
            Tuple.Create("F9", "120"),
            Tuple.Create("Insert", "45"),
            Tuple.Create("F7 (Conflita c/ 1a Pessoa)", "118")
        };

        private static readonly Tuple<string, string>[] LanguageItems =
        {
            Tuple.Create("Portugues (BR)", "pt-BR"),
            Tuple.Create("English", "en"),
            Tuple.Create("Espanol", "es-ES"),
            Tuple.Create("Francais", "fr-FR")
        };

        public LauncherForm()
        {
            _rootDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            _binDir = Path.Combine(_rootDir, "bin");
            _larpAmdExe = Path.Combine(_binDir, "larp_amd.exe");
            _larpNvidiaExe = Path.Combine(_binDir, "larp_nvidia.exe");
            _larpFallbackExe = Path.Combine(_binDir, "larp.exe");
            _menyooConfigPath = Path.Combine(_binDir, "menyooStuff", "menyooConfig.ini");
            _gameDirFile = Path.Combine(_rootDir, "game-dir.txt");
            _launcherIniPath = Path.Combine(_rootDir, "launcher.ini");

            _hw = HardwareInfo.Detect();
            InitializeUi();
            ApplyAutoConfig(false);
            LoadSettings();
            UpdateRuntimeUi();
            UpdateGameDirStatus();
            UpdateShortcutText();
        }

        private void InitializeUi()
        {
            Text = "Menyoo Universal Launcher v2.1.2 — Overlay DX12 (PT-BR) + Larp v1.1.6 / CNF";
            Size = new Size(820, 775);
            MinimumSize = new Size(820, 775);
            MaximumSize = new Size(820, 775);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgMain;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // Header Banner
            var header = new Panel { Dock = DockStyle.Top, Height = 80, BackColor = BgCard };
            header.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bgBrush = new LinearGradientBrush(
                    new Rectangle(0, 0, header.Width, header.Height),
                    Color.FromArgb(28, 18, 42), Color.FromArgb(14, 28, 46), LinearGradientMode.Horizontal))
                {
                    g.FillRectangle(bgBrush, header.ClientRectangle);
                }
                using (var accentBrush = new LinearGradientBrush(
                    new Rectangle(0, header.Height - 3, header.Width, 3),
                    AccentPink, AccentCyan, LinearGradientMode.Horizontal))
                {
                    g.FillRectangle(accentBrush, 0, header.Height - 3, header.Width, 3);
                }
            };
            header.Controls.Add(new Label
            {
                Text = "MENYOO UNIVERSAL LAUNCHER  •  AMD / NVIDIA / CNF",
                Font = new Font("Segoe UI", 15f, FontStyle.Bold),
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                Location = new Point(20, 12),
                AutoSize = true
            });
            header.Controls.Add(new Label
            {
                Text = "Menyoo DX12 v3.1.0 (PT-BR, 923 RVAs)  +  Larp v1.1.6 (AMD & NVIDIA DLSS)  +  Suporte CNF / Darner / VIctory",
                Font = new Font("Segoe UI", 8.8f),
                ForeColor = Color.FromArgb(190, 210, 235),
                BackColor = Color.Transparent,
                Location = new Point(22, 44),
                AutoSize = true
            });
            Controls.Add(header);

            int y = 92;

            // Card 1: Hardware DXGI + Auto-config
            var cardHw = CreateCard(20, y, 764, 78);
            cardHw.Controls.Add(new Label
            {
                Text = "HARDWARE DETECTADO (DXGI REAL)",
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = AccentCyan,
                Location = new Point(14, 8),
                AutoSize = true
            });
            string hybridTag = _hw.IsHybridMultiGpu ? " [2 GPUs: dGPU forcada]" : "";
            _lblHardware = new Label
            {
                Text = string.Format("{0} ({1:0.0} GB VRAM, {2}){3}  •  RAM: {4:0.0} GB  •  CPU: {5}T",
                    _hw.GpuName, _hw.VramGb, _hw.GpuArch, hybridTag, _hw.RamGb, _hw.CpuThreads),
                Font = new Font("Segoe UI", 9.2f, FontStyle.Bold),
                ForeColor = TextPrimary,
                Location = new Point(14, 27),
                Size = new Size(575, 21)
            };
            _lblAutoSummary = new Label
            {
                Text = "Recomendado: " + _hw.RecommendSummary(),
                Font = new Font("Segoe UI", 8.2f),
                ForeColor = AccentGreen,
                Location = new Point(14, 50),
                Size = new Size(575, 19)
            };
            _lblTdrStatus = new Label
            {
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                Location = new Point(595, 10),
                Size = new Size(155, 18),
                TextAlign = ContentAlignment.MiddleRight
            };
            UpdateTdrLabel();

            _btnAutoConfig = CreateFlatButton("Auto-Configurar PC", 602, 34, 148, 32, Color.FromArgb(38, 66, 92), AccentCyan);
            _btnAutoConfig.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _btnAutoConfig.Click += (s, e) => ApplyAutoConfig(true);

            cardHw.Controls.Add(_lblHardware);
            cardHw.Controls.Add(_lblAutoSummary);
            cardHw.Controls.Add(_lblTdrStatus);
            cardHw.Controls.Add(_btnAutoConfig);
            Controls.Add(cardHw);
            y += 88;

            // Card 2: Pasta do Jogo
            var cardGame = CreateCard(20, y, 764, 86);
            cardGame.Controls.Add(new Label
            {
                Text = "1. PASTA / EXECUTAVEL DO TITULO (.exe)",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = AccentPink,
                Location = new Point(14, 9),
                AutoSize = true
            });
            _txtGameDir = new TextBox
            {
                Location = new Point(14, 31),
                Size = new Size(582, 25),
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.2f)
            };
            _txtGameDir.TextChanged += (s, e) => UpdateGameDirStatus();

            _btnBrowse = CreateFlatButton("Selecionar...", 606, 29, 144, 28, Color.FromArgb(48, 58, 86), Color.White);
            _btnBrowse.Click += OnBrowseGameClick;

            _lblGameStatus = new Label
            {
                Location = new Point(14, 61),
                Size = new Size(736, 18),
                Font = new Font("Segoe UI", 8.3f, FontStyle.Bold)
            };
            cardGame.Controls.Add(_txtGameDir);
            cardGame.Controls.Add(_btnBrowse);
            cardGame.Controls.Add(_lblGameStatus);
            Controls.Add(cardGame);
            y += 96;

            // Card 3: Seletor de Emulador / Runtime (AMD / NVIDIA / CNF / Darner / VIctory)
            var cardRt = CreateCard(20, y, 764, 78);
            cardRt.Controls.Add(new Label
            {
                Text = "2. EMULADOR DE XBOX / RUNTIME (ADAPTAVEL POR HARDWARE)",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = AccentCyan,
                Location = new Point(14, 8),
                AutoSize = true
            });
            _cmbRuntime = CreateDarkCombo(14, 30, 340);
            _cmbRuntime.Items.AddRange(new object[]
            {
                "Auto (Escolhe AMD ou NVIDIA pela sua placa)",
                "Larp v1.1.6 — AMD Radeon (Embutido)",
                "Larp v1.1.6 — NVIDIA + DLSS (Embutido)",
                "Outro Emulador (CNF / Darner / VIctory)..."
            });
            _cmbRuntime.SelectedIndexChanged += (s, e) => UpdateRuntimeUi();

            _txtCustomRuntime = new TextBox
            {
                Location = new Point(364, 31),
                Size = new Size(272, 24),
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 8.5f),
                Enabled = false
            };
            _btnBrowseRuntime = CreateFlatButton("Escolher .exe", 644, 29, 106, 26, Color.FromArgb(48, 58, 86), Color.White);
            _btnBrowseRuntime.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
            _btnBrowseRuntime.Enabled = false;
            _btnBrowseRuntime.Click += OnBrowseRuntimeClick;

            var lblRtHint = new Label
            {
                Text = "Dica: Em \"Outro Emulador\", o Menyoo DX12 (dxgi.dll) e copiado automaticamente ao lado do CNF / Darner / VIctory escolhido.",
                Font = new Font("Segoe UI", 7.8f),
                ForeColor = TextMuted,
                Location = new Point(14, 57),
                Size = new Size(736, 16)
            };
            cardRt.Controls.Add(_cmbRuntime);
            cardRt.Controls.Add(_txtCustomRuntime);
            cardRt.Controls.Add(_btnBrowseRuntime);
            cardRt.Controls.Add(lblRtHint);
            Controls.Add(cardRt);
            y += 88;

            // Card 4 (Left): Graficos e Otimizacoes
            var cardGfx = CreateCard(20, y, 404, 212);
            cardGfx.Controls.Add(new Label
            {
                Text = "3. GRAFICOS & OTIMIZACOES",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = AccentCyan,
                Location = new Point(14, 10),
                AutoSize = true
            });

            cardGfx.Controls.Add(CreateFieldLabel("Perfil do Console:", 14, 34));
            _cmbConsole = CreateDarkCombo(14, 53, 374);
            _cmbConsole.Items.AddRange(new object[]
            {
                "Xbox Series S (1080p — Recomendado <=16 GB RAM / <=10 GB VRAM)",
                "Xbox Series X (4K — Recomendado >=24 GB RAM e >=12 GB VRAM)"
            });
            cardGfx.Controls.Add(_cmbConsole);

            cardGfx.Controls.Add(CreateFieldLabel("Modo de Tela:", 14, 84));
            _cmbDisplay = CreateDarkCombo(14, 103, 180);
            _cmbDisplay.Items.AddRange(new object[] { "Janela (Padrao)", "Tela Cheia (Borderless)" });
            cardGfx.Controls.Add(_cmbDisplay);

            cardGfx.Controls.Add(CreateFieldLabel("Threads Shaders:", 208, 84));
            _cmbThreads = CreateDarkCombo(208, 103, 180);
            _cmbThreads.Items.AddRange(new object[] { "2 (Estavel)", "4 (Rapido)", "6 (Maximo)" });
            cardGfx.Controls.Add(_cmbThreads);

            _chkAmdWave32 = new CheckBox
            {
                Text = "AMD Wave32 (Fix rosto/sombras pretas RX 6000/7000)",
                Location = new Point(14, 136),
                Size = new Size(376, 21),
                ForeColor = TextPrimary,
                Font = new Font("Segoe UI", 8.3f)
            };
            _chkAmdFsr316 = new CheckBox
            {
                Text = "AMD Forcar FSR 3.1.6 (Evita tela preta FSR 4 na RDNA 3)",
                Location = new Point(14, 160),
                Size = new Size(376, 21),
                ForeColor = TextPrimary,
                Font = new Font("Segoe UI", 8.3f)
            };
            _chkAmdExposure = new CheckBox
            {
                Text = "AMD FSR Auto-Exposure OFF (Opcional — teste RDNA 4)",
                Location = new Point(14, 184),
                Size = new Size(376, 21),
                ForeColor = TextPrimary,
                Font = new Font("Segoe UI", 8.3f)
            };
            cardGfx.Controls.Add(_chkAmdWave32);
            cardGfx.Controls.Add(_chkAmdFsr316);
            cardGfx.Controls.Add(_chkAmdExposure);
            Controls.Add(cardGfx);

            // Card 4 (Right): Mod Menu Menyoo DX12
            var cardMod = CreateCard(436, y, 348, 212);
            cardMod.Controls.Add(new Label
            {
                Text = "4. MOD MENU (MENYOO DX12 v3.1.0)",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = AccentPink,
                Location = new Point(14, 10),
                AutoSize = true
            });

            _chkMenyoo = new CheckBox
            {
                Text = "Ativar Mod Menu Menyoo DX12 (923 RVAs)",
                Location = new Point(14, 35),
                Size = new Size(320, 22),
                ForeColor = TextPrimary,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Checked = true
            };
            _chkMenyoo.CheckedChanged += (s, e) =>
            {
                _cmbHotkey.Enabled = _chkMenyoo.Checked;
                _cmbLanguage.Enabled = _chkMenyoo.Checked;
                UpdateShortcutText();
            };
            cardMod.Controls.Add(_chkMenyoo);

            cardMod.Controls.Add(CreateFieldLabel("Tecla para Abrir o Mod Menu:", 14, 67));
            _cmbHotkey = CreateDarkCombo(14, 86, 318);
            foreach (var item in HotkeyItems) _cmbHotkey.Items.Add(item.Item1);
            _cmbHotkey.SelectedIndexChanged += (s, e) => UpdateShortcutText();
            cardMod.Controls.Add(_cmbHotkey);

            cardMod.Controls.Add(CreateFieldLabel("Idioma do Mod Menu:", 14, 121));
            _cmbLanguage = CreateDarkCombo(14, 140, 318);
            foreach (var item in LanguageItems) _cmbLanguage.Items.Add(item.Item1);
            cardMod.Controls.Add(_cmbLanguage);

            cardMod.Controls.Add(new Label
            {
                Text = "Controle: RB + Seta Esq (Xbox)  |  R1 + Seta Esq (PS)",
                Font = new Font("Segoe UI", 8f),
                ForeColor = TextMuted,
                Location = new Point(14, 178),
                Size = new Size(320, 18)
            });
            Controls.Add(cardMod);
            y += 222;

            // Card 5: Atalhos + Log
            var cardLog = CreateCard(20, y, 764, 104);
            _lblShortcuts = new Label
            {
                Location = new Point(14, 7),
                Size = new Size(736, 18),
                Font = new Font("Segoe UI", 8.3f, FontStyle.Bold),
                ForeColor = AccentCyan
            };
            _txtLog = new TextBox
            {
                Location = new Point(14, 29),
                Size = new Size(736, 66),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(12, 14, 20),
                ForeColor = Color.FromArgb(195, 208, 228),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8.2f)
            };
            cardLog.Controls.Add(_lblShortcuts);
            cardLog.Controls.Add(_txtLog);
            Controls.Add(cardLog);
            y += 114;

            // Footer Bar
            _btnTdr = CreateFlatButton("TDR 15s", 20, y + 6, 76, 36, Color.FromArgb(44, 52, 74), TextPrimary);
            _btnTdr.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _btnTdr.Click += OnFixTdrClick;

            int nextX = 102;
            _btnNvProfile = CreateFlatButton(
                string.Format("Heap NV ({0}M)", _hw.RecommendNvidiaHeapMb()),
                nextX, y + 6, 108, 36, Color.FromArgb(30, 74, 48), Color.FromArgb(145, 255, 175));
            _btnNvProfile.Font = new Font("Segoe UI", 8.1f, FontStyle.Bold);
            _btnNvProfile.Visible = _hw.IsNvidia;
            _btnNvProfile.Click += OnApplyNvidiaProfileClick;
            if (_hw.IsNvidia) nextX += 114;

            _btnImportSave = CreateFlatButton("Importar Save", nextX, y + 6, 106, 36, Color.FromArgb(40, 56, 86), AccentCyan);
            _btnImportSave.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _btnImportSave.Click += OnImportSaveClick;
            nextX += 112;

            _btnLogs = CreateFlatButton("Logs", nextX, y + 6, 58, 36, Color.FromArgb(44, 52, 74), TextPrimary);
            _btnLogs.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _btnLogs.Click += OnOpenLogsClick;
            nextX += 64;

            _btnClearCache = CreateFlatButton("Limpar Cache", nextX, y + 6, 98, 36, Color.FromArgb(66, 40, 52), Color.FromArgb(255, 190, 205));
            _btnClearCache.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _btnClearCache.Click += OnClearCacheClick;

            _btnPlay = CreateFlatButton("▶   INICIAR", 522, y, 262, 48, AccentPink, Color.White);
            _btnPlay.Font = new Font("Segoe UI", 12.5f, FontStyle.Bold);
            _btnPlay.Click += OnPlayClick;

            Controls.Add(_btnTdr);
            Controls.Add(_btnNvProfile);
            Controls.Add(_btnImportSave);
            Controls.Add(_btnLogs);
            Controls.Add(_btnClearCache);
            Controls.Add(_btnPlay);

            // Initial helpful log lines
            AppendLog("Hardware detectado via DXGI: " + _hw.GpuName + " (" + _hw.VramGb.ToString("0.0") + " GB VRAM) | RAM: " + _hw.RamGb.ToString("0.0") + " GB | Pagefile total: " + _hw.CommitLimitGb.ToString("0.0") + " GB.");
            if (_hw.CommitLimitGb > 0 && _hw.CommitLimitGb < 30.0)
            {
                AppendLog("[AVISO] Memoria virtual (RAM + Pagefile = " + _hw.CommitLimitGb.ToString("0.0") + " GB) abaixo de 32 GB. Se ocorrer erro 1455/OOM, aumente o Arquivo de Paginacao do Windows.");
            }
            if (_hw.IsNvidia)
            {
                AppendLog("[DICA NVIDIA] Em placas RTX, clique uma vez em \"Heap NVIDIA\" como Admin para evitar crash -2005270523 apos o loading.");
            }
        }

        private void ApplyAutoConfig(bool announce)
        {
            _cmbRuntime.SelectedIndex = 0; // Auto (AMD or NVIDIA)
            _cmbConsole.SelectedIndex = _hw.RecommendSeriesX() ? 1 : 0;
            _cmbDisplay.SelectedIndex = 0;
            int pt = _hw.RecommendPreloadThreads();
            _cmbThreads.SelectedIndex = pt >= 6 ? 2 : (pt >= 4 ? 1 : 0);

            if (_hw.IsAmd)
            {
                _chkAmdWave32.Checked = !_hw.IsAmdRdna4;
                _chkAmdFsr316.Checked = !_hw.IsAmdRdna4;
                _chkAmdExposure.Checked = false;
            }
            else
            {
                _chkAmdWave32.Checked = false;
                _chkAmdFsr316.Checked = false;
                _chkAmdExposure.Checked = false;
            }

            _chkMenyoo.Checked = true;
            _cmbHotkey.SelectedIndex = 0; // F8
            _cmbLanguage.SelectedIndex = 0; // pt-BR

            if (announce)
            {
                AppendLog("[Auto-Config] Aplicado perfil ideal: " + _hw.RecommendSummary());
            }
        }

        private void UpdateRuntimeUi()
        {
            bool custom = _cmbRuntime.SelectedIndex == 3;
            _txtCustomRuntime.Enabled = custom;
            _btnBrowseRuntime.Enabled = custom;
        }

        private string ResolveRuntimeExe(out bool isVictoryStyle, out bool isAmdBuild)
        {
            isVictoryStyle = false;
            isAmdBuild = false;

            if (_cmbRuntime.SelectedIndex == 3)
            {
                string custom = (_txtCustomRuntime.Text ?? "").Trim().Trim('"');
                string fn = Path.GetFileName(custom).ToLowerInvariant();
                isVictoryStyle = fn.Contains("victory");
                isAmdBuild = fn.Contains("amd");
                return custom;
            }

            bool pickAmd = (_cmbRuntime.SelectedIndex == 1) || (_cmbRuntime.SelectedIndex == 0 && _hw.IsAmd);
            if (pickAmd)
            {
                isAmdBuild = true;
                if (File.Exists(_larpAmdExe)) return _larpAmdExe;
                if (File.Exists(_larpFallbackExe)) return _larpFallbackExe;
                return _larpNvidiaExe;
            }
            else
            {
                if (File.Exists(_larpNvidiaExe)) return _larpNvidiaExe;
                if (File.Exists(_larpFallbackExe)) return _larpFallbackExe;
                return _larpAmdExe;
            }
        }

        private void EnsureHighPerformanceGpuPreference(string exePath)
        {
            if (!_hw.IsHybridMultiGpu || string.IsNullOrEmpty(exePath)) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                {
                    if (key != null)
                    {
                        key.SetValue(exePath, "GpuPreference=2;", RegistryValueKind.String);
                    }
                }
            }
            catch { }
        }

        private void SyncMenyooToExternalRuntimeDir(string runtimeDir)
        {
            if (string.Equals(runtimeDir.TrimEnd('\\'), _binDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;

            string srcDll = Path.Combine(_binDir, "dxgi.dll");
            string dstDll = Path.Combine(runtimeDir, "dxgi.dll");
            string dstBak = Path.Combine(runtimeDir, "dxgi.dll.bak");
            if (File.Exists(srcDll))
            {
                if (File.Exists(dstDll) && !File.Exists(dstBak))
                {
                    // Check size to avoid backing up Menyoo's own dxgi.dll over itself
                    if (new FileInfo(dstDll).Length != new FileInfo(srcDll).Length)
                    {
                        File.Copy(dstDll, dstBak, true);
                    }
                }
                File.Copy(srcDll, dstDll, true);
            }

            string srcStuff = Path.Combine(_binDir, "menyooStuff");
            string dstStuff = Path.Combine(runtimeDir, "menyooStuff");
            if (Directory.Exists(srcStuff))
            {
                CopyDirectoryRecursive(srcStuff, dstStuff);
            }
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(destDir, name), true);
            }
            foreach (string sub in Directory.GetDirectories(sourceDir))
            {
                CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)));
            }
        }

        private Panel CreateCard(int x, int y, int w, int h)
        {
            var p = new Panel { Location = new Point(x, y), Size = new Size(w, h), BackColor = BgCard };
            p.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderCard, 1))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            return p;
        }

        private Label CreateFieldLabel(string text, int x, int y)
        {
            return new Label { Text = text, Location = new Point(x, y), AutoSize = true, ForeColor = TextMuted, Font = new Font("Segoe UI", 8.2f) };
        }

        private ComboBox CreateDarkCombo(int x, int y, int w)
        {
            return new ComboBox
            {
                Location = new Point(x, y),
                Size = new Size(w, 25),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                FlatStyle = FlatStyle.Flat
            };
        }

        private Button CreateFlatButton(string text, int x, int y, int w, int h, Color bg, Color fg)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                BackColor = bg,
                ForeColor = fg,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void UpdateTdrLabel()
        {
            if (_hw.TdrDelay >= 10)
            {
                _lblTdrStatus.Text = string.Format("✔ TDR GPU: {0}s", _hw.TdrDelay);
                _lblTdrStatus.ForeColor = AccentGreen;
            }
            else
            {
                _lblTdrStatus.Text = "⚠ TDR GPU: 2s";
                _lblTdrStatus.ForeColor = StatusAmber;
            }
        }

        private void UpdateShortcutText()
        {
            string keyName = _chkMenyoo.Checked && _cmbHotkey.SelectedIndex >= 0
                ? HotkeyItems[_cmbHotkey.SelectedIndex].Item1.Split(' ')[0]
                : "OFF";
            _lblShortcuts.Text = string.Format(
                "ATALHOS NO JOGO:   {0} / RB+Esq = Menyoo   |   F10 = Menu Larp (FSR/DLSS/FrameGen)   |   F7 = 1a Pessoa   |   Alt+Enter = Tela Cheia",
                keyName);
        }

        private static string ResolveTitleExe(string inputPath, out string titleDir)
        {
            titleDir = "";
            string clean = (inputPath ?? "").Trim().Trim('"').TrimEnd('\\');
            if (string.IsNullOrEmpty(clean)) return "";

            if (File.Exists(clean) && clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                titleDir = Path.GetDirectoryName(clean) ?? "";
                return clean;
            }

            if (Directory.Exists(clean))
            {
                titleDir = clean;
                try
                {
                    string[] exes = Directory.GetFiles(clean, "*.exe", SearchOption.TopDirectoryOnly);
                    string best = null;
                    long bestSize = -1;
                    foreach (string exe in exes)
                    {
                        string fn = Path.GetFileName(exe).ToLowerInvariant();
                        if (fn.StartsWith("larp") || fn.StartsWith("unins") || fn.StartsWith("crash") ||
                            fn.StartsWith("setup") || fn.StartsWith("launcher") || fn.StartsWith("menyoo") ||
                            fn.StartsWith("vc_redist") || fn.StartsWith("dxsetup"))
                            continue;
                        if (fn.EndsWith("_master.exe")) return exe;
                        long len = 0;
                        try { len = new FileInfo(exe).Length; } catch { }
                        if (len > bestSize) { bestSize = len; best = exe; }
                    }
                    if (!string.IsNullOrEmpty(best)) return best;
                }
                catch { }
            }
            return "";
        }

        private void UpdateGameDirStatus()
        {
            string dir;
            string exe = ResolveTitleExe(_txtGameDir.Text, out dir);
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                _lblGameStatus.Text = "✔ Executavel validado (" + Path.GetFileName(exe) + ")";
                _lblGameStatus.ForeColor = AccentGreen;
            }
            else
            {
                _lblGameStatus.Text = "⚠ Clique em \"Selecionar...\" e escolha o executavel principal (.exe) do titulo";
                _lblGameStatus.ForeColor = StatusAmber;
            }
        }

        private void LoadSettings()
        {
            if (File.Exists(_gameDirFile))
            {
                try
                {
                    string saved = File.ReadAllText(_gameDirFile).Trim().Trim('"');
                    if (!string.IsNullOrEmpty(saved)) _txtGameDir.Text = saved;
                }
                catch { }
            }

            if (!File.Exists(_launcherIniPath)) return;
            try
            {
                foreach (string rawLine in File.ReadAllLines(_launcherIniPath))
                {
                    int eq = rawLine.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = rawLine.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = rawLine.Substring(eq + 1).Trim();
                    if (k == "runtime")
                    {
                        int idx;
                        if (int.TryParse(v, out idx) && idx >= 0 && idx < _cmbRuntime.Items.Count) _cmbRuntime.SelectedIndex = idx;
                    }
                    else if (k == "title_exe" && !string.IsNullOrEmpty(v)) _txtGameDir.Text = v;
                    else if (k == "custom_runtime") _txtCustomRuntime.Text = v;
                    else if (k == "console") _cmbConsole.SelectedIndex = (v == "series-x") ? 1 : 0;
                    else if (k == "display") _cmbDisplay.SelectedIndex = (v == "borderless") ? 1 : 0;
                    else if (k == "threads") _cmbThreads.SelectedIndex = (v == "4") ? 1 : ((v == "6") ? 2 : 0);
                    else if (k == "amd_wave32") _chkAmdWave32.Checked = (v == "1");
                    else if (k == "amd_fsr316") _chkAmdFsr316.Checked = (v == "1");
                    else if (k == "amd_exposure") _chkAmdExposure.Checked = (v == "1");
                    else if (k == "menyoo") _chkMenyoo.Checked = (v != "0");
                    else if (k == "hotkey")
                    {
                        for (int i = 0; i < HotkeyItems.Length; i++)
                            if (HotkeyItems[i].Item2 == v) _cmbHotkey.SelectedIndex = i;
                    }
                    else if (k == "language")
                    {
                        for (int i = 0; i < LanguageItems.Length; i++)
                            if (LanguageItems[i].Item2.Equals(v, StringComparison.OrdinalIgnoreCase)) _cmbLanguage.SelectedIndex = i;
                    }
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            string dir;
            string resolvedExe = ResolveTitleExe(_txtGameDir.Text, out dir);
            if (!string.IsNullOrEmpty(dir))
            {
                try { File.WriteAllText(_gameDirFile, dir + Environment.NewLine, Encoding.UTF8); } catch { }
            }

            string threads = _cmbThreads.SelectedIndex == 1 ? "4" : (_cmbThreads.SelectedIndex == 2 ? "6" : "2");
            string hotkeyVk = _cmbHotkey.SelectedIndex >= 0 ? HotkeyItems[_cmbHotkey.SelectedIndex].Item2 : "119";
            string langCode = _cmbLanguage.SelectedIndex >= 0 ? LanguageItems[_cmbLanguage.SelectedIndex].Item2 : "pt-BR";

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(resolvedExe)) sb.AppendLine("title_exe=" + resolvedExe);
            sb.AppendLine("runtime=" + _cmbRuntime.SelectedIndex);
            sb.AppendLine("custom_runtime=" + (_txtCustomRuntime.Text ?? "").Trim());
            sb.AppendLine("console=" + (_cmbConsole.SelectedIndex == 1 ? "series-x" : "series-s"));
            sb.AppendLine("display=" + (_cmbDisplay.SelectedIndex == 1 ? "borderless" : "windowed"));
            sb.AppendLine("threads=" + threads);
            sb.AppendLine("amd_wave32=" + (_chkAmdWave32.Checked ? "1" : "0"));
            sb.AppendLine("amd_fsr316=" + (_chkAmdFsr316.Checked ? "1" : "0"));
            sb.AppendLine("amd_exposure=" + (_chkAmdExposure.Checked ? "1" : "0"));
            sb.AppendLine("menyoo=" + (_chkMenyoo.Checked ? "1" : "0"));
            sb.AppendLine("hotkey=" + hotkeyVk);
            sb.AppendLine("language=" + langCode);
            try { File.WriteAllText(_launcherIniPath, sb.ToString(), Encoding.UTF8); } catch { }

            if (File.Exists(_menyooConfigPath))
            {
                try
                {
                    string ini = File.ReadAllText(_menyooConfigPath, Encoding.UTF8);
                    ini = Regex.Replace(ini, @"(?m)^open_key\s*=.*$", "open_key = " + hotkeyVk);
                    if (Regex.IsMatch(ini, @"(?m)^language\s*="))
                        ini = Regex.Replace(ini, @"(?m)^language\s*=.*$", "language = " + langCode);
                    else
                        ini = ini.TrimEnd() + Environment.NewLine + Environment.NewLine + "[ui]" + Environment.NewLine + "language = " + langCode + Environment.NewLine;
                    File.WriteAllText(_menyooConfigPath, ini, Encoding.UTF8);
                }
                catch { }
            }
        }

        private void OnBrowseGameClick(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Selecione o executavel principal (.exe) na pasta do titulo";
                dlg.Filter = "Executaveis (*.exe)|*.exe";
                dlg.CheckFileExists = true;
                string curDir;
                ResolveTitleExe(_txtGameDir.Text, out curDir);
                if (Directory.Exists(curDir)) dlg.InitialDirectory = curDir;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _txtGameDir.Text = dlg.FileName;
                    SaveSettings();
                    UpdateGameDirStatus();
                }
            }
        }

        private void OnBrowseRuntimeClick(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Selecione o executavel do emulador (CNF larp.exe, darner.exe ou victory.exe)";
                dlg.Filter = "Emuladores (*.exe)|*.exe";
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _txtCustomRuntime.Text = dlg.FileName;
                    SaveSettings();
                }
            }
        }

        private void OnApplyNvidiaProfileClick(object sender, EventArgs e)
        {
            string nvBin = File.Exists(_larpNvidiaExe) ? _larpNvidiaExe : _larpFallbackExe;
            if (!File.Exists(nvBin))
            {
                MessageBox.Show("bin\\larp_nvidia.exe nao encontrado.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            int mb = _hw.RecommendNvidiaHeapMb();
            var res = MessageBox.Show(
                string.Format("Isso vai aumentar o Shader Heap do driver NVIDIA de 512 MB para {0} MB (via larp nv-profile --mb {0}).\n\n" +
                "Isso previne o erro -2005270523 logo apos a tela de carregamento em placas RTX.\n\nExecutar como Administrador agora?", mb),
                "Perfil NVIDIA Shader Heap",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (res != DialogResult.Yes) return;

            try
            {
                var psi = new ProcessStartInfo(nvBin, "nv-profile --mb " + mb)
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit();
                    if (p != null && p.ExitCode == 0)
                    {
                        MessageBox.Show("Perfil NVIDIA (" + mb + " MB) aplicado com sucesso!", "Sucesso", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        AppendLog("[NVIDIA] Shader Heap ajustado para " + mb + " MB com sucesso.");
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Nao foi possivel aplicar o perfil NVIDIA: " + ex.Message, "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnFixTdrClick(object sender, EventArgs e)
        {
            var res = MessageBox.Show(
                "Isso ajusta o Timeout de GPU do Windows (TdrDelay) de 2s para 15s (mantendo recuperacao segura TdrLevel=3).\n\nDeseja aplicar como Administrador?",
                "Corrigir Timeout GPU (15s)",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (res != DialogResult.Yes) return;

            try
            {
                string args = "/c reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v TdrLevel /t REG_DWORD /d 3 /f && " +
                              "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v TdrDelay /t REG_DWORD /d 15 /f && " +
                              "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v TdrDdiDelay /t REG_DWORD /d 15 /f";
                var psi = new ProcessStartInfo("cmd.exe", args)
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit();
                    if (p != null && p.ExitCode == 0)
                    {
                        _hw.RefreshTdr();
                        UpdateTdrLabel();
                        MessageBox.Show("TDR configurado para 15s! REINICIE O WINDOWS para entrar em vigor.", "Sucesso", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Nao foi possivel aplicar: " + ex.Message, "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnOpenLogsClick(object sender, EventArgs e)
        {
            string logsDir = Path.Combine(_rootDir, "logs");
            Directory.CreateDirectory(logsDir);
            Process.Start("explorer.exe", logsDir);
        }

        private static bool IsHexTitleId(string name)
        {
            return !string.IsNullOrEmpty(name) && Regex.IsMatch(name, "^[0-9A-Fa-f]{8}$");
        }

        private string DetectLocalTitleId()
        {
            string dataRoot = Path.Combine(_rootDir, "data");
            if (Directory.Exists(dataRoot))
            {
                try
                {
                    foreach (string sub in Directory.GetDirectories(dataRoot))
                    {
                        string name = Path.GetFileName(sub);
                        if (IsHexTitleId(name)) return name;
                    }
                }
                catch { }
            }
            return null;
        }

        private static string ExtractTitleIdFromPath(string dirPath)
        {
            try
            {
                DirectoryInfo cur = new DirectoryInfo(dirPath);
                for (int i = 0; i < 4 && cur != null; i++)
                {
                    if (IsHexTitleId(cur.Name)) return cur.Name;
                    cur = cur.Parent;
                }
            }
            catch { }
            return null;
        }

        private string ResolveSavesDir(string pickedPath, out string titleId)
        {
            titleId = null;
            if (string.IsNullOrWhiteSpace(pickedPath) || !Directory.Exists(pickedPath)) return null;
            string p = pickedPath.Trim().Trim('"').TrimEnd('\\');

            var candidates = new List<string>();
            // Look under <picked>\data\<TitleID>\saves and <picked>\state\<TitleID>\saves
            foreach (string subRootName in new[] { "data", "state" })
            {
                string subRoot = Path.Combine(p, subRootName);
                if (Directory.Exists(subRoot))
                {
                    try
                    {
                        foreach (string tidDir in Directory.GetDirectories(subRoot))
                        {
                            if (IsHexTitleId(Path.GetFileName(tidDir)))
                                candidates.Add(Path.Combine(tidDir, "saves"));
                        }
                    }
                    catch { }
                }
            }
            // Look under <picked>\<TitleID>\saves
            try
            {
                foreach (string tidDir in Directory.GetDirectories(p))
                {
                    if (IsHexTitleId(Path.GetFileName(tidDir)))
                        candidates.Add(Path.Combine(tidDir, "saves"));
                }
            }
            catch { }

            candidates.Add(Path.Combine(p, "saves"));
            candidates.Add(p);

            foreach (string c in candidates)
            {
                if (Directory.Exists(c))
                {
                    try
                    {
                        if (Directory.GetFiles(c, "*", SearchOption.AllDirectories).Length > 0)
                        {
                            titleId = ExtractTitleIdFromPath(c) ?? DetectLocalTitleId();
                            return c;
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        private static DateTime GetNewestSaveFileTimeUtc(string dir)
        {
            DateTime newest = DateTime.MinValue;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return newest;
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    DateTime t = File.GetLastWriteTimeUtc(f);
                    if (t > newest) newest = t;
                }
            }
            catch { }
            return newest;
        }

        private List<string> FindExistingSaveDirs()
        {
            var found = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string ownDataRoot = Path.Combine(_rootDir, "data").TrimEnd('\\');

            Action<string> scanTitleRoot = baseDataDir =>
            {
                if (string.IsNullOrEmpty(baseDataDir) || !Directory.Exists(baseDataDir)) return;
                try
                {
                    foreach (string tidDir in Directory.GetDirectories(baseDataDir))
                    {
                        if (!IsHexTitleId(Path.GetFileName(tidDir))) continue;
                        string savesPath = Path.Combine(tidDir, "saves");
                        if (!Directory.Exists(savesPath)) continue;
                        string norm = Path.GetFullPath(savesPath).TrimEnd('\\');
                        if (norm.StartsWith(ownDataRoot + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                        if (seen.Contains(norm)) continue;
                        if (Directory.GetFiles(norm, "*", SearchOption.AllDirectories).Length > 0)
                        {
                            seen.Add(norm);
                            found.Add(norm);
                        }
                    }
                }
                catch { }
            };

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localApp))
            {
                scanTitleRoot(Path.Combine(localApp, "victory", "data"));
                scanTitleRoot(Path.Combine(localApp, "larp", "data"));
                scanTitleRoot(Path.Combine(localApp, "darner", "data"));
                scanTitleRoot(Path.Combine(localApp, "DexNom Runtime", "state"));
            }

            try
            {
                DirectoryInfo parent = Directory.GetParent(_rootDir);
                if (parent != null && parent.Exists)
                {
                    foreach (DirectoryInfo sib in parent.GetDirectories())
                    {
                        scanTitleRoot(Path.Combine(sib.FullName, "data"));
                    }
                }
            }
            catch { }

            // Sort by newest actual save file first
            found.Sort((a, b) => GetNewestSaveFileTimeUtc(b).CompareTo(GetNewestSaveFileTimeUtc(a)));
            return found;
        }

        private void OnImportSaveClick(object sender, EventArgs e)
        {
            if (_gameProcess != null && !_gameProcess.HasExited)
            {
                MessageBox.Show("Feche o jogo antes de importar um save.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string sourceSaves = null;
            string titleId = DetectLocalTitleId();
            bool confirmedOlder = false;
            var autoFound = FindExistingSaveDirs();
            if (autoFound.Count > 0)
            {
                string best = autoFound[0];
                string bestTid = ExtractTitleIdFromPath(best) ?? titleId;
                string previewDest = !string.IsNullOrEmpty(bestTid)
                    ? Path.Combine(_rootDir, "data", bestTid, "saves")
                    : "";
                DateTime curNewestUtc = GetNewestSaveFileTimeUtc(previewDest);
                bool hasCurrent = curNewestUtc > DateTime.MinValue;

                int count = 0;
                try { count = Directory.GetFiles(best, "*", SearchOption.AllDirectories).Length; } catch { }
                DateTime bestNewestUtc = GetNewestSaveFileTimeUtc(best);
                string dateLine = bestNewestUtc > DateTime.MinValue
                    ? bestNewestUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm")
                    : "desconhecida";

                string extraWarn = "";
                if (hasCurrent)
                {
                    string curDate = curNewestUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
                    extraWarn = string.Format("\nSave atual neste launcher: {0}", curDate);
                    if (curNewestUtc > bestNewestUtc)
                    {
                        extraWarn += "\n\nATENCAO: o save atual deste launcher e MAIS RECENTE que o save detectado! (Se continuar, o atual sera salvo em saves_backup_...)";
                    }
                }

                var ans = MessageBox.Show(
                    string.Format("Save existente detectado automaticamente!\n\nOrigem: {0}\nData do save: {1}  ({2} arquivos){3}\n\n" +
                    "Clique em SIM para importar este save agora.\n" +
                    "Clique em NAO para escolher outra pasta manualmente.\n" +
                    "Clique em CANCELAR para sair.", best, dateLine, count, extraWarn),
                    "Importar Save Existente",
                    MessageBoxButtons.YesNoCancel,
                    (hasCurrent && curNewestUtc > bestNewestUtc) ? MessageBoxIcon.Warning : MessageBoxIcon.Question);
                if (ans == DialogResult.Cancel) return;
                if (ans == DialogResult.Yes)
                {
                    sourceSaves = best;
                    titleId = bestTid;
                    confirmedOlder = true;
                }
            }

            if (string.IsNullOrEmpty(sourceSaves))
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Selecione a pasta do seu Larp / VIctory / Darner antigo (ou a pasta saves / saves_backup_...)";
                    dlg.ShowNewFolderButton = false;
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    string pickedTid;
                    sourceSaves = ResolveSavesDir(dlg.SelectedPath, out pickedTid);
                    if (!string.IsNullOrEmpty(pickedTid)) titleId = pickedTid;
                    if (string.IsNullOrEmpty(sourceSaves))
                    {
                        MessageBox.Show(
                            "Nenhum arquivo de save encontrado na pasta selecionada.\n\n" +
                            "Selecione a pasta raiz de outro Larp/VIctory ou diretamente a pasta \"saves\".",
                            "Save Nao Encontrado",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }
                }
            }

            if (string.IsNullOrEmpty(titleId))
            {
                MessageBox.Show(
                    "Nao foi possivel identificar a pasta de ID do titulo para este save.\n\n" +
                    "Inicie o jogo uma vez para criar a estrutura em data\\ ou selecione a pasta raiz do outro emulador (contendo data\\<ID>\\saves).",
                    "ID do Titulo Nao Identificado",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            string destSaves = Path.Combine(_rootDir, "data", titleId, "saves");
            if (string.Equals(Path.GetFullPath(sourceSaves).TrimEnd('\\'), Path.GetFullPath(destSaves).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("A pasta escolhida ja e a pasta de saves atual deste launcher.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            DateTime destNewestUtc = GetNewestSaveFileTimeUtc(destSaves);
            bool hasCurrentSave = destNewestUtc > DateTime.MinValue;
            if (!confirmedOlder && hasCurrentSave)
            {
                DateTime srcNewestUtc = GetNewestSaveFileTimeUtc(sourceSaves);
                if (destNewestUtc > srcNewestUtc)
                {
                    var warnAns = MessageBox.Show(
                        string.Format("ATENCAO: o save atual deste launcher ({0}) e MAIS RECENTE que o save escolhido ({1}).\n\n" +
                        "Se continuar, seu save atual sera guardado em backup (saves_backup_...) antes da substituicao.\n\nDeseja continuar mesmo assim?",
                        destNewestUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                        srcNewestUtc > DateTime.MinValue ? srcNewestUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") : "desconhecida"),
                        "Confirmar Substituicao de Save Mais Recente",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (warnAns != DialogResult.Yes) return;
                }
            }

            try
            {
                if (Directory.Exists(destSaves) && Directory.GetFiles(destSaves, "*", SearchOption.AllDirectories).Length > 0)
                {
                    string backupDir = Path.Combine(_rootDir, "data", titleId, string.Format("saves_backup_{0:yyyyMMdd-HHmmss}", DateTime.Now));
                    Directory.Move(destSaves, backupDir);
                    AppendLog("[Save] Backup do save atual salvo em: " + backupDir);
                }

                CopyDirectoryRecursive(sourceSaves, destSaves);
                int copied = Directory.GetFiles(destSaves, "*", SearchOption.AllDirectories).Length;
                AppendLog(string.Format("[Save] Importados {0} arquivo(s) de save com sucesso! ({1})", copied, sourceSaves));
                MessageBox.Show(
                    string.Format("Save importado com sucesso! ({0} arquivos)\n\nNa proxima vez que clicar em INICIAR, seu progresso sera carregado automaticamente.", copied),
                    "Save Importado",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Erro ao importar save: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnClearCacheClick(object sender, EventArgs e)
        {
            string cacheDir = Path.Combine(_rootDir, "cache");
            if (!Directory.Exists(cacheDir))
            {
                MessageBox.Show("A pasta cache\\ ja esta vazia.", "Limpar Cache", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show("Apagar apenas os shaders em cache? Seus SAVES em data\\ NAO serao tocados.",
                "Limpar Cache", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                Directory.Delete(cacheDir, true);
                AppendLog("[Launcher] Cache limpo (saves preservados).");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Feche o jogo antes de limpar o cache.\n" + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnPlayClick(object sender, EventArgs e)
        {
            if (_gameProcess != null && !_gameProcess.HasExited) return;

            string gameDir;
            string gameExe = ResolveTitleExe(_txtGameDir.Text, out gameDir);
            if (string.IsNullOrEmpty(gameExe) || !File.Exists(gameExe))
            {
                MessageBox.Show("Selecione primeiro o executavel principal (.exe) na pasta do titulo!", "Executavel nao encontrado", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                OnBrowseGameClick(sender, e);
                return;
            }

            bool isVictoryStyle, isAmdBuild;
            string runtimeExe = ResolveRuntimeExe(out isVictoryStyle, out isAmdBuild);
            if (string.IsNullOrEmpty(runtimeExe) || !File.Exists(runtimeExe))
            {
                MessageBox.Show("Executavel do emulador nao encontrado:\n" + runtimeExe, "Emulador nao encontrado", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SaveSettings();
            EnsureHighPerformanceGpuPreference(runtimeExe);

            string runtimeDir = Path.GetDirectoryName(runtimeExe) ?? _binDir;
            if (_cmbRuntime.SelectedIndex == 3 && _chkMenyoo.Checked)
            {
                try
                {
                    SyncMenyooToExternalRuntimeDir(runtimeDir);
                    AppendLog("[Menyoo] dxgi.dll + menyooStuff sincronizados em: " + runtimeDir);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Aviso ao copiar Menyoo para o emulador externo: " + ex.Message, "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }

            string logsDir = Path.Combine(_rootDir, "logs");
            Directory.CreateDirectory(logsDir);
            string mode = _cmbConsole.SelectedIndex == 1 ? "series-x" : "series-s";
            _currentLogPath = Path.Combine(logsDir, string.Format("play-{0}-{1:yyyyMMdd-HHmmss}.log", mode, DateTime.Now));

            _txtLog.Clear();
            AppendLog(string.Format("Iniciando: {0} ({1}) | Menyoo={2}", Path.GetFileName(runtimeExe), mode, _chkMenyoo.Checked ? "ON" : "OFF"));
            AppendLog("Log completo: " + _currentLogPath);

            try
            {
                _logWriter = new StreamWriter(_currentLogPath, false, Encoding.UTF8) { AutoFlush = true };

                string cliArgs = isVictoryStyle
                    ? string.Format("run \"{0}\" --execute", gameExe)
                    : string.Format("run \"{0}\" --console {1} --execute", gameExe, mode);

                var psi = new ProcessStartInfo
                {
                    FileName = runtimeExe,
                    Arguments = cliArgs,
                    WorkingDirectory = runtimeDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                psi.EnvironmentVariables["LARP_GAME_DIR"] = gameDir;
                psi.EnvironmentVariables["LARP_CACHE_DIR"] = Path.Combine(_rootDir, "cache");
                psi.EnvironmentVariables["LARP_DATA_DIR"] = Path.Combine(_rootDir, "data");
                psi.EnvironmentVariables["LARP_FSR_PATH"] = Path.Combine(_binDir, "fsr");
                if (Directory.Exists(Path.Combine(_binDir, "dlss")))
                    psi.EnvironmentVariables["LARP_DLSS_PATH"] = Path.Combine(_binDir, "dlss");

                // Pick matching shader-replace folder for AMD vs NVIDIA v1.1.6 builds
                string srAmd = Path.Combine(_binDir, "shader-replace-amd");
                string srNv = Path.Combine(_binDir, "shader-replace-nvidia");
                string srDefault = Path.Combine(_binDir, "shader-replace");
                if (isAmdBuild && Directory.Exists(srAmd)) psi.EnvironmentVariables["LARP_SHADER_REPLACE"] = srAmd;
                else if (!isAmdBuild && Directory.Exists(srNv)) psi.EnvironmentVariables["LARP_SHADER_REPLACE"] = srNv;
                else if (Directory.Exists(srDefault)) psi.EnvironmentVariables["LARP_SHADER_REPLACE"] = srDefault;

                psi.EnvironmentVariables["LARP_PRELOAD_THREADS"] = _cmbThreads.SelectedIndex == 1 ? "4" : (_cmbThreads.SelectedIndex == 2 ? "6" : "2");
                psi.EnvironmentVariables["LARP_DSTORAGE_WORKERS"] = _hw.RecommendDStorageWorkers().ToString();
                psi.EnvironmentVariables["LARP_DSTORAGE_STAGING_MB"] = "64";
                psi.EnvironmentVariables["LARP_PIPELINE_WAIT_MS"] = "0";
                psi.EnvironmentVariables["LARP_D3D12_DRED"] = "1";
                psi.EnvironmentVariables["LARP_LANGUAGE"] = "pt-BR";
                psi.EnvironmentVariables["LARP_CONTROLS"] = "auto";
                psi.EnvironmentVariables["LARP_PROMPTS"] = "auto";
                psi.EnvironmentVariables["LARP_DARK_TITLE"] = "auto";

                if (_cmbDisplay.SelectedIndex == 1) psi.EnvironmentVariables["LARP_DISPLAY_MODE"] = "borderless";
                if (_chkAmdWave32.Checked) psi.EnvironmentVariables["LARP_HOST_MAX_WAVE"] = "32";
                if (_chkAmdFsr316.Checked) psi.EnvironmentVariables["LARP_FSR_VERSION"] = "3.1.6";
                if (_chkAmdExposure.Checked)
                {
                    psi.EnvironmentVariables["LARP_FSR_AUTO_EXPOSURE"] = "0";
                    psi.EnvironmentVariables["LARP_FSR_PRE_EXPOSURE"] = "0.25";
                }

                psi.EnvironmentVariables["MENYOO_DX12"] = _chkMenyoo.Checked ? "1" : "0";
                psi.EnvironmentVariables["MENYOO_DX12_LIVE_HOOKS"] = _chkMenyoo.Checked ? "1" : "0";
                psi.EnvironmentVariables["MENYOO_DX12_DIR"] = Path.Combine(runtimeDir, "menyooStuff");

                _gameProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _gameProcess.OutputDataReceived += (s, ev) => HandleLogLine(ev.Data);
                _gameProcess.ErrorDataReceived += (s, ev) => HandleLogLine(ev.Data);
                _gameProcess.Exited += OnGameExited;

                _gameProcess.Start();
                _gameProcess.BeginOutputReadLine();
                _gameProcess.BeginErrorReadLine();
                SetRunningState(true);
            }
            catch (Exception ex)
            {
                CloseLogWriter();
                SetRunningState(false);
                MessageBox.Show("Erro ao iniciar: " + ex.Message, "Erro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void HandleLogLine(string line)
        {
            if (line == null) return;
            string clean = Regex.Replace(line, @"\x1B\[[0-9;]*m", "");
            lock (_logLock)
            {
                try { if (_logWriter != null) _logWriter.WriteLine(clean); } catch { }
            }
            if (clean.Contains("build ") || clean.Contains("FSR:") || clean.Contains("DLSS") ||
                clean.Contains("wave lanes") || clean.Contains("ERROR") || clean.Contains("fps,") ||
                clean.Contains("pipelines:") || clean.Contains("AMD GPU"))
            {
                AppendLog(clean);
            }
        }

        private void OnGameExited(object sender, EventArgs e)
        {
            int exitCode = 0;
            try { exitCode = _gameProcess.ExitCode; } catch { }
            CloseLogWriter();
            BeginInvoke((Action)(() =>
            {
                SetRunningState(false);
                AppendLog(string.Format("[Launcher] Jogo encerrado (codigo {0}).", exitCode));
                if (exitCode == -2005270523)
                {
                    if (_hw.IsNvidia)
                    {
                        var ans = MessageBox.Show(
                            "O jogo encerrou com erro de GPU (-2005270523).\n\nEm placas NVIDIA, isso quase sempre e resolvido aplicando o Perfil NVIDIA (Shader Heap).\nDeseja aplicar agora?",
                            "Aviso NVIDIA", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (ans == DialogResult.Yes) OnApplyNvidiaProfileClick(this, EventArgs.Empty);
                    }
                    else if (_hw.TdrDelay < 10)
                    {
                        var ans = MessageBox.Show(
                            "O jogo encerrou com erro de timeout de GPU (-2005270523).\nDeseja aumentar o TDR do Windows para 15s agora?",
                            "Aviso TDR", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (ans == DialogResult.Yes) OnFixTdrClick(this, EventArgs.Empty);
                    }
                }
            }));
        }

        private void CloseLogWriter()
        {
            lock (_logLock)
            {
                try { if (_logWriter != null) { _logWriter.Flush(); _logWriter.Dispose(); _logWriter = null; } } catch { }
            }
        }

        private void SetRunningState(bool running)
        {
            _btnPlay.Enabled = !running;
            _btnPlay.Text = running ? "●   EM EXECUCAO..." : "▶   INICIAR";
            _btnPlay.BackColor = running ? Color.FromArgb(46, 130, 88) : AccentPink;
            _btnBrowse.Enabled = !running;
            _btnImportSave.Enabled = !running;
            _btnClearCache.Enabled = !running;
            _cmbRuntime.Enabled = !running;
            _btnAutoConfig.Enabled = !running;
        }

        private void AppendLog(string msg)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)(() => AppendLog(msg))); } catch { }
                return;
            }
            if (_txtLog.TextLength > 12000) _txtLog.Text = _txtLog.Text.Substring(_txtLog.TextLength - 6000);
            _txtLog.AppendText((_txtLog.TextLength > 0 ? Environment.NewLine : "") + msg);
            _txtLog.SelectionStart = _txtLog.TextLength;
            _txtLog.ScrollToCaret();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            CloseLogWriter();
            base.OnFormClosing(e);
        }
    }
}

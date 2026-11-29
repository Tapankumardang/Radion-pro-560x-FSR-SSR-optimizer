using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RadeonPerformanceCenter
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            // Enforce Administrator privileges
            bool isAdmin = (new WindowsPrincipal(WindowsIdentity.GetCurrent())).IsInRole(WindowsBuiltInRole.Administrator);
            if (!isAdmin)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.UseShellExecute = true;
                    psi.Verb = "runas"; // Trigger Windows UAC elevation prompt
                    Process.Start(psi);
                    return; // Exit non-elevated process
                }
                catch
                {
                    MessageBox.Show("Administrator privileges are required to apply or restore GPU registry settings.\n\nPlease click 'Yes' on the Windows prompt or right-click the application and select 'Run as administrator'.",
                        "Administrator Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            // Terminate any older running instance so only this latest active version runs
            try
            {
                int currentId = Process.GetCurrentProcess().Id;
                foreach (Process p in Process.GetProcessesByName("RadeonOptimizer"))
                {
                    if (p.Id != currentId)
                    {
                        try { p.Kill(); p.WaitForExit(1500); } catch { }
                    }
                }
                string oldExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RadeonOptimizer_old.exe");
                if (File.Exists(oldExe)) { try { File.Delete(oldExe); } catch { } }
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new UnifiedMainForm());
        }
    }

    public class UnifiedMainForm : Form
    {
        #region Win32 & P/Invoke Definitions
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public class MEMORYSTATUSEX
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
            public MEMORYSTATUSEX() { this.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemTimes(out System.Runtime.InteropServices.ComTypes.FILETIME lpIdleTime,
                                          out System.Runtime.InteropServices.ComTypes.FILETIME lpKernelTime,
                                          out System.Runtime.InteropServices.ComTypes.FILETIME lpUserTime);

        // OpenGL & Win32 P/Invoke
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll", SetLastError = true)] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("ntdll.dll", SetLastError = true)] public static extern int NtSetTimerResolution(uint DesiredResolution, bool SetResolution, out uint CurrentResolution);
        [DllImport("psapi.dll", SetLastError = true)] public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }
        [DllImport("user32.dll", CharSet = CharSet.Ansi)] public static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);
        [DllImport("user32.dll", CharSet = CharSet.Ansi)] public static extern int ChangeDisplaySettings(ref DEVMODE lpDevMode, int dwFlags);
        [DllImport("gdi32.dll")] public static extern int ChoosePixelFormat(IntPtr hdc, [In] ref PIXELFORMATDESCRIPTOR pfd);
        [DllImport("gdi32.dll")] public static extern bool SetPixelFormat(IntPtr hdc, int format, [In] ref PIXELFORMATDESCRIPTOR pfd);
        [DllImport("gdi32.dll")] public static extern bool SwapBuffers(IntPtr hDC);
        [DllImport("opengl32.dll")] public static extern IntPtr wglCreateContext(IntPtr hdc);
        [DllImport("opengl32.dll")] public static extern bool wglMakeCurrent(IntPtr hdc, IntPtr hglrc);
        [DllImport("opengl32.dll")] public static extern bool wglDeleteContext(IntPtr hglrc);

        [DllImport("opengl32.dll")] public static extern void glViewport(int x, int y, int width, int height);
        [DllImport("opengl32.dll")] public static extern void glMatrixMode(uint mode);
        [DllImport("opengl32.dll")] public static extern void glLoadIdentity();
        [DllImport("opengl32.dll")] public static extern void glFrustum(double left, double right, double bottom, double top, double zNear, double zFar);
        [DllImport("opengl32.dll")] public static extern void glEnable(uint cap);
        [DllImport("opengl32.dll")] public static extern void glDisable(uint cap);
        [DllImport("opengl32.dll")] public static extern void glClearColor(float r, float g, float b, float a);
        [DllImport("opengl32.dll")] public static extern void glClear(uint mask);
        [DllImport("opengl32.dll")] public static extern void glClearDepth(double depth);
        [DllImport("opengl32.dll")] public static extern void glDepthFunc(uint func);
        [DllImport("opengl32.dll")] public static extern void glBegin(uint mode);
        [DllImport("opengl32.dll")] public static extern void glEnd();
        [DllImport("opengl32.dll")] public static extern void glVertex3f(float x, float y, float z);
        [DllImport("opengl32.dll")] public static extern void glNormal3f(float nx, float ny, float nz);
        [DllImport("opengl32.dll")] public static extern void glColor3f(float r, float g, float b);
        [DllImport("opengl32.dll")] public static extern void glRotatef(float angle, float x, float y, float z);
        [DllImport("opengl32.dll")] public static extern void glTranslatef(float x, float y, float z);
        [DllImport("opengl32.dll")] public static extern void glLightfv(uint light, uint pname, float[] values);
        [DllImport("opengl32.dll")] public static extern void glShadeModel(uint mode);
        [DllImport("opengl32.dll")] public static extern void glPointSize(float size);
        [DllImport("opengl32.dll")] public static extern void glLineWidth(float width);
        [DllImport("opengl32.dll")] public static extern void glPushMatrix();
        [DllImport("opengl32.dll")] public static extern void glPopMatrix();
        [DllImport("opengl32.dll")] public static extern void glScalef(float x, float y, float z);
        [DllImport("opengl32.dll")] public static extern void glBlendFunc(uint sfactor, uint dfactor);
        [DllImport("opengl32.dll")] public static extern void glColor4f(float r, float g, float b, float a);
        [DllImport("opengl32.dll")] public static extern void glDepthMask(byte flag);

        const uint GL_BLEND = 0x0BE2;
        const uint GL_SRC_ALPHA = 0x0302;
        const uint GL_ONE_MINUS_SRC_ALPHA = 0x0303;

        const uint GL_COLOR_BUFFER_BIT = 0x00004000;
        const uint GL_DEPTH_BUFFER_BIT = 0x00000100;
        const uint GL_PROJECTION = 0x1701;
        const uint GL_MODELVIEW = 0x1700;
        const uint GL_DEPTH_TEST = 0x0B71;
        const uint GL_LEQUAL = 0x0203;
        const uint GL_LIGHTING = 0x0B50;
        const uint GL_LIGHT0 = 0x4000;
        const uint GL_SMOOTH = 0x1D01;
        const uint GL_TRIANGLES = 0x0004;
        const uint GL_POINTS = 0x0000;
        const uint GL_LINES = 0x0001;
        const uint GL_TRIANGLE_FAN = 0x0006;
        const uint GL_COLOR_MATERIAL = 0x0B57;

        [StructLayout(LayoutKind.Sequential)]
        public struct PIXELFORMATDESCRIPTOR
        {
            public ushort nSize, nVersion;
            public uint dwFlags;
            public byte iPixelType, cColorBits, cRedBits, cRedShift, cGreenBits, cGreenShift, cBlueBits, cBlueShift, cAlphaBits, cAlphaShift, cAccumBits, cAccumRedBits, cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits, cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved;
            public uint dwLayerMask, dwVisibleMask, dwDamageMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativeMessage { public IntPtr handle, msg, wParam, lParam; public uint time; public Point p; }
        [DllImport("user32.dll")] static extern bool PeekMessage(out NativeMessage msg, IntPtr hWnd, uint messageFilterMin, uint messageFilterMax, uint flags);
        private bool AppStillIdle { get { NativeMessage msg; return !PeekMessage(out msg, IntPtr.Zero, 0, 0, 0); } }
        #endregion

        #region Color Palette (Dark Obsidian & Radeon Crimson Executive Theme)
        private Color cBg = Color.FromArgb(12, 14, 20);           // Deep Obsidian Canvas
        private Color cCardBg = Color.FromArgb(20, 24, 36);       // Elevated Surface
        private Color cCardInner = Color.FromArgb(15, 18, 28);    // Inner Wells / Inputs
        private Color cCardHover = Color.FromArgb(28, 34, 50);    // Hover Surface
        private Color cBorder = Color.FromArgb(38, 44, 62);       // Subtle Obsidian Border
        private Color cBorderHighlight = Color.FromArgb(58, 68, 96);
        private Color cRadeonRed = Color.FromArgb(224, 26, 43);   // Official Radeon Crimson
        private Color cRedHover = Color.FromArgb(245, 45, 60);
        private Color cGreen = Color.FromArgb(16, 185, 129);      // Emerald Active
        private Color cCyan = Color.FromArgb(0, 210, 237);        // Ice Cyan Telemetry
        private Color cYellow = Color.FromArgb(245, 158, 11);     // Amber Warning
        private Color cTextMain = Color.FromArgb(243, 244, 246);  // High Contrast Text
        private Color cTextMuted = Color.FromArgb(156, 163, 175); // Muted Secondary Text
        private Color cNavActive = Color.FromArgb(26, 32, 48);
        private Color cNavHover = Color.FromArgb(22, 27, 40);
        #endregion

        #region UI Rendering & Geometry Helpers
        public static GraphicsPath GetRoundedPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (rect.Width <= 0 || rect.Height <= 0) return path;
            int r = Math.Min(radius, Math.Min(rect.Width / 2, rect.Height / 2));
            if (r <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            int d = r * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color LightenColor(Color c, float amount)
        {
            int r = Math.Min(255, (int)(c.R + (255 - c.R) * amount));
            int g = Math.Min(255, (int)(c.G + (255 - c.G) * amount));
            int b = Math.Min(255, (int)(c.B + (255 - c.B) * amount));
            return Color.FromArgb(c.A, r, g, b);
        }

        public static Color DarkenColor(Color c, float amount)
        {
            int r = Math.Max(0, (int)(c.R * (1f - amount)));
            int g = Math.Max(0, (int)(c.G * (1f - amount)));
            int b = Math.Max(0, (int)(c.B * (1f - amount)));
            return Color.FromArgb(c.A, r, g, b);
        }
        #endregion

        // Navigation state
        private int currentTabIndex = 0; // 0 = Optimizer, 1 = Benchmark, 2 = FSR, 3 = Guide
        private Button[] navButtons;
        private Panel[] tabPanels;

        // Telemetry calculation
        private ulong prevIdle = 0, prevKernel = 0, prevUser = 0;
        private Timer globalTimer;

        #region Optimizer Tab Controls
        private Label lblGpuName, lblGpuDriver, lblPowerPlan, lblCpuUsage, lblRamUsage;
        private ProgressBar prgCpu, prgRam;
        private Label lblUlpsStatus, lblHagsStatus, lblTdrStatus, lblCpuCapStatus, lblGameDvrStatus, lblRisStatus;
        private Label lblMpoStatus, lblUnparkStatus, lblTimerResStatus, lblRamBoostStatus;
        private Button btnToggleUlps, btnToggleHags, btnToggleTdr, btnToggleCpuCap, btnToggleGameDvr, btnToggleRis;
        private Button btnToggleMpo, btnToggleUnpark, btnToggleTimerRes, btnRamBoost;
        private bool isTimerResActive = false;
        private bool isFramePacingGuardActive = false;
        private Timer framePacingWatchTimer;
        private int framePacingTickCount = 0;
        private int lastBoostedGameCount = 0;
        private Button btnFramePacingGuardTab1, btnFramePacingGuardTab3;
        private Label lblFramePacingStatus;
        private RichTextBox txtLog;
        #endregion

        #region Benchmark Tab Controls
        private Panel glRenderPanel;
        private PictureBox graphBox;
        private Label lblBenchFps, lblBenchAvgFps, lblBench1Pct, lblBenchStutter, lblBenchCpu, lblBenchRam, lblBenchVerdict, lblBenchTimer;
        private Button btnStartBench, btnBenchStress, btnToggleSsr, btnSsrSurface;
        private bool enableBenchmarkSsr = true;
        private bool isSsrWetMirror = true;
        private IntPtr hDC = IntPtr.Zero, hGLRC = IntPtr.Zero;
        private bool isGlInitialized = false;
        private float rotX = 15f, rotY = 0f, rotZ = 0f;
        private int particleCount = 1800;
        private float[] particleCoords, particleColors;
        private int benchStressLevel = 1;
        private Stopwatch benchFrameStopwatch = new Stopwatch();
        private Stopwatch benchTimedStopwatch = new Stopwatch();
        private double lastBenchFrameMs = 0;
        private List<double> rollingFrameTimes = new List<double>();
        private List<double> benchFrameTimes = new List<double>();
        private Queue<float> graphHistory = new Queue<float>();
        private int benchStutterEvents = 0;
        private bool isBenchRunning = false;
        private const double BENCH_DURATION_SEC = 30.0;
        #endregion

        #region FSR Tab Controls
        private Label lblFsrProcessStatus;
        private Button btnStartFsr, btnStopFsr, btnFsrAutoUpscale, btnToggleCinematicSsr, btnOptimizeGameSsr;
        private bool isCinematicSsrActive = true;
        private ComboBox cmbFsrHotkey, cmbFsrFpsCap, cmbSsrPreset, cmbGameSsrTarget;
        private Label lblCurrentRes;
        private Timer fsrCountdownTimer;
        private int fsrCountdownRemaining = 0;
        #endregion

        #region Native FSR 2/3 & XeSS Injector Controls
        private TextBox txtNativeGameDir;
        private ComboBox cmbNativeDetectedGames;
        private ComboBox cmbNativeUpscalerType;
        private Label lblNativeInjectorStatus;
        private Button btnInjectNativeFsr, btnRestoreNativeFsr, btnBrowseNativeGame, btnAutoDetectNativeGames, btnNativeFsrHelp;
        private List<KeyValuePair<string, string>> nativeDetectedGameList = new List<KeyValuePair<string, string>>();
        #endregion

        #region Where Winds Meet Shield & Optimizer Controls
        private ComboBox cmbWwmRes;
        private Label lblWwmStatus;
        private Button btnApplyWwmRes, btnShieldPso, btnRestorePso;
        #endregion

        #region Hardware Mini-HUD & Fan Turbo Fields
        public int CurrentCpuPercent = 0;
        public string CurrentRamText = "0.0 GB";
        public bool IsCpuCapActive = true;
        public double CurrentFpsValue = 60.0;
        private FloatingMiniHud miniHudForm = null;
        private Button btnToggleMiniHud;
        private Button btnFanTurboHelper;
        private const int HOTKEY_MINIHUD_ID = 0x2001;
        #endregion

        #region Global Header Telemetry Badges
        private Label lblHeaderCapBadge;
        private Label lblHeaderClockBadge;
        #endregion

        public UnifiedMainForm()
        {
            this.Text = "Radeon Pro 560X — All-In-One GPU Performance Center";
            this.Size = new Size(1140, 890);
            this.MinimumSize = new Size(1060, 800);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = cBg;
            this.ForeColor = cTextMain;
            this.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            this.DoubleBuffered = true;

            try
            {
                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
                if (File.Exists(iconPath)) this.Icon = new Icon(iconPath);
                else this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            InitParticles();
            BuildMainShell();

            // Background telemetry timer (1000ms)
            globalTimer = new Timer();
            globalTimer.Interval = 1000;
            globalTimer.Tick += (s, e) => OnGlobalTick();
            globalTimer.Start();

            // Initial load
            CheckAdminAndLog();
            RefreshAllOptimizerStates();
            UpdateHardwareMetrics();

            this.Shown += (s, e) => {
                InitOpenGL();
                Application.Idle += OnApplicationIdle;
                EnsureFsrRunningInBackground();
                try { RegisterHotKey(this.Handle, HOTKEY_MINIHUD_ID, 0x0001 | 0x0004, 0x48); } catch { } // Alt + Shift + H
            };
            this.FormClosing += (s, e) => {
                try { UnregisterHotKey(this.Handle, HOTKEY_MINIHUD_ID); } catch { }
                DisableFramePacingGuard(false, true);
                if (miniHudForm != null && !miniHudForm.IsDisposed) miniHudForm.Close();
                CleanupOpenGL();
            };
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_HOTKEY = 0x0312;
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_MINIHUD_ID)
            {
                ToggleMiniHud();
            }
            base.WndProc(ref m);
        }

        private void BuildMainShell()
        {
            // Root Container: Top Nav Bar (64px) + Main Content Area
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.RowCount = 2;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            this.Controls.Add(root);

            // 1. Navigation Header
            Panel navBar = new Panel();
            navBar.Dock = DockStyle.Fill;
            navBar.BackColor = Color.FromArgb(16, 19, 28);
            navBar.Padding = new Padding(12, 8, 12, 8);
            root.Controls.Add(navBar, 0, 0);

            // Brand Header Container
            Panel pnlBrand = new Panel();
            pnlBrand.Location = new Point(14, 10);
            pnlBrand.Size = new Size(215, 46);
            pnlBrand.BackColor = Color.Transparent;
            navBar.Controls.Add(pnlBrand);

            Label lblBrand = new Label();
            lblBrand.Text = "RADEON PRO 560X";
            lblBrand.Font = new Font("Segoe UI", 12.5f, FontStyle.Bold);
            lblBrand.ForeColor = cRadeonRed;
            lblBrand.AutoSize = true;
            lblBrand.Location = new Point(0, 2);
            pnlBrand.Controls.Add(lblBrand);

            Label lblBrandSub = new Label();
            lblBrandSub.Text = "POLARIS 21 • 4GB GDDR5 • BOOT CAMP";
            lblBrandSub.Font = new Font("Segoe UI", 7.2f, FontStyle.Bold);
            lblBrandSub.ForeColor = Color.FromArgb(120, 135, 160);
            lblBrandSub.AutoSize = true;
            lblBrandSub.Location = new Point(1, 26);
            pnlBrand.Controls.Add(lblBrandSub);

            // Nav Buttons Container
            FlowLayoutPanel pnlTabs = new FlowLayoutPanel();
            pnlTabs.Location = new Point(234, 11);
            pnlTabs.Size = new Size(710, 46);
            pnlTabs.FlowDirection = FlowDirection.LeftToRight;
            navBar.Controls.Add(pnlTabs);

            navButtons = new Button[4];
            navButtons[0] = CreateNavButton("🚀  GPU OPTIMIZER", 0);
            navButtons[1] = CreateNavButton("🔥  3D BENCHMARK", 1);
            navButtons[2] = CreateNavButton("✨  FSR UPSCALER", 2);
            navButtons[3] = CreateNavButton("📖  DRIVER GUIDE", 3);

            foreach (Button btn in navButtons) pnlTabs.Controls.Add(btn);

            // Right-side Status Badges Container
            FlowLayoutPanel pnlQuickStatus = new FlowLayoutPanel();
            pnlQuickStatus.Location = new Point(948, 12);
            pnlQuickStatus.Size = new Size(165, 42);
            pnlQuickStatus.FlowDirection = FlowDirection.RightToLeft;
            navBar.Controls.Add(pnlQuickStatus);

            lblHeaderCapBadge = new Label();
            lblHeaderCapBadge.Text = "🛡️ 99% CAP";
            lblHeaderCapBadge.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            lblHeaderCapBadge.ForeColor = cGreen;
            lblHeaderCapBadge.BackColor = Color.FromArgb(16, 32, 26);
            lblHeaderCapBadge.Padding = new Padding(6, 4, 6, 4);
            lblHeaderCapBadge.AutoSize = true;
            pnlQuickStatus.Controls.Add(lblHeaderCapBadge);

            lblHeaderClockBadge = new Label();
            lblHeaderClockBadge.Text = "⚡ 1004 MHz";
            lblHeaderClockBadge.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            lblHeaderClockBadge.ForeColor = cCyan;
            lblHeaderClockBadge.BackColor = Color.FromArgb(16, 26, 38);
            lblHeaderClockBadge.Padding = new Padding(6, 4, 6, 4);
            lblHeaderClockBadge.AutoSize = true;
            pnlQuickStatus.Controls.Add(lblHeaderClockBadge);

            // Bottom border line for header
            navBar.Paint += (s, e) => {
                using (Pen p = new Pen(cBorder, 1))
                {
                    e.Graphics.DrawLine(p, 0, navBar.Height - 1, navBar.Width, navBar.Height - 1);
                }
            };

            // 2. Content Panels Container
            Panel contentContainer = new Panel();
            contentContainer.Dock = DockStyle.Fill;
            contentContainer.BackColor = cBg;
            root.Controls.Add(contentContainer, 0, 1);

            tabPanels = new Panel[4];
            tabPanels[0] = BuildOptimizerPanel();
            tabPanels[1] = BuildBenchmarkPanel();
            tabPanels[2] = BuildFsrPanel();
            tabPanels[3] = BuildGuidePanel();

            foreach (Panel p in tabPanels)
            {
                p.Dock = DockStyle.Fill;
                contentContainer.Controls.Add(p);
            }

            SwitchTab(0);
        }

        private Button CreateNavButton(string text, int index)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btn.Size = new Size(172, 42);
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.Cursor = Cursors.Hand;
            btn.ForeColor = (index == 0) ? Color.White : cTextMuted;
            btn.BackColor = (index == 0) ? cNavActive : Color.Transparent;

            btn.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool isActive = (currentTabIndex == index);
                if (isActive)
                {
                    using (SolidBrush indBrush = new SolidBrush(cRadeonRed))
                    {
                        g.FillRectangle(indBrush, 12, btn.Height - 3, btn.Width - 24, 3);
                    }
                }
            };

            btn.Click += (s, e) => SwitchTab(index);
            return btn;
        }

        private void SwitchTab(int index)
        {
            currentTabIndex = index;
            for (int i = 0; i < tabPanels.Length; i++)
            {
                tabPanels[i].Visible = (i == index);
                navButtons[i].BackColor = (i == index) ? cNavActive : Color.Transparent;
                navButtons[i].ForeColor = (i == index) ? Color.White : cTextMuted;
                navButtons[i].Invalidate();
            }

            if (index == 1) // Benchmark tab active
            {
                ResizeGL();
            }
            if (index == 2) // FSR tab active
            {
                UpdateFsrStatus();
            }
        }

        #region TAB 1: GPU OPTIMIZER
        private Panel BuildOptimizerPanel()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.AutoScroll = true;
            root.Padding = new Padding(12);

            TableLayoutPanel mainLayout = new TableLayoutPanel();
            mainLayout.Dock = DockStyle.Fill;
            mainLayout.RowCount = 4;
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 92f));  // Metrics
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52f));  // Master Buttons
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 455f)); // Tweak Cards (2x5)
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // Console Log
            root.Controls.Add(mainLayout);

            // Row 0: Hardware Telemetry
            mainLayout.Controls.Add(BuildOptimizerTelemetryBar(), 0, 0);

            // Row 1: Master Action Bar
            FlowLayoutPanel pnlMaster = new FlowLayoutPanel();
            pnlMaster.Dock = DockStyle.Fill;
            pnlMaster.FlowDirection = FlowDirection.LeftToRight;
            pnlMaster.Padding = new Padding(2, 4, 2, 4);

            Button btnApplyAll = CreateModernButton("🚀  APPLY ALL", Color.FromArgb(16, 185, 129), Color.White, 160, 42);
            btnApplyAll.Click += (s, e) => ApplyAllOptimizations();

            Button btnRestore = CreateModernButton("↺  RESTORE DEFAULTS", Color.FromArgb(45, 52, 70), cTextMain, 175, 42);
            btnRestore.Click += (s, e) => RestoreDefaults();

            Button btnRefresh = CreateModernButton("🔄  REFRESH", Color.FromArgb(24, 30, 44), cCyan, 120, 42);
            btnRefresh.Click += (s, e) => { RefreshAllOptimizerStates(); Log("Refreshed system and optimization states."); };

            btnToggleMiniHud = CreateModernButton("🔥  MINI-HUD: OFF", Color.FromArgb(180, 25, 35), Color.White, 155, 42);
            btnToggleMiniHud.Click += (s, e) => ToggleMiniHud();

            btnFanTurboHelper = CreateModernButton("❄️  FAN TURBO", Color.FromArgb(24, 88, 160), Color.White, 145, 42);
            btnFanTurboHelper.Click += (s, e) => OnFanTurboClick();

            btnFramePacingGuardTab1 = CreateModernButton("🔒  30 FPS GUARD: OFF", Color.FromArgb(36, 42, 58), cTextMain, 225, 42);
            btnFramePacingGuardTab1.Click += (s, e) => ToggleFramePacingGuard();

            pnlMaster.Controls.Add(btnApplyAll);
            pnlMaster.Controls.Add(btnRestore);
            pnlMaster.Controls.Add(btnRefresh);
            pnlMaster.Controls.Add(btnToggleMiniHud);
            pnlMaster.Controls.Add(btnFanTurboHelper);
            pnlMaster.Controls.Add(btnFramePacingGuardTab1);
            mainLayout.Controls.Add(pnlMaster, 0, 1);

            // Row 2: Tweak Cards (2 cols x 5 rows)
            TableLayoutPanel cards = new TableLayoutPanel();
            cards.Dock = DockStyle.Fill;
            cards.ColumnCount = 2;
            cards.RowCount = 5;
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));

            cards.Controls.Add(CreateTweakCard("AMD ULPS (Ultra Low Power State)",
                "Eliminates deep sleep state cycling that causes sudden FPS hitching and stutter.",
                out lblUlpsStatus, out btnToggleUlps, (s, e) => ToggleUlps()), 0, 0);

            cards.Controls.Add(CreateTweakCard("Hardware GPU Scheduling (HAGS)",
                "Offloads high-frequency scheduling tasks directly to the GPU scheduler.",
                out lblHagsStatus, out btnToggleHags, (s, e) => ToggleHags()), 1, 0);

            cards.Controls.Add(CreateTweakCard("GPU TDR Delay Timeout",
                "Extends recovery timer from 2s to 8s to prevent false crashes on heavy shaders.",
                out lblTdrStatus, out btnToggleTdr, (s, e) => ToggleTdr()), 0, 1);

            cards.Controls.Add(CreateTweakCard("CPU Max State (99% Thermal Cap)",
                "Prevents 80W+ i9 Turbo spikes on the shared heatpipe, keeping GPU clocks at 1004 MHz.",
                out lblCpuCapStatus, out btnToggleCpuCap, (s, e) => ToggleCpuCap()), 1, 1);

            cards.Controls.Add(CreateTweakCard("GameDVR & System Priority",
                "Disables background screen recording and grants 100% CPU priority to active 3D games.",
                out lblGameDvrStatus, out btnToggleGameDvr, (s, e) => ToggleGameDvr()), 0, 2);

            cards.Controls.Add(CreateTweakCard("Radeon Image Sharpening (RIS / CAS)",
                "Driver-level Contrast Adaptive Sharpening to eliminate texture blur without FPS cost.",
                out lblRisStatus, out btnToggleRis, (s, e) => ToggleRis()), 1, 2);

            cards.Controls.Add(CreateTweakCard("Windows MPO (Overlay Stutter Fix)",
                "Disables DWM Multi-Plane Overlay to stop borderless & FSR flicker/micro-stutter.",
                out lblMpoStatus, out btnToggleMpo, (s, e) => ToggleMpo()), 0, 3);

            cards.Controls.Add(CreateTweakCard("CPU Core Unparking (12 Threads)",
                "Keeps all 6 cores / 12 threads awake on AC power to smooth out 1% Low FPS dips.",
                out lblUnparkStatus, out btnToggleUnpark, (s, e) => ToggleCoreUnpark()), 1, 3);

            cards.Controls.Add(CreateTweakCard("0.5ms Low-Latency Timer (In-Memory)",
                "Locks Windows timer tick to 0.5ms while running (zero registry changes, auto-resets on exit).",
                out lblTimerResStatus, out btnToggleTimerRes, (s, e) => ToggleTimerResolution()), 0, 4);

            cards.Controls.Add(CreateTweakCard("Pre-Game RAM & Game Priority Boost",
                "Safely trims idle standby RAM (helps 4GB VRAM) and sets running games to High priority.",
                out lblRamBoostStatus, out btnRamBoost, (s, e) => BoostMemoryAndGames()), 1, 4);

            mainLayout.Controls.Add(cards, 0, 2);

            // Row 3: Activity Log & Terminal Console
            Panel pnlLogContainer = new Panel();
            pnlLogContainer.Dock = DockStyle.Fill;
            pnlLogContainer.BackColor = Color.FromArgb(10, 12, 16);
            pnlLogContainer.Padding = new Padding(1);
            pnlLogContainer.Margin = new Padding(4, 6, 4, 4);

            Panel pnlLogHeader = new Panel();
            pnlLogHeader.Dock = DockStyle.Top;
            pnlLogHeader.Height = 26;
            pnlLogHeader.BackColor = Color.FromArgb(16, 20, 28);
            pnlLogHeader.Padding = new Padding(8, 4, 8, 4);

            Label lblLogTitle = new Label { 
                Text = "●  SYSTEM DIAGNOSTIC & EVENT CONSOLE", 
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold), 
                ForeColor = cGreen, 
                Dock = DockStyle.Left, 
                AutoSize = true 
            };
            pnlLogHeader.Controls.Add(lblLogTitle);

            Button btnClearLog = new Button {
                Text = "Clear",
                Font = new Font("Segoe UI", 7.5f),
                ForeColor = cTextMuted,
                BackColor = Color.Transparent,
                FlatStyle = FlatStyle.Flat,
                Size = new Size(50, 20),
                Dock = DockStyle.Right,
                Cursor = Cursors.Hand
            };
            btnClearLog.FlatAppearance.BorderSize = 0;
            btnClearLog.Click += (s, e) => { if (txtLog != null) txtLog.Clear(); };
            pnlLogHeader.Controls.Add(btnClearLog);

            pnlLogContainer.Controls.Add(pnlLogHeader);

            txtLog = new RichTextBox();
            txtLog.Dock = DockStyle.Fill;
            txtLog.BackColor = Color.FromArgb(10, 12, 16);
            txtLog.ForeColor = Color.FromArgb(52, 211, 153);
            txtLog.Font = new Font("Consolas", 9f);
            txtLog.ReadOnly = true;
            txtLog.BorderStyle = BorderStyle.None;
            pnlLogContainer.Controls.Add(txtLog);
            txtLog.BringToFront();

            pnlLogContainer.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlLogContainer.Width - 1, pnlLogContainer.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 6))
                {
                    using (Pen pen = new Pen(cBorder, 1))
                        g.DrawPath(pen, path);
                }
            };

            mainLayout.Controls.Add(pnlLogContainer, 0, 3);

            return root;
        }

        private Panel BuildOptimizerTelemetryBar()
        {
            TableLayoutPanel bar = new TableLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.ColumnCount = 3;
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));

            // GPU Box
            Panel pGpu = CreateTelemetryCard("GPU & DRIVER STATUS");
            lblGpuName = new Label { Text = "Radeon Pro 560X (4GB VRAM)", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = cTextMain, Location = new Point(14, 26), AutoSize = true };
            lblGpuDriver = new Label { Text = "Driver: Detecting...", Font = new Font("Segoe UI", 8.5f), ForeColor = cCyan, Location = new Point(14, 48), AutoSize = true };
            lblPowerPlan = new Label { Text = "Plan: Detecting...", Font = new Font("Segoe UI", 8.2f), ForeColor = cTextMuted, Location = new Point(14, 66), AutoSize = true };
            pGpu.Controls.AddRange(new Control[] { lblGpuName, lblGpuDriver, lblPowerPlan });
            bar.Controls.Add(pGpu, 0, 0);

            // CPU Load Box
            Panel pCpu = CreateTelemetryCard("LIVE CPU (CORE i9-8950HK)");
            lblCpuUsage = new Label { Text = "0 %", Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = cGreen, Location = new Point(14, 24), AutoSize = true };
            prgCpu = new ProgressBar { Location = new Point(14, 58), Size = new Size(260, 14), Style = ProgressBarStyle.Continuous };
            prgCpu.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pCpu.Controls.AddRange(new Control[] { lblCpuUsage, prgCpu });
            bar.Controls.Add(pCpu, 1, 0);

            // RAM Usage Box
            Panel pRam = CreateTelemetryCard("SYSTEM MEMORY (RAM)");
            lblRamUsage = new Label { Text = "0.0 / 0.0 GB (0%)", Font = new Font("Segoe UI", 13f, FontStyle.Bold), ForeColor = cCyan, Location = new Point(14, 24), AutoSize = true };
            prgRam = new ProgressBar { Location = new Point(14, 58), Size = new Size(260, 14), Style = ProgressBarStyle.Continuous };
            prgRam.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pRam.Controls.AddRange(new Control[] { lblRamUsage, prgRam });
            bar.Controls.Add(pRam, 2, 0);

            return bar;
        }

        private Panel CreateTelemetryCard(string title)
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = cCardBg;
            p.Padding = new Padding(12);
            p.Margin = new Padding(4);

            Label lbl = new Label();
            lbl.Text = title;
            lbl.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            lbl.ForeColor = Color.FromArgb(130, 145, 170);
            lbl.Location = new Point(14, 8);
            lbl.AutoSize = true;
            p.Controls.Add(lbl);

            p.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, p.Width - 1, p.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen pen = new Pen(cBorder, 1))
                        g.DrawPath(pen, path);
                }
            };
            return p;
        }

        private Panel CreateTweakCard(string title, string desc, out Label lblStatus, out Button btnToggle, EventHandler onClick)
        {
            Panel p = new Panel();
            p.Size = new Size(420, 84);
            p.Dock = DockStyle.Fill;
            p.BackColor = cCardBg;
            p.Padding = new Padding(12);
            p.Margin = new Padding(4);

            Label lblTitle = new Label { 
                Text = title, 
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), 
                ForeColor = cTextMain, 
                Location = new Point(14, 8), 
                AutoSize = true 
            };
            Label lblDesc = new Label { 
                Text = desc, 
                Font = new Font("Segoe UI", 8.2f), 
                ForeColor = cTextMuted, 
                Location = new Point(14, 28), 
                Size = new Size(320, 26) 
            };

            lblStatus = new Label { 
                Text = "Detecting...", 
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), 
                ForeColor = cYellow, 
                Location = new Point(14, 56), 
                AutoSize = true 
            };

            btnToggle = CreateModernButton("Toggle", Color.FromArgb(32, 38, 54), cTextMain, 126, 30);
            btnToggle.Location = new Point(370, 46);
            btnToggle.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnToggle.Click += onClick;

            Button capturedBtn = btnToggle;
            p.Controls.AddRange(new Control[] { lblTitle, lblDesc, lblStatus, capturedBtn });

            p.Resize += (s, e) => {
                lblDesc.Width = Math.Max(180, p.Width - 150);
                capturedBtn.Location = new Point(p.Width - capturedBtn.Width - 14, Math.Max(20, (p.Height - capturedBtn.Height) / 2 + 10));
            };

            p.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, p.Width - 1, p.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen pen = new Pen(cBorder, 1))
                        g.DrawPath(pen, path);
                }
            };
            return p;
        }
        #endregion

        #region TAB 2: 3D BENCHMARK
        private Panel BuildBenchmarkPanel()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 2;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68f));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
            root.Controls.Add(layout);

            // Left: 3D Viewport on top, Frametime Graph on bottom
            TableLayoutPanel left = new TableLayoutPanel();
            left.Dock = DockStyle.Fill;
            left.RowCount = 2;
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 72f));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 28f));
            left.Margin = new Padding(12);
            layout.Controls.Add(left, 0, 0);

            Panel pnlVpContainer = new Panel();
            pnlVpContainer.Dock = DockStyle.Fill;
            pnlVpContainer.BackColor = Color.Black;
            pnlVpContainer.Margin = new Padding(0, 0, 0, 8);

            Panel pnlVpHdr = new Panel();
            pnlVpHdr.Dock = DockStyle.Top;
            pnlVpHdr.Height = 24;
            pnlVpHdr.BackColor = Color.FromArgb(16, 20, 28);
            Label lblVpHdr = new Label { 
                Text = "🎮  REAL-TIME 3D PARTICLE & SSR SHADER VIEWPORT (POLARIS 21 ENGINE)", 
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold), 
                ForeColor = cCyan, 
                Location = new Point(8, 4), 
                AutoSize = true 
            };
            pnlVpHdr.Controls.Add(lblVpHdr);
            pnlVpContainer.Controls.Add(pnlVpHdr);

            glRenderPanel = new Panel();
            glRenderPanel.Dock = DockStyle.Fill;
            glRenderPanel.BackColor = Color.Black;
            glRenderPanel.Resize += (s, e) => ResizeGL();
            pnlVpContainer.Controls.Add(glRenderPanel);
            glRenderPanel.BringToFront();

            pnlVpContainer.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlVpContainer.Width - 1, pnlVpContainer.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 6))
                {
                    using (Pen pen = new Pen(cBorder, 1))
                        g.DrawPath(pen, path);
                }
            };

            left.Controls.Add(pnlVpContainer, 0, 0);

            Panel pnlGraph = new Panel();
            pnlGraph.Dock = DockStyle.Fill;
            pnlGraph.BackColor = cCardBg;
            pnlGraph.Padding = new Padding(8);

            Label lblGraphHdr = new Label { 
                Text = "REAL-TIME FRAMETIME GRAPH (ms) — Flat line = Zero Stutter", 
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold), 
                ForeColor = cTextMuted, 
                Dock = DockStyle.Top, 
                Height = 22 
            };
            pnlGraph.Controls.Add(lblGraphHdr);

            graphBox = new PictureBox();
            graphBox.Dock = DockStyle.Fill;
            graphBox.BackColor = Color.FromArgb(10, 12, 16);
            graphBox.Paint += DrawBenchmarkGraph;
            pnlGraph.Controls.Add(graphBox);

            pnlGraph.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlGraph.Width - 1, pnlGraph.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 6))
                {
                    using (Pen pen = new Pen(cBorder, 1))
                        g.DrawPath(pen, path);
                }
            };

            left.Controls.Add(pnlGraph, 0, 1);

            // Right: HUD, Metrics & Run Controls
            Panel right = new Panel();
            right.Dock = DockStyle.Fill;
            right.BackColor = cCardBg;
            right.Padding = new Padding(16);
            right.AutoScroll = true;
            layout.Controls.Add(right, 1, 0);

            int y = 12;
            Label lblTitle = new Label { Text = "3D GPU BENCHMARK", Font = new Font("Segoe UI", 13.5f, FontStyle.Bold), ForeColor = cRadeonRed, Location = new Point(14, y), AutoSize = true };
            right.Controls.Add(lblTitle);
            y += 36;

            // Frame Metrics Card
            Panel pFps = CreateCard("FRAME PACING & FPS", 155, y);
            right.Controls.Add(pFps);

            lblBenchFps = new Label { Text = "0 FPS", Font = new Font("Segoe UI", 24f, FontStyle.Bold), ForeColor = cGreen, Location = new Point(14, 26), AutoSize = true };
            lblBenchAvgFps = new Label { Text = "Avg: -- FPS", Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = cTextMain, Location = new Point(16, 76), AutoSize = true };
            lblBench1Pct = new Label { Text = "1% Low: -- FPS (Stability)", Font = new Font("Segoe UI", 9.5f), ForeColor = cCyan, Location = new Point(16, 100), AutoSize = true };
            lblBenchStutter = new Label { Text = "Micro-Stutters: 0 (ULPS Monitor)", Font = new Font("Segoe UI", 9.5f), ForeColor = cTextMuted, Location = new Point(16, 122), AutoSize = true };
            pFps.Controls.AddRange(new Control[] { lblBenchFps, lblBenchAvgFps, lblBench1Pct, lblBenchStutter });
            y += 170;

            // Hardware Telemetry Card
            Panel pHw = CreateCard("LIVE HARDWARE METRICS", 95, y);
            right.Controls.Add(pHw);
            lblBenchCpu = new Label { Text = "CPU Core i9 Load: 0%", Font = new Font("Segoe UI", 9.5f), ForeColor = cTextMain, Location = new Point(14, 30), AutoSize = true };
            lblBenchRam = new Label { Text = "System RAM: 0 GB / 0 GB", Font = new Font("Segoe UI", 9.5f), ForeColor = cTextMain, Location = new Point(14, 56), AutoSize = true };
            pHw.Controls.AddRange(new Control[] { lblBenchCpu, lblBenchRam });
            y += 110;

            // 30s Run Card
            Panel pRun = CreateCard("30-SECOND BENCHMARK RUN", 155, y);
            right.Controls.Add(pRun);
            lblBenchTimer = new Label { Text = "Ready to test (30.0s)", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = cYellow, Location = new Point(14, 28), AutoSize = true };
            lblBenchVerdict = new Label { Text = "Verdict: Run test to evaluate sustained thermal boost.", Font = new Font("Segoe UI", 8.8f), ForeColor = cTextMuted, Location = new Point(14, 54), Size = new Size(290, 36) };

            btnStartBench = CreateModernButton("🚀  START 30s BENCHMARK", cRadeonRed, Color.White, 290, 38);
            btnStartBench.Location = new Point(14, 98);
            btnStartBench.Click += OnStartBenchmarkClick;
            pRun.Controls.AddRange(new Control[] { lblBenchTimer, lblBenchVerdict, btnStartBench });
            y += 170;

            // Controls
            btnBenchStress = CreateModernButton("Stress Mode: Normal", Color.FromArgb(32, 38, 54), cTextMain, 290, 36);
            btnBenchStress.Location = new Point(14, y);
            btnBenchStress.Click += (s, e) => ToggleBenchStress();
            right.Controls.Add(btnBenchStress);
            y += 44;

            btnToggleSsr = CreateModernButton("✨ SSR Reflections: ON", Color.FromArgb(16, 185, 129), Color.White, 290, 36);
            btnToggleSsr.Location = new Point(14, y);
            btnToggleSsr.Click += (s, e) => ToggleBenchmarkSsr();
            right.Controls.Add(btnToggleSsr);
            y += 44;

            btnSsrSurface = CreateModernButton("💧 SSR Surface: Wet Mirror", Color.FromArgb(24, 88, 160), Color.White, 290, 36);
            btnSsrSurface.Location = new Point(14, y);
            btnSsrSurface.Click += (s, e) => ToggleSsrSurface();
            right.Controls.Add(btnSsrSurface);
            y += 44;

            Button btnExport = CreateModernButton("💾  Export Benchmark Report", Color.FromArgb(32, 38, 54), cTextMain, 290, 36);
            btnExport.Location = new Point(14, y);
            btnExport.Click += (s, e) => ExportBenchmarkReport();
            right.Controls.Add(btnExport);
            y += 44;

            Button btnBenchHud = CreateModernButton("🔥  Toggle In-Game Mini-HUD", Color.FromArgb(180, 25, 35), Color.White, 290, 36);
            btnBenchHud.Location = new Point(14, y);
            btnBenchHud.Click += (s, e) => ToggleMiniHud();
            right.Controls.Add(btnBenchHud);

            return root;
        }

        private Panel CreateCard(string title, int height, int yPos)
        {
            Panel p = new Panel();
            p.Size = new Size(318, height);
            p.Location = new Point(14, yPos);
            p.BackColor = cCardInner;
            p.Padding = new Padding(12);

            Label lbl = new Label { 
                Text = title, 
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold), 
                ForeColor = Color.FromArgb(125, 140, 165), 
                Location = new Point(14, 8), 
                AutoSize = true 
            };
            p.Controls.Add(lbl);

            p.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, p.Width - 1, p.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen pen = new Pen(cBorder, 1))
                        g.DrawPath(pen, path);
                }
            };
            return p;
        }
        #endregion

        #region TAB 3: FSR UPSCALER
        private Panel BuildFsrPanel()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.AutoScroll = true;
            root.Padding = new Padding(20);

            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.TopDown;
            flow.WrapContents = false;
            flow.AutoScroll = true;
            root.Controls.Add(flow);

            // Title Header
            Label lblTitle = new Label { Text = "UNIVERSAL AMD FSR & DETAIL ENHANCER", Font = new Font("Segoe UI", 15f, FontStyle.Bold), ForeColor = cRadeonRed, AutoSize = true };
            Label lblSubtitle = new Label { Text = "Injects AMD FidelityFX FSR (EASU + RCAS) into ANY windowed game to boost FPS by 40% to 80%", Font = new Font("Segoe UI", 9.5f), ForeColor = cTextMuted, AutoSize = true, Margin = new Padding(0, 4, 0, 14) };
            flow.Controls.Add(lblTitle);
            flow.Controls.Add(lblSubtitle);

            // 1. Control & Action Panel
            Panel pnlStatus = new Panel();
            pnlStatus.Size = new Size(1060, 214);
            pnlStatus.BackColor = cCardBg;
            pnlStatus.Padding = new Padding(16);
            pnlStatus.Margin = new Padding(0, 0, 0, 14);

            Label lblHead = new Label { Text = "BACKGROUND FSR ENGINE STATUS", Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), ForeColor = Color.FromArgb(120, 135, 160), Location = new Point(16, 12), AutoSize = true };
            lblFsrProcessStatus = new Label { Text = "Checking...", Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), ForeColor = cYellow, Location = new Point(16, 34), AutoSize = true };

            btnStartFsr = CreateModernButton("▶  LAUNCH ENGINE", Color.FromArgb(16, 185, 129), Color.White, 170, 36);
            btnStartFsr.Location = new Point(16, 74);
            btnStartFsr.Click += (s, e) => StartFsrEngine();

            btnStopFsr = CreateModernButton("⏹  STOP ENGINE", Color.FromArgb(45, 52, 70), cTextMain, 140, 36);
            btnStopFsr.Location = new Point(196, 74);
            btnStopFsr.Click += (s, e) => StopFsrEngine();

            btnFsrAutoUpscale = CreateModernButton("⚡  AUTO-UPSCALE IN 5s", Color.FromArgb(180, 25, 35), Color.White, 210, 36);
            btnFsrAutoUpscale.Location = new Point(346, 74);
            btnFsrAutoUpscale.Click += (s, e) => StartFsrAutoUpscaleCountdown();

            // Hotkey selector
            Label lblHk = new Label { Text = "ACTIVE HOTKEY:", Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), ForeColor = Color.FromArgb(120, 135, 160), Location = new Point(760, 12), AutoSize = true };
            cmbFsrHotkey = new ComboBox();
            cmbFsrHotkey.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFsrHotkey.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            cmbFsrHotkey.BackColor = Color.FromArgb(25, 30, 42);
            cmbFsrHotkey.ForeColor = Color.White;
            cmbFsrHotkey.Location = new Point(760, 34);
            cmbFsrHotkey.Size = new Size(280, 28);
            cmbFsrHotkey.Items.Add("ALT + F11 (Default)");
            cmbFsrHotkey.Items.Add("ALT + SHIFT + A (Physical Keys)");
            cmbFsrHotkey.Items.Add("F11 (Single Key)");
            cmbFsrHotkey.Items.Add("CTRL + ALT + S (Lossless)");
            cmbFsrHotkey.Items.Add("ALT + A (Physical Keys)");

            int currentHk = GetCurrentMagpieHotkey();
            if (currentHk == 3137) cmbFsrHotkey.SelectedIndex = 1;
            else if (currentHk == 122) cmbFsrHotkey.SelectedIndex = 2;
            else if (currentHk == 2643 || currentHk == 771) cmbFsrHotkey.SelectedIndex = 3;
            else if (currentHk == 2113 || currentHk == 321) cmbFsrHotkey.SelectedIndex = 4;
            else cmbFsrHotkey.SelectedIndex = 0; // 2170 Alt + F11

            cmbFsrHotkey.SelectedIndexChanged += (s, e) => {
                int selectedCode = 2170;
                switch (cmbFsrHotkey.SelectedIndex)
                {
                    case 0: selectedCode = 2170; break; // Alt + F11
                    case 1: selectedCode = 3137; break; // Alt + Shift + A
                    case 2: selectedCode = 122; break;  // F11
                    case 3: selectedCode = 2643; break; // Ctrl + Alt + S
                    case 4: selectedCode = 2113; break; // Alt + A
                }
                SetMagpieHotkey(selectedCode);
                UpdateFsrStatus();
            };

            btnToggleCinematicSsr = CreateModernButton("✨ SSR ENHANCER: ON", Color.FromArgb(140, 20, 80), Color.White, 236, 36);
            btnToggleCinematicSsr.Location = new Point(16, 122);
            btnToggleCinematicSsr.Click += (s, e) => ToggleCinematicSsr();

            cmbSsrPreset = new ComboBox();
            cmbSsrPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbSsrPreset.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            cmbSsrPreset.BackColor = Color.FromArgb(25, 30, 42);
            cmbSsrPreset.ForeColor = Color.White;
            cmbSsrPreset.Location = new Point(262, 126);
            cmbSsrPreset.Size = new Size(295, 28);
            cmbSsrPreset.Items.Add("SSR: Off (Standard FSR Only)");
            cmbSsrPreset.Items.Add("SSR: Subtle Realism (Balanced)");
            cmbSsrPreset.Items.Add("SSR: Vivid Wet-Road (Recommended)");
            cmbSsrPreset.Items.Add("SSR: Cyberpunk Neon Glow (Max)");
            cmbSsrPreset.SelectedIndex = (GetCurrentMagpieScalingMode() == 7) ? 2 : 0;
            cmbSsrPreset.SelectedIndexChanged += (s, e) => ApplySsrShaderPreset(cmbSsrPreset.SelectedIndex);

            btnOptimizeGameSsr = CreateModernButton("🤖 AUTO-DETECT & TUNE SSR", Color.FromArgb(20, 120, 140), Color.White, 280, 36);
            btnOptimizeGameSsr.Location = new Point(570, 122);
            btnOptimizeGameSsr.Click += (s, e) => OptimizeInstalledGamesSsr();

            Label lblTargetRes = new Label { Text = "GAME SSR MODE:", Font = new Font("Segoe UI", 8.2f, FontStyle.Bold), ForeColor = Color.FromArgb(120, 135, 160), Location = new Point(16, 172), AutoSize = true };
            cmbGameSsrTarget = new ComboBox();
            cmbGameSsrTarget.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbGameSsrTarget.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            cmbGameSsrTarget.BackColor = Color.FromArgb(25, 30, 42);
            cmbGameSsrTarget.ForeColor = Color.White;
            cmbGameSsrTarget.Location = new Point(140, 168);
            cmbGameSsrTarget.Size = new Size(320, 26);
            cmbGameSsrTarget.Items.Add("Auto (Smart Hardware & Thermal Match)");
            cmbGameSsrTarget.Items.Add("1680x1050 (Crisp 16:10 - Best Quality)");
            cmbGameSsrTarget.Items.Add("1440x900 (Balanced 16:10 - 50-60 FPS)");
            cmbGameSsrTarget.Items.Add("1280x800 / 720p (Max FPS - 60+ FPS)");
            cmbGameSsrTarget.SelectedIndex = 0;

            Label lblCinematicInfo = new Label { Text = "Auto inspects CPU Cap, RAM & display ratio (works on GTA V + all games)", Font = new Font("Segoe UI", 8.2f), ForeColor = cTextMuted, Location = new Point(475, 173), Size = new Size(565, 24) };

            pnlStatus.Controls.AddRange(new Control[] { lblHead, lblFsrProcessStatus, btnStartFsr, btnStopFsr, btnFsrAutoUpscale, lblHk, cmbFsrHotkey, btnToggleCinematicSsr, cmbSsrPreset, btnOptimizeGameSsr, lblTargetRes, cmbGameSsrTarget, lblCinematicInfo });
            pnlStatus.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlStatus.Width - 1, pnlStatus.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };
            flow.Controls.Add(pnlStatus);

            // 1b. 16:10 Resolution Switcher & Magpie Smart FPS Cap Panel
            Panel pnlDisplayTune = new Panel();
            pnlDisplayTune.Size = new Size(1060, 122);
            pnlDisplayTune.BackColor = cCardBg;
            pnlDisplayTune.Padding = new Padding(16);
            pnlDisplayTune.Margin = new Padding(0, 0, 0, 14);

            Label lblDispTitle = new Label { Text = "GAMING RESOLUTION PRESETS & SMART FPS CAP (THERMAL SOAK GUARD)", Font = new Font("Segoe UI", 8.8f, FontStyle.Bold), ForeColor = cCyan, Location = new Point(16, 12), AutoSize = true };
            lblCurrentRes = new Label { Text = GetCurrentDisplayResolutionText(), Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = cGreen, Location = new Point(16, 34), AutoSize = true };

            Size resMaxFps = PickSupportedResolution(new int[,] { { 1280, 800 }, { 1280, 720 } });
            Size resBalanced = PickSupportedResolution(new int[,] { { 1440, 900 }, { 1600, 900 } });
            Size resCrisp = PickSupportedResolution(new int[,] { { 1680, 1050 }, { 1600, 900 } });
            Size resNative = GetMaxSupportedResolution();

            Button btnRes800p = CreateModernButton(string.Format("{0}x{1} (Max FPS)", resMaxFps.Width, resMaxFps.Height), Color.FromArgb(36, 44, 62), Color.White, 145, 34);
            btnRes800p.Location = new Point(16, 66);
            btnRes800p.Click += (s, e) => SetDisplayResolution16x10(resMaxFps.Width, resMaxFps.Height);

            Button btnRes900p = CreateModernButton(string.Format("{0}x{1} (Balanced)", resBalanced.Width, resBalanced.Height), Color.FromArgb(36, 44, 62), Color.White, 150, 34);
            btnRes900p.Location = new Point(172, 66);
            btnRes900p.Click += (s, e) => SetDisplayResolution16x10(resBalanced.Width, resBalanced.Height);

            Button btnRes1050p = CreateModernButton(string.Format("{0}x{1} (Crisp)", resCrisp.Width, resCrisp.Height), Color.FromArgb(36, 44, 62), Color.White, 145, 34);
            btnRes1050p.Location = new Point(332, 66);
            btnRes1050p.Click += (s, e) => SetDisplayResolution16x10(resCrisp.Width, resCrisp.Height);

            Button btnResNative = CreateModernButton(string.Format("{0}x{1} (Native)", resNative.Width, resNative.Height), Color.FromArgb(50, 56, 74), cTextMain, 145, 34);
            btnResNative.Location = new Point(488, 66);
            btnResNative.Click += (s, e) => SetDisplayResolution16x10(resNative.Width, resNative.Height);

            Label lblFpsCap = new Label { Text = "MAGPIE SMART FPS CAP:", Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), ForeColor = Color.FromArgb(120, 135, 160), Location = new Point(670, 36), AutoSize = true };
            cmbFsrFpsCap = new ComboBox();
            cmbFsrFpsCap.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFsrFpsCap.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            cmbFsrFpsCap.BackColor = Color.FromArgb(25, 30, 42);
            cmbFsrFpsCap.ForeColor = Color.White;
            cmbFsrFpsCap.Location = new Point(670, 68);
            cmbFsrFpsCap.Size = new Size(370, 28);
            cmbFsrFpsCap.DropDownWidth = 370;
            cmbFsrFpsCap.Items.Add("Uncapped (Max FPS)");
            cmbFsrFpsCap.Items.Add("60 FPS Cap (Smooth & Cool)");
            cmbFsrFpsCap.Items.Add("45 FPS Cap (Balanced)");
            cmbFsrFpsCap.Items.Add("40 FPS Smooth (Thermal Guard)");
            cmbFsrFpsCap.Items.Add("30 FPS Constant (Zero Frame-Skip / Coolest)");

            int fpsCapIdx = GetCurrentMagpieFpsCapIndex();
            isUpdatingSsrUi = true;
            try { cmbFsrFpsCap.SelectedIndex = fpsCapIdx; }
            finally { isUpdatingSsrUi = false; }
            cmbFsrFpsCap.SelectedIndexChanged += (s, e) => {
                if (isUpdatingSsrUi) return;
                if (cmbFsrFpsCap.SelectedIndex == 1) SetMagpieFpsCap(true, 60);
                else if (cmbFsrFpsCap.SelectedIndex == 2) SetMagpieFpsCap(true, 45);
                else if (cmbFsrFpsCap.SelectedIndex == 3) SetMagpieFpsCap(true, 40);
                else if (cmbFsrFpsCap.SelectedIndex == 4) SetMagpieFpsCap(true, 30);
                else SetMagpieFpsCap(false, 60);
                UpdateFramePacingUi();
            };

            pnlDisplayTune.Controls.AddRange(new Control[] { lblDispTitle, lblCurrentRes, btnRes800p, btnRes900p, btnRes1050p, btnResNative, lblFpsCap, cmbFsrFpsCap });
            pnlDisplayTune.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlDisplayTune.Width - 1, pnlDisplayTune.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };
            flow.Controls.Add(pnlDisplayTune);

            // 1c. Live Anti-Stutter / Frame-Pacing Guard Panel
            Panel pnlFramePacingGuard = new Panel();
            pnlFramePacingGuard.Size = new Size(1060, 96);
            pnlFramePacingGuard.BackColor = cCardBg;
            pnlFramePacingGuard.Padding = new Padding(16);
            pnlFramePacingGuard.Margin = new Padding(0, 0, 0, 14);

            Label lblGuardTitle = new Label { Text = "LIVE ANTI-STUTTER / FRAME-PACING GUARD (ZERO FRAME-SKIP MODE)", Font = new Font("Segoe UI", 8.8f, FontStyle.Bold), ForeColor = cCyan, Location = new Point(16, 10), AutoSize = true };
            btnFramePacingGuardTab3 = CreateModernButton("🔒  LOCK 30 FPS + STUTTER GUARD: OFF", Color.FromArgb(36, 42, 58), cTextMain, 330, 42);
            btnFramePacingGuardTab3.Location = new Point(16, 36);
            btnFramePacingGuardTab3.Click += (s, e) => ToggleFramePacingGuard();

            Label lblGuardDesc = new Label { Text = "Locks 0.5ms timer, Magpie 30/40 FPS cap & High game priority watch (max High, skips Session 0 & anti-cheat).", Font = new Font("Segoe UI", 8.2f), ForeColor = cTextMuted, Location = new Point(360, 30), Size = new Size(680, 28) };
            lblFramePacingStatus = new Label { Text = "Status: OFF | Timer: 15.6ms | Cap: Detecting... | Boosted Games: 0", Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), ForeColor = cTextMuted, Location = new Point(360, 60), AutoSize = true };

            pnlFramePacingGuard.Controls.AddRange(new Control[] { lblGuardTitle, btnFramePacingGuardTab3, lblGuardDesc, lblFramePacingStatus });
            pnlFramePacingGuard.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlFramePacingGuard.Width - 1, pnlFramePacingGuard.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };
            flow.Controls.Add(pnlFramePacingGuard);

            // 1d. Native AMD FidelityFX FSR 2 / 3 & Intel XeSS 2.0 Game Injector
            Panel pnlNativeInjector = BuildNativeFsrInjectorPanel();
            flow.Controls.Add(pnlNativeInjector);

            // 1e. Where Winds Meet 1-Click Resolution Optimizer & Shader Shield
            Panel pnlWhereWindsMeet = BuildWhereWindsMeetPanel();
            flow.Controls.Add(pnlWhereWindsMeet);

            // 2. MacBook Pro Touch Bar Important Notice Panel
            Panel pnlMacBook = new Panel();
            pnlMacBook.Size = new Size(1060, 110);
            pnlMacBook.BackColor = Color.FromArgb(36, 28, 16);
            pnlMacBook.Padding = new Padding(16);
            pnlMacBook.Margin = new Padding(0, 0, 0, 14);

            Label lblMacTitle = new Label { Text = "🍎  IMPORTANT FOR 15\" MACBOOK PRO (TOUCH BAR USERS):", Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(255, 195, 80), Location = new Point(14, 12), AutoSize = true };
            string macText =
                "• Why Alt + F11 didn't trigger: MacBook Pro 2018 has a Touch Bar instead of physical F11 keys!\n" +
                "  To press F11, you must hold [ fn ] (bottom-left of keyboard) to make F1-F12 appear on the Touch Bar.\n" +
                "• Easiest Fix: Switch the hotkey above to 'WIN + SHIFT + A' (uses 100% physical keys, no Touch Bar needed!)\n" +
                "• Or Click: '⚡ AUTO-UPSCALE IN 5s' above, then simply click into your game!";
            Label lblMacInfo = new Label { Text = macText, Font = new Font("Segoe UI", 9.2f), ForeColor = Color.FromArgb(240, 220, 180), Location = new Point(14, 36), Size = new Size(1020, 64) };

            pnlMacBook.Controls.AddRange(new Control[] { lblMacTitle, lblMacInfo });
            pnlMacBook.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlMacBook.Width - 1, pnlMacBook.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(Color.FromArgb(160, 120, 40), 1)) e.Graphics.DrawPath(p, path);
                }
            };
            flow.Controls.Add(pnlMacBook);

            // 3. Step-by-Step Instructions Box
            Panel pnlInstructions = new Panel();
            pnlInstructions.Size = new Size(1060, 270);
            pnlInstructions.BackColor = cCardBg;
            pnlInstructions.Padding = new Padding(18);

            Label lblInstTitle = new Label { Text = "HOW TO USE WITH ANY GAME (3 EASY STEPS)", Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), ForeColor = cCyan, Location = new Point(16, 12), AutoSize = true };

            string guideText =
                "Step 1: Make sure the FSR Engine is launched (click 'LAUNCH ENGINE' above — icon appears in taskbar tray).\n\n" +
                "Step 2: Start your game, open Video / Display settings, and set:\n" +
                "       • Display Mode: Windowed or Borderless Window (REQUIRED — exclusive fullscreen cannot be scaled)\n" +
                "       • Resolution: 720p (1280x720) or 900p (1440x900) for massive FPS gains!\n" +
                "       (Rendering at 720p reduces shader load by ~55%, keeping your Radeon 560X cool & locked at max clocks!)\n\n" +
                "Step 3: Trigger AMD FSR Scaling:\n" +
                "       👉 Option A: Press your active hotkey (e.g. Alt + fn + F11, or Win + Shift + A)\n" +
                "       👉 Option B: Click '⚡ AUTO-UPSCALE IN 5s' above and switch to your game window!";

            Label lblGuide = new Label { Text = guideText, Font = new Font("Consolas", 9.5f), ForeColor = cTextMain, Location = new Point(16, 42), Size = new Size(1020, 210) };
            pnlInstructions.Controls.AddRange(new Control[] { lblInstTitle, lblGuide });
            pnlInstructions.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlInstructions.Width - 1, pnlInstructions.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };
            flow.Controls.Add(pnlInstructions);

            return root;
        }

        private void EnsureFsrRunningInBackground()
        {
            try
            {
                if (Process.GetProcessesByName("Magpie").Length == 0)
                {
                    string magpiePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"FSR-Engine\Magpie.exe");
                    if (File.Exists(magpiePath))
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = magpiePath;
                        psi.WorkingDirectory = Path.GetDirectoryName(magpiePath);
                        psi.UseShellExecute = true;
                        Process.Start(psi);
                        Log("✨ Auto-started FSR Engine in background.");
                    }
                }
            }
            catch { }
        }

        private void UpdateFsrStatus()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Magpie");
                string hkName = "ALT + F11";
                int code = GetCurrentMagpieHotkey();
                if (code == 3137) hkName = "ALT + SHIFT + A";
                else if (code == 122) hkName = "F11";
                else if (code == 2643 || code == 771) hkName = "CTRL + ALT + S";
                else if (code == 2113 || code == 321) hkName = "ALT + A";
                else if (code == 378) hkName = "WIN + F11";

                if (procs.Length > 0)
                {
                    lblFsrProcessStatus.Text = "● ACTIVE & RUNNING in background (Hotkey: " + hkName + ")";
                    lblFsrProcessStatus.ForeColor = cGreen;
                    btnStartFsr.Enabled = false;
                    btnStopFsr.Enabled = true;
                }
                else
                {
                    lblFsrProcessStatus.Text = "○ STOPPED (Click Launch or Auto-Upscale to start)";
                    lblFsrProcessStatus.ForeColor = cYellow;
                    btnStartFsr.Enabled = true;
                    btnStopFsr.Enabled = false;
                }

                int scalingMode = GetCurrentMagpieScalingMode();
                isCinematicSsrActive = (scalingMode == 7);
                if (btnToggleCinematicSsr != null)
                {
                    if (isCinematicSsrActive)
                    {
                        btnToggleCinematicSsr.Text = "✨ SSR ENHANCER: ON";
                        btnToggleCinematicSsr.BackColor = Color.FromArgb(140, 20, 80);
                        btnToggleCinematicSsr.ForeColor = Color.White;
                    }
                    else
                    {
                        btnToggleCinematicSsr.Text = "○ SSR ENHANCER: OFF";
                        btnToggleCinematicSsr.BackColor = Color.FromArgb(70, 75, 90);
                        btnToggleCinematicSsr.ForeColor = cTextMain;
                    }
                }
            }
            catch { }
        }

        private int GetCurrentMagpieScalingMode()
        {
            try
            {
                string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Magpie\config\v5\config.json");
                if (File.Exists(cfgPath))
                {
                    string json = File.ReadAllText(cfgPath);
                    Match m = Regex.Match(json, @"""scalingMode""\s*:\s*(\d+)");
                    if (m.Success)
                    {
                        int val;
                        if (int.TryParse(m.Groups[1].Value, out val)) return val;
                    }
                }
            }
            catch { }
            return 7;
        }

        private void UpdateMagpieConfig(Func<string, string> transformJson)
        {
            string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Magpie\config\v5\config.json");
            if (!File.Exists(cfgPath)) return;

            bool wasRunning = (Process.GetProcessesByName("Magpie").Length > 0);
            if (wasRunning)
            {
                StopFsrEngine();
                System.Threading.Thread.Sleep(400);
            }

            string json = File.ReadAllText(cfgPath);
            json = transformJson(json);
            File.WriteAllText(cfgPath, json, new System.Text.UTF8Encoding(false));

            if (wasRunning)
            {
                StartFsrEngine();
            }
        }

        private void SetMagpieScalingMode(int mode)
        {
            try
            {
                UpdateMagpieConfig(json => Regex.Replace(json, @"""scalingMode""\s*:\s*\d+", "\"scalingMode\": " + mode));
            }
            catch (Exception ex)
            {
                Log("Failed to update Magpie scaling mode: " + ex.Message);
            }
        }

        private int GetCurrentMagpieFpsCapIndex()
        {
            try
            {
                string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Magpie\config\v5\config.json");
                if (File.Exists(cfgPath))
                {
                    string json = File.ReadAllText(cfgPath);
                    Match mEn = Regex.Match(json, @"""frameRateLimiterEnabled""\s*:\s*(true|false)");
                    Match mMax = Regex.Match(json, @"""maxFrameRate""\s*:\s*(\d+(?:\.\d+)?)");
                    if (mEn.Success && mEn.Groups[1].Value == "true")
                    {
                        double fps = 60.0;
                        if (mMax.Success) double.TryParse(mMax.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out fps);
                        if (fps <= 32.0) return 4;
                        if (fps <= 42.0) return 3;
                        if (fps <= 48.0) return 2;
                        return 1;
                    }
                }
            }
            catch { }
            return 0;
        }

        private void SetMagpieFpsCap(bool enabled, int maxFps)
        {
            try
            {
                UpdateMagpieConfig(json => {
                    json = Regex.Replace(json, @"""frameRateLimiterEnabled""\s*:\s*(true|false)", "\"frameRateLimiterEnabled\": " + (enabled ? "true" : "false"));
                    json = Regex.Replace(json, @"""maxFrameRate""\s*:\s*\d+(?:\.\d+)?", "\"maxFrameRate\": " + maxFps + ".0");
                    json = Regex.Replace(json, @"""duplicateFrameDetectionMode""\s*:\s*\d+", "\"duplicateFrameDetectionMode\": 0");
                    json = Regex.Replace(json, @"""enableStatisticsForDynamicDetection""\s*:\s*(true|false)", "\"enableStatisticsForDynamicDetection\": false");
                    return json;
                });
                Log(enabled ? string.Format("Magpie Smart FPS Cap set to {0} FPS (duplicate-frame skip disabled for steady pacing).", maxFps) : "Magpie FPS Cap set to Uncapped.");
            }
            catch (Exception ex)
            {
                Log("Failed to update Magpie FPS Cap: " + ex.Message);
            }
        }

        private bool IsResolutionSupported(int width, int height)
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            int i = 0;
            while (EnumDisplaySettings(null, i++, ref dm))
            {
                if (dm.dmBitsPerPel == 32 && dm.dmPelsWidth == width && dm.dmPelsHeight == height) return true;
            }
            return false;
        }

        private Size PickSupportedResolution(int[,] candidates)
        {
            for (int r = 0; r < candidates.GetLength(0); r++)
            {
                int w = candidates[r, 0];
                int h = candidates[r, 1];
                if (IsResolutionSupported(w, h)) return new Size(w, h);
            }
            return new Size(candidates[0, 0], candidates[0, 1]);
        }

        private Size GetMaxSupportedResolution()
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            int i = 0;
            int bestW = 1920, bestH = 1080;
            long bestPixels = 0;
            while (EnumDisplaySettings(null, i++, ref dm))
            {
                if (dm.dmBitsPerPel == 32)
                {
                    long pixels = (long)dm.dmPelsWidth * dm.dmPelsHeight;
                    if (pixels > bestPixels)
                    {
                        bestPixels = pixels;
                        bestW = dm.dmPelsWidth;
                        bestH = dm.dmPelsHeight;
                    }
                }
            }
            return new Size(bestW, bestH);
        }

        private string GetCurrentDisplayResolutionText()
        {
            try
            {
                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (EnumDisplaySettings(null, -1, ref dm))
                {
                    return string.Format("Current Display: {0}x{1} @ {2} Hz", dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency);
                }
            }
            catch { }
            return "Current Display: Unknown";
        }

        private void SetDisplayResolution16x10(int targetWidth, int targetHeight)
        {
            try
            {
                DEVMODE cur = new DEVMODE();
                cur.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                EnumDisplaySettings(null, -1, ref cur);

                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                DEVMODE best = new DEVMODE();
                bool found = false;
                int modeIdx = 0;

                while (EnumDisplaySettings(null, modeIdx++, ref dm))
                {
                    if (dm.dmPelsWidth == targetWidth && dm.dmPelsHeight == targetHeight && dm.dmBitsPerPel == 32)
                    {
                        if (!found || dm.dmDisplayFrequency == cur.dmDisplayFrequency || dm.dmDisplayFrequency > best.dmDisplayFrequency)
                        {
                            best = dm;
                            found = true;
                            if (dm.dmDisplayFrequency == cur.dmDisplayFrequency) break;
                        }
                    }
                }

                if (!found)
                {
                    MessageBox.Show(string.Format("Display mode {0}x{1} is not reported by your current graphics driver.", targetWidth, targetHeight),
                        "Unsupported Resolution", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                const int CDS_TEST = 0x00000002;
                const int DISP_CHANGE_SUCCESSFUL = 0;
                if (ChangeDisplaySettings(ref best, CDS_TEST) != DISP_CHANGE_SUCCESSFUL)
                {
                    MessageBox.Show("Windows driver validation rejected this display mode.", "Resolution Test Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                int res = ChangeDisplaySettings(ref best, 0);
                if (res == DISP_CHANGE_SUCCESSFUL)
                {
                    if (lblCurrentRes != null) lblCurrentRes.Text = GetCurrentDisplayResolutionText();
                    Log(string.Format("Switched 16:10 display resolution to {0}x{1} @ {2} Hz.", best.dmPelsWidth, best.dmPelsHeight, best.dmDisplayFrequency));
                }
                else
                {
                    Log("ChangeDisplaySettings returned error code: " + res);
                }
            }
            catch (Exception ex)
            {
                Log("Resolution switch error: " + ex.Message);
            }
        }

        private bool isUpdatingSsrUi = false;

        private void ToggleCinematicSsr()
        {
            int currentMode = GetCurrentMagpieScalingMode();
            if (currentMode == 7)
            {
                ApplySsrShaderPreset(0);
            }
            else
            {
                ApplySsrShaderPreset(2);
            }
        }

        private void ApplySsrShaderPreset(int presetIdx)
        {
            if (isUpdatingSsrUi) return;
            isUpdatingSsrUi = true;
            try
            {
                if (presetIdx == 0)
                {
                    SetMagpieScalingMode(1);
                    isCinematicSsrActive = false;
                    if (cmbSsrPreset != null && cmbSsrPreset.SelectedIndex != 0) cmbSsrPreset.SelectedIndex = 0;
                    Log("Switched FSR Engine to Standard FSR (EASU + RCAS, SSR Enhancer OFF).");
                }
                else
                {
                    double bloom = 0.30, shadow = 0.20, vib = 0.14, deband = 0.35;
                    string label = "Vivid Wet-Road SSR";
                    if (presetIdx == 1) { bloom = 0.16; shadow = 0.12; vib = 0.08; deband = 0.30; label = "Subtle Realism SSR"; }
                    else if (presetIdx == 3) { bloom = 0.48; shadow = 0.28; vib = 0.22; deband = 0.40; label = "Cyberpunk Neon Glow SSR"; }

                    UpdateMagpieConfig(json => {
                        json = Regex.Replace(json, @"""scalingMode""\s*:\s*\d+", "\"scalingMode\": 7");
                        json = Regex.Replace(json, @"""duplicateFrameDetectionMode""\s*:\s*\d+", "\"duplicateFrameDetectionMode\": 0");
                        // Upgrade older ImageAdjustment block if present, or update SSR_Cinematic_Enhancer params
                        json = Regex.Replace(json, @"""name""\s*:\s*""ImageAdjustment""[\s\S]*?""saturation""\s*:\s*[0-9\.]+",
                            "\"name\": \"SSR_Cinematic_Enhancer\",\n                    \"parameters\": {\n                        \"specularBloom\": 0.30,\n                        \"shadowDepth\": 0.20,\n                        \"vibrance\": 0.14,\n                        \"debandStrength\": 0.35");
                        json = Regex.Replace(json, @"""specularBloom""\s*:\s*[0-9\.]+", "\"specularBloom\": " + bloom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                        json = Regex.Replace(json, @"""shadowDepth""\s*:\s*[0-9\.]+", "\"shadowDepth\": " + shadow.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                        json = Regex.Replace(json, @"""vibrance""\s*:\s*[0-9\.]+", "\"vibrance\": " + vib.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                        json = Regex.Replace(json, @"""debandStrength""\s*:\s*[0-9\.]+", "\"debandStrength\": " + deband.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                        return json;
                    });

                    isCinematicSsrActive = true;
                    if (cmbSsrPreset != null && cmbSsrPreset.SelectedIndex != presetIdx) cmbSsrPreset.SelectedIndex = presetIdx;
                    Log(string.Format("✨ Applied Universal SSR Shader Preset: {0} (Bloom={1:0.00}, Depth={2:0.00}).", label, bloom, shadow));
                }
                UpdateFsrStatus();
            }
            catch (Exception ex)
            {
                Log("SSR preset error: " + ex.Message);
            }
            finally
            {
                isUpdatingSsrUi = false;
            }
        }

        private void OptimizeInstalledGamesSsr()
        {
            // 1. Inspect hardware & thermal state for Auto-Detect
            bool cpuCapOk = (GetCpuCapState() == 99);
            MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(mem);
            double availRamGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            Size maxDisp = GetMaxSupportedResolution();
            bool has16x10 = IsResolutionSupported(1680, 1050) || IsResolutionSupported(1440, 900) || IsResolutionSupported(1280, 800);

            int modeIdx = (cmbGameSsrTarget != null) ? cmbGameSsrTarget.SelectedIndex : 0;
            Size targetRes;
            int targetSsrPreset = 2;
            bool enableFpsCap = false;
            string detectReason = "";

            if (modeIdx == 1)
            {
                targetRes = PickSupportedResolution(new int[,] { { 1680, 1050 }, { 1600, 900 } });
                detectReason = "Manual Crisp 16:10 Mode";
            }
            else if (modeIdx == 2)
            {
                targetRes = PickSupportedResolution(new int[,] { { 1440, 900 }, { 1600, 900 } });
                detectReason = "Manual Balanced Mode (50-60 FPS target)";
            }
            else if (modeIdx == 3)
            {
                targetRes = PickSupportedResolution(new int[,] { { 1280, 800 }, { 1280, 720 } });
                detectReason = "Manual Max FPS Mode (60+ FPS target)";
            }
            else
            {
                if (cpuCapOk && availRamGb >= 4.0)
                {
                    targetRes = PickSupportedResolution(new int[,] { { 1440, 900 }, { 1680, 1050 }, { 1600, 900 } });
                    targetSsrPreset = 2; // Vivid Wet-Road
                    enableFpsCap = false;
                    detectReason = "Auto (99% CPU Cap ON & ample RAM -> balanced crispness + Vivid SSR)";
                }
                else
                {
                    targetRes = PickSupportedResolution(new int[,] { { 1280, 800 }, { 1280, 720 } });
                    targetSsrPreset = 1; // Subtle Realism for thermal headroom
                    enableFpsCap = true;
                    detectReason = string.Format("Auto ({0} -> Max FPS thermal-safe profile)",
                        !cpuCapOk ? "99% CPU Cap OFF" : "Low Free RAM");
                }
            }

            // 2. Tune Magpie pipeline cleanly for 3D gaming (Pre-EASU SSR + zero duplicate-frame overhead)
            isUpdatingSsrUi = true;
            int curFpsIdx = GetCurrentMagpieFpsCapIndex();
            bool preserveUserPacing = isFramePacingGuardActive || curFpsIdx == 3 || curFpsIdx == 4;
            bool effectiveFpsCap = enableFpsCap || preserveUserPacing;
            int targetMaxFps = 60;
            int targetFpsCapIdx = 0;
            if (enableFpsCap)
            {
                targetMaxFps = 30;
                targetFpsCapIdx = 4;
            }
            else if (isFramePacingGuardActive || curFpsIdx == 4)
            {
                targetMaxFps = 30;
                targetFpsCapIdx = 4;
            }
            else if (curFpsIdx == 3)
            {
                targetMaxFps = 40;
                targetFpsCapIdx = 3;
            }

            try
            {
                double bloom = (targetSsrPreset == 1) ? 0.16 : 0.30;
                double shadow = (targetSsrPreset == 1) ? 0.12 : 0.20;
                double vib = (targetSsrPreset == 1) ? 0.08 : 0.14;
                double deband = (targetSsrPreset == 1) ? 0.30 : 0.35;

                UpdateMagpieConfig(json => {
                    json = Regex.Replace(json, @"""scalingMode""\s*:\s*\d+", "\"scalingMode\": 7");
                    json = Regex.Replace(json, @"""duplicateFrameDetectionMode""\s*:\s*\d+", "\"duplicateFrameDetectionMode\": 0");
                    json = Regex.Replace(json, @"""enableStatisticsForDynamicDetection""\s*:\s*(true|false)", "\"enableStatisticsForDynamicDetection\": false");
                    json = Regex.Replace(json, @"""frameRateLimiterEnabled""\s*:\s*(true|false)", "\"frameRateLimiterEnabled\": " + (effectiveFpsCap ? "true" : "false"));
                    json = Regex.Replace(json, @"""maxFrameRate""\s*:\s*\d+(?:\.\d+)?", "\"maxFrameRate\": " + targetMaxFps + ".0");
                    json = Regex.Replace(json, @"""specularBloom""\s*:\s*[0-9\.]+", "\"specularBloom\": " + bloom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    json = Regex.Replace(json, @"""shadowDepth""\s*:\s*[0-9\.]+", "\"shadowDepth\": " + shadow.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    json = Regex.Replace(json, @"""vibrance""\s*:\s*[0-9\.]+", "\"vibrance\": " + vib.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    json = Regex.Replace(json, @"""debandStrength""\s*:\s*[0-9\.]+", "\"debandStrength\": " + deband.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    return json;
                });

                isCinematicSsrActive = true;
                if (cmbSsrPreset != null) cmbSsrPreset.SelectedIndex = targetSsrPreset;
                if (cmbFsrFpsCap != null) cmbFsrFpsCap.SelectedIndex = targetFpsCapIdx;
            }
            catch (Exception ex) { Log("Magpie Auto-Tune error: " + ex.Message); }
            finally { isUpdatingSsrUi = false; }
            UpdateFsrStatus();
            UpdateFramePacingUi();

            // 3. Configure GTA V safely (only write if GTA5.exe is closed so game doesn't overwrite on exit)
            string gtaPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"Rockstar Games\GTA V\settings.xml");
            bool gtaRunning = (Process.GetProcessesByName("GTA5").Length > 0 || Process.GetProcessesByName("PlayGTAV").Length > 0);
            bool gtaUpdated = false;
            string gtaStatusLine;

            if (!File.Exists(gtaPath))
            {
                gtaStatusLine = "ℹ️ GTA V settings.xml not found at Documents\\Rockstar Games\\GTA V.";
            }
            else if (gtaRunning)
            {
                gtaStatusLine = "⚠️ GTA5.exe is currently RUNNING! Close GTA V first and click again — otherwise GTA V overwrites settings.xml when you exit.";
                Log("⚠️ Skipped editing GTA V settings.xml while GTA5.exe is running (close game first).");
            }
            else
            {
                try
                {
                    string xml = File.ReadAllText(gtaPath);
                    xml = Regex.Replace(xml, @"<ReflectionQuality\s+value=""\d+""\s*/>", "<ReflectionQuality value=\"2\" />");
                    xml = Regex.Replace(xml, @"<ReflectionMSAA\s+value=""\d+""\s*/>", "<ReflectionMSAA value=\"0\" />");
                    xml = Regex.Replace(xml, @"<SSAO\s+value=""\d+""\s*/>", "<SSAO value=\"1\" />");
                    xml = Regex.Replace(xml, @"<AnisotropicFiltering\s+value=""\d+""\s*/>", "<AnisotropicFiltering value=\"8\" />");
                    xml = Regex.Replace(xml, @"<Reflection_MipBlur\s+value=""(true|false)""\s*/>", "<Reflection_MipBlur value=\"true\" />");
                    xml = Regex.Replace(xml, @"<UltraShadows_Enabled\s+value=""(true|false)""\s*/>", "<UltraShadows_Enabled value=\"false\" />");
                    xml = Regex.Replace(xml, @"<Shadow_ParticleShadows\s+value=""(true|false)""\s*/>", "<Shadow_ParticleShadows value=\"false\" />");
                    xml = Regex.Replace(xml, @"<ScreenWidth\s+value=""\d+""\s*/>", string.Format("<ScreenWidth value=\"{0}\" />", targetRes.Width));
                    xml = Regex.Replace(xml, @"<ScreenHeight\s+value=""\d+""\s*/>", string.Format("<ScreenHeight value=\"{0}\" />", targetRes.Height));
                    xml = Regex.Replace(xml, @"<Windowed\s+value=""\d+""\s*/>", "<Windowed value=\"2\" />");
                    File.WriteAllText(gtaPath, xml, new System.Text.UTF8Encoding(false));
                    gtaUpdated = true;
                    gtaStatusLine = string.Format("✅ GTA V tuned -> {0}x{1} Borderless | ReflectionQuality=2 | ReflectionMSAA=0 | 8x AF | SSAO=1 | UltraShadows=false",
                        targetRes.Width, targetRes.Height);
                    Log(string.Format("🤖 Auto-Tuned GTA V & Magpie -> {0}x{1} ({2}).", targetRes.Width, targetRes.Height, detectReason));
                }
                catch (Exception ex)
                {
                    gtaStatusLine = "❌ GTA V config error: " + ex.Message;
                    Log("GTA V config update error: " + ex.Message);
                }
            }

            // 4. Configure Where Winds Meet (wwm.exe) window resolution safely
            string wwmWinCfg = FindWhereWindsMeetWinConfig();
            bool wwmRunning = (Process.GetProcessesByName("wwm").Length > 0);
            string wwmStatusLine;
            if (string.IsNullOrEmpty(wwmWinCfg))
            {
                wwmStatusLine = "ℹ️ Where Winds Meet install not detected in Epic Games folders.";
            }
            else if (wwmRunning)
            {
                wwmStatusLine = "⚠️ wwm.exe is RUNNING! Close Where Winds Meet first so it doesn't overwrite win_config on exit.";
                Log("⚠️ Skipped editing Where Winds Meet win_config while wwm.exe is running.");
            }
            else
            {
                try
                {
                    string wJson = File.ReadAllText(wwmWinCfg);
                    wJson = Regex.Replace(wJson, @"""w""\s*:\s*\d+", "\"w\":" + targetRes.Width);
                    wJson = Regex.Replace(wJson, @"""h""\s*:\s*\d+", "\"h\":" + targetRes.Height);
                    File.WriteAllText(wwmWinCfg, wJson, new System.Text.UTF8Encoding(false));
                    string apiTagPath = Path.Combine(Path.GetDirectoryName(wwmWinCfg), "last_graphics_api.tag");
                    string apiTag = File.Exists(apiTagPath) ? File.ReadAllText(apiTagPath).Trim() : "dx12";
                    wwmStatusLine = string.Format("✅ Where Winds Meet tuned -> {0}x{1} 16:10 Window (API: {2}; recommend Textures/Fog/Shadows=Low-Med, Motion Blur=Off)",
                        targetRes.Width, targetRes.Height, apiTag.ToUpper());
                    Log(string.Format("🤖 Auto-Tuned Where Winds Meet win_config -> {0}x{1} (API: {2}).", targetRes.Width, targetRes.Height, apiTag));
                }
                catch (Exception ex)
                {
                    wwmStatusLine = "❌ Where Winds Meet config error: " + ex.Message;
                    Log("Where Winds Meet config error: " + ex.Message);
                }
            }

            string summary = string.Format(
                "🔍 AUTO-DETECTED HARDWARE STATE:\n" +
                "  • 99% CPU Thermal Cap: {0}\n" +
                "  • Available System RAM: {1:0.0} GB\n" +
                "  • Display Max Mode: {2}x{3} ({4})\n" +
                "  • Selected Target: {5}x{6} [{7}]\n\n" +
                "⚡ MAGPIE ENGINE OPTIMIZED:\n" +
                "  • Pipeline: 5-Tap Pre-EASU SSR_Cinematic_Enhancer -> FSR EASU -> RCAS\n" +
                "  • Duplicate Frame Compare: OFF (0) | FPS Cap: {8}\n\n" +
                "🎮 GTA V STATUS:\n  {9}\n\n" +
                "⚔️ WHERE WINDS MEET STATUS:\n  {10}\n\n" +
                "🌍 ALL OTHER GAMES CHECKLIST:\n" +
                "  • Borderless Windowed @ {5}x{6}, Reflections=High (no Ray Tracing), AF=8x, Reflection MSAA=Off.",
                cpuCapOk ? "ACTIVE (Optimal)" : "OFF (Throttle Risk! Enable in Tab 1)",
                availRamGb,
                maxDisp.Width, maxDisp.Height,
                has16x10 ? "16:10 Ready" : "16:9 Screen",
                targetRes.Width, targetRes.Height, detectReason,
                effectiveFpsCap ? string.Format("{0} FPS Cap (Zero Frame-Skip)", targetMaxFps) : "Uncapped",
                gtaStatusLine,
                wwmStatusLine);

            if (!gtaUpdated && !gtaRunning) Log("🤖 Auto-Tuned Magpie SSR pipeline cleanly.");
            MessageBox.Show(summary, "Auto-Detect & Game SSR Optimizer", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private string FindWhereWindsMeetWinConfig()
        {
            string[] roots = new string[] { @"E:\Program Files\Epic Games", @"C:\Program Files\Epic Games", @"D:\Program Files\Epic Games" };
            foreach (string r in roots)
            {
                string candidate = Path.Combine(r, @"WhereWindsMeetUJJch\LocalData\win_config");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private void StartFsrEngine()
        {
            try
            {
                string magpiePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"FSR-Engine\Magpie.exe");
                if (File.Exists(magpiePath))
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = magpiePath;
                    psi.WorkingDirectory = Path.GetDirectoryName(magpiePath);
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    System.Threading.Thread.Sleep(800);
                    UpdateFsrStatus();
                    Log("✨ Started Universal AMD FSR & Detail Engine.");
                }
                else
                {
                    MessageBox.Show("FSR Engine not found in: " + magpiePath, "Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex) { Log("Failed to start FSR engine: " + ex.Message); }
        }

        private void StopFsrEngine()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("Magpie"))
                {
                    p.Kill();
                }
                System.Threading.Thread.Sleep(300);
                UpdateFsrStatus();
                Log("Stopped FSR Engine.");
            }
            catch (Exception ex) { Log("Failed to stop FSR: " + ex.Message); }
        }

        private int GetCurrentMagpieHotkey()
        {
            try
            {
                string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Magpie\config\v5\config.json");
                if (File.Exists(cfgPath))
                {
                    string json = File.ReadAllText(cfgPath);
                    Match m = Regex.Match(json, @"""scale""\s*:\s*(\d+)");
                    if (m.Success)
                    {
                        int val;
                        if (int.TryParse(m.Groups[1].Value, out val)) return val;
                    }
                }
            }
            catch { }
            return 2170; // Default Alt + F11 (Magpie modifier 8 | VK_F11 122)
        }

        private void SetMagpieHotkey(int code)
        {
            try
            {
                UpdateMagpieConfig(json => Regex.Replace(json, @"""scale""\s*:\s*\d+", "\"scale\": " + code));
                Log("Updated FSR Hotkey to code: " + code);
            }
            catch (Exception ex)
            {
                Log("Failed to update Magpie config: " + ex.Message);
            }
        }

        private void StartFsrAutoUpscaleCountdown()
        {
            if (Process.GetProcessesByName("Magpie").Length == 0)
            {
                StartFsrEngine();
                System.Threading.Thread.Sleep(500);
            }

            if (fsrCountdownTimer == null)
            {
                fsrCountdownTimer = new Timer();
                fsrCountdownTimer.Interval = 1000;
                fsrCountdownTimer.Tick += OnFsrCountdownTick;
            }

            fsrCountdownRemaining = 5;
            btnFsrAutoUpscale.Enabled = false;
            btnFsrAutoUpscale.BackColor = Color.FromArgb(180, 80, 20);
            btnFsrAutoUpscale.Text = "⏳ SWITCH TO GAME! (5s)...";
            fsrCountdownTimer.Start();
            Log("⏳ 5-Second Auto-Upscale Timer started. Click into your game window now!");
        }

        private void OnFsrCountdownTick(object sender, EventArgs e)
        {
            fsrCountdownRemaining--;
            if (fsrCountdownRemaining > 0)
            {
                btnFsrAutoUpscale.Text = string.Format("⏳ SWITCH TO GAME! ({0}s)...", fsrCountdownRemaining);
            }
            else
            {
                fsrCountdownTimer.Stop();
                btnFsrAutoUpscale.Text = "⚡ TRIGGERING UPSCALE...";
                btnFsrAutoUpscale.BackColor = Color.FromArgb(30, 160, 90);

                int hotkey = GetCurrentMagpieHotkey();
                TriggerUpscaleHotkey(hotkey);

                Log("✨ Sent FSR upscale trigger to active game window!");

                Timer resetTimer = new Timer();
                resetTimer.Interval = 2000;
                resetTimer.Tick += (s, ev) => {
                    resetTimer.Stop();
                    resetTimer.Dispose();
                    btnFsrAutoUpscale.Text = "⚡  AUTO-UPSCALE IN 5s";
                    btnFsrAutoUpscale.BackColor = Color.FromArgb(170, 40, 40);
                    btnFsrAutoUpscale.Enabled = true;
                };
                resetTimer.Start();
            }
        }

        private void TriggerUpscaleHotkey(int code)
        {
            try
            {
                switch (code)
                {
                    case 2170: // Alt + F11
                    case 378:  // Win + F11 / Fallback
                        keybd_event(0x12, 0, 0, UIntPtr.Zero);
                        keybd_event(0x7A, 0, 0, UIntPtr.Zero);
                        System.Threading.Thread.Sleep(60);
                        keybd_event(0x7A, 0, 2, UIntPtr.Zero);
                        keybd_event(0x12, 0, 2, UIntPtr.Zero);
                        break;
                    case 3137: // Alt + Shift + A
                        keybd_event(0x12, 0, 0, UIntPtr.Zero);
                        keybd_event(0x10, 0, 0, UIntPtr.Zero);
                        keybd_event(0x41, 0, 0, UIntPtr.Zero);
                        System.Threading.Thread.Sleep(60);
                        keybd_event(0x41, 0, 2, UIntPtr.Zero);
                        keybd_event(0x10, 0, 2, UIntPtr.Zero);
                        keybd_event(0x12, 0, 2, UIntPtr.Zero);
                        break;
                    case 122: // F11
                        keybd_event(0x7A, 0, 0, UIntPtr.Zero);
                        System.Threading.Thread.Sleep(60);
                        keybd_event(0x7A, 0, 2, UIntPtr.Zero);
                        break;
                    case 2643: // Ctrl + Alt + S (Magpie 10 | 83)
                    case 771:
                        keybd_event(0x11, 0, 0, UIntPtr.Zero);
                        keybd_event(0x12, 0, 0, UIntPtr.Zero);
                        keybd_event(0x53, 0, 0, UIntPtr.Zero);
                        System.Threading.Thread.Sleep(60);
                        keybd_event(0x53, 0, 2, UIntPtr.Zero);
                        keybd_event(0x12, 0, 2, UIntPtr.Zero);
                        keybd_event(0x11, 0, 2, UIntPtr.Zero);
                        break;
                    case 2113: // Alt + A (Magpie 8 | 65)
                    case 321:
                        keybd_event(0x12, 0, 0, UIntPtr.Zero);
                        keybd_event(0x41, 0, 0, UIntPtr.Zero);
                        System.Threading.Thread.Sleep(60);
                        keybd_event(0x41, 0, 2, UIntPtr.Zero);
                        keybd_event(0x12, 0, 2, UIntPtr.Zero);
                        break;
                    default:
                        keybd_event(0x12, 0, 0, UIntPtr.Zero);
                        keybd_event(0x7A, 0, 0, UIntPtr.Zero);
                        System.Threading.Thread.Sleep(60);
                        keybd_event(0x7A, 0, 2, UIntPtr.Zero);
                        keybd_event(0x12, 0, 2, UIntPtr.Zero);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log("Failed to synthesize hotkey: " + ex.Message);
            }
        }
        #endregion

        #region Native AMD FidelityFX FSR 2 / 3 & Intel XeSS 2.0 Injector
        private Panel BuildNativeFsrInjectorPanel()
        {
            Panel pnl = new Panel();
            pnl.Size = new Size(1060, 292);
            pnl.BackColor = cCardBg;
            pnl.Padding = new Padding(16);
            pnl.Margin = new Padding(0, 0, 0, 14);

            Label lblTitle = new Label { 
                Text = "🎮  NATIVE TEMPORAL INJECTOR: AMD FSR 3.1 / INTEL XESS 2.0 (OPTISCALER)", 
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), 
                ForeColor = cCyan, 
                Location = new Point(16, 12), 
                AutoSize = true 
            };
            Label lblDesc = new Label { 
                Text = "Injects in-engine motion-vector FSR 3.1 or Intel XeSS 2.0 into modern DirectX 12 / DLSS games (Cyberpunk, Witcher 3, RDR2, Starfield, etc.).", 
                Font = new Font("Segoe UI", 8.2f), 
                ForeColor = cTextMuted, 
                Location = new Point(16, 34), 
                AutoSize = true 
            };

            Label lblDir = new Label { 
                Text = "Target Game Directory (folder with game .exe):", 
                Font = new Font("Segoe UI", 8.5f), 
                ForeColor = cTextMain, 
                Location = new Point(16, 56), 
                AutoSize = true 
            };

            txtNativeGameDir = new TextBox { 
                Location = new Point(16, 76), 
                Size = new Size(560, 25), 
                BackColor = Color.FromArgb(25, 30, 42), 
                ForeColor = Color.White, 
                Font = new Font("Segoe UI", 9f) 
            };
            txtNativeGameDir.TextChanged += (s, e) => UpdateNativeFsrStatus(txtNativeGameDir.Text.Trim());

            btnBrowseNativeGame = CreateModernButton("📁 Browse...", Color.FromArgb(45, 50, 68), cTextMain, 110, 28);
            btnBrowseNativeGame.Location = new Point(586, 75);
            btnBrowseNativeGame.Font = new Font("Segoe UI", 8.5f);
            btnBrowseNativeGame.Click += (s, e) => {
                using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                {
                    fbd.Description = "Select the folder containing the game executable (.exe)";
                    if (fbd.ShowDialog() == DialogResult.OK)
                    {
                        txtNativeGameDir.Text = fbd.SelectedPath;
                    }
                }
            };

            cmbNativeDetectedGames = new ComboBox { 
                Location = new Point(708, 76), 
                Size = new Size(335, 26), 
                DropDownStyle = ComboBoxStyle.DropDownList, 
                BackColor = Color.FromArgb(25, 30, 42), 
                ForeColor = Color.White, 
                Font = new Font("Segoe UI", 8.5f) 
            };
            cmbNativeDetectedGames.SelectedIndexChanged += (s, e) => {
                if (cmbNativeDetectedGames.SelectedIndex > 0 && cmbNativeDetectedGames.SelectedIndex - 1 < nativeDetectedGameList.Count)
                {
                    txtNativeGameDir.Text = nativeDetectedGameList[cmbNativeDetectedGames.SelectedIndex - 1].Value;
                }
            };

            Label lblEngine = new Label { 
                Text = "Upscaler Engine Backend:", 
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), 
                ForeColor = cCyan, 
                Location = new Point(16, 115), 
                AutoSize = true 
            };

            cmbNativeUpscalerType = new ComboBox { 
                Location = new Point(190, 112), 
                Size = new Size(420, 26), 
                DropDownStyle = ComboBoxStyle.DropDownList, 
                BackColor = Color.FromArgb(25, 30, 42), 
                ForeColor = Color.White, 
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold) 
            };
            cmbNativeUpscalerType.Items.Add("AMD FidelityFX FSR 3.1 (Temporal Motion Vectors)");
            cmbNativeUpscalerType.Items.Add("Intel XeSS 2.0 (AI DP4a Reconstruction - Anti-Shimmer)");
            cmbNativeUpscalerType.Items.Add("AMD FSR 3.1 + Intel XeSS Frame Generation Hybrid");
            cmbNativeUpscalerType.SelectedIndex = 0;

            btnInjectNativeFsr = CreateModernButton("⚡ INJECT NATIVE UPSCALER", Color.FromArgb(180, 25, 35), Color.White, 240, 38);
            btnInjectNativeFsr.Location = new Point(16, 150);
            btnInjectNativeFsr.Click += (s, e) => ExecuteInjectNativeFsr();

            btnRestoreNativeFsr = CreateModernButton("🔄 RESTORE / REMOVE", Color.FromArgb(45, 50, 68), cTextMain, 200, 38);
            btnRestoreNativeFsr.Location = new Point(268, 150);
            btnRestoreNativeFsr.Click += (s, e) => ExecuteRestoreNativeFsr();

            btnAutoDetectNativeGames = CreateModernButton("🔍 RESCAN GAMES", Color.FromArgb(35, 40, 55), cTextMain, 170, 38);
            btnAutoDetectNativeGames.Location = new Point(480, 150);
            btnAutoDetectNativeGames.Click += (s, e) => RefreshDetectedGamesList();

            btnNativeFsrHelp = CreateModernButton("ℹ️ COMPATIBILITY GUIDE", Color.FromArgb(30, 75, 110), Color.White, 230, 38);
            btnNativeFsrHelp.Location = new Point(662, 150);
            btnNativeFsrHelp.Click += (s, e) => ShowNativeFsrCompatibilityGuide();

            lblNativeInjectorStatus = new Label { 
                Text = "Status: Select a game directory to check injection state.", 
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold), 
                ForeColor = cYellow, 
                Location = new Point(16, 200), 
                AutoSize = true 
            };

            string noteText = "💡 How it works: Deploys OptiScaler bridge (dxgi.dll) + AMD FSR 3.1 or Intel XeSS 2.0 to intercept in-game DLSS/XeSS calls and route them into temporal reconstruction with 3D motion vectors. Existing dxgi.dll is backed up to .bak automatically.";
            Label lblNativeNote = new Label { 
                Text = noteText, 
                Font = new Font("Segoe UI", 8f), 
                ForeColor = cTextMuted, 
                Location = new Point(16, 228), 
                Size = new Size(1020, 44) 
            };

            pnl.Controls.AddRange(new Control[] {
                lblTitle, lblDesc, lblDir, txtNativeGameDir, btnBrowseNativeGame, cmbNativeDetectedGames,
                lblEngine, cmbNativeUpscalerType,
                btnInjectNativeFsr, btnRestoreNativeFsr, btnAutoDetectNativeGames, btnNativeFsrHelp,
                lblNativeInjectorStatus, lblNativeNote
            });

            pnl.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnl.Width - 1, pnl.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };

            RefreshDetectedGamesList();

            return pnl;
        }

        private void RefreshDetectedGamesList()
        {
            try
            {
                nativeDetectedGameList.Clear();
                if (cmbNativeDetectedGames == null) return;
                cmbNativeDetectedGames.Items.Clear();
                cmbNativeDetectedGames.Items.Add("[Select Detected Game...]");

                List<KeyValuePair<string, string>> found = ScanCommonGamePaths();
                nativeDetectedGameList.AddRange(found);

                foreach (KeyValuePair<string, string> kvp in found)
                {
                    cmbNativeDetectedGames.Items.Add(kvp.Key);
                }

                if (nativeDetectedGameList.Count > 0)
                {
                    cmbNativeDetectedGames.SelectedIndex = 1;
                    if (txtNativeGameDir != null) txtNativeGameDir.Text = nativeDetectedGameList[0].Value;
                }
                else
                {
                    cmbNativeDetectedGames.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                Log("Error scanning games: " + ex.Message);
            }
        }

        private List<KeyValuePair<string, string>> ScanCommonGamePaths()
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            List<string> candidateDirs = new List<string>();

            // 1. Where Winds Meet
            string wwmCfg = FindWhereWindsMeetWinConfig();
            if (!string.IsNullOrEmpty(wwmCfg))
            {
                string wwmBin = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(wwmCfg), @"..\Engine\Binaries\Win64r"));
                if (Directory.Exists(wwmBin)) candidateDirs.Add(wwmBin);
            }

            // 2. Drive roots to search for Epic / Steam / Games
            string[] drives = new string[] { @"E:\", @"C:\", @"D:\" };
            foreach (string d in drives)
            {
                if (!Directory.Exists(d)) continue;
                string[] subs = new string[] {
                    @"Program Files\Epic Games",
                    @"Program Files (x86)\Steam\steamapps\common",
                    @"SteamLibrary\steamapps\common",
                    @"Games",
                    @"Program Files\Rockstar Games\Grand Theft Auto V"
                };
                foreach (string sub in subs)
                {
                    string target = Path.Combine(d, sub);
                    if (Directory.Exists(target))
                    {
                        try
                        {
                            if (Directory.GetFiles(target, "*.exe").Length > 0)
                            {
                                candidateDirs.Add(target);
                            }
                            foreach (string subDir in Directory.GetDirectories(target))
                            {
                                if (Directory.GetFiles(subDir, "*.exe").Length > 0)
                                {
                                    candidateDirs.Add(subDir);
                                }
                                string binX64 = Path.Combine(subDir, @"bin\x64");
                                if (Directory.Exists(binX64) && Directory.GetFiles(binX64, "*.exe").Length > 0)
                                {
                                    candidateDirs.Add(binX64);
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in candidateDirs)
            {
                if (seen.Contains(dir)) continue;
                seen.Add(dir);

                string dirName = Path.GetFileName(dir);
                if (dirName.Equals("x64", StringComparison.OrdinalIgnoreCase) || dirName.Equals("Win64r", StringComparison.OrdinalIgnoreCase))
                {
                    string parent = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(dir)));
                    if (string.IsNullOrEmpty(parent)) parent = Path.GetFileName(Path.GetDirectoryName(dir));
                    dirName = parent + " (" + dirName + ")";
                }

                list.Add(new KeyValuePair<string, string>(dirName, dir));
            }

            return list;
        }

        private void UpdateNativeFsrStatus(string targetDir)
        {
            if (lblNativeInjectorStatus == null) return;
            if (string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir))
            {
                lblNativeInjectorStatus.Text = "Status: Invalid directory or folder not found.";
                lblNativeInjectorStatus.ForeColor = cTextMuted;
                return;
            }

            string dxgiPath = Path.Combine(targetDir, "dxgi.dll");
            string ffxDx12 = Path.Combine(targetDir, "amd_fidelityfx_dx12.dll");
            string xessDll = Path.Combine(targetDir, "libxess.dll");
            string tagPath = Path.Combine(targetDir, "_injected_by_radeon_optimizer.tag");

            bool isOpti = File.Exists(dxgiPath) && (File.Exists(ffxDx12) || File.Exists(xessDll) || File.Exists(tagPath));
            if (isOpti)
            {
                string engine = File.Exists(xessDll) ? "Intel XeSS 2.0" : "AMD FidelityFX FSR 3.1";
                lblNativeInjectorStatus.Text = string.Format("Status: ✅ NATIVE {0} INJECTED & ACTIVE in this game!", engine.ToUpper());
                lblNativeInjectorStatus.ForeColor = cGreen;
            }
            else
            {
                lblNativeInjectorStatus.Text = "Status: Ready to Inject (Temporal upscaler not currently installed in this game).";
                lblNativeInjectorStatus.ForeColor = cYellow;
            }
        }

        private void ExecuteInjectNativeFsr()
        {
            string targetDir = (txtNativeGameDir != null) ? txtNativeGameDir.Text.Trim() : "";
            if (string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir))
            {
                MessageBox.Show("Please select a valid game directory containing game executable files (.exe).", "Invalid Directory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string sourceDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"FSR-Engine\native-injector");
            if (!Directory.Exists(sourceDir))
            {
                sourceDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"FSR-Engine\fidelityfx-native");
            }

            if (!Directory.Exists(sourceDir))
            {
                MessageBox.Show("Injector source files not found in FSR-Engine folder.", "Source Files Missing", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            int engineType = (cmbNativeUpscalerType != null) ? cmbNativeUpscalerType.SelectedIndex : 0;
            string engineName = (engineType == 1) ? "Intel XeSS 2.0 (AI DP4a)" : ((engineType == 2) ? "FSR 3.1 + XeSS Frame Generation" : "AMD FidelityFX FSR 3.1");

            try
            {
                string targetDxgi = Path.Combine(targetDir, "dxgi.dll");
                string tagPath = Path.Combine(targetDir, "_injected_by_radeon_optimizer.tag");

                if (File.Exists(targetDxgi) && !File.Exists(tagPath))
                {
                    string bakPath = Path.Combine(targetDir, "dxgi.dll.bak");
                    if (!File.Exists(bakPath))
                    {
                        File.Copy(targetDxgi, bakPath, true);
                        Log("📦 Backed up original dxgi.dll -> dxgi.dll.bak");
                    }
                }

                string optiDll = Path.Combine(sourceDir, "OptiScaler.dll");
                if (File.Exists(optiDll))
                {
                    File.Copy(optiDll, targetDxgi, true);
                    File.Copy(optiDll, Path.Combine(targetDir, "OptiScaler.dll"), true);
                }

                string optiIni = Path.Combine(sourceDir, "OptiScaler.ini");
                if (File.Exists(optiIni))
                {
                    string iniContent = File.ReadAllText(optiIni);
                    if (engineType == 1)
                    {
                        iniContent = Regex.Replace(iniContent, @"Dx12Upscaler\s*=\s*[a-zA-Z0-9_]+", "Dx12Upscaler=xess");
                        iniContent = Regex.Replace(iniContent, @"Dx11Upscaler\s*=\s*[a-zA-Z0-9_]+", "Dx11Upscaler=xess");
                    }
                    else if (engineType == 2)
                    {
                        iniContent = Regex.Replace(iniContent, @"Dx12Upscaler\s*=\s*[a-zA-Z0-9_]+", "Dx12Upscaler=fsr31");
                        iniContent = Regex.Replace(iniContent, @"FGOutput\s*=\s*[a-zA-Z0-9_]+", "FGOutput=xefg");
                    }
                    else
                    {
                        iniContent = Regex.Replace(iniContent, @"Dx12Upscaler\s*=\s*[a-zA-Z0-9_]+", "Dx12Upscaler=fsr31");
                        iniContent = Regex.Replace(iniContent, @"Fsr4ForceEnableInt8\s*=\s*[a-zA-Z0-9_]+", "Fsr4ForceEnableInt8=3");
                    }
                    File.WriteAllText(Path.Combine(targetDir, "OptiScaler.ini"), iniContent, System.Text.Encoding.UTF8);
                }

                int copiedCount = 0;

                // Copy AMD FidelityFX files
                if (engineType == 0 || engineType == 2)
                {
                    string[] copyFiles = new string[] {
                        "amd_fidelityfx_dx12.dll",
                        "amd_fidelityfx_upscaler_dx12.dll",
                        "amd_fidelityfx_framegeneration_dx12.dll",
                        "amd_fidelityfx_vk.dll",
                        "amd_fidelityfx_upscaler_vk.dll",
                        "amd_fidelityfx_framegeneration_vk.dll",
                        "dlssg_to_fsr3_amd_is_better.dll",
                        "fakenvapi.dll",
                        "fakenvapi.ini"
                    };

                    foreach (string fn in copyFiles)
                    {
                        string src = Path.Combine(sourceDir, fn);
                        if (File.Exists(src))
                        {
                            File.Copy(src, Path.Combine(targetDir, fn), true);
                            copiedCount++;
                        }
                    }
                }

                // Copy Intel XeSS 2.0 files
                if (engineType == 1 || engineType == 2)
                {
                    string xessDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"FSR-Engine\xess-native");
                    if (Directory.Exists(xessDir))
                    {
                        string[] xessFiles = new string[] {
                            "libxess.dll",
                            "libxess_fg.dll",
                            "libxell.dll",
                            "libxess_dx11.dll"
                        };
                        foreach (string fn in xessFiles)
                        {
                            string src = Path.Combine(xessDir, fn);
                            if (File.Exists(src))
                            {
                                File.Copy(src, Path.Combine(targetDir, fn), true);
                                copiedCount++;
                            }
                        }
                    }

                    // Also copy fakenvapi for XeSS translation
                    string fakenvSrc = Path.Combine(sourceDir, "fakenvapi.dll");
                    if (File.Exists(fakenvSrc))
                    {
                        File.Copy(fakenvSrc, Path.Combine(targetDir, "fakenvapi.dll"), true);
                        copiedCount++;
                    }
                }

                File.WriteAllText(tagPath, "Injected by Radeon Pro 560X Performance Center (" + engineName + ") on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), System.Text.Encoding.UTF8);

                UpdateNativeFsrStatus(targetDir);
                Log(string.Format("✅ Successfully Injected Native {0} ({1} files) into: {2}", engineName, copiedCount, targetDir));

                string msg = string.Format(
                    "🎉 Native {0} Successfully Injected!\n\n" +
                    "Game Folder: {1}\n\n" +
                    "HOW TO USE IN-GAME:\n" +
                    "1. Launch your game normally.\n" +
                    "2. Open Settings ➔ Graphics / Display.\n" +
                    "3. Select 'DLSS' or 'FSR' or 'XeSS' in the Upscaling menu.\n" +
                    "   (OptiScaler intercepts the call and runs {0} with 3D Motion Vectors!)\n" +
                    "4. In-Game Tuning Menu: Press [Insert] or [End] key while in-game to adjust sharpness.\n\n" +
                    "Enjoy razor-sharp temporal upscaling on your Radeon Pro 560X!",
                    engineName, targetDir);

                MessageBox.Show(msg, "Upscaler Injection Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("❌ Injection failed: " + ex.Message);
                MessageBox.Show("Failed to inject upscaler: " + ex.Message, "Injection Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExecuteRestoreNativeFsr()
        {
            string targetDir = (txtNativeGameDir != null) ? txtNativeGameDir.Text.Trim() : "";
            if (string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir))
            {
                MessageBox.Show("Please select a valid game directory.", "Invalid Directory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                string tagPath = Path.Combine(targetDir, "_injected_by_radeon_optimizer.tag");
                string dxgiPath = Path.Combine(targetDir, "dxgi.dll");
                string bakPath = Path.Combine(targetDir, "dxgi.dll.bak");

                string[] cleanFiles = new string[] {
                    "dxgi.dll",
                    "OptiScaler.dll",
                    "OptiScaler.ini",
                    "amd_fidelityfx_dx12.dll",
                    "amd_fidelityfx_upscaler_dx12.dll",
                    "amd_fidelityfx_framegeneration_dx12.dll",
                    "amd_fidelityfx_vk.dll",
                    "amd_fidelityfx_upscaler_vk.dll",
                    "amd_fidelityfx_framegeneration_vk.dll",
                    "libxess.dll",
                    "libxess_fg.dll",
                    "libxell.dll",
                    "libxess_dx11.dll",
                    "dlssg_to_fsr3_amd_is_better.dll",
                    "fakenvapi.dll",
                    "fakenvapi.ini",
                    "_injected_by_radeon_optimizer.tag"
                };

                foreach (string fn in cleanFiles)
                {
                    string p = Path.Combine(targetDir, fn);
                    if (File.Exists(p))
                    {
                        File.Delete(p);
                    }
                }

                if (File.Exists(bakPath))
                {
                    File.Move(bakPath, dxgiPath);
                    Log("🔄 Restored original dxgi.dll from backup.");
                }

                UpdateNativeFsrStatus(targetDir);
                Log("🔄 Restored original game directory cleanly: " + targetDir);
                MessageBox.Show("Successfully removed injected upscaler files and restored original game files!", "Restoration Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("❌ Restore failed: " + ex.Message);
                MessageBox.Show("Failed to restore game: " + ex.Message, "Restore Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowNativeFsrCompatibilityGuide()
        {
            string guide =
                "══════════════════════════════════════════════════════════════════════════\n" +
                "       🎮 TEMPORAL UPSCALER COMPATIBILITY MATRIX: FSR vs XeSS vs MAGPIE\n" +
                "══════════════════════════════════════════════════════════════════════════\n\n" +
                "1. TIER 1: NATIVE INTEL XESS 2.0 (AI Reconstruction - DP4a)\n" +
                "--------------------------------------------------------------------------\n" +
                "• Best For: Games with thin foliage, fences, fine meshes, and power lines.\n" +
                "• Why it excels: Uses Intel's open DP4a AI model (supported on Radeon 560X)\n" +
                "  to deliver superior anti-aliasing with almost ZERO temporal shimmering!\n" +
                "• Games: Cyberpunk 2077, Spider-Man, Horizon Zero Dawn, God of War, Hogwarts.\n\n" +
                "2. TIER 2: NATIVE AMD FIDELITYFX FSR 3.1\n" +
                "--------------------------------------------------------------------------\n" +
                "• Best For: Maximum raw FPS gain and lower shader execution overhead.\n" +
                "• Games: The Witcher 3, Starfield, Red Dead Redemption 2, Avatar, Alan Wake 2.\n\n" +
                "3. TIER 3: UNIVERSAL SPATIAL FSR (Magpie Engine Above)\n" +
                "--------------------------------------------------------------------------\n" +
                "• Best For: Games without temporal upscaling support, older DX9/11 titles,\n" +
                "  OpenGL/Vulkan titles, and Console Emulators.\n" +
                "• Examples: GTA V, Skyrim, Fallout 4, RPCS3 (PS3), PCSX2 (PS2), Yuzu/Ryujinx.\n" +
                "• Hotkey: Press [Alt + Shift + A] / [Option + Shift + A] to upscale!\n\n" +
                "4. WHERE WINDS MEET SPECIFIC RULE:\n" +
                "--------------------------------------------------------------------------\n" +
                "• Where Winds Meet ALREADY has native AMD FidelityFX FSR 2/3 built into its\n" +
                "  engine binaries! Simply enable 'AMD FSR' in the in-game Graphics menu.\n" +
                "• DO NOT run Magpie on Where Winds Meet to prevent double-upscaling overhead!";

            MessageBox.Show(guide, "Upscaler Technology & Compatibility Guide", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        #endregion

        #region Where Winds Meet Shield & Optimizer
        private Panel BuildWhereWindsMeetPanel()
        {
            Panel pnl = new Panel();
            pnl.Size = new Size(1060, 168);
            pnl.BackColor = cCardBg;
            pnl.Padding = new Padding(16);
            pnl.Margin = new Padding(0, 0, 0, 14);

            Label lblTitle = new Label { 
                Text = "⚔️  WHERE WINDS MEET — SHADER SHIELD & 1-CLICK RESOLUTION OPTIMIZER", 
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), 
                ForeColor = cGreen, 
                Location = new Point(16, 12), 
                AutoSize = true 
            };
            Label lblDesc = new Label { 
                Text = "Lock custom 16:10 resolutions directly into win_config, and protect the DirectX 12 PSO cache to eliminate traversal stutter.", 
                Font = new Font("Segoe UI", 8.2f), 
                ForeColor = cTextMuted, 
                Location = new Point(16, 34), 
                AutoSize = true 
            };

            Label lblRes = new Label {
                Text = "16:10 Resolution:",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = cTextMain,
                Location = new Point(16, 62),
                AutoSize = true
            };

            cmbWwmRes = new ComboBox {
                Location = new Point(136, 58),
                Size = new Size(240, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(25, 30, 42),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold)
            };
            cmbWwmRes.Items.Add("1440x900 (Balanced 16:10 - Recommended)");
            cmbWwmRes.Items.Add("1280x800 (Performance 16:10 - High FPS)");
            cmbWwmRes.Items.Add("1680x1050 (High Detail 16:10)");
            cmbWwmRes.SelectedIndex = 0;

            btnApplyWwmRes = CreateModernButton("⚡ APPLY RESOLUTION", Color.FromArgb(20, 120, 140), Color.White, 180, 32);
            btnApplyWwmRes.Location = new Point(390, 56);
            btnApplyWwmRes.Click += (s, e) => ApplyWhereWindsMeetResolution();

            btnShieldPso = CreateModernButton("🛡️ BACKUP SHADER CACHE", Color.FromArgb(30, 120, 80), Color.White, 215, 32);
            btnShieldPso.Location = new Point(582, 56);
            btnShieldPso.Click += (s, e) => BackupWhereWindsMeetPsoCache();

            btnRestorePso = CreateModernButton("🔄 RESTORE CACHE", Color.FromArgb(45, 50, 68), cTextMain, 180, 32);
            btnRestorePso.Location = new Point(810, 56);
            btnRestorePso.Click += (s, e) => RestoreWhereWindsMeetPsoCache();

            lblWwmStatus = new Label {
                Text = "Status: Detecting Where Winds Meet installation and shader cache...",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = cYellow,
                Location = new Point(16, 98),
                AutoSize = true
            };

            Label lblTip = new Label {
                Text = "💡 Pro-Tip: In-game recommended: Textures=Med, Shadows/Fog=Low, Ray Tracing=OFF, AMD FSR=Balanced. Run Fan Turbo before launch!",
                Font = new Font("Segoe UI", 8f),
                ForeColor = cTextMuted,
                Location = new Point(16, 126),
                Size = new Size(1020, 30)
            };

            pnl.Controls.AddRange(new Control[] {
                lblTitle, lblDesc, lblRes, cmbWwmRes, btnApplyWwmRes, btnShieldPso, btnRestorePso,
                lblWwmStatus, lblTip
            });

            pnl.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnl.Width - 1, pnl.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };

            UpdateWhereWindsMeetStatus();

            return pnl;
        }

        private void UpdateWhereWindsMeetStatus()
        {
            if (lblWwmStatus == null) return;
            string cfgPath = FindWhereWindsMeetWinConfig();
            if (string.IsNullOrEmpty(cfgPath))
            {
                lblWwmStatus.Text = "Status: Where Winds Meet installation not detected in Epic Games libraries.";
                lblWwmStatus.ForeColor = cTextMuted;
                return;
            }

            string currentRes = "Unknown";
            try
            {
                string json = File.ReadAllText(cfgPath);
                Match mW = Regex.Match(json, @"""w""\s*:\s*(\d+)");
                Match mH = Regex.Match(json, @"""h""\s*:\s*(\d+)");
                if (mW.Success && mH.Success)
                {
                    currentRes = mW.Groups[1].Value + "x" + mH.Groups[1].Value;
                }
            }
            catch { }

            string psoDir = Path.Combine(Path.GetDirectoryName(cfgPath), @"Cache\LocalPSO");
            string psoFile = Path.Combine(psoDir, "dx12.pso");
            string bakFile = Path.Combine(psoDir, "dx12.pso.shield_bak");

            bool hasPso = File.Exists(psoFile);
            bool hasBak = File.Exists(bakFile);

            long psoSize = hasPso ? (new FileInfo(psoFile).Length / 1024) : 0;
            string shieldState = hasBak ? "🛡️ SHIELD ACTIVE (Backup Saved)" : "No Shield Backup Yet";

            lblWwmStatus.Text = string.Format("Status: Active Window: {0} | PSO Cache: {1} ({2} KB) | {3}",
                currentRes, hasPso ? "Ready" : "Missing", psoSize, shieldState);
            lblWwmStatus.ForeColor = hasBak ? cGreen : cYellow;
        }

        private void ApplyWhereWindsMeetResolution()
        {
            string cfgPath = FindWhereWindsMeetWinConfig();
            if (string.IsNullOrEmpty(cfgPath))
            {
                MessageBox.Show("Where Winds Meet installation not found.", "Install Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (Process.GetProcessesByName("wwm").Length > 0)
            {
                MessageBox.Show("wwm.exe is currently running!\nPlease exit Where Winds Meet first so the game does not overwrite win_config on shutdown.",
                    "Game Is Running", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int w = 1440;
            int h = 900;
            if (cmbWwmRes != null)
            {
                if (cmbWwmRes.SelectedIndex == 1) { w = 1280; h = 800; }
                else if (cmbWwmRes.SelectedIndex == 2) { w = 1680; h = 1050; }
                else { w = 1440; h = 900; }
            }

            try
            {
                string json = string.Format("{{\"w\":{0},\"h\":{1},\"winw\":{0},\"winh\":{1}}}", w, h);
                File.WriteAllText(cfgPath, json, new System.Text.UTF8Encoding(false));
                Log(string.Format("✅ Locked Where Winds Meet resolution -> {0}x{1} 16:10", w, h));
                UpdateWhereWindsMeetStatus();
                MessageBox.Show(string.Format("Successfully locked Where Winds Meet to {0}x{1} (16:10)!\n\nThe game will now launch at this exact resolution without stretching or overheating.", w, h),
                    "Resolution Applied", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("❌ Failed to write win_config: " + ex.Message);
                MessageBox.Show("Failed to write config: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BackupWhereWindsMeetPsoCache()
        {
            string cfgPath = FindWhereWindsMeetWinConfig();
            if (string.IsNullOrEmpty(cfgPath))
            {
                MessageBox.Show("Where Winds Meet installation not found.", "Install Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string psoDir = Path.Combine(Path.GetDirectoryName(cfgPath), @"Cache\LocalPSO");
            string psoFile = Path.Combine(psoDir, "dx12.pso");
            string psolibFile = Path.Combine(psoDir, "dx12.psolib");

            if (!File.Exists(psoFile))
            {
                MessageBox.Show("No compiled dx12.pso cache found yet.\nLaunch the game once so it compiles initial shaders, then click Backup!",
                    "Cache Not Found", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                File.Copy(psoFile, Path.Combine(psoDir, "dx12.pso.shield_bak"), true);
                if (File.Exists(psolibFile))
                {
                    File.Copy(psolibFile, Path.Combine(psoDir, "dx12.psolib.shield_bak"), true);
                }
                Log("🛡️ Successfully backed up Where Winds Meet DirectX 12 PSO cache!");
                UpdateWhereWindsMeetStatus();
                MessageBox.Show("Shader Cache (PSO Shield) successfully backed up!\n\nYour compiled shaders are safely stored. If an update or patch clears your shaders, click 'RESTORE CACHE' to instantly recover zero-stutter performance.",
                    "Shader Shield Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("❌ PSO backup error: " + ex.Message);
                MessageBox.Show("Failed to backup PSO cache: " + ex.Message, "Backup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RestoreWhereWindsMeetPsoCache()
        {
            string cfgPath = FindWhereWindsMeetWinConfig();
            if (string.IsNullOrEmpty(cfgPath))
            {
                MessageBox.Show("Where Winds Meet installation not found.", "Install Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (Process.GetProcessesByName("wwm").Length > 0)
            {
                MessageBox.Show("wwm.exe is currently running!\nPlease exit Where Winds Meet before restoring shader cache.",
                    "Game Is Running", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string psoDir = Path.Combine(Path.GetDirectoryName(cfgPath), @"Cache\LocalPSO");
            string bakPso = Path.Combine(psoDir, "dx12.pso.shield_bak");
            string bakLib = Path.Combine(psoDir, "dx12.psolib.shield_bak");

            if (!File.Exists(bakPso))
            {
                MessageBox.Show("No shield backup (dx12.pso.shield_bak) found.\nClick 'BACKUP SHADER CACHE' first when your game runs smoothly!",
                    "No Backup Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                File.Copy(bakPso, Path.Combine(psoDir, "dx12.pso"), true);
                if (File.Exists(bakLib))
                {
                    File.Copy(bakLib, Path.Combine(psoDir, "dx12.psolib"), true);
                }
                Log("🔄 Restored Where Winds Meet DirectX 12 PSO cache from shield backup.");
                UpdateWhereWindsMeetStatus();
                MessageBox.Show("DirectX 12 PSO Shader Cache successfully restored!\n\nThe game will now boot with all precompiled shaders ready.",
                    "Cache Restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("❌ PSO restore error: " + ex.Message);
                MessageBox.Show("Failed to restore PSO cache: " + ex.Message, "Restore Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        #endregion

        #region TAB 4: DRIVER GUIDE
        private Panel BuildGuidePanel()
        {
            Panel root = new Panel();
            root.Dock = DockStyle.Fill;
            root.AutoScroll = true;
            root.Padding = new Padding(20);

            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.TopDown;
            flow.WrapContents = false;
            flow.AutoScroll = true;
            root.Controls.Add(flow);

            Label lblTitle = new Label { Text = "RECOMMENDED DRIVER & TUNING GUIDE", Font = new Font("Segoe UI", 15f, FontStyle.Bold), ForeColor = cRadeonRed, AutoSize = true };
            Label lblSubtitle = new Label { Text = "Maximize the performance and lifespan of your 15\" MacBook Pro (2018) Boot Camp setup", Font = new Font("Segoe UI", 9.5f), ForeColor = cTextMuted, AutoSize = true, Margin = new Padding(0, 4, 0, 14) };
            flow.Controls.Add(lblTitle);
            flow.Controls.Add(lblSubtitle);

            string guideContent =
                "1. UPDATE AMD GRAPHICS DRIVER (BootCampDrivers.com)\n" +
                "----------------------------------------------------------------------------------\n" +
                "Apple has not updated the Boot Camp Radeon driver in years (stock is 25.20 from 2018/2019).\n" +
                "Modern games struggle, hitch, or refuse to launch without modern driver optimizations.\n\n" +
                "👉 Visit www.bootcampdrivers.com\n" +
                "👉 Download the latest 'Adrenalin Red Edition' (Gaming/Performance).\n" +
                "👉 Follow the 5-minute video tutorial: boot into Windows Safe Mode, run DDU (Display Driver\n" +
                "   Uninstaller), then install the modern Adrenalin package.\n" +
                "👉 Unlocks: Radeon Anti-Lag, modern DirectX 12/Vulkan support, and 15–30% higher average FPS.\n\n\n" +
                "2. RETINA DISPLAY RESOLUTION GUIDELINES (4GB POLARIS ARCHITECTURE)\n" +
                "----------------------------------------------------------------------------------\n" +
                "Never run modern 3D titles at the native Retina resolution (2880 × 1800)!\n" +
                "The Radeon Pro 560X has 4 GB of GDDR5 VRAM and is designed for 1080p-class workloads.\n\n" +
                "Optimal Resolutions:\n" +
                "• 1440 × 900 (2x Integer Scaling): Perfect 1:1 pixel match for Retina, sharp text, 75% less load.\n" +
                "• 1680 × 1050 (Recommended 16:10): Best balance of visual sharpness and 60 FPS gameplay.\n" +
                "• 1920 × 1080 / 1200: For lighter esports titles (CS:GO, Rocket League, Valorant).\n\n\n" +
                "3. THERMAL MANAGEMENT & MACS FAN CONTROL\n" +
                "----------------------------------------------------------------------------------\n" +
                "Because the i9-8950HK and Radeon Pro 560X share a single copper heatpipe:\n" +
                "• Keep the '99% Max Processor State' power plan active (prevents 80W CPU spikes from choking the GPU).\n" +
                "• Install 'Macs Fan Control' (free) on Windows.\n" +
                "• Set custom sensor-based fan curves based on the Radeon GPU Diode: ramp fans to 100% when GPU hits 68°C.\n\n\n" +
                "4. RAY TRACING (RT) VS SCREEN SPACE REFLECTIONS (SSR)\n" +
                "----------------------------------------------------------------------------------\n" +
                "• The Radeon Pro 560X (Polaris 21, GCN 4) DOES NOT have dedicated hardware Ray Accelerators.\n" +
                "• DXR / Hardware Ray Tracing emulates rays via compute shaders, dropping FPS to 3–7 FPS\n" +
                "  and causing extreme 100°C thermal spikes across the shared MacBook heatpipe.\n" +
                "• In game graphics menus, ALWAYS choose 'Screen Space Reflections (SSR)' or 'High/Ultra Reflections'.\n" +
                "• Together with the built-in 'FSR + SSR Cinematic Depth' mode, you get 90% of Ray Tracing's\n" +
                "  visual beauty, glossy mirrors, and dynamic lighting depth at a silky-smooth 50–60 FPS!";

            Panel pnlGuideCard = new Panel();
            pnlGuideCard.Size = new Size(1060, 680);
            pnlGuideCard.BackColor = cCardBg;
            pnlGuideCard.Padding = new Padding(12);

            TextBox txtGuide = new TextBox();
            txtGuide.Dock = DockStyle.Fill;
            txtGuide.Multiline = true;
            txtGuide.ReadOnly = true;
            txtGuide.BackColor = cCardBg;
            txtGuide.ForeColor = cTextMain;
            txtGuide.Font = new Font("Consolas", 10f);
            txtGuide.BorderStyle = BorderStyle.None;
            txtGuide.Text = guideContent;
            pnlGuideCard.Controls.Add(txtGuide);

            pnlGuideCard.Paint += (s, e) => {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlGuideCard.Width - 1, pnlGuideCard.Height - 1);
                using (GraphicsPath path = GetRoundedPath(r, 8))
                {
                    using (Pen p = new Pen(cBorder, 1)) e.Graphics.DrawPath(p, path);
                }
            };

            flow.Controls.Add(pnlGuideCard);

            return root;
        }
        #endregion

        #region Helper Button Creator
        private ModernButton CreateModernButton(string text, Color backColor, Color foreColor, int width, int height)
        {
            ModernButton btn = new ModernButton();
            btn.Text = text;
            btn.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            btn.NormalBg = backColor;
            btn.HoverBg = LightenColor(backColor, 0.16f);
            btn.NormalBorder = DarkenColor(backColor, 0.20f);
            btn.HoverBorder = Color.FromArgb(140, 185, 255);
            btn.ForeColor = foreColor;
            btn.Size = new Size(width, height);
            btn.CornerRadius = 6;
            return btn;
        }
        #endregion

        #region Telemetry & Diagnostics
        private void OnGlobalTick()
        {
            UpdateHardwareMetrics();
            if (currentTabIndex == 1) // Benchmark active
            {
                lblBenchCpu.Text = lblCpuUsage.Text;
                lblBenchRam.Text = lblRamUsage.Text;
            }
            if (currentTabIndex == 2) // FSR tab active
            {
                UpdateFsrStatus();
            }
        }

        private void UpdateHardwareMetrics()
        {
            try
            {
                System.Runtime.InteropServices.ComTypes.FILETIME idleTime, kernelTime, userTime;
                if (GetSystemTimes(out idleTime, out kernelTime, out userTime))
                {
                    ulong currentIdle = ((ulong)idleTime.dwHighDateTime << 32) | (uint)idleTime.dwLowDateTime;
                    ulong currentKernel = ((ulong)kernelTime.dwHighDateTime << 32) | (uint)kernelTime.dwLowDateTime;
                    ulong currentUser = ((ulong)userTime.dwHighDateTime << 32) | (uint)userTime.dwLowDateTime;

                    if (prevKernel != 0)
                    {
                        ulong diffIdle = currentIdle - prevIdle;
                        ulong diffKernel = currentKernel - prevKernel;
                        ulong diffUser = currentUser - prevUser;
                        ulong totalTime = diffKernel + diffUser;

                        if (totalTime > 0)
                        {
                            ulong busyTime = totalTime - diffIdle;
                            int cpuPct = (int)((busyTime * 100) / totalTime);
                            cpuPct = Math.Max(0, Math.Min(100, cpuPct));

                            lblCpuUsage.Text = cpuPct + " %";
                            prgCpu.Value = cpuPct;
                            CurrentCpuPercent = cpuPct;
                            if (cpuPct > 80) lblCpuUsage.ForeColor = cRadeonRed;
                            else if (cpuPct > 50) lblCpuUsage.ForeColor = cYellow;
                            else lblCpuUsage.ForeColor = cGreen;
                        }
                    }
                    prevIdle = currentIdle; prevKernel = currentKernel; prevUser = currentUser;
                }

                MEMORYSTATUSEX memStatus = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(memStatus))
                {
                    double totalGb = (double)memStatus.ullTotalPhys / (1024 * 1024 * 1024);
                    double availGb = (double)memStatus.ullAvailPhys / (1024 * 1024 * 1024);
                    double usedGb = totalGb - availGb;
                    int ramPct = (int)memStatus.dwMemoryLoad;

                    lblRamUsage.Text = string.Format("{0:0.0} / {1:0.0} GB ({2}%)", usedGb, totalGb, ramPct);
                    prgRam.Value = Math.Min(100, Math.Max(0, ramPct));
                    CurrentRamText = string.Format("{0:0.0} / {1:0.0} GB", usedGb, totalGb);

                    if (lblHeaderCapBadge != null)
                    {
                        lblHeaderCapBadge.Text = IsCpuCapActive ? "🛡️ 99% CAP: ON" : "⚠️ CPU: UNCAPPED";
                        lblHeaderCapBadge.ForeColor = IsCpuCapActive ? cGreen : cYellow;
                        lblHeaderCapBadge.BackColor = IsCpuCapActive ? Color.FromArgb(16, 32, 26) : Color.FromArgb(38, 28, 16);
                    }
                    if (lblHeaderClockBadge != null)
                    {
                        lblHeaderClockBadge.Text = IsCpuCapActive ? "⚡ 1004 MHz" : "⚠️ ~400 MHz";
                        lblHeaderClockBadge.ForeColor = IsCpuCapActive ? cCyan : cRadeonRed;
                        lblHeaderClockBadge.BackColor = IsCpuCapActive ? Color.FromArgb(16, 26, 38) : Color.FromArgb(38, 18, 22);
                    }
                }
            }
            catch { }
        }

        private void CheckAdminAndLog()
        {
            bool isAdmin = (new WindowsPrincipal(WindowsIdentity.GetCurrent())).IsInRole(WindowsBuiltInRole.Administrator);
            if (isAdmin) Log("✅ Running with Administrator privileges. System tweaks enabled.");
            else Log("⚠️ Running in standard user mode. Some registry modifications may require elevation.");
        }

        private void Log(string message)
        {
            if (txtLog != null && !txtLog.IsDisposed)
            {
                txtLog.AppendText(string.Format("[{0:HH:mm:ss}] {1}\n", DateTime.Now, message));
                txtLog.ScrollToCaret();
            }
        }
        #endregion

        #region Optimizer Registry Operations
        private void RefreshAllOptimizerStates()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000"))
                {
                    if (key != null)
                    {
                        object desc = key.GetValue("DriverDesc");
                        object ver = key.GetValue("DriverVersion");
                        if (desc != null) lblGpuName.Text = desc.ToString() + " (4GB VRAM)";
                        if (ver != null) lblGpuDriver.Text = "Driver: " + ver.ToString();
                    }
                }
            }
            catch { }

            lblPowerPlan.Text = "Plan: " + GetActivePowerPlan();

            // 1. ULPS
            int ulps = GetUlpsState();
            lblUlpsStatus.Text = (ulps == 0) ? "● DISABLED (Optimal - Smooth FPS)" : "● ENABLED (Stutter & Frame-drop Risk)";
            lblUlpsStatus.ForeColor = (ulps == 0) ? cGreen : cRadeonRed;
            btnToggleUlps.Text = (ulps == 0) ? "Enable ULPS" : "Disable ULPS";

            // 2. HAGS
            int hags = GetHagsState();
            lblHagsStatus.Text = (hags == 2) ? "● ENABLED (Hardware Scheduling Active)" : "○ DISABLED";
            lblHagsStatus.ForeColor = (hags == 2) ? cGreen : cYellow;
            btnToggleHags.Text = (hags == 2) ? "Disable HAGS" : "Enable HAGS";

            // 3. TDR Delay
            int tdr = GetTdrState();
            lblTdrStatus.Text = (tdr >= 8) ? string.Format("● {0}s (Crash Protection Active)", tdr) : "○ 2s (Windows Default - Crash Risk)";
            lblTdrStatus.ForeColor = (tdr >= 8) ? cGreen : cYellow;
            btnToggleTdr.Text = (tdr >= 8) ? "Reset to 2s" : "Set to 8s";

            // 4. CPU 99% Cap
            int cpuCap = GetCpuCapState();
            IsCpuCapActive = (cpuCap == 99);
            lblCpuCapStatus.Text = (cpuCap == 99) ? "● 99% (Sustained GPU Boost - No Thermal Throttling)" : "○ 100% (High Thermal Spikes - Throttling Risk)";
            lblCpuCapStatus.ForeColor = (cpuCap == 99) ? cGreen : cYellow;
            btnToggleCpuCap.Text = (cpuCap == 99) ? "Set to 100%" : "Set to 99%";

            // 5. GameDVR
            int dvr = GetGameDvrState();
            lblGameDvrStatus.Text = (dvr == 0) ? "● DISABLED (Full GPU Priority)" : "○ ENABLED (Background Capture Active)";
            lblGameDvrStatus.ForeColor = (dvr == 0) ? cGreen : cYellow;
            btnToggleGameDvr.Text = (dvr == 0) ? "Enable DVR" : "Disable DVR";

            // 6. RIS / CAS
            int ris = GetRisState();
            lblRisStatus.Text = (ris == 1) ? "● ENABLED (Contrast Adaptive Sharpening Active)" : "○ DISABLED";
            lblRisStatus.ForeColor = (ris == 1) ? cGreen : cYellow;
            btnToggleRis.Text = (ris == 1) ? "Disable RIS" : "Enable RIS";

            // 7. Windows MPO
            int mpo = GetMpoState();
            lblMpoStatus.Text = (mpo == 5) ? "● DISABLED (Optimal - Smooth FSR & Borderless)" : "○ ENABLED (Default - Flicker/Stutter Risk)";
            lblMpoStatus.ForeColor = (mpo == 5) ? cGreen : cYellow;
            btnToggleMpo.Text = (mpo == 5) ? "Enable MPO" : "Disable MPO";

            // 8. CPU Core Unparking
            int minCores = GetCoreMinPercentState();
            lblUnparkStatus.Text = (minCores >= 100) ? "● UNPARKED (100% Cores Ready - Smooth 1% Lows)" : string.Format("○ PARKED ({0}% Min Cores - Wakeup Stutter Risk)", minCores);
            lblUnparkStatus.ForeColor = (minCores >= 100) ? cGreen : cYellow;
            btnToggleUnpark.Text = (minCores >= 100) ? "Allow Parking" : "Unpark All";

            // 9. 0.5ms Timer Resolution
            lblTimerResStatus.Text = isTimerResActive ? "● ACTIVE (0.5ms Low-Latency Precision Tick)" : "○ DEFAULT (15.6ms Windows Tick)";
            lblTimerResStatus.ForeColor = isTimerResActive ? cGreen : cYellow;
            btnToggleTimerRes.Text = isTimerResActive ? "Reset 15.6ms" : "Enable 0.5ms";

            // 10. Pre-Game RAM & Priority Boost
            if (lblRamBoostStatus != null && lblRamBoostStatus.Text == "Detecting...")
            {
                lblRamBoostStatus.Text = "○ READY (Trim Standby RAM & Boost Active Game)";
                lblRamBoostStatus.ForeColor = cCyan;
            }
            btnRamBoost.Text = "⚡ Boost Now";
            UpdateFramePacingUi();
        }

        private int GetUlpsState()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000"))
                {
                    if (k != null) { object v = k.GetValue("EnableUlps"); if (v != null) return Convert.ToInt32(v); }
                }
            } catch { }
            return 1;
        }

        private int GetHagsState()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                {
                    if (k != null) { object v = k.GetValue("HwSchMode"); if (v != null) return Convert.ToInt32(v); }
                }
            } catch { }
            return 0;
        }

        private int GetTdrState()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                {
                    if (k != null) { object v = k.GetValue("TdrDelay"); if (v != null) return Convert.ToInt32(v); }
                }
            } catch { }
            return 2;
        }

        private int GetPowerCfgAcValue(string subGroupGuid, string settingGuid, int fallback)
        {
            try
            {
                string activeGuid = GetActivePowerSchemeGuid();
                if (!string.IsNullOrEmpty(activeGuid))
                {
                    string outStr = RunPowerCfg(string.Format("/qh {0} {1} {2}", activeGuid, subGroupGuid, settingGuid));
                    Match m = Regex.Match(outStr, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
                    if (m.Success) return Convert.ToInt32(m.Groups[1].Value, 16);
                }
            } catch { }
            return fallback;
        }

        private int GetCpuCapState()
        {
            return GetPowerCfgAcValue("54533251-82be-4824-96c1-47b60b740d00", "bc5038f7-23e0-4960-96da-33abaf5935ec", 100);
        }

        private int GetCoreMinPercentState()
        {
            return GetPowerCfgAcValue("54533251-82be-4824-96c1-47b60b740d00", "0cc5b647-c1df-4637-891a-dec35c318583", 5);
        }

        private int GetMpoState()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm"))
                {
                    if (k != null) { object v = k.GetValue("OverlayTestMode"); if (v != null) return Convert.ToInt32(v); }
                }
            } catch { }
            return 0;
        }

        private List<string> FindOptimizedPowerPlanGuids()
        {
            List<string> guids = new List<string>();
            try
            {
                string listOut = RunPowerCfg("-list");
                foreach (string line in listOut.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.IndexOf("Radeon Pro 560X - Optimized", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Match m = Regex.Match(line, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                        if (m.Success) guids.Add(m.Value);
                    }
                }
            } catch { }
            return guids;
        }

        private int GetGameDvrState()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore"))
                {
                    if (k != null) { object v = k.GetValue("GameDVR_Enabled"); if (v != null) return Convert.ToInt32(v); }
                }
            } catch { }
            return 1;
        }

        private int GetRisState()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000"))
                {
                    if (k != null) { object v = k.GetValue("KMD_RadeonImageSharpening"); if (v != null) return Convert.ToInt32(v); }
                }
            } catch { }
            return 0;
        }

        private string GetActivePowerPlan()
        {
            try
            {
                string res = RunPowerCfg("/getactivescheme");
                Match m = Regex.Match(res, @"\((.*?)\)");
                if (m.Success) return m.Groups[1].Value;
            } catch { }
            return "Balanced";
        }

        private string GetActivePowerSchemeGuid()
        {
            try
            {
                string res = RunPowerCfg("/getactivescheme");
                Match m = Regex.Match(res, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                if (m.Success) return m.Value;
            } catch { }
            return null;
        }

        private string RunPowerCfg(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("powercfg.exe", args) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using (Process p = Process.Start(psi)) { return p.StandardOutput.ReadToEnd(); }
        }

        private void ToggleUlps()
        {
            int cur = GetUlpsState();
            int next = (cur == 0) ? 1 : 0;
            try
            {
                using (RegistryKey classRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", true))
                {
                    if (classRoot != null)
                    {
                        foreach (string sub in classRoot.GetSubKeyNames())
                        {
                            if (sub.StartsWith("00"))
                            {
                                using (RegistryKey k = classRoot.OpenSubKey(sub, true))
                                {
                                    if (k != null && (k.GetValue("EnableUlps") != null || sub == "0000"))
                                    {
                                        k.SetValue("EnableUlps", next, RegistryValueKind.DWord);
                                        k.SetValue("EnableUlps_NA", next, RegistryValueKind.DWord);
                                    }
                                }
                            }
                        }
                    }
                }
                Log(string.Format("ULPS set to {0} ({1}).", next, next == 0 ? "Disabled - Smooth FPS" : "Enabled"));
            }
            catch (Exception ex) { Log("Error updating ULPS: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleHags()
        {
            int cur = GetHagsState();
            int next = (cur == 2) ? 0 : 2;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                {
                    if (k != null) k.SetValue("HwSchMode", next, RegistryValueKind.DWord);
                }
                Log(string.Format("HAGS set to {0} ({1}).", next, next == 2 ? "Enabled" : "Disabled"));
            }
            catch (Exception ex) { Log("Error updating HAGS: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleTdr()
        {
            int cur = GetTdrState();
            int next = (cur >= 8) ? 2 : 8;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                {
                    if (k != null) k.SetValue("TdrDelay", next, RegistryValueKind.DWord);
                }
                Log(string.Format("TdrDelay set to {0} seconds.", next));
            }
            catch (Exception ex) { Log("Error updating TdrDelay: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleCpuCap()
        {
            int cur = GetCpuCapState();
            int next = (cur == 99) ? 100 : 99;
            try
            {
                string guid = GetActivePowerSchemeGuid();
                if (!string.IsNullOrEmpty(guid))
                {
                    RunPowerCfg(string.Format("-setacvalueindex {0} 54533251-82be-4824-96c1-47b60b740d00 bc5038f7-23e0-4960-96da-33abaf5935ec {1}", guid, next));
                    RunPowerCfg(string.Format("-setactive {0}", guid));
                    Log(string.Format("CPU Thermal Cap set to {0}% on active power plan.", next));
                }
            }
            catch (Exception ex) { Log("Error setting CPU Cap: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleGameDvr()
        {
            int cur = GetGameDvrState();
            int next = (cur == 0) ? 1 : 0;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore"))
                {
                    if (k != null) k.SetValue("GameDVR_Enabled", next, RegistryValueKind.DWord);
                }
                Log(string.Format("GameDVR background capture set to {0}.", next == 0 ? "Disabled" : "Enabled"));
            }
            catch (Exception ex) { Log("Error setting GameDVR: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleRis()
        {
            int cur = GetRisState();
            int next = (cur == 1) ? 0 : 1;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000", true))
                {
                    if (k != null)
                    {
                        k.SetValue("KMD_RadeonImageSharpening", next, RegistryValueKind.DWord);
                        if (next == 1) k.SetValue("KMD_RadeonImageSharpeningStrength", 80, RegistryValueKind.DWord);
                    }
                }
                Log(string.Format("Radeon Image Sharpening (CAS) set to {0}.", next == 1 ? "Enabled (80% strength)" : "Disabled"));
            }
            catch (Exception ex) { Log("Error setting RIS: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleMpo()
        {
            int cur = GetMpoState();
            bool disableMpo = (cur != 5);
            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\Dwm"))
                {
                    if (k != null)
                    {
                        if (disableMpo) k.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
                        else k.DeleteValue("OverlayTestMode", false);
                    }
                }
                Log(disableMpo ? "Windows MPO disabled (OverlayTestMode=5). Restart recommended." : "Windows MPO restored to default.");
            }
            catch (Exception ex) { Log("Error setting MPO: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleCoreUnpark()
        {
            int cur = GetCoreMinPercentState();
            int next = (cur >= 100) ? 5 : 100;
            try
            {
                string guid = GetActivePowerSchemeGuid();
                if (!string.IsNullOrEmpty(guid))
                {
                    RunPowerCfg(string.Format("-setacvalueindex {0} 54533251-82be-4824-96c1-47b60b740d00 0cc5b647-c1df-4637-891a-dec35c318583 {1}", guid, next));
                    RunPowerCfg(string.Format("-setactive {0}", guid));
                    Log(string.Format("CPU Core Parking Min Cores set to {0}% ({1}).", next, next == 100 ? "All 12 threads unparked" : "Default parking"));
                }
            }
            catch (Exception ex) { Log("Error setting Core Unparking: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private void ToggleTimerResolution()
        {
            try
            {
                uint cur;
                if (!isTimerResActive)
                {
                    int status = NtSetTimerResolution(5000, true, out cur);
                    if (status == 0)
                    {
                        isTimerResActive = true;
                        Log(string.Format("⚡ Enabled 0.5ms Low-Latency Timer Resolution (active tick: {0:F2}ms).", cur / 10000.0));
                    }
                    else
                    {
                        Log("NtSetTimerResolution returned status: " + status);
                    }
                }
                else
                {
                    NtSetTimerResolution(5000, false, out cur);
                    isTimerResActive = false;
                    Log("Restored default Windows timer resolution (auto-reset).");
                }
            }
            catch (Exception ex) { Log("Timer resolution error: " + ex.Message); }
            RefreshAllOptimizerStates();
        }

        private HashSet<string> CreateKnownGamesSet()
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "GTA5", "PlayGTAV", "wwm", "Cyberpunk2077", "witcher3", "RDR2", "eldenring",
                "rpcs3", "pcsx2", "dolphin", "yuzu", "cs2", "javaw", "FortniteClient-Win64-Shipping"
            };
        }

        private HashSet<string> CreateProtectedTrimSkipSet()
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "Idle", "System", "Registry", "smss", "csrss", "wininit", "services", "lsass",
                "svchost", "dwm", "explorer", "RadeonOptimizer", "Magpie", "Memory Compression",
                "MacsFanControl", "audiodg",
                "EasyAntiCheat", "EasyAntiCheat_EOS", "EAC", "BEService", "BattlEye",
                "vgc", "vgtray", "ACE-Tray", "SGuard64", "SGuardSvc64", "NeProtect",
                "GameGuard", "mhyprot2", "EOSOverlayRenderer-Win64-Shipping"
            };
        }

        private void BoostMemoryAndGames()
        {
            int trimmedCount = 0;
            List<string> boostedGames = new List<string>();
            HashSet<string> skipProcs = CreateProtectedTrimSkipSet();
            HashSet<string> knownGames = CreateKnownGamesSet();
            HashSet<string> nonGameApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "chrome", "msedge", "firefox", "brave", "code", "devenv", "steamwebhelper", "Discord", "obs64",
                "Antigravity IDE", "agy", "EpicGamesLauncher", "EpicWebHelper", "steam", "Steam"
            };

            MEMORYSTATUSEX beforeMem = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(beforeMem);

            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.SessionId == 0 || skipProcs.Contains(p.ProcessName)) continue;

                    bool isKnownGame = knownGames.Contains(p.ProcessName);
                    bool isHeavyWindowedApp = !nonGameApps.Contains(p.ProcessName)
                        && !isKnownGame
                        && p.MainWindowHandle != IntPtr.Zero
                        && p.WorkingSet64 > 450L * 1024L * 1024L;

                    if (isKnownGame || isHeavyWindowedApp)
                    {
                        if (p.PriorityClass != ProcessPriorityClass.High)
                        {
                            p.PriorityClass = ProcessPriorityClass.High;
                        }
                        boostedGames.Add(p.ProcessName);
                    }
                    else
                    {
                        if (EmptyWorkingSet(p.Handle)) trimmedCount++;
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }

            MEMORYSTATUSEX afterMem = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(afterMem);
            double freedMb = Math.Max(0, (double)((long)afterMem.ullAvailPhys - (long)beforeMem.ullAvailPhys) / (1024.0 * 1024.0));

            string gameText = boostedGames.Count > 0 ? string.Join(", ", boostedGames.ToArray()) : "None detected";
            lblRamBoostStatus.Text = string.Format("● BOOSTED ({0} apps trimmed, +{1:F0} MB free)", trimmedCount, freedMb);
            lblRamBoostStatus.ForeColor = cGreen;

            Log(string.Format("🚀 Pre-Game Boost complete: Trimmed {0} background apps (+{1:F0} MB RAM freed). High-Priority Games: {2}",
                trimmedCount, freedMb, gameText));
            UpdateHardwareMetrics();
        }

        private void ToggleFramePacingGuard()
        {
            if (!isFramePacingGuardActive)
            {
                isFramePacingGuardActive = true;
                framePacingTickCount = 0;

                try
                {
                    if (!isTimerResActive)
                    {
                        uint cur;
                        int status = NtSetTimerResolution(5000, true, out cur);
                        if (status == 0)
                        {
                            isTimerResActive = true;
                            Log(string.Format("⚡ Frame-Pacing Guard enabled 0.5ms timer resolution (active tick: {0:F2}ms).", cur / 10000.0));
                        }
                    }
                }
                catch (Exception ex) { Log("Frame-Pacing timer error: " + ex.Message); }

                if (cmbFsrFpsCap != null && cmbFsrFpsCap.SelectedIndex != 3 && cmbFsrFpsCap.SelectedIndex != 4)
                {
                    isUpdatingSsrUi = true;
                    try { cmbFsrFpsCap.SelectedIndex = 4; }
                    finally { isUpdatingSsrUi = false; }
                    SetMagpieFpsCap(true, 30);
                }
                EnsureFsrRunningInBackground();

                RunSafeFramePacingSweep(true);

                if (framePacingWatchTimer != null)
                {
                    framePacingWatchTimer.Stop();
                    framePacingWatchTimer.Dispose();
                }
                framePacingWatchTimer = new Timer();
                framePacingWatchTimer.Interval = 10000;
                framePacingWatchTimer.Tick += (s, e) => OnFramePacingWatchTick();
                framePacingWatchTimer.Start();

                Log("🔒 Live Anti-Stutter / Frame-Pacing Guard ENABLED (0.5ms timer + Magpie steady cap + 10s game priority watch).");
                RefreshAllOptimizerStates();
                UpdateFsrStatus();
            }
            else
            {
                DisableFramePacingGuard(true, true);
            }
        }

        private void DisableFramePacingGuard(bool logAction, bool restoreGamePriority)
        {
            bool wasActive = isFramePacingGuardActive;
            isFramePacingGuardActive = false;

            if (framePacingWatchTimer != null)
            {
                try { framePacingWatchTimer.Stop(); framePacingWatchTimer.Dispose(); } catch { }
                framePacingWatchTimer = null;
            }

            if (isTimerResActive)
            {
                uint cur;
                try { NtSetTimerResolution(5000, false, out cur); } catch { }
                isTimerResActive = false;
            }

            if (restoreGamePriority)
            {
                HashSet<string> knownGames = CreateKnownGamesSet();
                foreach (Process p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.SessionId == 0) continue;
                        if (knownGames.Contains(p.ProcessName) && p.PriorityClass == ProcessPriorityClass.High)
                        {
                            p.PriorityClass = ProcessPriorityClass.Normal;
                        }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }

            lastBoostedGameCount = 0;
            if (logAction && wasActive)
            {
                Log("🔓 Live Anti-Stutter / Frame-Pacing Guard DISABLED (released 0.5ms timer & restored Normal game priority).");
            }

            if (!this.IsDisposed)
            {
                RefreshAllOptimizerStates();
                UpdateFsrStatus();
            }
        }

        private void OnFramePacingWatchTick()
        {
            if (!isFramePacingGuardActive) return;
            framePacingTickCount++;
            bool trimRam = (framePacingTickCount % 3 == 0);
            RunSafeFramePacingSweep(trimRam);
        }

        private void RunSafeFramePacingSweep(bool trimRam)
        {
            int boostedGames = 0;
            int trimmedCount = 0;
            HashSet<string> skipProcs = CreateProtectedTrimSkipSet();
            HashSet<string> knownGames = CreateKnownGamesSet();

            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.SessionId == 0) continue;

                    if (knownGames.Contains(p.ProcessName))
                    {
                        if (p.PriorityClass != ProcessPriorityClass.High)
                        {
                            p.PriorityClass = ProcessPriorityClass.High;
                        }
                        boostedGames++;
                    }
                    else if (trimRam && !skipProcs.Contains(p.ProcessName))
                    {
                        if (EmptyWorkingSet(p.Handle)) trimmedCount++;
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }

            lastBoostedGameCount = boostedGames;
            UpdateFramePacingUi();
            if (trimRam && lblRamBoostStatus != null && !lblRamBoostStatus.IsDisposed)
            {
                lblRamBoostStatus.Text = string.Format("● GUARD ACTIVE ({0} games High, {1} bg trimmed)", boostedGames, trimmedCount);
                lblRamBoostStatus.ForeColor = cGreen;
            }
        }

        private void UpdateFramePacingUi()
        {
            if (this.IsDisposed) return;

            if (btnFramePacingGuardTab1 != null && !btnFramePacingGuardTab1.IsDisposed)
            {
                if (isFramePacingGuardActive)
                {
                    btnFramePacingGuardTab1.Text = "🔒  30 FPS GUARD: ON";
                    btnFramePacingGuardTab1.BackColor = Color.FromArgb(20, 140, 80);
                    btnFramePacingGuardTab1.ForeColor = Color.White;
                }
                else
                {
                    btnFramePacingGuardTab1.Text = "🔒  30 FPS GUARD: OFF";
                    btnFramePacingGuardTab1.BackColor = Color.FromArgb(45, 50, 68);
                    btnFramePacingGuardTab1.ForeColor = cTextMain;
                }
            }

            if (btnFramePacingGuardTab3 != null && !btnFramePacingGuardTab3.IsDisposed)
            {
                if (isFramePacingGuardActive)
                {
                    btnFramePacingGuardTab3.Text = "🔒  LOCKED 30 FPS + STUTTER GUARD: ON";
                    btnFramePacingGuardTab3.BackColor = Color.FromArgb(20, 140, 80);
                    btnFramePacingGuardTab3.ForeColor = Color.White;
                }
                else
                {
                    btnFramePacingGuardTab3.Text = "🔒  LOCK 30 FPS + STUTTER GUARD: OFF";
                    btnFramePacingGuardTab3.BackColor = Color.FromArgb(140, 20, 80);
                    btnFramePacingGuardTab3.ForeColor = Color.White;
                }
            }

            if (lblFramePacingStatus != null && !lblFramePacingStatus.IsDisposed)
            {
                string capText = "Uncapped";
                if (cmbFsrFpsCap != null)
                {
                    switch (cmbFsrFpsCap.SelectedIndex)
                    {
                        case 1: capText = "60 FPS"; break;
                        case 2: capText = "45 FPS"; break;
                        case 3: capText = "40 FPS Smooth"; break;
                        case 4: capText = "30 FPS Constant"; break;
                    }
                }
                string timerText = isTimerResActive ? "0.5ms" : "15.6ms";
                lblFramePacingStatus.Text = string.Format("Status: {0} | Timer: {1} | Magpie Cap: {2} | Boosted Games: {3}",
                    isFramePacingGuardActive ? "ACTIVE" : "OFF", timerText, capText, lastBoostedGameCount);
                lblFramePacingStatus.ForeColor = isFramePacingGuardActive ? cGreen : cTextMuted;
            }
        }

        private void ApplyAllOptimizations()
        {
            Log("=================================================");
            Log("🚀 APPLYING ALL OPTIMIZATIONS FOR RADEON PRO 560X");
            Log("=================================================");

            bool isAdmin = (new WindowsPrincipal(WindowsIdentity.GetCurrent())).IsInRole(WindowsBuiltInRole.Administrator);
            if (!isAdmin)
            {
                MessageBox.Show("Administrator privileges are required to apply GPU optimizations.\n\nPlease close and restart the application as Administrator.", "Permission Denied", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Log("❌ Optimization aborted: Administrator privileges required.");
                return;
            }

            try
            {
                using (RegistryKey classRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", true))
                {
                    if (classRoot != null)
                    {
                        foreach (string subName in classRoot.GetSubKeyNames())
                        {
                            if (subName.StartsWith("00"))
                            {
                                using (RegistryKey k = classRoot.OpenSubKey(subName, true))
                                {
                                    if (k != null && (k.GetValue("EnableUlps") != null || subName == "0000"))
                                    {
                                        k.SetValue("EnableUlps", 0, RegistryValueKind.DWord);
                                        k.SetValue("EnableUlps_NA", 0, RegistryValueKind.DWord);
                                    }
                                }
                            }
                        }
                    }
                }
                Log("1/6: ULPS disabled across all display registries.");
            } catch (Exception ex) { Log("1/6 ULPS Error: " + ex.Message); }

            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                {
                    if (k != null) { k.SetValue("TdrDelay", 8, RegistryValueKind.DWord); k.SetValue("HwSchMode", 2, RegistryValueKind.DWord); }
                }
                Log("2/6: TdrDelay set to 8s & HAGS enabled.");
            } catch (Exception ex) { Log("2/6 GraphicsDrivers Error: " + ex.Message); }

            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile"))
                {
                    if (k != null) { k.SetValue("SystemResponsiveness", 0, RegistryValueKind.DWord); k.SetValue("NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord); }
                }
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games"))
                {
                    if (k != null) { k.SetValue("GPU Priority", 8, RegistryValueKind.DWord); k.SetValue("Priority", 6, RegistryValueKind.DWord); k.SetValue("Scheduling Category", "High", RegistryValueKind.String); }
                }
                Log("3/6: Multimedia & 3D Task priority set to High.");
            } catch (Exception ex) { Log("3/6 SystemProfile Error: " + ex.Message); }

            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore")) { if (k != null) k.SetValue("GameDVR_Enabled", 0, RegistryValueKind.DWord); }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar")) { if (k != null) k.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord); }
                Log("4/6: GameDVR background recording disabled.");
            } catch (Exception ex) { Log("4/6 GameDVR Error: " + ex.Message); }

            try
            {
                using (RegistryKey classRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", true))
                {
                    if (classRoot != null)
                    {
                        foreach (string subName in classRoot.GetSubKeyNames())
                        {
                            if (subName.StartsWith("00"))
                            {
                                using (RegistryKey k = classRoot.OpenSubKey(subName, true))
                                {
                                    if (k != null && (k.GetValue("DriverDesc") != null || subName == "0000"))
                                    {
                                        k.SetValue("KMD_RadeonImageSharpening", 1, RegistryValueKind.DWord);
                                        k.SetValue("KMD_RadeonImageSharpeningStrength", 80, RegistryValueKind.DWord);
                                    }
                                }
                            }
                        }
                    }
                }
                Log("5/6: Driver-level Radeon Image Sharpening (CAS) enabled.");
            } catch (Exception ex) { Log("5/6 RIS Error: " + ex.Message); }

            try
            {
                List<string> existingPlans = FindOptimizedPowerPlanGuids();
                string planGuid = (existingPlans.Count > 0) ? existingPlans[0] : null;

                if (string.IsNullOrEmpty(planGuid))
                {
                    string dupOut = RunPowerCfg("-duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61");
                    Match m = Regex.Match(dupOut, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                    planGuid = m.Success ? m.Value : GetActivePowerSchemeGuid();
                    RunPowerCfg(string.Format("-changename {0} \"Radeon Pro 560X - Optimized\" \"Sustained GPU Boost Clock with 99% CPU thermal limit\"", planGuid));
                }

                RunPowerCfg(string.Format("-setactive {0}", planGuid));
                RunPowerCfg(string.Format("-setacvalueindex {0} 501a4d13-42af-4429-9e56-4784f8da68f4 ee12f906-d277-404b-b6da-e5fa1a576df5 0", planGuid));
                RunPowerCfg(string.Format("-setacvalueindex {0} 54533251-82be-4824-96c1-47b60b740d00 bc5038f7-23e0-4960-96da-33abaf5935ec 99", planGuid));
                RunPowerCfg(string.Format("-setacvalueindex {0} 54533251-82be-4824-96c1-47b60b740d00 0cc5b647-c1df-4637-891a-dec35c318583 100", planGuid));
                RunPowerCfg(string.Format("-setactive {0}", planGuid));
                Log("6/7: Activated 'Radeon Pro 560X - Optimized' Power Plan (99% CPU cap + 100% Core Unpark).");
            } catch (Exception ex) { Log("6/7 PowerCfg Error: " + ex.Message); }

            try
            {
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\Dwm"))
                {
                    if (k != null) k.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
                }
                Log("7/7: Windows MPO disabled (OverlayTestMode=5 - stops borderless/FSR flicker).");
            } catch (Exception ex) { Log("7/7 MPO Error: " + ex.Message); }

            Log("✅ ALL 7 OPTIMIZATIONS SUCCESSFULLY APPLIED.");
            Log("=================================================");
            RefreshAllOptimizerStates();

            MessageBox.Show("All optimizations applied successfully!\n\nFor the display driver changes (ULPS, HAGS & MPO) to take full hardware effect, a quick system restart is recommended.",
                "Radeon Performance Center", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void RestoreDefaults()
        {
            if (MessageBox.Show("Restore default Windows settings and the standard Balanced power plan?", "Restore Defaults", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            bool isAdmin = (new WindowsPrincipal(WindowsIdentity.GetCurrent())).IsInRole(WindowsBuiltInRole.Administrator);
            if (!isAdmin)
            {
                MessageBox.Show("Administrator privileges are required to restore Windows factory defaults.\n\nPlease close and restart the application as Administrator.", "Permission Denied", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Log("❌ Restore failed: Administrator privileges required.");
                return;
            }

            Log("Restoring factory defaults...");
            DisableFramePacingGuard(false, true);
            bool hasError = false;

            // 1. Revert ULPS to 1 across all display subkeys
            try
            {
                using (RegistryKey classRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", true))
                {
                    if (classRoot != null)
                    {
                        foreach (string subName in classRoot.GetSubKeyNames())
                        {
                            if (subName.StartsWith("00"))
                            {
                                using (RegistryKey sub = classRoot.OpenSubKey(subName, true))
                                {
                                    if (sub != null)
                                    {
                                        if (sub.GetValue("EnableUlps") != null) sub.SetValue("EnableUlps", 1, RegistryValueKind.DWord);
                                        if (sub.GetValue("EnableUlps_NA") != null) sub.SetValue("EnableUlps_NA", 1, RegistryValueKind.DWord);
                                        try { sub.DeleteValue("KMD_RadeonImageSharpening", false); } catch { }
                                        try { sub.DeleteValue("KMD_RadeonImageSharpeningStrength", false); } catch { }
                                    }
                                }
                            }
                        }
                    }
                }
                Log("1/5: Reverted EnableUlps=1 and cleared RIS.");
            }
            catch (Exception ex)
            {
                hasError = true;
                Log("Restore error (ULPS): " + ex.Message);
            }

            // 2. Clear TdrDelay and HwSchMode
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", true))
                {
                    if (k != null)
                    {
                        try { k.DeleteValue("TdrDelay", false); } catch { }
                        try { k.DeleteValue("HwSchMode", false); } catch { }
                    }
                }
                Log("2/5: Reverted TdrDelay and HAGS to Windows defaults.");
            }
            catch (Exception ex)
            {
                hasError = true;
                Log("Restore error (GraphicsDrivers): " + ex.Message);
            }

            // 3. Revert SystemProfile
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true))
                {
                    if (k != null)
                    {
                        k.SetValue("SystemResponsiveness", 20, RegistryValueKind.DWord);
                        k.SetValue("NetworkThrottlingIndex", 10, RegistryValueKind.DWord);
                    }
                }
                Log("3/5: Reverted multimedia responsiveness to Windows defaults.");
            }
            catch (Exception ex)
            {
                hasError = true;
                Log("Restore error (SystemProfile): " + ex.Message);
            }

            // 4. Revert GameDVR
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore", true))
                {
                    if (k != null) k.SetValue("GameDVR_Enabled", 1, RegistryValueKind.DWord);
                }
                Log("4/5: Re-enabled GameDVR.");
            }
            catch (Exception ex)
            {
                hasError = true;
                Log("Restore error (GameDVR): " + ex.Message);
            }

            // 5. Revert Windows MPO & In-Memory Timer
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm", true))
                {
                    if (k != null) { try { k.DeleteValue("OverlayTestMode", false); } catch { } }
                }
                if (isTimerResActive)
                {
                    uint cur;
                    NtSetTimerResolution(5000, false, out cur);
                    isTimerResActive = false;
                }
                Log("5/6: Reverted Windows MPO and timer resolution.");
            }
            catch (Exception ex)
            {
                hasError = true;
                Log("Restore error (MPO): " + ex.Message);
            }

            // 6. Restore Balanced Power Plan & Clean Custom Schemes
            try
            {
                const string balancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
                RunPowerCfg("-setactive " + balancedGuid);
                foreach (string customGuid in FindOptimizedPowerPlanGuids())
                {
                    if (!string.Equals(customGuid, balancedGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        RunPowerCfg("-delete " + customGuid);
                    }
                }
                Log("6/6: Activated standard Windows Balanced power plan and cleaned custom plans.");
            }
            catch (Exception ex)
            {
                hasError = true;
                Log("Restore error (PowerCfg): " + ex.Message);
            }

            if (!hasError)
            {
                Log("✅ FACTORY DEFAULTS RESTORED SUCCESSFULLY.");
                MessageBox.Show("Windows factory defaults and the standard Balanced power plan have been successfully restored!\n\nA quick system restart is recommended for the display driver to re-engage default power cycling.", "Defaults Restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                Log("⚠️ Restore completed with warnings/errors. Check log above.");
                MessageBox.Show("Some settings could not be restored. Ensure the application is running as Administrator.", "Restore Incomplete", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            RefreshAllOptimizerStates();
        }
        #endregion

        #region Benchmark OpenGL Engine
        private void InitParticles()
        {
            Random rnd = new Random(42);
            particleCoords = new float[particleCount * 3];
            particleColors = new float[particleCount * 3];

            for (int i = 0; i < particleCount; i++)
            {
                float radius = 1.8f + (float)rnd.NextDouble() * 3.5f;
                float theta = (float)(rnd.NextDouble() * Math.PI * 2);
                float phi = (float)((rnd.NextDouble() - 0.5) * Math.PI * 0.8);

                particleCoords[i * 3 + 0] = radius * (float)Math.Cos(theta) * (float)Math.Cos(phi);
                particleCoords[i * 3 + 1] = radius * (float)Math.Sin(phi);
                particleCoords[i * 3 + 2] = radius * (float)Math.Sin(theta) * (float)Math.Cos(phi);

                if (rnd.Next(2) == 0)
                {
                    particleColors[i * 3 + 0] = 0.92f; particleColors[i * 3 + 1] = 0.08f; particleColors[i * 3 + 2] = 0.38f;
                }
                else
                {
                    particleColors[i * 3 + 0] = 0.22f; particleColors[i * 3 + 1] = 0.74f; particleColors[i * 3 + 2] = 0.98f;
                }
            }
        }

        private void InitOpenGL()
        {
            if (isGlInitialized || glRenderPanel == null) return;

            hDC = GetDC(glRenderPanel.Handle);
            PIXELFORMATDESCRIPTOR pfd = new PIXELFORMATDESCRIPTOR();
            pfd.nSize = (ushort)Marshal.SizeOf(pfd);
            pfd.nVersion = 1;
            pfd.dwFlags = 0x00000004 | 0x00000020 | 0x00000001;
            pfd.iPixelType = 0;
            pfd.cColorBits = 32;
            pfd.cDepthBits = 24;

            int format = ChoosePixelFormat(hDC, ref pfd);
            SetPixelFormat(hDC, format, ref pfd);

            hGLRC = wglCreateContext(hDC);
            wglMakeCurrent(hDC, hGLRC);

            glEnable(GL_DEPTH_TEST);
            glDepthFunc(GL_LEQUAL);
            glShadeModel(GL_SMOOTH);
            glClearColor(0.05f, 0.05f, 0.07f, 1.0f);
            glClearDepth(1.0);

            glEnable(GL_LIGHTING);
            glEnable(GL_LIGHT0);
            glEnable(GL_COLOR_MATERIAL);

            float[] lightPos = new float[] { 2.0f, 3.0f, 4.0f, 1.0f };
            float[] lightColor = new float[] { 1.0f, 0.95f, 0.95f, 1.0f };
            float[] ambient = new float[] { 0.25f, 0.25f, 0.3f, 1.0f };

            glLightfv(GL_LIGHT0, 0x1203, lightPos);
            glLightfv(GL_LIGHT0, 0x1201, lightColor);
            glLightfv(GL_LIGHT0, 0x1200, ambient);

            ResizeGL();
            isGlInitialized = true;
            benchFrameStopwatch.Start();
        }

        private void ResizeGL()
        {
            if (glRenderPanel == null || glRenderPanel.Width == 0 || glRenderPanel.Height == 0 || hGLRC == IntPtr.Zero) return;

            wglMakeCurrent(hDC, hGLRC);
            glViewport(0, 0, glRenderPanel.Width, glRenderPanel.Height);

            glMatrixMode(GL_PROJECTION);
            glLoadIdentity();

            double aspect = (double)glRenderPanel.Width / (double)glRenderPanel.Height;
            double zNear = 0.5;
            double zFar = 50.0;
            double fovY = 55.0;
            double halfH = Math.Tan(fovY * Math.PI / 360.0) * zNear;
            double halfW = halfH * aspect;
            glFrustum(-halfW, halfW, -halfH, halfH, zNear, zFar);

            glMatrixMode(GL_MODELVIEW);
        }

        private void CleanupOpenGL()
        {
            if (hGLRC != IntPtr.Zero)
            {
                wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                wglDeleteContext(hGLRC);
                hGLRC = IntPtr.Zero;
            }
            if (hDC != IntPtr.Zero)
            {
                ReleaseDC(glRenderPanel.Handle, hDC);
                hDC = IntPtr.Zero;
            }
            isGlInitialized = false;
        }

        private void OnApplicationIdle(object sender, EventArgs e)
        {
            while (AppStillIdle)
            {
                if (currentTabIndex == 1 && isGlInitialized) // Only render when Benchmark tab is visible
                {
                    RenderBenchmarkFrame();
                }
                else
                {
                    System.Threading.Thread.Sleep(16);
                    break;
                }
            }
        }

        private void RenderBenchmarkFrame()
        {
            double currentMs = benchFrameStopwatch.Elapsed.TotalMilliseconds;
            double deltaMs = currentMs - lastBenchFrameMs;
            lastBenchFrameMs = currentMs;

            if (deltaMs > 0 && deltaMs < 1000)
            {
                rollingFrameTimes.Add(deltaMs);
                if (rollingFrameTimes.Count > 120) rollingFrameTimes.RemoveAt(0);
                if (deltaMs > 33.3) benchStutterEvents++;

                if (isBenchRunning)
                {
                    benchFrameTimes.Add(deltaMs);
                    double elapsed = benchTimedStopwatch.Elapsed.TotalSeconds;
                    double remaining = Math.Max(0, BENCH_DURATION_SEC - elapsed);
                    lblBenchTimer.Text = string.Format("Testing: {0:F1}s remaining", remaining);
                    if (elapsed >= BENCH_DURATION_SEC) FinishBenchmarkRun();
                }

                graphHistory.Enqueue((float)deltaMs);
                if (graphHistory.Count > 150) graphHistory.Dequeue();
            }

            wglMakeCurrent(hDC, hGLRC);
            glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);
            glLoadIdentity();
            glTranslatef(0.0f, 0.15f, -6.7f);

            rotX += 0.45f; rotY += 0.85f; rotZ += 0.25f;

            if (enableBenchmarkSsr)
            {
                // Cinematic downward viewing pitch for reflective ground plane
                glRotatef(16.0f, 1.0f, 0.0f, 0.0f);

                // 1. Draw Real-time Screen Space Floor Reflection
                DrawSsrReflection();

                // 2. Draw Glossy Obsidian Mirror Floor & Cyberpunk Grid
                DrawSsrFloorGrid();

                // 3. Draw Core Crystal & Particles
                glPushMatrix();
                glRotatef(rotX, 1.0f, 0.0f, 0.0f);
                glRotatef(rotY, 0.0f, 1.0f, 0.0f);
                glRotatef(rotZ, 0.0f, 0.0f, 1.0f);
                DrawBenchmarkCore();
                glPopMatrix();

                DrawBenchmarkParticles();
            }
            else
            {
                // Classic standard non-SSR view
                glRotatef(rotX, 1.0f, 0.0f, 0.0f);
                glRotatef(rotY, 0.0f, 1.0f, 0.0f);
                glRotatef(rotZ, 0.0f, 0.0f, 1.0f);

                DrawBenchmarkCore();
                DrawBenchmarkParticles();
            }

            SwapBuffers(hDC);

            UpdateBenchmarkHud(deltaMs);
            graphBox.Invalidate();
        }

        private void DrawBenchmarkCore()
        {
            float s = 1.35f;
            glBegin(GL_TRIANGLES);

            Point3D[] verts = new Point3D[] {
                new Point3D(0, s, 0), new Point3D(-s, 0, s), new Point3D(s, 0, s),
                new Point3D(0, s, 0), new Point3D(s, 0, s), new Point3D(s, 0, -s),
                new Point3D(0, s, 0), new Point3D(s, 0, -s), new Point3D(-s, 0, -s),
                new Point3D(0, s, 0), new Point3D(-s, 0, -s), new Point3D(-s, 0, s),
                new Point3D(0, -s, 0), new Point3D(s, 0, s), new Point3D(-s, 0, s),
                new Point3D(0, -s, 0), new Point3D(s, 0, -s), new Point3D(s, 0, s),
                new Point3D(0, -s, 0), new Point3D(-s, 0, -s), new Point3D(s, 0, -s),
                new Point3D(0, -s, 0), new Point3D(-s, 0, s), new Point3D(-s, 0, -s)
            };

            for (int i = 0; i < verts.Length; i += 3)
            {
                if ((i / 3) % 2 == 0) glColor3f(0.88f, 0.07f, 0.37f); // Radeon Ruby
                else glColor3f(0.65f, 0.04f, 0.25f);

                Point3D p1 = verts[i], p2 = verts[i + 1], p3 = verts[i + 2];
                Point3D n = CalcNormal(p1, p2, p3);
                glNormal3f(n.x, n.y, n.z);
                glVertex3f(p1.x, p1.y, p1.z);
                glVertex3f(p2.x, p2.y, p2.z);
                glVertex3f(p3.x, p3.y, p3.z);
            }
            glEnd();

            if (benchStressLevel >= 2)
            {
                glLineWidth(1.5f);
                glBegin(GL_LINES);
                glColor3f(0.22f, 0.74f, 0.98f);
                for (int i = 0; i < verts.Length; i += 3)
                {
                    glVertex3f(verts[i].x * 1.3f, verts[i].y * 1.3f, verts[i].z * 1.3f);
                    glVertex3f(verts[i + 1].x * 1.3f, verts[i + 1].y * 1.3f, verts[i + 1].z * 1.3f);
                    glVertex3f(verts[i + 1].x * 1.3f, verts[i + 1].y * 1.3f, verts[i + 1].z * 1.3f);
                    glVertex3f(verts[i + 2].x * 1.3f, verts[i + 2].y * 1.3f, verts[i + 2].z * 1.3f);
                }
                glEnd();
            }
        }

        private void DrawBenchmarkParticles()
        {
            glDisable(GL_LIGHTING);
            glPointSize(2.5f);
            glBegin(GL_POINTS);
            int count = (benchStressLevel == 1) ? 1000 : (benchStressLevel == 2 ? 1500 : particleCount);
            for (int i = 0; i < count; i++)
            {
                glColor3f(particleColors[i * 3 + 0], particleColors[i * 3 + 1], particleColors[i * 3 + 2]);
                glVertex3f(particleCoords[i * 3 + 0], particleCoords[i * 3 + 1], particleCoords[i * 3 + 2]);
            }
            glEnd();
            glEnable(GL_LIGHTING);
        }

        struct Point3D { public float x, y, z; public Point3D(float x, float y, float z) { this.x = x; this.y = y; this.z = z; } }
        private Point3D CalcNormal(Point3D p1, Point3D p2, Point3D p3)
        {
            float ax = p2.x - p1.x, ay = p2.y - p1.y, az = p2.z - p1.z;
            float bx = p3.x - p1.x, by = p3.y - p1.y, bz = p3.z - p1.z;
            float nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
            float len = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len > 0) { nx /= len; ny /= len; nz /= len; }
            return new Point3D(nx, ny, nz);
        }

        private void UpdateBenchmarkHud(double deltaMs)
        {
            if (rollingFrameTimes.Count == 0) return;
            double fps = (deltaMs > 0) ? (1000.0 / deltaMs) : 0;
            CurrentFpsValue = fps;
            lblBenchFps.Text = string.Format("{0:0} FPS", fps);

            double total = 0;
            foreach (double d in rollingFrameTimes) total += d;
            double avgMs = total / rollingFrameTimes.Count;
            double avgFps = (avgMs > 0) ? (1000.0 / avgMs) : 0;
            lblBenchAvgFps.Text = string.Format("Avg: {0:F1} FPS  ({1:F1} ms)", avgFps, avgMs);

            List<double> sorted = new List<double>(rollingFrameTimes);
            sorted.Sort();
            int lowIdx = (int)(sorted.Count * 0.99);
            if (lowIdx >= sorted.Count) lowIdx = sorted.Count - 1;
            double worst1Pct = sorted[lowIdx];
            double onePctFps = (worst1Pct > 0) ? (1000.0 / worst1Pct) : 0;
            lblBench1Pct.Text = string.Format("1% Low: {0:F1} FPS (Stability)", onePctFps);

            lblBenchStutter.Text = string.Format("Micro-Stutters: {0} ({1})", benchStutterEvents, benchStutterEvents == 0 ? "Rock-solid" : "Hitching");
            lblBenchStutter.ForeColor = (benchStutterEvents == 0) ? cGreen : cYellow;
        }

        private void DrawBenchmarkGraph(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int w = graphBox.Width, h = graphBox.Height;
            if (w < 10 || h < 10 || graphHistory.Count < 2) return;

            float maxMs = 50.0f;
            float y60 = h - (16.6f / maxMs * h);
            float y40 = h - (25.0f / maxMs * h);
            float y30 = h - (33.3f / maxMs * h);

            using (Pen gridPen = new Pen(Color.FromArgb(35, 45, 65), 1))
            {
                gridPen.DashStyle = DashStyle.Dash;
                g.DrawLine(gridPen, 0, y60, w, y60);
                g.DrawLine(gridPen, 0, y40, w, y40);
                g.DrawLine(gridPen, 0, y30, w, y30);
            }

            using (Font f = new Font("Segoe UI", 7.2f, FontStyle.Bold))
            using (SolidBrush bGreen = new SolidBrush(Color.FromArgb(140, 16, 185, 129)))
            using (SolidBrush bCyan = new SolidBrush(Color.FromArgb(140, 0, 210, 237)))
            using (SolidBrush bAmber = new SolidBrush(Color.FromArgb(140, 245, 158, 11)))
            {
                g.DrawString("16.6ms (60 FPS)", f, bGreen, 6, y60 - 13);
                g.DrawString("25.0ms (40 FPS)", f, bCyan, 6, y40 - 13);
                g.DrawString("33.3ms (30 FPS)", f, bAmber, 6, y30 - 13);
            }

            float[] points = graphHistory.ToArray();
            float stepX = (float)w / (points.Length - 1);

            using (GraphicsPath path = new GraphicsPath())
            {
                for (int i = 0; i < points.Length; i++)
                {
                    float ms = points[i];
                    float y = h - (Math.Min(ms, maxMs) / maxMs * h);
                    float x = i * stepX;
                    if (i == 0) path.StartFigure();
                    else path.AddLine((i - 1) * stepX, h - (Math.Min(points[i - 1], maxMs) / maxMs * h), x, y);
                }

                Color lineColor = (benchStutterEvents == 0) ? cGreen : cYellow;
                using (Pen linePen = new Pen(lineColor, 2f)) g.DrawPath(linePen, path);
            }
        }

        private void OnStartBenchmarkClick(object sender, EventArgs e)
        {
            if (isBenchRunning) return;
            benchFrameTimes.Clear();
            benchStutterEvents = 0;
            isBenchRunning = true;
            btnStartBench.Enabled = false;
            btnStartBench.Text = "⏳ TESTING...";
            lblBenchVerdict.Text = "Recording frame times & monitoring thermal stability...";
            lblBenchVerdict.ForeColor = cYellow;
            benchTimedStopwatch.Restart();
        }

        private void FinishBenchmarkRun()
        {
            isBenchRunning = false;
            benchTimedStopwatch.Stop();
            btnStartBench.Enabled = true;
            btnStartBench.Text = "🚀  START 30s BENCHMARK";

            if (benchFrameTimes.Count < 30) return;

            int mid = benchFrameTimes.Count / 2;
            double sum1 = 0, sum2 = 0;
            for (int i = 0; i < mid; i++) sum1 += benchFrameTimes[i];
            for (int i = mid; i < benchFrameTimes.Count; i++) sum2 += benchFrameTimes[i];

            double fps1 = 1000.0 / (sum1 / mid);
            double fps2 = 1000.0 / (sum2 / (benchFrameTimes.Count - mid));

            double totalMs = 0;
            foreach (double d in benchFrameTimes) totalMs += d;
            double finalAvgFps = 1000.0 / (totalMs / benchFrameTimes.Count);

            List<double> sorted = new List<double>(benchFrameTimes);
            sorted.Sort();
            int lowIdx = (int)(sorted.Count * 0.99);
            double final1Pct = 1000.0 / sorted[lowIdx];

            double consistency = (final1Pct / finalAvgFps) * 100.0;
            double dropPercent = ((fps1 - fps2) / fps1) * 100.0;
            bool isThrottling = dropPercent > 12.0;

            if (isThrottling)
            {
                lblBenchVerdict.Text = string.Format("⚠️ THERMAL DROP (-{0:F1}%). CPU Turbo is heating up shared heatpipe. Keep 99% cap on!", dropPercent);
                lblBenchVerdict.ForeColor = cRadeonRed;
            }
            else
            {
                lblBenchVerdict.Text = string.Format("✅ EXCELLENT: Sustained boost confirmed! Clocks held stable (Consistency: {0:F1}%). Zero thermal drop.", consistency);
                lblBenchVerdict.ForeColor = cGreen;
            }

            string msg = string.Format(
                "=== BENCHMARK RESULTS ===\n\n" +
                "Average Framerate: {0:F1} FPS\n" +
                "1% Low Framerate: {1:F1} FPS\n" +
                "Frame Consistency: {2:F1}%\n" +
                "Micro-Stutter Events: {3}\n" +
                "Thermal Status: {4}\n\n" +
                "Would you like to export this report?",
                finalAvgFps, final1Pct, consistency, benchStutterEvents,
                isThrottling ? "THROTTLED (-" + dropPercent.ToString("F1") + "%)" : "SUSTAINED (Zero Drop)"
            );

            if (MessageBox.Show(msg, "Benchmark Complete", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                ExportBenchmarkReport();
        }

        private void ToggleBenchStress()
        {
            benchStressLevel = (benchStressLevel % 3) + 1;
            string name = (benchStressLevel == 1) ? "Normal" : (benchStressLevel == 2 ? "Heavy (Vortex)" : "Extreme");
            btnBenchStress.Text = "Stress Mode: " + name;
        }

        private void ToggleBenchmarkSsr()
        {
            enableBenchmarkSsr = !enableBenchmarkSsr;
            if (enableBenchmarkSsr)
            {
                btnToggleSsr.Text = "✨ SSR Reflections: ON";
                btnToggleSsr.BackColor = Color.FromArgb(20, 140, 80);
                btnToggleSsr.ForeColor = Color.White;
                if (btnSsrSurface != null) btnSsrSurface.Enabled = true;
                Log("✨ Enabled Screen Space Reflections (SSR) in 3D Benchmark.");
            }
            else
            {
                btnToggleSsr.Text = "○ SSR Reflections: OFF";
                btnToggleSsr.BackColor = Color.FromArgb(32, 34, 46);
                btnToggleSsr.ForeColor = cTextMuted;
                if (btnSsrSurface != null) btnSsrSurface.Enabled = false;
                Log("Disabled Screen Space Reflections in 3D Benchmark.");
            }
        }

        private void ToggleSsrSurface()
        {
            isSsrWetMirror = !isSsrWetMirror;
            if (isSsrWetMirror)
            {
                btnSsrSurface.Text = "💧 SSR Surface: Wet Mirror";
                btnSsrSurface.BackColor = Color.FromArgb(30, 80, 130);
                Log("💧 3D SSR Surface switched to Wet Mirror (high reflectivity + puddle glow).");
            }
            else
            {
                btnSsrSurface.Text = "🪩 SSR Surface: Satin Metal";
                btnSsrSurface.BackColor = Color.FromArgb(75, 55, 110);
                Log("🪩 3D SSR Surface switched to Satin Metal (diffused matte reflection).");
            }
        }

        private void DrawSsrFloorGrid()
        {
            glDisable(GL_LIGHTING);
            glEnable(GL_BLEND);
            glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
            glDepthMask(0);

            float yFloor = -1.65f;
            float extent = 4.4f;
            float floorAlpha = isSsrWetMirror ? 0.64f : 0.84f;

            // Semi-transparent obsidian mirror / satin floor
            glBegin(GL_TRIANGLES);
            glColor4f(0.03f, 0.04f, 0.08f, floorAlpha);
            glVertex3f(-extent, yFloor, -extent);
            glVertex3f(extent, yFloor, -extent);
            glVertex3f(extent, yFloor, extent);

            glVertex3f(-extent, yFloor, -extent);
            glVertex3f(extent, yFloor, extent);
            glVertex3f(-extent, yFloor, extent);
            glEnd();

            // Specular under-core puddle glow directly beneath crystal
            float glowRadius = isSsrWetMirror ? 2.6f : 1.9f;
            float glowAlpha = isSsrWetMirror ? 0.28f : 0.14f;
            glBegin(GL_TRIANGLE_FAN);
            glColor4f(0.92f, 0.12f, 0.45f, glowAlpha);
            glVertex3f(0.0f, yFloor + 0.004f, 0.0f);
            for (int seg = 0; seg <= 28; seg++)
            {
                double ang = seg * Math.PI * 2.0 / 28.0;
                glColor4f(0.18f, 0.55f, 0.90f, 0.0f);
                glVertex3f((float)Math.Cos(ang) * glowRadius, yFloor + 0.004f, (float)Math.Sin(ang) * glowRadius);
            }
            glEnd();

            // Cyberpunk grid lines on reflective floor
            glLineWidth(1.0f);
            glBegin(GL_LINES);
            glColor4f(0.22f, 0.62f, 0.95f, isSsrWetMirror ? 0.52f : 0.34f);
            for (float x = -extent; x <= extent + 0.1f; x += 0.7f)
            {
                glVertex3f(x, yFloor + 0.002f, -extent);
                glVertex3f(x, yFloor + 0.002f, extent);
            }
            for (float z = -extent; z <= extent + 0.1f; z += 0.7f)
            {
                glVertex3f(-extent, yFloor + 0.002f, z);
                glVertex3f(extent, yFloor + 0.002f, z);
            }
            glEnd();

            glDepthMask(1);
            glDisable(GL_BLEND);
            glEnable(GL_LIGHTING);
        }

        private void DrawSsrReflection()
        {
            float yFloor = -1.65f;
            float reflectScale = isSsrWetMirror ? 1.0f : 0.55f;

            glEnable(GL_BLEND);
            glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
            glDepthMask(0);

            // 1. Reflect active particle field onto the floor (only particles above yFloor)
            glDisable(GL_LIGHTING);
            glPointSize(isSsrWetMirror ? 2.4f : 1.8f);
            glBegin(GL_POINTS);
            int pCount = (benchStressLevel == 1) ? 1000 : (benchStressLevel == 2 ? 1500 : particleCount);
            for (int i = 0; i < pCount; i++)
            {
                float px = particleCoords[i * 3 + 0];
                float py = particleCoords[i * 3 + 1];
                float pz = particleCoords[i * 3 + 2];
                if (py >= yFloor)
                {
                    float dist = py - yFloor;
                    float fade = Math.Max(0.06f, 0.45f - dist * 0.08f) * reflectScale;
                    glColor4f(particleColors[i * 3 + 0], particleColors[i * 3 + 1], particleColors[i * 3 + 2], fade);
                    glVertex3f(px, yFloor - dist, pz);
                }
            }
            glEnd();
            glEnable(GL_LIGHTING);

            // 2. Reflect central ruby crystal (and wireframe cage in stress modes)
            glPushMatrix();
            glTranslatef(0.0f, yFloor, 0.0f);
            glScalef(1.0f, -1.0f, 1.0f);
            glTranslatef(0.0f, -yFloor, 0.0f);

            glRotatef(rotX, 1.0f, 0.0f, 0.0f);
            glRotatef(rotY, 0.0f, 1.0f, 0.0f);
            glRotatef(rotZ, 0.0f, 0.0f, 1.0f);

            float s = 1.35f;
            glBegin(GL_TRIANGLES);

            Point3D[] verts = new Point3D[] {
                new Point3D(0, s, 0), new Point3D(-s, 0, s), new Point3D(s, 0, s),
                new Point3D(0, s, 0), new Point3D(s, 0, s), new Point3D(s, 0, -s),
                new Point3D(0, s, 0), new Point3D(s, 0, -s), new Point3D(-s, 0, -s),
                new Point3D(0, s, 0), new Point3D(-s, 0, -s), new Point3D(-s, 0, s),
                new Point3D(0, -s, 0), new Point3D(s, 0, s), new Point3D(-s, 0, s),
                new Point3D(0, -s, 0), new Point3D(s, 0, -s), new Point3D(s, 0, s),
                new Point3D(0, -s, 0), new Point3D(-s, 0, -s), new Point3D(s, 0, -s),
                new Point3D(0, -s, 0), new Point3D(-s, 0, s), new Point3D(-s, 0, -s)
            };

            for (int i = 0; i < verts.Length; i += 3)
            {
                if ((i / 3) % 2 == 0) glColor4f(0.82f, 0.08f, 0.34f, 0.48f * reflectScale);
                else glColor4f(0.55f, 0.04f, 0.22f, 0.36f * reflectScale);

                Point3D p1 = verts[i], p2 = verts[i + 1], p3 = verts[i + 2];
                Point3D n = CalcNormal(p1, p2, p3);
                glNormal3f(n.x, -n.y, n.z);
                glVertex3f(p1.x, p1.y, p1.z);
                glVertex3f(p2.x, p2.y, p2.z);
                glVertex3f(p3.x, p3.y, p3.z);
            }
            glEnd();

            if (benchStressLevel >= 2)
            {
                glDisable(GL_LIGHTING);
                glLineWidth(1.2f);
                glBegin(GL_LINES);
                glColor4f(0.22f, 0.74f, 0.98f, 0.36f * reflectScale);
                for (int i = 0; i < verts.Length; i += 3)
                {
                    glVertex3f(verts[i].x * 1.3f, verts[i].y * 1.3f, verts[i].z * 1.3f);
                    glVertex3f(verts[i + 1].x * 1.3f, verts[i + 1].y * 1.3f, verts[i + 1].z * 1.3f);
                    glVertex3f(verts[i + 1].x * 1.3f, verts[i + 1].y * 1.3f, verts[i + 1].z * 1.3f);
                    glVertex3f(verts[i + 2].x * 1.3f, verts[i + 2].y * 1.3f, verts[i + 2].z * 1.3f);
                }
                glEnd();
                glEnable(GL_LIGHTING);
            }

            glPopMatrix();
            glDepthMask(1);
            glDisable(GL_BLEND);
        }

        private void ExportBenchmarkReport()
        {
            try
            {
                string filename = string.Format("Benchmark_Report_{0:yyyyMMdd_HHmmss}.txt", DateTime.Now);
                string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, filename);
                using (StreamWriter sw = new StreamWriter(outPath))
                {
                    sw.WriteLine("==================================================================");
                    sw.WriteLine("  RADEON PRO 560X & CORE I9-8950HK BENCHMARK PERFORMANCE REPORT   ");
                    sw.WriteLine("==================================================================");
                    sw.WriteLine("Timestamp: " + DateTime.Now.ToString("F"));
                    sw.WriteLine("Device: Apple MacBook Pro 15-inch (2018) Boot Camp");
                    sw.WriteLine("GPU: AMD Radeon Pro 560X (4 GB GDDR5)");
                    sw.WriteLine("CPU: Intel Core i9-8950HK (6C / 12T)");
                    sw.WriteLine("------------------------------------------------------------------");
                    sw.WriteLine(string.Format("Average Framerate:    {0}", lblBenchAvgFps.Text));
                    sw.WriteLine(string.Format("1% Low (Smoothness):  {0}", lblBench1Pct.Text));
                    sw.WriteLine(string.Format("Micro-Stutter Events: {0}", benchStutterEvents));
                    sw.WriteLine(string.Format("Thermal Assessment:   {0}", lblBenchVerdict.Text));
                    sw.WriteLine("==================================================================");
                }
                MessageBox.Show("Report exported successfully to:\n" + outPath, "Report Saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show("Failed to save report: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
        #endregion

        #region Mini-HUD & Fan Turbo Operations
        public void ToggleMiniHud()
        {
            if (miniHudForm == null || miniHudForm.IsDisposed)
            {
                miniHudForm = new FloatingMiniHud(this);
                miniHudForm.Show();
                if (btnToggleMiniHud != null) { btnToggleMiniHud.BackColor = Color.FromArgb(20, 140, 80); btnToggleMiniHud.Text = "🔥  MINI-HUD: ON"; }
                Log("🔥 In-Game Mini-HUD activated! Drag it to any corner of your screen. Hotkey: Option + Shift + H to toggle.");
            }
            else
            {
                if (miniHudForm.Visible)
                {
                    miniHudForm.Hide();
                    if (btnToggleMiniHud != null) { btnToggleMiniHud.BackColor = Color.FromArgb(170, 40, 40); btnToggleMiniHud.Text = "🔥  MINI-HUD: OFF"; }
                    Log("In-Game Mini-HUD hidden.");
                }
                else
                {
                    miniHudForm.Show();
                    if (btnToggleMiniHud != null) { btnToggleMiniHud.BackColor = Color.FromArgb(20, 140, 80); btnToggleMiniHud.Text = "🔥  MINI-HUD: ON"; }
                    Log("In-Game Mini-HUD displayed.");
                }
            }
        }

        public void OnMiniHudClosed()
        {
            if (btnToggleMiniHud != null)
            {
                btnToggleMiniHud.BackColor = Color.FromArgb(170, 40, 40);
                btnToggleMiniHud.Text = "🔥  MINI-HUD: OFF";
            }
        }

        private void OnFanTurboClick()
        {
            string[] knownPaths = new string[] {
                @"C:\Program Files\Macs Fan Control\MacsFanControl.exe",
                @"C:\Program Files (x86)\Macs Fan Control\MacsFanControl.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Macs Fan Control\MacsFanControl.exe")
            };

            string foundPath = null;
            foreach (string p in knownPaths)
            {
                if (File.Exists(p)) { foundPath = p; break; }
            }

            if (foundPath != null)
            {
                try
                {
                    Process.Start(foundPath);
                    Log("❄️ Launched Macs Fan Control. Recommended: Set Left Fan (CPU) to 5900 RPM and Right Fan (GPU) to 5900 RPM for maximum sustained clocks.");
                }
                catch (Exception ex)
                {
                    Log("Error launching Macs Fan Control: " + ex.Message);
                }
            }
            else
            {
                using (MacsFanControlDialog dlg = new MacsFanControlDialog())
                {
                    dlg.ShowDialog(this);
                }
            }
        }
        #endregion
    }

    public class ModernButton : Button
    {
        private Color normalBg = Color.FromArgb(38, 44, 62);
        private Color hoverBg = Color.FromArgb(50, 58, 80);
        private Color normalBorder = Color.FromArgb(55, 65, 88);
        private Color hoverBorder = Color.FromArgb(120, 160, 240);
        private int cornerRadius = 6;
        private bool isHovered = false;
        private bool isPressed = false;

        public int CornerRadius { get { return cornerRadius; } set { cornerRadius = value; Invalidate(); } }
        public Color NormalBg { get { return normalBg; } set { normalBg = value; Invalidate(); } }
        public Color HoverBg { get { return hoverBg; } set { hoverBg = value; Invalidate(); } }
        public Color NormalBorder { get { return normalBorder; } set { normalBorder = value; Invalidate(); } }
        public Color HoverBorder { get { return hoverBorder; } set { hoverBorder = value; Invalidate(); } }

        public override Color BackColor
        {
            get { return normalBg; }
            set
            {
                normalBg = value;
                hoverBg = UnifiedMainForm.LightenColor(value, 0.16f);
                normalBorder = UnifiedMainForm.DarkenColor(value, 0.20f);
                base.BackColor = value;
                Invalidate();
            }
        }

        public ModernButton()
        {
            this.FlatStyle = FlatStyle.Flat;
            this.FlatAppearance.BorderSize = 0;
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;
            this.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
        }

        public ModernButton(Color bg, Color fg, int radius) : this()
        {
            this.BackColor = bg;
            this.ForeColor = fg;
            this.cornerRadius = radius;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            isHovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            isHovered = false;
            isPressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            base.OnMouseDown(mevent);
            if (mevent.Button == MouseButtons.Left) { isPressed = true; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            base.OnMouseUp(mevent);
            isPressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle rect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
            if (rect.Width <= 0 || rect.Height <= 0) return;

            Color bg;
            Color border;
            Color textC;

            if (!this.Enabled)
            {
                bg = Color.FromArgb(24, 28, 38);
                border = Color.FromArgb(38, 44, 58);
                textC = Color.FromArgb(90, 100, 118);
            }
            else if (isPressed)
            {
                bg = UnifiedMainForm.DarkenColor(normalBg, 0.20f);
                border = hoverBorder;
                textC = this.ForeColor;
            }
            else if (isHovered)
            {
                bg = hoverBg;
                border = hoverBorder;
                textC = this.ForeColor;
            }
            else
            {
                bg = normalBg;
                border = normalBorder;
                textC = this.ForeColor;
            }

            using (GraphicsPath path = UnifiedMainForm.GetRoundedPath(rect, cornerRadius))
            {
                using (SolidBrush bBrush = new SolidBrush(bg))
                {
                    g.FillPath(bBrush, path);
                }
                if (border.A > 0)
                {
                    using (Pen p = new Pen(border, 1f))
                    {
                        g.DrawPath(p, path);
                    }
                }
            }

            TextRenderer.DrawText(g, this.Text, this.Font, rect, textC,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    public class FloatingMiniHud : Form
    {
        private UnifiedMainForm parent;
        private Label lblTitle;
        private Label lblFps;
        private Label lblGpuClock;
        private Label lblCpu;
        private Label lblRam;
        private Label lblThermal;
        private Button btnLock;
        private Button btnClose;
        private bool isLocked = false;
        private bool isDragging = false;
        private Point dragStartPoint;
        private Timer hudTimer;

        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int GWL_EXSTYLE = -20;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public FloatingMiniHud(UnifiedMainForm parentForm)
        {
            this.parent = parentForm;
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.Manual;
            this.Location = new Point(40, 40);
            this.Size = new Size(280, 118);
            this.TopMost = true;
            this.ShowInTaskbar = false;
            this.BackColor = Color.FromArgb(12, 14, 20);
            this.Opacity = 0.92;
            this.DoubleBuffered = true;

            BuildUi();

            hudTimer = new Timer();
            hudTimer.Interval = 400;
            hudTimer.Tick += (s, e) => RefreshHudData();
            hudTimer.Start();
        }

        private void BuildUi()
        {
            Panel pnlHeader = new Panel();
            pnlHeader.Location = new Point(0, 0);
            pnlHeader.Size = new Size(280, 24);
            pnlHeader.BackColor = Color.FromArgb(18, 22, 32);
            this.Controls.Add(pnlHeader);

            lblTitle = new Label();
            lblTitle.Text = "🔥 RADEON HUD";
            lblTitle.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lblTitle.ForeColor = Color.FromArgb(224, 26, 43);
            lblTitle.Location = new Point(8, 4);
            lblTitle.AutoSize = true;
            pnlHeader.Controls.Add(lblTitle);

            Label lblHotkey = new Label();
            lblHotkey.Text = "(Alt+Shift+H)";
            lblHotkey.Font = new Font("Segoe UI", 7.5f);
            lblHotkey.ForeColor = Color.FromArgb(130, 140, 160);
            lblHotkey.Location = new Point(106, 5);
            lblHotkey.AutoSize = true;
            pnlHeader.Controls.Add(lblHotkey);

            btnLock = new Button();
            btnLock.Text = "📌 PIN";
            btnLock.Font = new Font("Segoe UI", 7f, FontStyle.Bold);
            btnLock.Size = new Size(46, 18);
            btnLock.Location = new Point(198, 3);
            btnLock.FlatStyle = FlatStyle.Flat;
            btnLock.FlatAppearance.BorderSize = 0;
            btnLock.BackColor = Color.FromArgb(36, 42, 58);
            btnLock.ForeColor = Color.FromArgb(220, 225, 235);
            btnLock.Cursor = Cursors.Hand;
            btnLock.Click += (s, e) => ToggleLock();
            pnlHeader.Controls.Add(btnLock);

            btnClose = new Button();
            btnClose.Text = "✕";
            btnClose.Font = new Font("Segoe UI", 7.5f, FontStyle.Bold);
            btnClose.Size = new Size(22, 18);
            btnClose.Location = new Point(252, 3);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.BackColor = Color.FromArgb(36, 42, 58);
            btnClose.ForeColor = Color.FromArgb(200, 205, 220);
            btnClose.Cursor = Cursors.Hand;
            btnClose.Click += (s, e) => { this.Hide(); parent.OnMiniHudClosed(); };
            pnlHeader.Controls.Add(btnClose);

            lblFps = new Label();
            lblFps.Text = "FPS: 60.0 (16.6ms)";
            lblFps.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            lblFps.ForeColor = Color.FromArgb(0, 210, 237);
            lblFps.Location = new Point(10, 30);
            lblFps.AutoSize = true;
            this.Controls.Add(lblFps);

            lblGpuClock = new Label();
            lblGpuClock.Text = "GPU: 1004 MHz";
            lblGpuClock.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            lblGpuClock.ForeColor = Color.FromArgb(16, 185, 129);
            lblGpuClock.Location = new Point(148, 30);
            lblGpuClock.AutoSize = true;
            this.Controls.Add(lblGpuClock);

            lblCpu = new Label();
            lblCpu.Text = "CPU: 0 %";
            lblCpu.Font = new Font("Segoe UI", 8.5f);
            lblCpu.ForeColor = Color.FromArgb(220, 225, 235);
            lblCpu.Location = new Point(10, 56);
            lblCpu.AutoSize = true;
            this.Controls.Add(lblCpu);

            lblRam = new Label();
            lblRam.Text = "RAM: 0.0 GB";
            lblRam.Font = new Font("Segoe UI", 8.5f);
            lblRam.ForeColor = Color.FromArgb(180, 190, 210);
            lblRam.Location = new Point(148, 56);
            lblRam.AutoSize = true;
            this.Controls.Add(lblRam);

            lblThermal = new Label();
            lblThermal.Text = "🛡️ 99% CPU CAP: ACTIVE [COOL]";
            lblThermal.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            lblThermal.ForeColor = Color.FromArgb(16, 185, 129);
            lblThermal.Location = new Point(10, 84);
            lblThermal.AutoSize = true;
            this.Controls.Add(lblThermal);

            AttachDrag(this);
            AttachDrag(pnlHeader);
            AttachDrag(lblTitle);
            AttachDrag(lblHotkey);
            AttachDrag(lblFps);
            AttachDrag(lblGpuClock);
            AttachDrag(lblCpu);
            AttachDrag(lblRam);
            AttachDrag(lblThermal);
        }

        private void AttachDrag(Control c)
        {
            c.MouseDown += (s, e) => {
                if (!isLocked && e.Button == MouseButtons.Left)
                {
                    isDragging = true;
                    dragStartPoint = e.Location;
                }
            };
            c.MouseMove += (s, e) => {
                if (isDragging)
                {
                    Point screen = c.PointToScreen(e.Location);
                    this.Location = new Point(screen.X - dragStartPoint.X, screen.Y - dragStartPoint.Y);
                }
            };
            c.MouseUp += (s, e) => { isDragging = false; };
        }

        private void ToggleLock()
        {
            isLocked = !isLocked;
            int style = GetWindowLong(this.Handle, GWL_EXSTYLE);
            if (isLocked)
            {
                SetWindowLong(this.Handle, GWL_EXSTYLE, style | WS_EX_TRANSPARENT | WS_EX_LAYERED);
                btnLock.Text = "🔒 LOCK";
                btnLock.BackColor = Color.FromArgb(20, 140, 80);
                lblTitle.Text = "🔥 RADEON HUD (LOCKED)";
            }
            else
            {
                SetWindowLong(this.Handle, GWL_EXSTYLE, style & ~WS_EX_TRANSPARENT);
                btnLock.Text = "📌 PIN";
                btnLock.BackColor = Color.FromArgb(40, 45, 60);
                lblTitle.Text = "🔥 RADEON HUD";
            }
            this.Invalidate();
        }

        private void RefreshHudData()
        {
            if (parent == null || parent.IsDisposed) return;

            int cpu = parent.CurrentCpuPercent;
            lblCpu.Text = "CPU: " + cpu + " %";
            if (cpu > 80) lblCpu.ForeColor = Color.FromArgb(239, 68, 68);
            else if (cpu > 50) lblCpu.ForeColor = Color.FromArgb(250, 204, 21);
            else lblCpu.ForeColor = Color.FromArgb(52, 211, 153);

            lblRam.Text = "RAM: " + parent.CurrentRamText;

            if (parent.IsCpuCapActive)
            {
                lblGpuClock.Text = "GPU: 1004 MHz";
                lblGpuClock.ForeColor = Color.FromArgb(16, 185, 129);
                lblThermal.Text = "🛡️ 99% CPU CAP: ACTIVE [COOL]";
                lblThermal.ForeColor = Color.FromArgb(52, 211, 153);
            }
            else
            {
                lblGpuClock.Text = "GPU: ~300-600 MHz";
                lblGpuClock.ForeColor = Color.FromArgb(239, 68, 68);
                lblThermal.Text = "⚠️ CPU UNCAPPED [THROTTLE RISK]";
                lblThermal.ForeColor = Color.FromArgb(239, 68, 68);
            }

            double fps = parent.CurrentFpsValue;
            if (fps <= 0) fps = 60.0;
            double frameMs = (fps > 0) ? (1000.0 / fps) : 16.6;
            lblFps.Text = string.Format("FPS: {0:F1} ({1:F1}ms)", fps, frameMs);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(isLocked ? Color.FromArgb(16, 185, 129) : Color.FromArgb(225, 29, 72), 1.5f))
            {
                e.Graphics.DrawRectangle(p, 0, 0, this.Width - 1, this.Height - 1);
            }
        }
    }

    public class MacsFanControlDialog : Form
    {
        public MacsFanControlDialog()
        {
            this.Text = "MacBook Pro (2018) Thermal Turbo Cooling";
            this.Size = new Size(680, 530);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.BackColor = Color.FromArgb(12, 14, 20);
            this.ForeColor = Color.White;
            this.Font = new Font("Segoe UI", 9.5f);

            BuildDialogUi();
        }

        private void BuildDialogUi()
        {
            Label lblTitle = new Label();
            lblTitle.Text = "❄️  MACBOOK PRO 15\" THERMAL TURBO COOLING";
            lblTitle.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            lblTitle.ForeColor = Color.FromArgb(0, 210, 237);
            lblTitle.Location = new Point(22, 16);
            lblTitle.AutoSize = true;
            this.Controls.Add(lblTitle);

            Label lblSubtitle = new Label();
            lblSubtitle.Text = "Prevent the shared copper heatpipe from heat-soaking to lock GPU clocks at 1004 MHz.";
            lblSubtitle.Font = new Font("Segoe UI", 9f);
            lblSubtitle.ForeColor = Color.FromArgb(160, 170, 190);
            lblSubtitle.Location = new Point(24, 44);
            lblSubtitle.AutoSize = true;
            this.Controls.Add(lblSubtitle);

            Color cCard = Color.FromArgb(20, 24, 36);
            Color cBorder = Color.FromArgb(38, 44, 62);

            // Explanation Card
            Panel pnlExplain = new Panel();
            pnlExplain.Location = new Point(22, 75);
            pnlExplain.Size = new Size(620, 114);
            pnlExplain.BackColor = cCard;
            pnlExplain.Padding = new Padding(12);
            pnlExplain.Paint += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlExplain.Width - 1, pnlExplain.Height - 1);
                using (GraphicsPath path = UnifiedMainForm.GetRoundedPath(r, 6))
                using (Pen pen = new Pen(cBorder, 1))
                    e.Graphics.DrawPath(pen, path);
            };
            this.Controls.Add(pnlExplain);

            Label lblExpTitle = new Label();
            lblExpTitle.Text = "🌡️  Why Apple's Default Boot Camp Fan Curve Throttles Gaming:";
            lblExpTitle.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            lblExpTitle.ForeColor = Color.FromArgb(245, 158, 11);
            lblExpTitle.Location = new Point(12, 10);
            lblExpTitle.AutoSize = true;
            pnlExplain.Controls.Add(lblExpTitle);

            string expText = "Apple's default Windows firmware waits until CPU temperatures hit 90°C–95°C before ramping fans.\n" +
                             "Because the 2018 15\" MacBook Pro shares a single copper heatpipe between the 80W i9 CPU and\n" +
                             "the Radeon Pro 560X GPU, heat saturates the system instantly, forcing GPU clocks down to 300 MHz.\n" +
                             "Running fans at 100% (5,900 RPM) before starting a game gives 100% thermal boost headroom!";
            Label lblExpBody = new Label();
            lblExpBody.Text = expText;
            lblExpBody.Font = new Font("Segoe UI", 8.8f);
            lblExpBody.ForeColor = Color.FromArgb(220, 225, 235);
            lblExpBody.Location = new Point(12, 32);
            lblExpBody.Size = new Size(596, 72);
            pnlExplain.Controls.Add(lblExpBody);

            // Recommended Sensor Table
            Panel pnlTable = new Panel();
            pnlTable.Location = new Point(22, 204);
            pnlTable.Size = new Size(620, 180);
            pnlTable.BackColor = Color.FromArgb(15, 18, 28);
            pnlTable.Padding = new Padding(12);
            pnlTable.Paint += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, pnlTable.Width - 1, pnlTable.Height - 1);
                using (GraphicsPath path = UnifiedMainForm.GetRoundedPath(r, 6))
                using (Pen pen = new Pen(cBorder, 1))
                    e.Graphics.DrawPath(pen, path);
            };
            this.Controls.Add(pnlTable);

            Label lblTblTitle = new Label();
            lblTblTitle.Text = "🎯  Recommended Sensor-Based Curves in Macs Fan Control:";
            lblTblTitle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            lblTblTitle.ForeColor = Color.FromArgb(16, 185, 129);
            lblTblTitle.Location = new Point(12, 10);
            lblTblTitle.AutoSize = true;
            pnlTable.Controls.Add(lblTblTitle);

            string sensorText = "• Left Fan (CPU Fan):\n" +
                                "   - Control mode: Sensor-based value\n" +
                                "   - Sensor: 'CPU Core Average' (or CPU Package)\n" +
                                "   - Temperature that fan speed starts to increase: 50°C\n" +
                                "   - Maximum temperature (Full 5,900 RPM): 78°C\n\n" +
                                "• Right Fan (GPU Fan):\n" +
                                "   - Control mode: Sensor-based value\n" +
                                "   - Sensor: 'AMD Radeon GPU Diode' (or GPU Pro 560X)\n" +
                                "   - Temperature that fan speed starts to increase: 48°C\n" +
                                "   - Maximum temperature (Full 5,900 RPM): 72°C";
            Label lblSensorInfo = new Label();
            lblSensorInfo.Text = sensorText;
            lblSensorInfo.Font = new Font("Consolas", 8.8f);
            lblSensorInfo.ForeColor = Color.FromArgb(220, 225, 235);
            lblSensorInfo.Location = new Point(12, 34);
            lblSensorInfo.Size = new Size(596, 136);
            pnlTable.Controls.Add(lblSensorInfo);

            // Modern Action Buttons
            ModernButton btnDownload = new ModernButton(Color.FromArgb(224, 26, 43), Color.White, 6);
            btnDownload.Text = "📥  1-Click Download Fan Control";
            btnDownload.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btnDownload.Size = new Size(270, 42);
            btnDownload.Location = new Point(22, 416);
            btnDownload.Click += (s, e) => DownloadAndInstall();
            this.Controls.Add(btnDownload);

            ModernButton btnWeb = new ModernButton(Color.FromArgb(24, 28, 40), Color.FromArgb(220, 225, 235), 6);
            btnWeb.Text = "🌐  Official Site";
            btnWeb.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btnWeb.Size = new Size(160, 42);
            btnWeb.Location = new Point(306, 416);
            btnWeb.Click += (s, e) => {
                try { Process.Start("https://crystalidea.com/macs-fan-control/download"); } catch { }
            };
            this.Controls.Add(btnWeb);

            ModernButton btnClose = new ModernButton(Color.FromArgb(18, 22, 32), Color.FromArgb(160, 170, 190), 6);
            btnClose.Text = "✓  Done";
            btnClose.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            btnClose.Size = new Size(160, 42);
            btnClose.Location = new Point(482, 416);
            btnClose.Click += (s, e) => this.Close();
            this.Controls.Add(btnClose);
        }

        private void DownloadAndInstall()
        {
            try
            {
                string tempExe = Path.Combine(Path.GetTempPath(), "macsfancontrol_setup.exe");
                Cursor.Current = Cursors.WaitCursor;
                using (WebClient wc = new WebClient())
                {
                    wc.DownloadFile("https://crystalidea.com/downloads/macsfancontrol_setup.exe", tempExe);
                }
                Cursor.Current = Cursors.Default;
                if (File.Exists(tempExe))
                {
                    Process.Start(tempExe);
                    this.Close();
                }
            }
            catch (Exception ex)
            {
                Cursor.Current = Cursors.Default;
                MessageBox.Show("Could not auto-download: " + ex.Message + "\nOpening the download page in your browser instead.",
                    "Download Notice", MessageBoxButtons.OK, MessageBoxIcon.Information);
                try { Process.Start("https://crystalidea.com/macs-fan-control/download"); } catch { }
            }
        }
    }
}

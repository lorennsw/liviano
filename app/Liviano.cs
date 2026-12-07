// Liviano: navegador propio sobre el motor web de Windows (WebView2).
// Ventana, pestañas, barra, bloqueo de anuncios, suspensión de pestañas y
// modos Eco, Pro y Extremo. Se compila con compilar.cmd, usando el
// compilador de C# que ya trae Windows (C# 5).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Liviano
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            args = args ?? new string[0];
            foreach (var a in args)
                if (a.StartsWith("--perfil=")) Settings.Override = a.Substring(9);
            // Si Liviano ya está abierto, los enlaces se abren ahí como pestañas
            // nuevas en vez de abrir otra ventana. Al reiniciar no: la ventana
            // vieja se está cerrando.
            if (!args.Contains("--reinicio") && Instance.SendToRunning(args.Where(a => !a.StartsWith("--")).ToArray())) return;
            try { SetProcessDPIAware(); } catch (Exception) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
        }
    }

    // --- Una sola ventana -------------------------------------------------------
    // La primera ventana escucha en un canal con nombre (uno por carpeta de
    // datos). Las siguientes le pasan sus direcciones y se cierran.
    static class Instance
    {
        static string PipeName
        {
            get
            {
                string dir;
                try { dir = Path.GetFullPath(Settings.Dir); } catch (Exception) { dir = Settings.Dir; }
                dir = dir.TrimEnd('\\').ToLowerInvariant();
                using (var sha = System.Security.Cryptography.SHA1.Create())
                {
                    var h = sha.ComputeHash(Encoding.UTF8.GetBytes(dir));
                    return "Liviano-" + BitConverter.ToString(h, 0, 8).Replace("-", "");
                }
            }
        }

        public static bool SendToRunning(string[] urls)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    pipe.Connect(400);
                    var data = Encoding.UTF8.GetBytes(string.Join("\n", urls));
                    pipe.Write(data, 0, data.Length);
                    pipe.Flush();
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        public static void Listen(Action<string[]> onUrls)
        {
            var t = new System.Threading.Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using (var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1))
                        {
                            pipe.WaitForConnection();
                            using (var r = new StreamReader(pipe, Encoding.UTF8))
                            {
                                var urls = r.ReadToEnd().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                                onUrls(urls);
                            }
                        }
                    }
                    catch (Exception) { System.Threading.Thread.Sleep(500); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // --- Navegador predeterminado ---------------------------------------------------
    // Registra Liviano (solo para este usuario, sin pedir permisos) para que
    // aparezca en la lista de navegadores de Windows. Windows no deja que un
    // programa se ponga solo como predeterminado: eso lo elige la persona en
    // Configuración.
    static class DefaultBrowser
    {
        const string Prog = "LivianoHTML";
        const string Client = @"Software\Clients\StartMenuInternet\Liviano";

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        public static void Register()
        {
            try
            {
                string exe = Application.ExecutablePath;
                string icon = "\"" + exe + "\",0";
                string open = "\"" + exe + "\" \"%1\"";
                var cu = Microsoft.Win32.Registry.CurrentUser;

                using (var k = cu.CreateSubKey(@"Software\Classes\" + Prog))
                {
                    k.SetValue("", "Página web de Liviano");
                    k.SetValue("URL Protocol", "");
                    using (var a = k.CreateSubKey("Application"))
                    {
                        a.SetValue("ApplicationName", "Liviano");
                        a.SetValue("ApplicationIcon", icon);
                        a.SetValue("ApplicationDescription", "Navegador liviano para PCs de gama baja");
                    }
                    using (var d = k.CreateSubKey("DefaultIcon")) d.SetValue("", icon);
                    using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", open);
                }

                using (var k = cu.CreateSubKey(Client))
                {
                    k.SetValue("", "Liviano");
                    using (var d = k.CreateSubKey("DefaultIcon")) d.SetValue("", icon);
                    using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + exe + "\"");
                    using (var cap = k.CreateSubKey("Capabilities"))
                    {
                        cap.SetValue("ApplicationName", "Liviano");
                        cap.SetValue("ApplicationIcon", icon);
                        cap.SetValue("ApplicationDescription", "Navegador liviano para PCs de gama baja");
                        using (var u = cap.CreateSubKey("URLAssociations"))
                            foreach (var s in new[] { "http", "https" }) u.SetValue(s, Prog);
                        using (var f = cap.CreateSubKey("FileAssociations"))
                            foreach (var s in new[] { ".htm", ".html", ".xhtml", ".shtml" }) f.SetValue(s, Prog);
                        using (var sm = cap.CreateSubKey("StartMenu")) sm.SetValue("StartMenuInternet", "Liviano");
                    }
                }

                using (var r = cu.CreateSubKey(@"Software\RegisteredApplications"))
                    r.SetValue("Liviano", Client + @"\Capabilities");

                // Avisa a Windows que cambiaron las asociaciones.
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception) { }
        }

        public static void OpenSettings()
        {
            Register();
            try { Process.Start("ms-settings:defaultapps?registeredAppUser=Liviano"); }
            catch (Exception)
            {
                try { Process.Start("ms-settings:defaultapps"); } catch (Exception) { }
            }
        }
    }

    // --- Aspecto ----------------------------------------------------------------
    static class Ui
    {
        public static float S = 1f;
        public static int P(float v) { return (int)Math.Round(v * S); }

        // Colores de la ventana. Cambian con el tema (SetDark).
        public static bool Dark = true;
        public static Color Frame, Bar, Field, Hover, HoverSoft, Pressed, Line, Text, TextDim, Muted, Disabled, Page, Menu;

        static Ui() { SetDark(true); }

        public static void SetDark(bool dark)
        {
            Dark = dark;
            if (dark)
            {
                Frame = Color.FromArgb(17, 19, 23);
                Bar = Color.FromArgb(30, 33, 39);
                Field = Color.FromArgb(18, 20, 24);
                Hover = Color.FromArgb(48, 52, 61);
                HoverSoft = Color.FromArgb(25, 28, 33);
                Pressed = Color.FromArgb(58, 63, 73);
                Line = Color.FromArgb(44, 48, 56);
                Text = Color.FromArgb(238, 240, 243);
                TextDim = Color.FromArgb(196, 201, 208);
                Muted = Color.FromArgb(141, 150, 163);
                Disabled = Color.FromArgb(86, 92, 102);
                Page = Color.FromArgb(14, 16, 19);
                Menu = Color.FromArgb(32, 35, 41);
            }
            else
            {
                Frame = Color.FromArgb(226, 229, 234);
                Bar = Color.FromArgb(248, 249, 251);
                Field = Color.FromArgb(236, 238, 242);
                Hover = Color.FromArgb(218, 222, 228);
                HoverSoft = Color.FromArgb(237, 239, 243);
                Pressed = Color.FromArgb(204, 209, 217);
                Line = Color.FromArgb(210, 214, 221);
                Text = Color.FromArgb(20, 23, 28);
                TextDim = Color.FromArgb(58, 64, 74);
                Muted = Color.FromArgb(98, 106, 118);
                Disabled = Color.FromArgb(168, 173, 181);
                Page = Color.FromArgb(245, 246, 248);
                Menu = Color.FromArgb(252, 252, 253);
            }
        }

        public static readonly Font Body = new Font("Segoe UI", 9f);
        public static readonly Font Bold = new Font("Segoe UI Semibold", 9f);
        public static readonly Font Address = new Font("Segoe UI", 10.5f);
        public static readonly Font Glyph = new Font("Segoe MDL2 Assets", 10.5f);
        public static readonly Font GlyphSmall = new Font("Segoe MDL2 Assets", 7.5f);

        public static Color Accent(string mode)
        {
            if (mode == "eco") return Dark ? Color.FromArgb(62, 189, 114) : Color.FromArgb(31, 138, 75);
            if (mode == "extremo") return Dark ? Color.FromArgb(240, 100, 106) : Color.FromArgb(214, 54, 59);
            return Dark ? Color.FromArgb(91, 143, 245) : Color.FromArgb(47, 111, 237);
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Center(Graphics g, string text, Font font, Rectangle r, Color c)
        {
            TextRenderer.DrawText(g, text, font, r, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    // --- Modos ------------------------------------------------------------------
    static class Modes
    {
        public static bool Valid(string m) { return m == "eco" || m == "pro" || m == "extremo"; }

        public static string Name(string m)
        {
            if (m == "eco") return "Eco";
            if (m == "extremo") return "Extremo";
            return "Pro";
        }

        public static string Describe(string m)
        {
            if (m == "eco") return "ahorra batería y memoria";
            if (m == "extremo") return "lo mínimo indispensable";
            return "rápido, sin romper nada";
        }

        // Minutos sin usar antes de suspender una pestaña.
        public static int SuspendMinutes(string m)
        {
            if (m == "eco") return 10;
            if (m == "extremo") return 3;
            return 30;
        }

        // Opciones del motor: solo se pueden fijar al arrancar.
        public static string Args(string m)
        {
            // Funciones internas apagadas en todos los modos: modelos y pistas en
            // segundo plano, funciones de IA, anuncios integrados en el motor y
            // seguimiento de precios.
            string off = "OptimizationHints,SegmentationPlatform,Glic,LensOverlay,Compose,HistoryEmbeddings,AutofillAi,BrowsingTopics,Fledge,ShoppingList";
            string a = "--disable-breakpad --disable-domain-reliability --no-pings";
            if (m == "eco")
            {
                off += ",MediaRouter,SpareRendererForSitePerProcess";
                a += " --process-per-site --disable-smooth-scrolling --force-prefers-reduced-motion";
            }
            else if (m == "extremo")
            {
                off += ",MediaRouter,SpareRendererForSitePerProcess,Translate,BackForwardCache,GlobalMediaControls";
                a += " --process-per-site --renderer-process-limit=4 --disable-smooth-scrolling --force-prefers-reduced-motion";
            }
            else
            {
                a += " --enable-features=ParallelDownloading";
            }
            return a + " --disable-features=" + off;
        }
    }

    // --- Configuración ----------------------------------------------------------
    class Settings
    {
        public string Mode = "pro";
        public bool NoImages;
        public string Theme = "auto";
        public List<string> Paused = new List<string>();

        // --perfil=CARPETA usa otra carpeta de datos (sirve para pruebas).
        public static string Override;

        public static string Dir
        {
            get { return Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Liviano"); }
        }
        public static string DataDir { get { return Path.Combine(Dir, "Datos"); } }
        static string FilePath { get { return Path.Combine(Dir, "config.txt"); } }

        public static Settings Load()
        {
            var s = new Settings();
            bool found = false;
            try
            {
                if (File.Exists(FilePath))
                {
                    found = true;
                    foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i <= 0) continue;
                        string k = line.Substring(0, i).Trim();
                        string v = line.Substring(i + 1).Trim();
                        if (k == "modo" && Modes.Valid(v)) s.Mode = v;
                        else if (k == "solo_texto") s.NoImages = v == "si";
                        else if (k == "tema" && (v == "auto" || v == "claro" || v == "oscuro")) s.Theme = v;
                        else if (k == "pausados")
                            s.Paused = v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).Distinct().ToList();
                    }
                }
            }
            catch (Exception) { }
            if (!found)
            {
                s.Mode = Recommended();
                s.Save();
            }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[]
                {
                    "modo=" + Mode,
                    "solo_texto=" + (NoImages ? "si" : "no"),
                    "tema=" + Theme,
                    "pausados=" + string.Join(",", Paused)
                }, Encoding.UTF8);
            }
            catch (Exception) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        class MemoryStatus
        {
            public uint Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            public uint Load;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus m);

        // Primera vez: hasta 4 GB de memoria, Extremo; hasta 8 GB, Eco; más, Pro.
        static string Recommended()
        {
            try
            {
                var m = new MemoryStatus();
                if (GlobalMemoryStatusEx(m))
                {
                    double gb = m.TotalPhys / (1024.0 * 1024 * 1024);
                    if (gb <= 4.5) return "extremo";
                    if (gb <= 8.5) return "eco";
                }
            }
            catch (Exception) { }
            return "pro";
        }
    }

    // --- Pestaña ----------------------------------------------------------------
    class BrowserTab
    {
        public WebView2 View;
        public string Title = "Nueva pestaña";
        public Image Icon;
        public DateTime LastActive = DateTime.Now;
        public int Blocked;
        public bool Loading;
        public string StartUrl;
        public readonly List<KeyValuePair<string, CoreWebView2WebResourceContext>> Filters = new List<KeyValuePair<string, CoreWebView2WebResourceContext>>();
        public readonly List<string> Scripts = new List<string>();

        public CoreWebView2 Core { get { return View == null ? null : View.CoreWebView2; } }

        public string Url
        {
            get
            {
                var c = Core;
                if (c != null) { try { return c.Source ?? ""; } catch (Exception) { } }
                return StartUrl ?? "";
            }
        }

        public bool Suspended
        {
            get { var c = Core; try { return c != null && c.IsSuspended; } catch (Exception) { return false; } }
        }

        public bool Audio
        {
            get { var c = Core; try { return c != null && c.IsDocumentPlayingAudio; } catch (Exception) { return false; } }
        }
    }

    // --- Ventana principal ------------------------------------------------------
    class MainForm : Form
    {
        public const string NewTabHost = "liviano.example";
        public const string NewTabUrl = "https://liviano.example/newtab.html";
        const string SearchUrl = "https://www.google.com/search?q=";
        const string RepoUrl = "https://github.com/lorennsw/liviano";

        public readonly List<BrowserTab> Tabs = new List<BrowserTab>();
        public BrowserTab Current;
        public Image Logo;

        readonly string[] startArgs;
        readonly Settings settings;
        readonly string envMode;
        readonly string appDir;
        readonly string webDir;
        readonly HashSet<string> trackers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        CoreWebView2Environment env;

        readonly TabStrip strip;
        readonly Panel bar;
        readonly Panel host;
        readonly IconButton backBtn, fwdBtn, reloadBtn, homeBtn, menuBtn;
        readonly AddressBox address;
        readonly ModeButton modeBtn;
        readonly ToolTip tips = new ToolTip();
        readonly Timer sweepTimer = new Timer();

        bool fullscreen;
        FormWindowState savedState;
        Rectangle savedBounds;

        public MainForm(string[] args)
        {
            startArgs = args ?? new string[0];
            foreach (var a in startArgs)
                if (a.StartsWith("--perfil=")) Settings.Override = a.Substring(9);
            using (var g = CreateGraphics()) Ui.S = g.DpiX / 96f;
            settings = Settings.Load();
            Ui.SetDark(ThemeIsDark());
            envMode = settings.Mode;
            appDir = AppDomain.CurrentDomain.BaseDirectory;
            webDir = Path.Combine(appDir, "web");
            LoadTrackers();

            Text = "Liviano";
            try
            {
                string ico = Path.Combine(appDir, "liviano.ico");
                if (File.Exists(ico))
                {
                    Icon = new Icon(ico);
                    Logo = new Icon(ico, 32, 32).ToBitmap();
                }
            }
            catch (Exception) { }

            FormBorderStyle = FormBorderStyle.Sizable;
            BackColor = Ui.Frame;
            KeyPreview = true;
            MinimumSize = new Size(Ui.P(520), Ui.P(340));
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Ui.P(1280), wa.Width - Ui.P(40)), Math.Min(Ui.P(800), wa.Height - Ui.P(40)));
            // Centrada a mano: con el marco propio, CenterScreen la deja corrida.
            StartPosition = FormStartPosition.Manual;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            if (wa.Width < Ui.P(1100)) WindowState = FormWindowState.Maximized;

            host = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Page };

            bar = new BarPanel { Dock = DockStyle.Top, Height = Ui.P(46), BackColor = Ui.Bar };
            backBtn = new IconButton("");
            fwdBtn = new IconButton("");
            reloadBtn = new IconButton("");
            homeBtn = new IconButton("");
            menuBtn = new IconButton("");
            address = new AddressBox();
            modeBtn = new ModeButton();
            bar.Controls.AddRange(new Control[] { backBtn, fwdBtn, reloadBtn, homeBtn, address, modeBtn, menuBtn });
            bar.Resize += delegate { LayoutBar(); };

            tips.SetToolTip(backBtn, "Atrás (Alt+Izquierda)");
            tips.SetToolTip(fwdBtn, "Adelante (Alt+Derecha)");
            tips.SetToolTip(reloadBtn, "Recargar (F5)");
            tips.SetToolTip(homeBtn, "Nueva pestaña de inicio");
            tips.SetToolTip(menuBtn, "Menú");

            backBtn.Click += delegate { var c = CurrentCore(); if (c != null && c.CanGoBack) c.GoBack(); };
            fwdBtn.Click += delegate { var c = CurrentCore(); if (c != null && c.CanGoForward) c.GoForward(); };
            reloadBtn.Click += delegate { ReloadOrStop(); };
            homeBtn.Click += delegate { var c = CurrentCore(); if (c != null) c.Navigate(NewTabUrl); };
            menuBtn.Click += delegate { ShowMainMenu(); };
            modeBtn.Click += delegate { ShowModeMenu(); };
            address.Box.KeyDown += AddressKeyDown;

            strip = new TabStrip(this) { Dock = DockStyle.Top, Height = Ui.P(42) };

            Controls.Add(host);
            Controls.Add(bar);
            Controls.Add(strip);

            sweepTimer.Interval = 30000;
            sweepTimer.Tick += async delegate { await Sweep(false); };

            Resize += delegate { UpdatePadding(); strip.Invalidate(); };
            Load += async delegate { await Start(); };
            // En "auto" sigue al tema de Windows cuando cambia.
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemTheme;
            FormClosed += delegate { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemTheme; };
            UpdatePadding();
            ApplyAccent();
        }

        // --- Marco de ventana propio: las pestañas van en la barra de título ----
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct NCCALCSIZE_PARAMS { public RECT r0, r1, r2; public IntPtr pos; }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }

        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public int Size; public IntPtr Wnd; public uint CallbackMessage, Edge; public RECT Rect; public IntPtr Param; }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        // Borde del monitor con una barra de tareas que se oculta sola
        // (0 izquierda, 1 arriba, 2 derecha, 3 abajo), o -1 si no hay.
        static int AutoHideEdge(RECT monitor)
        {
            const uint ABM_GETSTATE = 4, ABM_GETAUTOHIDEBAREX = 11, ABS_AUTOHIDE = 1;
            var d = new APPBARDATA { Size = Marshal.SizeOf(typeof(APPBARDATA)) };
            if (((uint)SHAppBarMessage(ABM_GETSTATE, ref d).ToInt64() & ABS_AUTOHIDE) == 0) return -1;
            for (uint edge = 0; edge < 4; edge++)
            {
                var q = new APPBARDATA { Size = Marshal.SizeOf(typeof(APPBARDATA)), Edge = edge, Rect = monitor };
                if (SHAppBarMessage(ABM_GETAUTOHIDEBAREX, ref q) != IntPtr.Zero) return (int)edge;
            }
            return -1;
        }

        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                // Mantiene la sombra de Windows sin la barra de título clásica.
                var m = new MARGINS { Left = 0, Right = 0, Top = 1, Bottom = 0 };
                DwmExtendFrameIntoClientArea(Handle, ref m);
            }
            catch (Exception) { }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_NCACTIVATE = 0x86;
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                if (IsZoomed(Handle) && !fullscreen)
                {
                    // Maximizada, Windows agranda la ventana más allá del monitor:
                    // se ajusta al área de trabajo del monitor donde está.
                    var p = (NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(NCCALCSIZE_PARAMS));
                    var mi = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
                    if (GetMonitorInfo(MonitorFromWindow(Handle, 2), ref mi))
                    {
                        p.r0 = mi.Work;
                        // Con la barra de tareas oculta, una ventana que tapa todo el
                        // monitor parece de pantalla completa y Windows no deja que la
                        // barra asome. Se dejan 2 píxeles libres en su borde.
                        int edge = AutoHideEdge(mi.Monitor);
                        if (edge == 0) p.r0.Left += 2;
                        else if (edge == 1) p.r0.Top += 2;
                        else if (edge == 2) p.r0.Right -= 2;
                        else if (edge == 3) p.r0.Bottom -= 2;
                    }
                    else
                    {
                        int fx = GetSystemMetrics(32) + GetSystemMetrics(92);
                        int fy = GetSystemMetrics(33) + GetSystemMetrics(92);
                        p.r0.Left += fx; p.r0.Top += fy; p.r0.Right -= fx; p.r0.Bottom -= fy;
                    }
                    Marshal.StructureToPtr(p, m.LParam, false);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_NCACTIVATE)
            {
                // Evita que Windows repinte el marco clásico al cambiar de ventana.
                m.LParam = new IntPtr(-1);
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WM_NCHITTEST)
            {
                long lp = m.LParam.ToInt64();
                var pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                if (!fullscreen)
                {
                    if (WindowState == FormWindowState.Normal)
                    {
                        int b = Ui.P(6);
                        bool l = pt.X < b, r = pt.X >= ClientSize.Width - b, t = pt.Y < b, bo = pt.Y >= ClientSize.Height - b;
                        if (t && l) { m.Result = (IntPtr)13; return; }
                        if (t && r) { m.Result = (IntPtr)14; return; }
                        if (bo && l) { m.Result = (IntPtr)16; return; }
                        if (bo && r) { m.Result = (IntPtr)17; return; }
                        if (l) { m.Result = (IntPtr)10; return; }
                        if (r) { m.Result = (IntPtr)11; return; }
                        if (t) { m.Result = (IntPtr)12; return; }
                        if (bo) { m.Result = (IntPtr)15; return; }
                    }
                    if (strip.Visible && pt.Y < strip.Height) { m.Result = (IntPtr)2; return; }
                }
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        void UpdatePadding()
        {
            bool edge = WindowState == FormWindowState.Normal && !fullscreen;
            int b = edge ? Ui.P(3) : 0;
            Padding = new Padding(b, 0, b, b);
        }

        // --- Arranque -----------------------------------------------------------
        async Task Start()
        {
            // --depurar=PUERTO abre el puerto de depuración (sirve para pruebas).
            string engineArgs = Modes.Args(envMode);
            foreach (var a in startArgs)
                if (Regex.IsMatch(a, @"^--depurar=\d+$")) engineArgs += " --remote-debugging-port=" + a.Substring(10);
            var opts = new CoreWebView2EnvironmentOptions(engineArgs);
            var urls = startArgs.Where(a => !a.StartsWith("--")).Select(ArgToUrl).ToList();
            var first = CreateTab(urls.Count > 0 ? urls[0] : null, true, false);

            // Al reiniciar, el motor anterior puede tardar en cerrarse: se reintenta.
            Exception last = null;
            for (int i = 0; i < 24; i++)
            {
                bool ok = false;
                try
                {
                    env = await CoreWebView2Environment.CreateAsync(null, Settings.DataDir, opts);
                    await InitTab(first);
                    ok = true;
                }
                catch (WebView2RuntimeNotFoundException)
                {
                    NoRuntime();
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
                if (ok) break;
                await Task.Delay(500);
            }
            if (first.Core == null)
            {
                MessageBox.Show(this, "No se pudo iniciar el motor web.\n\n" + (last == null ? "" : last.Message), "Liviano",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }
            NavigateTo(first, first.StartUrl);
            for (int i = 1; i < urls.Count; i++) await NewTab(urls[i], false, false);
            sweepTimer.Start();
            Instance.Listen(list => BeginInvoke(new Action(() => OpenFromOutside(list))));
            // Las copias de prueba (--perfil) no se anotan en Windows.
            if (Settings.Override == null) await Task.Run(() => DefaultBrowser.Register());
        }

        // --- Tema claro / oscuro ------------------------------------------------
        static bool WindowsUsesDark()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    if (v is int) return (int)v == 0;
                }
            }
            catch (Exception) { }
            return true;
        }

        bool ThemeIsDark()
        {
            if (settings.Theme == "claro") return false;
            if (settings.Theme == "oscuro") return true;
            return WindowsUsesDark();
        }

        static string ThemeName(string t)
        {
            if (t == "claro") return "Claro";
            if (t == "oscuro") return "Oscuro";
            return "Automático (como Windows)";
        }

        void OnSystemTheme(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (settings.Theme != "auto" || e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
            if (IsHandleCreated) BeginInvoke(new Action(ApplyTheme));
        }

        void SetTheme(string t)
        {
            if (t != "auto" && t != "claro" && t != "oscuro") return;
            settings.Theme = t;
            settings.Save();
            ApplyTheme();
        }

        void ApplyTheme()
        {
            Ui.SetDark(ThemeIsDark());
            BackColor = Ui.Frame;
            host.BackColor = Ui.Page;
            strip.BackColor = Ui.Frame;
            bar.BackColor = Ui.Bar;
            foreach (Control c in bar.Controls) c.BackColor = Ui.Bar;
            address.Box.BackColor = Ui.Field;
            address.Box.ForeColor = Ui.Text;
            foreach (var t in Tabs) ApplyColorScheme(t);
            ApplyAccent();
            Invalidate(true);
            Broadcast();
        }

        // Las páginas (y la nueva pestaña) ven el tema con prefers-color-scheme.
        void ApplyColorScheme(BrowserTab tab)
        {
            var c = tab.Core;
            if (c == null) return;
            try
            {
                c.Profile.PreferredColorScheme = settings.Theme == "claro" ? CoreWebView2PreferredColorScheme.Light
                    : settings.Theme == "oscuro" ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Auto;
            }
            catch (Exception) { }
        }

        // Un archivo (por ejemplo, un .html abierto desde el Explorador) se
        // convierte en dirección file:///; lo demás queda igual.
        static string ArgToUrl(string a)
        {
            try
            {
                if (a.Length > 2 && (a[1] == ':' || a.StartsWith(@"\\")) && File.Exists(a))
                    return new Uri(Path.GetFullPath(a)).AbsoluteUri;
            }
            catch (Exception) { }
            return a;
        }

        // Enlaces que llegan de otra app con Liviano ya abierto.
        async void OpenFromOutside(string[] list)
        {
            if (WindowState == FormWindowState.Minimized) WindowState = savedState == FormWindowState.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            Activate();
            if (list.Length == 0) { NewTabFromUser(); return; }
            foreach (var a in list) await NewTab(ArgToUrl(a), true, false);
        }

        void NoRuntime()
        {
            var r = MessageBox.Show(this,
                "Liviano usa el motor web que trae Windows (WebView2) y en esta PC no está.\n\n" +
                "¿Abrir la página oficial de Microsoft para instalarlo?",
                "Liviano", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes)
            {
                try { Process.Start("https://go.microsoft.com/fwlink/p/?LinkId=2124703"); } catch (Exception) { }
            }
            Close();
        }

        void LoadTrackers()
        {
            try
            {
                foreach (var line in File.ReadAllLines(Path.Combine(appDir, "trackers.txt")))
                {
                    var d = line.Trim().ToLowerInvariant();
                    if (d.Length > 0 && !d.StartsWith("#")) trackers.Add(d);
                }
            }
            catch (Exception) { }
        }

        // --- Pestañas -----------------------------------------------------------
        BrowserTab CreateTab(string url, bool select, bool afterCurrent)
        {
            var tab = new BrowserTab { StartUrl = url ?? NewTabUrl };
            if (IsNewTab(tab.StartUrl)) tab.Icon = Logo;
            else tab.Title = HostOf(tab.StartUrl);
            // Fondo blanco: es el lienzo que esperan las páginas que no definen
            // su propio fondo. Con un fondo oscuro, el texto negro por defecto
            // quedaba ilegible (la nueva pestaña pinta su propio fondo).
            var v = new WebView2 { Dock = DockStyle.Fill, Visible = false, DefaultBackgroundColor = Color.White };
            // Con el foco en la página, el control recibe los atajos y no se los
            // pasa a la ventana: se atienden acá.
            v.KeyDown += (s, e) => { if (HandleShortcut(e.KeyData)) { e.Handled = true; e.SuppressKeyPress = true; } };
            tab.View = v;
            host.Controls.Add(v);
            int at = afterCurrent && Current != null ? Tabs.IndexOf(Current) + 1 : Tabs.Count;
            Tabs.Insert(at, tab);
            if (select) Select(tab);
            strip.Invalidate();
            return tab;
        }

        async Task InitTab(BrowserTab tab)
        {
            await tab.View.EnsureCoreWebView2Async(env);
            var c = tab.Core;
            c.Settings.IsStatusBarEnabled = true;
            c.Settings.AreDevToolsEnabled = true;
            c.Settings.IsZoomControlEnabled = true;
            c.Settings.IsGeneralAutofillEnabled = true;
            c.Settings.IsPasswordAutosaveEnabled = true;
            c.SetVirtualHostNameToFolderMapping(NewTabHost, webDir, CoreWebView2HostResourceAccessKind.DenyCors);
            ApplyTracking(c);
            ApplyColorScheme(tab);

            c.DocumentTitleChanged += delegate { UpdateTitle(tab); };
            c.SourceChanged += delegate { if (tab == Current) { UpdateAddress(); UpdateNav(); } };
            c.HistoryChanged += delegate { if (tab == Current) UpdateNav(); };
            c.NavigationStarting += delegate
            {
                tab.Loading = true;
                tab.Blocked = 0;
                if (tab == Current) { UpdateNav(); modeBtn.SetCount(0); }
                strip.Invalidate();
            };
            c.NavigationCompleted += delegate
            {
                tab.Loading = false;
                UpdateTitle(tab);
                if (tab == Current) UpdateNav();
                strip.Invalidate();
            };
            c.FaviconChanged += delegate { LoadFavicon(tab); };
            c.NewWindowRequested += OnNewWindow;
            c.WebResourceRequested += OnRequest;
            c.WebMessageReceived += OnMessage;
            c.ContainsFullScreenElementChanged += delegate { SetFullscreen(c.ContainsFullScreenElement); };
            c.WindowCloseRequested += delegate { CloseTab(tab); };
            c.IsDocumentPlayingAudioChanged += delegate { strip.Invalidate(); };

            ApplyFilters(tab);
            await ApplyScripts(tab);
        }

        async Task<BrowserTab> NewTab(string url, bool select, bool afterCurrent)
        {
            var tab = CreateTab(url, select, afterCurrent);
            try
            {
                await InitTab(tab);
            }
            catch (Exception)
            {
                CloseTab(tab);
                return null;
            }
            NavigateTo(tab, tab.StartUrl);
            return tab;
        }

        async void NewTabFromUser()
        {
            await NewTab(null, true, false);
        }

        async void OnNewWindow(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            // Ventanas emergentes y enlaces "abrir en pestaña nueva": van como
            // pestaña, conectada a la página que la abrió (logins, pagos).
            var deferral = e.GetDeferral();
            try
            {
                var tab = CreateTab(e.Uri, true, true);
                await InitTab(tab);
                e.NewWindow = tab.Core;
                e.Handled = true;
            }
            catch (Exception)
            {
                e.Handled = false;
            }
            finally
            {
                deferral.Complete();
            }
        }

        public void Select(BrowserTab tab)
        {
            if (tab == null || tab == Current) return;
            var prev = Current;
            Current = tab;
            tab.LastActive = DateTime.Now;
            tab.View.Visible = true;
            tab.View.BringToFront();
            if (prev != null)
            {
                prev.LastActive = DateTime.Now;
                prev.View.Visible = false;
                if (settings.Mode != "pro") SetMemoryLow(prev, true);
            }
            SetMemoryLow(tab, false);
            var c = tab.Core;
            try { if (c != null && c.IsSuspended) c.Resume(); } catch (Exception) { }
            UpdateAll();
            strip.Invalidate();
            if (IsNewTab(tab.Url)) address.Box.Focus();
            else tab.View.Focus();
        }

        public void CloseTab(BrowserTab tab)
        {
            int i = Tabs.IndexOf(tab);
            if (i < 0) return;
            Tabs.RemoveAt(i);
            if (Tabs.Count == 0) { Close(); return; }
            if (tab == Current)
            {
                Current = null;
                Select(Tabs[Math.Min(i, Tabs.Count - 1)]);
            }
            host.Controls.Remove(tab.View);
            try { tab.View.Dispose(); } catch (Exception) { }
            strip.Invalidate();
        }

        public void CloseOthers(BrowserTab keep)
        {
            foreach (var t in Tabs.ToList()) if (t != keep) CloseTab(t);
        }

        public async void Duplicate(BrowserTab tab)
        {
            await NewTab(tab.Url, true, true);
        }

        public void NewTabButton() { NewTabFromUser(); }

        void Cycle(int dir)
        {
            if (Tabs.Count < 2 || Current == null) return;
            int i = (Tabs.IndexOf(Current) + dir + Tabs.Count) % Tabs.Count;
            Select(Tabs[i]);
        }

        public void ReloadTab(BrowserTab tab)
        {
            var c = tab.Core;
            if (c != null) c.Reload();
        }

        void SetMemoryLow(BrowserTab tab, bool low)
        {
            var c = tab.Core;
            if (c == null) return;
            try
            {
                c.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            catch (Exception) { }
        }

        // Suspende pestañas que llevan tiempo sin usarse. La página queda
        // congelada en memoria: al volver sigue igual, con lo que hayas escrito.
        async Task Sweep(bool force)
        {
            int limit = Modes.SuspendMinutes(settings.Mode);
            foreach (var t in Tabs.ToList())
            {
                if (t == Current) continue;
                var c = t.Core;
                if (c == null) continue;
                bool skip;
                try { skip = c.IsSuspended || c.IsDocumentPlayingAudio; } catch (Exception) { skip = true; }
                if (skip) continue;
                if (!force && (DateTime.Now - t.LastActive).TotalMinutes < limit) continue;
                SetMemoryLow(t, true);
                try { await c.TrySuspendAsync(); } catch (Exception) { }
            }
            strip.Invalidate();
            Broadcast();
        }

        public int SuspendedCount { get { return Tabs.Count(t => t.Suspended); } }

        // --- Navegación -----------------------------------------------------------
        static bool IsNewTab(string url)
        {
            return url != null && url.StartsWith("https://" + NewTabHost + "/", StringComparison.OrdinalIgnoreCase);
        }

        static string HostOf(string url)
        {
            Uri u;
            if (Uri.TryCreate(url, UriKind.Absolute, out u) && !string.IsNullOrEmpty(u.Host))
                return u.Host.StartsWith("www.") ? u.Host.Substring(4) : u.Host;
            return "";
        }

        static string ToUrl(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return null;
            if (Regex.IsMatch(text, @"^[a-z][a-z\d+.-]*://\S+$", RegexOptions.IgnoreCase)) return text;
            if (text.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return text;
            if (Regex.IsMatch(text, @"^(localhost|[\w-]+(\.[\w-]+)+)(:\d+)?([/?#]\S*)?$", RegexOptions.IgnoreCase)) return "https://" + text;
            return SearchUrl + Uri.EscapeDataString(text);
        }

        void NavigateTo(BrowserTab tab, string url)
        {
            var c = tab.Core;
            if (c == null || string.IsNullOrEmpty(url)) return;
            try { c.Navigate(url); }
            catch (Exception) { c.Navigate(SearchUrl + Uri.EscapeDataString(url)); }
        }

        void Go(BrowserTab tab, string text)
        {
            if (tab == null) return;
            var url = ToUrl(text);
            if (url == null) return;
            NavigateTo(tab, url);
            tab.View.Focus();
        }

        CoreWebView2 CurrentCore() { return Current == null ? null : Current.Core; }

        void ReloadOrStop()
        {
            var c = CurrentCore();
            if (c == null) return;
            if (Current.Loading) c.Stop(); else c.Reload();
        }

        void AddressKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Go(Current, address.Box.Text);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                UpdateAddress(true);
                if (Current != null) Current.View.Focus();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            return HandleShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);
        }

        bool HandleShortcut(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.T: NewTabFromUser(); return true;
                case Keys.Control | Keys.W:
                case Keys.Control | Keys.F4: if (Current != null) CloseTab(Current); return true;
                case Keys.Control | Keys.L:
                case Keys.Alt | Keys.D:
                case Keys.F6: address.Box.Focus(); address.Box.SelectAll(); return true;
                case Keys.F5:
                case Keys.Control | Keys.R: if (CurrentCore() != null) CurrentCore().Reload(); return true;
                case Keys.Control | Keys.Tab: Cycle(1); return true;
                case Keys.Control | Keys.Shift | Keys.Tab: Cycle(-1); return true;
                case Keys.Alt | Keys.Left: backBtn.PerformClick(); return true;
                case Keys.Alt | Keys.Right: fwdBtn.PerformClick(); return true;
                case Keys.F11: SetFullscreen(!fullscreen); return true;
            }
            return false;
        }

        // --- Bloqueo ----------------------------------------------------------------
        static KeyValuePair<string, CoreWebView2WebResourceContext> Filter(string uri, CoreWebView2WebResourceContext ctx)
        {
            return new KeyValuePair<string, CoreWebView2WebResourceContext>(uri, ctx);
        }

        // El motor solo le avisa a Liviano de las peticiones que coinciden con
        // estos filtros: el resto no pasa por acá y no cuesta nada.
        void ApplyFilters(BrowserTab tab)
        {
            var c = tab.Core;
            if (c == null) return;
            foreach (var f in tab.Filters)
            {
                try { c.RemoveWebResourceRequestedFilter(f.Key, f.Value); } catch (Exception) { }
            }
            tab.Filters.Clear();
            var want = new List<KeyValuePair<string, CoreWebView2WebResourceContext>>();
            foreach (var d in trackers)
            {
                want.Add(Filter("*://" + d + "/*", CoreWebView2WebResourceContext.All));
                want.Add(Filter("*://*." + d + "/*", CoreWebView2WebResourceContext.All));
            }
            if (settings.Mode == "extremo")
            {
                want.Add(Filter("*", CoreWebView2WebResourceContext.Font));
                want.Add(Filter("*", CoreWebView2WebResourceContext.Media));
            }
            if (settings.NoImages) want.Add(Filter("*", CoreWebView2WebResourceContext.Image));
            foreach (var f in want)
            {
                try { c.AddWebResourceRequestedFilter(f.Key, f.Value); tab.Filters.Add(f); } catch (Exception) { }
            }
        }

        bool IsTracker(string host)
        {
            host = (host ?? "").ToLowerInvariant();
            while (host.Length > 0)
            {
                if (trackers.Contains(host)) return true;
                int dot = host.IndexOf('.');
                if (dot < 0) break;
                host = host.Substring(dot + 1);
            }
            return false;
        }

        static string SiteOf(string host)
        {
            var parts = (host ?? "").ToLowerInvariant().Split('.');
            return parts.Length <= 2 ? string.Join(".", parts) : parts[parts.Length - 2] + "." + parts[parts.Length - 1];
        }

        bool IsPaused(string host)
        {
            host = (host ?? "").ToLowerInvariant();
            foreach (var p in settings.Paused)
                if (host == p || host.EndsWith("." + p)) return true;
            return false;
        }

        BrowserTab Find(object core)
        {
            foreach (var t in Tabs) if (t.Core == core) return t;
            return null;
        }

        void OnRequest(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var tab = Find(sender);
            string page = tab == null ? "" : tab.Url;
            if (IsNewTab(page)) return;
            string pageHost = HostOf(page);
            if (IsPaused(pageHost)) return;
            Uri u;
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out u)) return;
            if (string.Equals(u.Host, NewTabHost, StringComparison.OrdinalIgnoreCase)) return;

            var ctx = e.ResourceContext;
            bool block;
            if (ctx == CoreWebView2WebResourceContext.Image && settings.NoImages) block = true;
            else if ((ctx == CoreWebView2WebResourceContext.Font || ctx == CoreWebView2WebResourceContext.Media) && settings.Mode == "extremo") block = true;
            else block = IsTracker(u.Host) && SiteOf(u.Host) != SiteOf(pageHost);
            if (!block) return;

            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
            if (tab != null)
            {
                tab.Blocked++;
                if (tab == Current) modeBtn.SetCount(tab.Blocked);
            }
        }

        // --- Scripts de página -----------------------------------------------------
        string ReadInject(string name)
        {
            try { return File.ReadAllText(Path.Combine(webDir, "inject", name), Encoding.UTF8); } catch (Exception) { return null; }
        }

        async Task ApplyScripts(BrowserTab tab)
        {
            var c = tab.Core;
            if (c == null) return;
            foreach (var id in tab.Scripts.ToList())
            {
                try { c.RemoveScriptToExecuteOnDocumentCreated(id); } catch (Exception) { }
            }
            tab.Scripts.Clear();

            // Ninguno corre en la página de inicio ni en los sitios en pausa.
            string guard =
                "if(location.hostname==='" + NewTabHost + "')return;" +
                "var p=" + json.Serialize(settings.Paused) + ",h=location.hostname.replace(/^www\\./,'');" +
                "for(var i=0;i<p.length;i++){if(h===p[i]||h.slice(-p[i].length-1)==='.'+p[i])return;}";

            var list = new List<string>();
            if (settings.Mode == "pro")
            {
                string pre = ReadInject("prefetch.js");
                if (pre != null) list.Add("document.addEventListener('DOMContentLoaded',function(){" + pre + "\n});");
            }
            else
            {
                string css = ReadInject("calm.css");
                if (css != null)
                    list.Add("var css=" + json.Serialize(css) + ";" +
                             "function add(){var s=document.createElement('style');s.textContent=css;(document.head||document.documentElement).appendChild(s);}" +
                             "if(document.documentElement)add();else new MutationObserver(function(m,o){if(document.documentElement){o.disconnect();add();}}).observe(document,{childList:true});");
                string auto = ReadInject("autoplay.js");
                if (auto != null) list.Add(auto);
            }
            foreach (var js in list)
            {
                try { tab.Scripts.Add(await c.AddScriptToExecuteOnDocumentCreatedAsync("(function(){" + guard + "\n" + js + "\n})();")); }
                catch (Exception) { }
            }
        }

        void ApplyTracking(CoreWebView2 c)
        {
            try
            {
                c.Profile.PreferredTrackingPreventionLevel = settings.Mode == "pro"
                    ? CoreWebView2TrackingPreventionLevel.Balanced
                    : CoreWebView2TrackingPreventionLevel.Strict;
            }
            catch (Exception) { }
        }

        // --- Ajustes ----------------------------------------------------------------
        bool RestartPending { get { return settings.Mode != envMode; } }
        public string ModeName { get { return settings.Mode; } }

        void SetMode(string mode)
        {
            if (!Modes.Valid(mode) || mode == settings.Mode) return;
            settings.Mode = mode;
            settings.Save();
            foreach (var t in Tabs)
            {
                ApplyFilters(t);
                var ignored = ApplyScripts(t);
                if (t.Core != null) ApplyTracking(t.Core);
            }
            ApplyAccent();
            Broadcast();
        }

        void SetNoImages(bool value)
        {
            settings.NoImages = value;
            settings.Save();
            foreach (var t in Tabs) ApplyFilters(t);
            Broadcast();
            if (Current != null && !IsNewTab(Current.Url)) ReloadTab(Current);
        }

        void TogglePause(string hostName)
        {
            if (string.IsNullOrEmpty(hostName)) return;
            hostName = hostName.ToLowerInvariant();
            if (settings.Paused.Contains(hostName)) settings.Paused.Remove(hostName);
            else settings.Paused.Add(hostName);
            settings.Save();
            foreach (var t in Tabs) { var ignored = ApplyScripts(t); }
            if (Current != null) ReloadTab(Current);
        }

        void Restart()
        {
            var urls = Tabs.Select(t => t.Url).Where(u => u.Length > 0 && !IsNewTab(u)).ToList();
            // Se conservan las opciones de arranque (carpeta de datos, depuración).
            var keep = startArgs.Where(a => a.StartsWith("--perfil=") || a.StartsWith("--depurar="));
            var parts = urls.Concat(keep).Select(a => "\"" + a.Replace("\"", "%22") + "\"").ToList();
            parts.Add("--reinicio");
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", parts))); } catch (Exception) { return; }
            // Se cierra después de terminar el mensaje que pidió el reinicio.
            BeginInvoke(new Action(Close));
        }

        void ApplyAccent()
        {
            var a = Ui.Accent(settings.Mode);
            address.Accent = a;
            address.Invalidate();
            modeBtn.Mode = settings.Mode;
            modeBtn.Pending = RestartPending;
            tips.SetToolTip(modeBtn, "Modo " + Modes.Name(settings.Mode) + ": " + Modes.Describe(settings.Mode) +
                (RestartPending ? "\nSe completa al reiniciar Liviano." : "") + "\nAnuncios y rastreadores bloqueados en esta página.");
            LayoutBar();
            modeBtn.Invalidate();
        }

        // --- Página de inicio -----------------------------------------------------
        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // Solo se aceptan órdenes de la página de inicio de Liviano.
            if (!IsNewTab(e.Source)) return;
            var tab = Find(sender);
            Dictionary<string, object> msg;
            try { msg = json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson); } catch (Exception) { return; }
            if (msg == null) return;
            object type, value;
            if (!msg.TryGetValue("type", out type)) return;
            switch (type as string)
            {
                case "hello": SendState(tab); break;
                case "mode": if (msg.TryGetValue("mode", out value)) SetMode(value as string); break;
                case "noImages": SetNoImages(!settings.NoImages); break;
                case "sleep": var ignored = Sweep(true); break;
                case "go": if (msg.TryGetValue("text", out value)) Go(tab, value as string); break;
                case "restart": Restart(); break;
                case "theme": if (msg.TryGetValue("theme", out value)) SetTheme(value as string); break;
            }
        }

        void SendState(BrowserTab tab)
        {
            if (tab == null || tab.Core == null) return;
            var state = new Dictionary<string, object>
            {
                { "mode", settings.Mode },
                { "noImages", settings.NoImages },
                { "suspended", SuspendedCount },
                { "restart", RestartPending },
                { "theme", settings.Theme }
            };
            try { tab.Core.PostWebMessageAsJson(json.Serialize(state)); } catch (Exception) { }
        }

        void Broadcast()
        {
            foreach (var t in Tabs) if (IsNewTab(t.Url)) SendState(t);
        }

        // --- Barra y estado -----------------------------------------------------
        void LayoutBar()
        {
            if (bar == null) return;
            int h = bar.Height, s = Ui.P(34), y = (h - s) / 2, x = Ui.P(8), gap = Ui.P(2);
            foreach (var b in new Control[] { backBtn, fwdBtn, reloadBtn, homeBtn })
            {
                b.SetBounds(x, y, s, s);
                x += s + gap;
            }
            x += Ui.P(6);
            menuBtn.SetBounds(bar.Width - Ui.P(8) - s, y, s, s);
            int mw = modeBtn.PreferredWidth();
            modeBtn.SetBounds(menuBtn.Left - Ui.P(6) - mw, y, mw, s);
            address.SetBounds(x, y, Math.Max(Ui.P(80), modeBtn.Left - Ui.P(8) - x), s);
        }

        void UpdateAll()
        {
            UpdateAddress(true);
            UpdateNav();
            modeBtn.SetCount(Current == null ? 0 : Current.Blocked);
            UpdateWindowTitle();
        }

        void UpdateAddress(bool force = false)
        {
            if (!force && address.Box.Focused) return;
            string u = Current == null ? "" : Current.Url;
            bool nt = IsNewTab(u);
            address.Box.Text = nt ? "" : u;
            address.Secure = !nt && u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            address.Invalidate();
        }

        void UpdateNav()
        {
            var c = CurrentCore();
            backBtn.Enabled = c != null && c.CanGoBack;
            fwdBtn.Enabled = c != null && c.CanGoForward;
            bool loading = Current != null && Current.Loading;
            reloadBtn.Glyph = loading ? "" : "";
            tips.SetToolTip(reloadBtn, loading ? "Detener" : "Recargar (F5)");
            reloadBtn.Invalidate();
        }

        void UpdateTitle(BrowserTab tab)
        {
            var c = tab.Core;
            string t = "";
            try { if (c != null) t = c.DocumentTitle; } catch (Exception) { }
            if (IsNewTab(tab.Url)) t = "Nueva pestaña";
            if (string.IsNullOrWhiteSpace(t)) t = HostOf(tab.Url);
            if (string.IsNullOrWhiteSpace(t)) t = "Pestaña";
            tab.Title = t;
            strip.Invalidate();
            if (tab == Current) UpdateWindowTitle();
        }

        void UpdateWindowTitle()
        {
            Text = Current == null ? "Liviano" : Current.Title + " - Liviano";
        }

        async void LoadFavicon(BrowserTab tab)
        {
            var c = tab.Core;
            if (c == null) return;
            if (IsNewTab(tab.Url)) { tab.Icon = Logo; strip.Invalidate(); return; }
            Image img = null;
            try
            {
                using (var s = await c.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png))
                {
                    if (s != null)
                    {
                        var ms = new MemoryStream();
                        await s.CopyToAsync(ms);
                        if (ms.Length > 0)
                        {
                            ms.Position = 0;
                            using (var raw = Image.FromStream(ms)) img = new Bitmap(raw);
                        }
                    }
                }
            }
            catch (Exception) { img = null; }
            tab.Icon = img;
            strip.Invalidate();
        }

        void SetFullscreen(bool on)
        {
            if (on == fullscreen) return;
            fullscreen = on;
            if (on)
            {
                savedState = WindowState;
                savedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                strip.Visible = false;
                bar.Visible = false;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
            }
            else
            {
                strip.Visible = true;
                bar.Visible = true;
                Bounds = savedBounds;
                WindowState = savedState;
            }
            UpdatePadding();
        }

        // --- Menús ------------------------------------------------------------------
        ContextMenuStrip NewMenu()
        {
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = new Font("Segoe UI", 9.5f) };
            m.Closed += delegate { BeginInvoke(new Action(() => m.Dispose())); };
            return m;
        }

        static ToolStripMenuItem Item(string text, Action action, string keys = null)
        {
            var it = new ToolStripMenuItem(text);
            if (keys != null) it.ShortcutKeyDisplayString = keys;
            it.Click += delegate { action(); };
            return it;
        }

        void ShowModeMenu()
        {
            var m = NewMenu();
            foreach (var mode in new[] { "eco", "pro", "extremo" })
            {
                string md = mode;
                var it = Item(Modes.Name(md) + "  —  " + Modes.Describe(md), () => SetMode(md));
                it.Checked = settings.Mode == md;
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            var text = Item("Solo texto (sin imágenes)", () => SetNoImages(!settings.NoImages));
            text.Checked = settings.NoImages;
            m.Items.Add(text);
            string h = Current == null || IsNewTab(Current.Url) ? "" : HostOf(Current.Url);
            var pause = Item(h.Length > 0 ? "Pausar Liviano en " + h : "Pausar Liviano en este sitio", () => TogglePause(h));
            pause.Enabled = h.Length > 0;
            pause.Checked = h.Length > 0 && IsPaused(h);
            m.Items.Add(pause);
            m.Items.Add(Item("Suspender las demás pestañas", () => { var ignored = Sweep(true); }));
            if (RestartPending)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(Item("Reiniciar para completar el modo " + Modes.Name(settings.Mode), Restart));
            }
            m.Show(modeBtn, new Point(modeBtn.Width - m.PreferredSize.Width, modeBtn.Height + Ui.P(4)));
        }

        void ShowMainMenu()
        {
            var m = NewMenu();
            m.ShowCheckMargin = false;
            m.Items.Add(Item("Nueva pestaña", NewTabFromUser, "Ctrl+T"));
            m.Items.Add(Item("Descargas", () => { var c = CurrentCore(); if (c != null) c.OpenDefaultDownloadDialog(); }));
            m.Items.Add(Item("Imprimir…", () => { var c = CurrentCore(); if (c != null) c.ShowPrintUI(); }, "Ctrl+P"));
            m.Items.Add(Item("Pantalla completa", () => SetFullscreen(!fullscreen), "F11"));
            m.Items.Add(new ToolStripSeparator());
            var theme = new ToolStripMenuItem("Tema");
            foreach (var t in new[] { "auto", "claro", "oscuro" })
            {
                string tt = t;
                var it = Item(ThemeName(tt), () => SetTheme(tt));
                it.Checked = settings.Theme == tt;
                theme.DropDownItems.Add(it);
            }
            theme.DropDown.Renderer = m.Renderer;
            ((ToolStripDropDownMenu)theme.DropDown).ShowImageMargin = false;
            ((ToolStripDropDownMenu)theme.DropDown).ShowCheckMargin = true;
            m.Items.Add(theme);
            m.Items.Add(Item("Usar como navegador predeterminado…", DefaultBrowser.OpenSettings));
            m.Items.Add(Item("Herramientas de desarrollo", () => { var c = CurrentCore(); if (c != null) c.OpenDevToolsWindow(); }, "F12"));
            m.Items.Add(Item("Acerca de Liviano", () => { var ignored = NewTab(RepoUrl, true, false); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Salir", Close));
            m.Show(menuBtn, new Point(menuBtn.Width - m.PreferredSize.Width, menuBtn.Height + Ui.P(4)));
        }

        public void ShowTabMenu(BrowserTab tab, Point at)
        {
            var m = NewMenu();
            m.ShowCheckMargin = false;
            m.Items.Add(Item("Nueva pestaña", NewTabFromUser, "Ctrl+T"));
            m.Items.Add(Item("Recargar", () => ReloadTab(tab)));
            m.Items.Add(Item("Duplicar", () => Duplicate(tab)));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Cerrar pestaña", () => CloseTab(tab), "Ctrl+W"));
            var others = Item("Cerrar las demás", () => CloseOthers(tab));
            others.Enabled = Tabs.Count > 1;
            m.Items.Add(others);
            m.Show(strip, at);
        }

        // --- Botones de ventana -------------------------------------------------
        public void ToggleMaximize()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }
    }

    // --- Barra de pestañas (también hace de barra de título) --------------------
    class TabStrip : Control
    {
        readonly MainForm f;
        int hoverTab = -1, hoverBtn = -1;
        bool hoverClose;

        public TabStrip(MainForm owner)
        {
            f = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Frame;
        }

        int Left0 { get { return Ui.P(42); } }
        int WinW { get { return Ui.P(46); } }
        int TabTop { get { return Ui.P(8); } }

        int TabWidth()
        {
            int n = Math.Max(1, f.Tabs.Count);
            int avail = Width - Left0 - Ui.P(40) - 3 * WinW - Ui.P(56);
            return Math.Max(Ui.P(44), Math.Min(Ui.P(236), avail / n));
        }

        Rectangle TabRect(int i)
        {
            int w = TabWidth();
            return new Rectangle(Left0 + i * w, TabTop, w, Height - TabTop);
        }

        Rectangle CloseRect(Rectangle t)
        {
            int s = Ui.P(20);
            return new Rectangle(t.Right - Ui.P(9) - s, t.Top + (t.Height - s) / 2, s, s);
        }

        Rectangle PlusRect()
        {
            int s = Ui.P(28);
            int x = Left0 + f.Tabs.Count * TabWidth() + Ui.P(6);
            return new Rectangle(x, TabTop + (Height - TabTop - s) / 2, s, s);
        }

        Rectangle WinRect(int k)
        {
            return new Rectangle(Width - (4 - k) * WinW, 0, WinW, Ui.P(32));
        }

        int HitTab(Point p)
        {
            for (int i = 0; i < f.Tabs.Count; i++) if (TabRect(i).Contains(p)) return i;
            return -1;
        }

        int HitBtn(Point p)
        {
            if (PlusRect().Contains(p)) return 0;
            for (int k = 1; k <= 3; k++) if (WinRect(k).Contains(p)) return k;
            return -1;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)
            {
                // Lo que no es pestaña ni botón se le pasa a la ventana, que lo
                // trata como barra de título (arrastrar, doble clic, borde).
                long lp = m.LParam.ToInt64();
                var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                bool topEdge = p.Y < Ui.P(5) && f.WindowState == FormWindowState.Normal;
                if (topEdge || (HitTab(p) < 0 && HitBtn(p) < 0))
                {
                    m.Result = new IntPtr(-1);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int t = HitTab(e.Location), b = HitBtn(e.Location);
            bool c = t >= 0 && CloseRect(TabRect(t)).Contains(e.Location);
            if (t != hoverTab || b != hoverBtn || c != hoverClose)
            {
                hoverTab = t; hoverBtn = b; hoverClose = c;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hoverTab = -1; hoverBtn = -1; hoverClose = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int t = HitTab(e.Location);
            if (t >= 0 && e.Button == MouseButtons.Left && !CloseRect(TabRect(t)).Contains(e.Location))
                f.Select(f.Tabs[t]);
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int t = HitTab(e.Location), b = HitBtn(e.Location);
            if (t >= 0)
            {
                var tab = f.Tabs[t];
                if (e.Button == MouseButtons.Middle) f.CloseTab(tab);
                else if (e.Button == MouseButtons.Left && CloseRect(TabRect(t)).Contains(e.Location)) f.CloseTab(tab);
                else if (e.Button == MouseButtons.Right) f.ShowTabMenu(tab, e.Location);
            }
            else if (e.Button == MouseButtons.Left)
            {
                if (b == 0) f.NewTabButton();
                else if (b == 1) f.WindowState = FormWindowState.Minimized;
                else if (b == 2) f.ToggleMaximize();
                else if (b == 3) f.Close();
            }
            hoverTab = HitTab(e.Location);
            Invalidate();
            base.OnMouseUp(e);
        }

        static GraphicsPath TabShape(Rectangle r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddLine(r.X - rad, r.Bottom, r.X - rad, r.Bottom);
            p.AddArc(r.X - d, r.Bottom - d, d, d, 90, -90);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right, r.Bottom - d, d, d, 180, -90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Ui.Frame);

            int logo = Ui.P(18);
            if (f.Logo != null)
                g.DrawImage(f.Logo, new Rectangle(Ui.P(14), TabTop + (Height - TabTop - logo) / 2, logo, logo));

            int cur = f.Current == null ? -1 : f.Tabs.IndexOf(f.Current);
            for (int i = 0; i < f.Tabs.Count; i++)
            {
                var r = TabRect(i);
                var t = f.Tabs[i];
                bool active = i == cur, hover = i == hoverTab;

                if (active)
                {
                    using (var path = TabShape(r, Ui.P(8)))
                    using (var b = new SolidBrush(Ui.Bar))
                        g.FillPath(b, path);
                }
                else
                {
                    if (hover)
                    {
                        using (var path = Ui.Round(new RectangleF(r.X + Ui.P(2), r.Y + Ui.P(2), r.Width - Ui.P(4), r.Height - Ui.P(7)), Ui.P(8)))
                        using (var b = new SolidBrush(Ui.HoverSoft))
                            g.FillPath(b, path);
                    }
                    bool nextActive = i + 1 == cur, nextHover = i + 1 == hoverTab;
                    if (!hover && !nextActive && !nextHover && i < f.Tabs.Count - 1)
                    {
                        using (var pen = new Pen(Ui.Line))
                            g.DrawLine(pen, r.Right, r.Y + Ui.P(9), r.Right, r.Bottom - Ui.P(11));
                    }
                }

                bool narrow = r.Width < Ui.P(84);
                bool showClose = !narrow && (active || hover);
                var cr = CloseRect(r);
                int iconSize = Ui.P(16);
                int ix = narrow ? r.X + (r.Width - iconSize) / 2 : r.X + Ui.P(12);
                var ir = new Rectangle(ix, r.Y + (r.Height - iconSize) / 2 - Ui.P(1), iconSize, iconSize);
                if (t.Loading)
                {
                    using (var pen = new Pen(Ui.Accent(f.ModeName), Ui.P(2)))
                        g.DrawArc(pen, ir.X + 1, ir.Y + 1, ir.Width - 2, ir.Height - 2, -90, 270);
                }
                else if (t.Icon != null) g.DrawImage(t.Icon, ir);
                else Ui.Center(g, "", Ui.Glyph, ir, Ui.Muted);

                if (!narrow)
                {
                    int textLeft = ir.Right + Ui.P(9);
                    int textRight = (showClose ? cr.Left : r.Right - Ui.P(10)) - Ui.P(2);
                    if (t.Audio)
                    {
                        var ar = new Rectangle(textRight - Ui.P(16), r.Y, Ui.P(16), r.Height - Ui.P(2));
                        Ui.Center(g, "", Ui.GlyphSmall, ar, Ui.Muted);
                        textRight = ar.Left - Ui.P(4);
                    }
                    Color tc = t.Suspended ? Ui.Muted : (active ? Ui.Text : Ui.TextDim);
                    TextRenderer.DrawText(g, t.Title, Ui.Body, new Rectangle(textLeft, r.Y, Math.Max(0, textRight - textLeft), r.Height - Ui.P(2)), tc,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                }
                if (showClose)
                {
                    if (hover && hoverClose)
                    {
                        using (var b = new SolidBrush(Ui.Hover)) g.FillEllipse(b, cr);
                    }
                    Ui.Center(g, "", Ui.GlyphSmall, cr, active ? Ui.Text : Ui.TextDim);
                }
            }

            var pr = PlusRect();
            if (hoverBtn == 0) { using (var b = new SolidBrush(Ui.Hover)) g.FillEllipse(b, pr); }
            Ui.Center(g, "", Ui.GlyphSmall, pr, Ui.TextDim);

            string[] glyphs = { "", f.WindowState == FormWindowState.Maximized ? "" : "", "" };
            for (int k = 1; k <= 3; k++)
            {
                var wr = WinRect(k);
                if (hoverBtn == k)
                {
                    using (var b = new SolidBrush(k == 3 ? Color.FromArgb(196, 43, 28) : Ui.Hover)) g.FillRectangle(b, wr);
                }
                Ui.Center(g, glyphs[k - 1], Ui.GlyphSmall, wr, hoverBtn == k && k == 3 ? Color.White : Ui.TextDim);
            }
        }
    }

    // --- Controles de la barra --------------------------------------------------
    class BarPanel : Panel
    {
        public BarPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (var pen = new Pen(Ui.Line)) e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }

    class IconButton : Control
    {
        public string Glyph;
        bool hover, down;

        public IconButton(string glyph)
        {
            Glyph = glyph;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Ui.Bar;
        }

        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            if (Enabled && hover)
            {
                using (var b = new SolidBrush(down ? Ui.Pressed : Ui.Hover))
                    g.FillEllipse(b, 1, 1, Width - 3, Height - 3);
            }
            Ui.Center(g, Glyph, Ui.Glyph, ClientRectangle, Enabled ? Ui.Text : Ui.Disabled);
        }
    }

    class AddressBox : Control
    {
        public readonly TextBox Box = new TextBox();
        public Color Accent = Ui.Accent("pro");
        public bool Secure;
        bool selectOnUp;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        public AddressBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Bar;
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Ui.Field;
            Box.ForeColor = Ui.Text;
            Box.Font = Ui.Address;
            Controls.Add(Box);
            Box.GotFocus += delegate { selectOnUp = true; Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Box.MouseUp += delegate
            {
                if (selectOnUp && Box.SelectionLength == 0) Box.SelectAll();
                selectOnUp = false;
            };
            Box.HandleCreated += delegate { SendMessage(Box.Handle, 0x1501, new IntPtr(1), "Buscar en Google o escribir una dirección"); };
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int left = Ui.P(38);
            Box.SetBounds(left, (Height - Box.PreferredHeight) / 2 + 1, Math.Max(10, Width - left - Ui.P(14)), Box.PreferredHeight);
            base.OnLayout(e);
        }

        protected override void OnResize(EventArgs e) { PerformLayout(); base.OnResize(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Box.Focus(); base.OnMouseDown(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Ui.Round(r, Height / 2f))
            {
                using (var b = new SolidBrush(Ui.Field)) g.FillPath(b, path);
                using (var pen = new Pen(Box.Focused ? Accent : Ui.Line, Box.Focused ? Ui.P(2) : 1))
                    g.DrawPath(pen, path);
            }
            var ir = new Rectangle(Ui.P(12), 0, Ui.P(18), Height);
            Ui.Center(g, Secure ? "" : "", Ui.GlyphSmall, ir, Box.Focused ? Accent : Ui.Muted);
        }
    }

    class ModeButton : Control
    {
        public string Mode = "pro";
        public bool Pending;
        int count;
        bool hover;

        public ModeButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Ui.Bar;
        }

        public void SetCount(int n)
        {
            if (n == count) return;
            count = n;
            Invalidate();
        }

        string CountText { get { return count > 999 ? "999+" : count.ToString(); } }

        public int PreferredWidth()
        {
            int w = Ui.P(30) + TextRenderer.MeasureText(Modes.Name(Mode), Ui.Bold).Width;
            w += TextRenderer.MeasureText("999", Ui.Body).Width + Ui.P(14);
            return w;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var accent = Ui.Accent(Mode);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Ui.Round(r, Height / 2f))
            {
                using (var b = new SolidBrush(hover ? Ui.Hover : Ui.Field)) g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(90, accent))) g.DrawPath(pen, path);
            }
            int d = Ui.P(8);
            var dot = new Rectangle(Ui.P(12), (Height - d) / 2, d, d);
            using (var b = new SolidBrush(accent)) g.FillEllipse(b, dot);
            if (Pending)
            {
                using (var pen = new Pen(accent, 1.5f)) g.DrawEllipse(pen, dot.X - 3, dot.Y - 3, dot.Width + 6, dot.Height + 6);
            }
            int x = dot.Right + Ui.P(8);
            var nameSize = TextRenderer.MeasureText(Modes.Name(Mode), Ui.Bold);
            TextRenderer.DrawText(g, Modes.Name(Mode), Ui.Bold, new Rectangle(x, 0, nameSize.Width + 2, Height), Ui.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            x += nameSize.Width;
            TextRenderer.DrawText(g, CountText, Ui.Body, new Rectangle(x, 0, Width - x - Ui.P(10), Height), count > 0 ? accent : Ui.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    // --- Menús oscuros --------------------------------------------------------------
    class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Ui.Menu; } }
        public override Color MenuBorder { get { return Ui.Line; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return Ui.Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Ui.Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Ui.Hover; } }
        public override Color ImageMarginGradientBegin { get { return Ui.Menu; } }
        public override Color ImageMarginGradientMiddle { get { return Ui.Menu; } }
        public override Color ImageMarginGradientEnd { get { return Ui.Menu; } }
        public override Color SeparatorDark { get { return Ui.Line; } }
        public override Color SeparatorLight { get { return Ui.Menu; } }
        public override Color CheckBackground { get { return Ui.Menu; } }
        public override Color CheckSelectedBackground { get { return Ui.Hover; } }
        public override Color CheckPressedBackground { get { return Ui.Hover; } }
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ui.Text : Ui.Disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            Ui.Center(e.Graphics, "", Ui.GlyphSmall, r, Ui.Text);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Ui.Line)) e.Graphics.DrawLine(pen, Ui.P(8), y, e.Item.Width - Ui.P(8), y);
        }
    }
}

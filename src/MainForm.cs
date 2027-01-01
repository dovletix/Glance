using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Glance
{
    sealed class MainForm : Form
    {
        const int HotkeyClickId = 1;
        const int HotkeyExpandId = 2;

        const int FullBaseW = 420;
        const int PeekBaseW = 206;
        const int PeekBaseH = 148;
        const int StripBaseW = 8;
        const int StripBaseH = 190;
        const int DrawerBaseW = 12;
        const int DrawerBaseH = 220;
        const int RailBaseW = 76;
        const int RailBaseH = 540;
        const int PillBaseW = 436;
        const int PillBaseH = 38;
        const int CornerBaseW = 228;
        const int CornerBaseH = 114;
        const int EdgeMargin = 12;
        const int SnapTolerance = 44;

        static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

        readonly object gate = new object();
        Snapshot current = new Snapshot();
        AppSettings settings;
        readonly Updater updater = new Updater();

        readonly Ring cpuRing = new Ring();
        readonly Ring ramRing = new Ring();
        readonly Ring gpuRing = new Ring();
        readonly Ring diskRing = new Ring();

        readonly Ease cpuEase = new Ease();
        readonly Ease ramEase = new Ease();
        readonly Ease ramUsedEase = new Ease();
        readonly Ease gpuEase = new Ease();
        readonly Ease tempEase = new Ease();
        readonly Ease vramEase = new Ease();
        readonly Ease vramUsedEase = new Ease();
        readonly Ease diskEase = new Ease();
        readonly Ease diskIoEase = new Ease();
        readonly Ease downEase = new Ease();
        readonly Ease upEase = new Ease();
        readonly Dictionary<string, Ease> flowDownEase = new Dictionary<string, Ease>();
        readonly Dictionary<string, Ease> flowUpEase = new Dictionary<string, Ease>();
        readonly Ease[] openEase = new Ease[] { new Ease(), new Ease(), new Ease(), new Ease(), new Ease(), new Ease() };

        DateTime lastFrame = DateTime.MinValue;
        DateTime lastHist = DateTime.MinValue;
        DateTime hintUntil = DateTime.MinValue;
        string hint = "";

        // Visual state machine
        bool userExpanded;
        bool alertActive;
        DateTime alertHoldUntil = DateTime.MinValue;
        AlertInfo alertInfo = new AlertInfo();
        DateTime hoverEnterUtc = DateTime.MinValue;
        DateTime hoverLeaveUtc = DateTime.MinValue;
        bool mouseInside;
        bool nativeMoving;
        bool appliedClickThrough;
        bool suppressExitCommit;
        int cachedFullH = 740;
        int hoverSection = -1;

        Rectangle closeRect;
        Rectangle pinRect;
        Rectangle gearRect;
        Rectangle gripRect;
        readonly Rectangle[] barHit = new Rectangle[6];
        readonly Rectangle[] listHit = new Rectangle[6];
        readonly Rectangle[] overlayBox = new Rectangle[6];
        readonly bool[] overlayOn = new bool[6];
        readonly Color[] overlayAccent = new Color[6];

        // Bounds animation
        Rectangle animStartBounds;
        Rectangle animTargetBounds;
        DateTime animStartUtc = DateTime.MinValue;
        double animDurationMs = 180;
        bool animatingBounds;
        Size lastTargetSize;

        System.Threading.Thread worker;
        volatile bool stop;
        System.Windows.Forms.Timer uiTimer;
        System.Windows.Forms.Timer updateTimer;
        Stopwatch clock = Stopwatch.StartNew();

        float scale = 1f;
        Font titleFont;
        Font labelFont;
        Font valueFont;
        Font smallFont;
        Font tinyFont;
        Font railNumFont;
        Font railLblFont;
        StringFormat textFormat;
        StringFormat centerFormat;

        ContextMenuStrip menu;
        ToolStripMenuItem miTop;
        ToolStripMenuItem miClick;
        ToolStripMenuItem miPin;
        ToolStripMenuItem miAuto;
        ToolStripMenuItem miAutoUpdate;
        ToolStripMenuItem miExpand;
        NotifyIcon tray;
        SettingsForm settingsDialog;
        readonly EventWaitHandle showEvent;
        RegisteredWaitHandle showWait;
        Size lastRegionSize = Size.Empty;
        int lastRegionRadius = -1;

        public MainForm(EventWaitHandle showEvent)
        {
            this.showEvent = showEvent;
            settings = AppSettings.Load();
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = settings.TopMost;
            BackColor = Palette.Bg;
            ForeColor = Palette.Text;
            Text = AppLabels.Title;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(4, 24);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            textFormat = new StringFormat();
            textFormat.Alignment = StringAlignment.Near;
            textFormat.LineAlignment = StringAlignment.Center;
            textFormat.Trimming = StringTrimming.EllipsisCharacter;
            textFormat.FormatFlags = StringFormatFlags.NoWrap;

            centerFormat = new StringFormat();
            centerFormat.Alignment = StringAlignment.Center;
            centerFormat.LineAlignment = StringAlignment.Center;
            centerFormat.Trimming = StringTrimming.EllipsisCharacter;
            centerFormat.FormatFlags = StringFormatFlags.NoWrap;

            BuildMenu();
            BuildTray();

            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 32;
            uiTimer.Tick += OnUiTick;
            uiTimer.Start();

            updateTimer = new System.Windows.Forms.Timer();
            updateTimer.Interval = 60 * 60 * 1000;
            updateTimer.Tick += delegate { updater.AutoUpdateTick(settings); };
            updateTimer.Start();

            updater.Changed += OnUpdaterChanged;
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                if (settings != null && settings.TopMost) cp.ExStyle |= 0x00000008;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dpi = (int)GetDpiForWindow(Handle);
            if (dpi <= 0) dpi = 96;
            ApplyDpi(dpi);
            appliedClickThrough = false;
            ApplyClickThroughState();
            RegisterHotkeys();
            if (showEvent != null && showWait == null)
            {
                showWait = System.Threading.ThreadPool.RegisterWaitForSingleObject(
                    showEvent,
                    delegate(object state, bool timedOut)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate
                            {
                                if (!IsExpandedView()) ToggleExpandPinned();
                                else OpenSettings();
                            });
                        }
                        catch { }
                    },
                    null, -1, false);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            cachedFullH = MeasureFullHeight(CurrentSnapshot());
            Rectangle target = ComputeTargetBounds(false);
            Bounds = target;
            lastTargetSize = target.Size;
            ApplyClickThroughState();
            UpdateRoundedRegion();

            if (Autostart.IsAdmin())
            {
                System.Threading.Thread boot = new System.Threading.Thread(Autostart.MaintainAutostart);
                boot.IsBackground = true;
                boot.Start();
            }

            if (worker == null)
            {
                worker = new System.Threading.Thread(WorkerLoop);
                worker.IsBackground = true;
                worker.Priority = System.Threading.ThreadPriority.AboveNormal;
                worker.Start();
            }

            if (settings.AutoUpdate)
            {
                System.Threading.Thread upd = new System.Threading.Thread(delegate()
                {
                    System.Threading.Thread.Sleep(8000);
                    if (!stop) updater.AutoUpdateTick(settings);
                });
                upd.IsBackground = true;
                upd.Start();
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpi(e.DeviceDpiNew);
            ApplyLayoutNow();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            stop = true;
            updater.Changed -= OnUpdaterChanged;
            if (showWait != null) { showWait.Unregister(null); showWait = null; }
            if (uiTimer != null) uiTimer.Stop();
            if (updateTimer != null) updateTimer.Stop();
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
                tray = null;
            }
            if (settings.Mode == GlanceMode.Classic)
            {
                settings.ClassicX = Location.X;
                settings.ClassicY = Location.Y;
                settings.HasClassicPos = true;
            }
            settings.Save();
            UnregisterHotkeys();
            base.OnFormClosing(e);
        }

        void RegisterHotkeys()
        {
            try
            {
                if (!RegisterHotKey(Handle, HotkeyClickId, 0x0001 | 0x0002 | 0x4000, 0x47)) // Ctrl+Alt+G
                    AppLog.Write("hotkey Ctrl+Alt+G registration failed");
            }
            catch (Exception ex) { AppLog.Write("hotkey G " + ex.Message); }
            try
            {
                if (!RegisterHotKey(Handle, HotkeyExpandId, 0x0001 | 0x0002 | 0x4000, 0x4D)) // Ctrl+Alt+M
                    AppLog.Write("hotkey Ctrl+Alt+M registration failed");
            }
            catch (Exception ex) { AppLog.Write("hotkey M " + ex.Message); }
        }

        void UnregisterHotkeys()
        {
            try { UnregisterHotKey(Handle, HotkeyClickId); } catch { }
            try { UnregisterHotKey(Handle, HotkeyExpandId); } catch { }
        }

        void OnUpdaterChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    UpdateStatus st = updater.GetStatus();
                    if (st.State == "available")
                    {
                        ShowHint("Доступна версия " + st.Latest, 5.0);
                        if (tray != null)
                        {
                            tray.ShowBalloonTip(4000, "Glance", "Доступна версия " + st.Latest + ". Откройте настройки, чтобы установить.", ToolTipIcon.Info);
                        }
                    }
                    else if (st.State == "uptodate" && settingsDialog == null)
                    {
                        ShowHint("У вас последняя версия (" + AppMeta.VersionString + ")", 3.0);
                    }
                });
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x0021;
            const int MA_NOACTIVATE = 3;
            const int WM_NCHITTEST = 0x0084;
            const int HTCLIENT = 1;
            const int HTCAPTION = 2;
            const int WM_ENTERSIZEMOVE = 0x0231;
            const int WM_EXITSIZEMOVE = 0x0232;
            const int WM_HOTKEY = 0x0312;
            const int WM_DISPLAYCHANGE = 0x007E;

            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HotkeyClickId)
                {
                    settings.ClickThroughManual = !settings.ClickThroughManual;
                    ApplyClickThroughState();
                    ShowHint(settings.ClickThroughManual ? "Клики проходят сквозь окно" : "Клики снова ловит окно", 2.5);
                    settings.Save();
                    Invalidate();
                }
                else if (id == HotkeyExpandId)
                {
                    ToggleExpandPinned();
                }
                return;
            }
            if (m.Msg == WM_NCHITTEST && CanDragCurrentState())
            {
                int xy = m.LParam.ToInt32();
                Point pt = PointToClient(new Point((short)(xy & 0xFFFF), (short)((xy >> 16) & 0xFFFF)));
                if (gripRect.Contains(pt) && !closeRect.Contains(pt) && !pinRect.Contains(pt) && !gearRect.Contains(pt))
                {
                    m.Result = new IntPtr(HTCAPTION);
                    return;
                }
                m.Result = new IntPtr(HTCLIENT);
                return;
            }
            if (m.Msg == WM_ENTERSIZEMOVE)
            {
                nativeMoving = true;
                animatingBounds = false;
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WM_EXITSIZEMOVE)
            {
                nativeMoving = false;
                if (!suppressExitCommit) CommitDragAnchor();
                suppressExitCommit = false;
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WM_DISPLAYCHANGE)
            {
                base.WndProc(ref m);
                ApplyLayoutNow();
                return;
            }
            base.WndProc(ref m);
        }

        bool CanDragCurrentState()
        {
            if (appliedClickThrough) return false;
            if (settings.Mode == GlanceMode.Classic) return true;
            return IsExpandedView() || settings.Mode == GlanceMode.Corner || settings.Mode == GlanceMode.Pill || settings.Mode == GlanceMode.Rail;
        }

        void CommitDragAnchor()
        {
            Point center = new Point(Location.X + Width / 2, Location.Y + Height / 2);
            Screen scr = Screen.FromPoint(center);
            if (settings.Mode == GlanceMode.Classic)
            {
                settings.ClassicX = Location.X;
                settings.ClassicY = Location.Y;
                settings.HasClassicPos = true;
                settings.MonitorDevice = scr.DeviceName;
                settings.Save();
                return;
            }

            double frac;
            bool snapped;
            DockEdge edge = ScreenHelper.SnapEdge(center, Size, scr, S(SnapTolerance), out frac, out snapped);
            settings.MonitorDevice = scr.DeviceName;
            settings.Edge = edge;
            settings.OffsetFrac = frac;
            settings.Save();
            ShowHint("Прикреплено: " + AppLabels.EdgeName(edge), 2.0);
            StartBoundsAnimation(ComputeTargetBounds(IsExpandedView()), 160);
        }

        void ToggleExpandPinned()
        {
            if (settings.Mode == GlanceMode.Classic)
            {
                settings.Pinned = true;
                ShowHint("Классический режим всегда открыт", 2.0);
                return;
            }
            if (IsExpandedView() && settings.Pinned)
            {
                settings.Pinned = false;
                userExpanded = false;
                ShowHint("Свёрнуто", 1.5);
            }
            else if (IsExpandedView())
            {
                userExpanded = false;
                ShowHint("Свёрнуто", 1.5);
            }
            else
            {
                userExpanded = true;
                settings.Pinned = true;
                ShowHint("Закреплено (Ctrl+Alt+M — свернуть)", 2.2);
            }
            settings.Save();
            SyncTargetBounds(true);
            ApplyClickThroughState();
        }

        bool IsExpandedView()
        {
            if (settings.Mode == GlanceMode.Classic) return true;
            return settings.Pinned || userExpanded;
        }

        bool IsPeekView()
        {
            return settings.Mode == GlanceMode.Peek && !IsExpandedView() && alertActive;
        }

        void ShowHint(string text, double sec)
        {
            hint = text;
            hintUntil = DateTime.UtcNow.AddSeconds(sec);
            Invalidate();
        }

        void ApplyDpi(int dpi)
        {
            float next = dpi / 96f;
            if (next < 0.75f) next = 1f;
            if (titleFont != null && Math.Abs(next - scale) < 0.02f) return;
            scale = next;
            DisposeFont(ref titleFont);
            DisposeFont(ref labelFont);
            DisposeFont(ref valueFont);
            DisposeFont(ref smallFont);
            DisposeFont(ref tinyFont);
            DisposeFont(ref railNumFont);
            DisposeFont(ref railLblFont);
            AppFonts.Load();
            titleFont = Mk(19f, FontStyle.Bold);
            labelFont = Mk(12.5f, FontStyle.Regular);
            valueFont = Mk(24f, FontStyle.Bold);
            smallFont = Mk(14.5f, FontStyle.Regular);
            tinyFont = Mk(11.5f, FontStyle.Regular);
            railNumFont = Mk(12f, FontStyle.Bold);
            railLblFont = Mk(9.5f, FontStyle.Regular);
            if (menu != null) menu.Font = labelFont;
        }

        Font Mk(float px, FontStyle style)
        {
            return AppFonts.Make(px * scale, style);
        }

        static void DisposeFont(ref Font f)
        {
            if (f != null) { f.Dispose(); f = null; }
        }

        int S(int px)
        {
            return (int)Math.Round(px * scale);
        }

        void BuildMenu()
        {
            menu = new ContextMenuStrip();
            miExpand = new ToolStripMenuItem("Раскрыть / свернуть (Ctrl+Alt+M)");
            miExpand.Click += delegate { ToggleExpandPinned(); };
            menu.Items.Add(miExpand);

            miPin = new ToolStripMenuItem("Закрепить раскрытой");
            miPin.Click += delegate
            {
                settings.Pinned = !settings.Pinned;
                if (settings.Pinned) userExpanded = true;
                settings.Save();
                SyncTargetBounds(true);
                ApplyClickThroughState();
            };
            menu.Items.Add(miPin);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Настройки…", null, delegate { OpenSettings(); });

            ToolStripMenuItem miMode = new ToolStripMenuItem("Режим");
            AddModeItem(miMode, GlanceMode.Peek);
            AddModeItem(miMode, GlanceMode.Drawer);
            AddModeItem(miMode, GlanceMode.Rail);
            AddModeItem(miMode, GlanceMode.Pill);
            AddModeItem(miMode, GlanceMode.Corner);
            AddModeItem(miMode, GlanceMode.Classic);
            menu.Items.Add(miMode);

            menu.Items.Add(new ToolStripSeparator());
            miTop = new ToolStripMenuItem("Поверх всех окон");
            miTop.Click += delegate
            {
                settings.TopMost = !settings.TopMost;
                TopMost = settings.TopMost;
                settings.Save();
            };
            menu.Items.Add(miTop);

            miClick = new ToolStripMenuItem("Пропускать клики вручную (Ctrl+Alt+G)");
            miClick.Click += delegate
            {
                settings.ClickThroughManual = !settings.ClickThroughManual;
                ApplyClickThroughState();
                settings.Save();
            };
            menu.Items.Add(miClick);

            miAuto = new ToolStripMenuItem("Запускать с Windows");
            miAuto.Click += delegate { Autostart.SetAutostart(!Autostart.IsAutostart()); };
            menu.Items.Add(miAuto);

            miAutoUpdate = new ToolStripMenuItem("Автообновление");
            miAutoUpdate.Click += delegate
            {
                settings.AutoUpdate = !settings.AutoUpdate;
                settings.Save();
            };
            menu.Items.Add(miAutoUpdate);

            menu.Items.Add("Проверить обновления", null, delegate { updater.CheckInBackground(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Диспетчер задач", null, delegate { try { Process.Start("taskmgr.exe"); } catch { } });
            menu.Items.Add("Закрыть", null, delegate { Close(); });

            menu.Opening += delegate
            {
                miTop.Checked = settings.TopMost;
                miClick.Checked = settings.ClickThroughManual;
                miPin.Checked = settings.Pinned;
                miAuto.Checked = Autostart.IsAutostart();
                miAutoUpdate.Checked = settings.AutoUpdate;
                foreach (ToolStripItem item in miMode.DropDownItems)
                {
                    ToolStripMenuItem sub = item as ToolStripMenuItem;
                    if (sub != null && sub.Tag is GlanceMode)
                        sub.Checked = ((GlanceMode)sub.Tag == settings.Mode);
                }
            };
            ContextMenuStrip = menu;
        }

        void AddModeItem(ToolStripMenuItem parent, GlanceMode mode)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(AppLabels.ModeName(mode));
            item.Tag = mode;
            item.Click += delegate
            {
                settings.Mode = mode;
                if (mode == GlanceMode.Classic)
                {
                    userExpanded = true;
                }
                else
                {
                    userExpanded = false;
                }
                settings.Save();
                ApplyLayoutNow();
            };
            parent.DropDownItems.Add(item);
        }

        void BuildTray()
        {
            tray = new NotifyIcon();
            tray.Text = "Glance — " + AppLabels.Title;
            try { tray.Icon = Icon ?? SystemIcons.Application; }
            catch { tray.Icon = SystemIcons.Application; }
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { OpenSettings(); };
            tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ToggleExpandPinned();
            };
        }

        void OpenSettings()
        {
            if (settingsDialog != null && !settingsDialog.IsDisposed)
            {
                settingsDialog.Activate();
                return;
            }
            settingsDialog = new SettingsForm(settings.Clone(), updater, CurrentSnapshot(), delegate(AppSettings updated)
            {
                ApplySettings(updated);
            });
            settingsDialog.FormClosed += delegate { settingsDialog = null; };
            settingsDialog.Show(this);
            settingsDialog.Activate();
        }

        void ApplySettings(AppSettings next)
        {
            bool modeChanged = next.Mode != settings.Mode;
            bool anchorChanged = next.MonitorDevice != settings.MonitorDevice || next.Edge != settings.Edge;
            AppSettings merged = next.Clone();
            // Preserve live runtime fields not edited in SettingsForm
            merged.ClickThroughManual = settings.ClickThroughManual;
            merged.LastUpdateCheckUtc = settings.LastUpdateCheckUtc;
            merged.ClassicX = settings.ClassicX;
            merged.ClassicY = settings.ClassicY;
            merged.HasClassicPos = settings.HasClassicPos;
            if (!anchorChanged) merged.OffsetFrac = settings.OffsetFrac;
            settings = merged;
            TopMost = settings.TopMost;
            if (modeChanged && settings.Mode != GlanceMode.Classic && !settings.Pinned)
                userExpanded = false;
            settings.Save();
            ApplyLayoutNow();
            Invalidate();
        }

        void ApplyLayoutNow()
        {
            animatingBounds = false;
            cachedFullH = MeasureFullHeight(CurrentSnapshot());
            Rectangle target = ComputeTargetBounds(IsExpandedView());
            suppressExitCommit = true;
            Bounds = target;
            suppressExitCommit = false;
            lastTargetSize = target.Size;
            ApplyClickThroughState();
            UpdateRoundedRegion();
            Invalidate();
        }

        void SyncTargetBounds(bool animate)
        {
            if (nativeMoving) return;
            Rectangle target = ComputeTargetBounds(IsExpandedView());
            if (Bounds == target)
            {
                lastTargetSize = target.Size;
                return;
            }
            if (animate) StartBoundsAnimation(target, IsExpandedView() ? 200 : 165);
            else
            {
                Bounds = target;
                lastTargetSize = target.Size;
                UpdateRoundedRegion();
            }
        }

        void StartBoundsAnimation(Rectangle target, double ms)
        {
            animStartBounds = Bounds;
            animTargetBounds = target;
            animStartUtc = DateTime.UtcNow;
            animDurationMs = ms;
            animatingBounds = true;
            lastTargetSize = target.Size;
        }

        Rectangle ComputeTargetBounds(bool expanded)
        {
            Screen scr = ScreenHelper.FindMonitor(settings.MonitorDevice);
            Rectangle wa = scr.WorkingArea;

            if (settings.Mode == GlanceMode.Classic)
            {
                int cw = S(FullBaseW);
                int ch = cachedFullH;
                int x, y;
                if (settings.HasClassicPos)
                {
                    x = settings.ClassicX;
                    y = settings.ClassicY;
                    Rectangle test = new Rectangle(x, y, cw, ch);
                    bool visible = false;
                    foreach (Screen s in Screen.AllScreens)
                    {
                        Rectangle inter = Rectangle.Intersect(test, s.WorkingArea);
                        if (inter.Width > S(60) && inter.Height > S(60)) { visible = true; break; }
                    }
                    if (!visible)
                    {
                        return ScreenHelper.ComputeAnchoredBounds(scr, DockEdge.Left, new Size(cw, ch), settings.OffsetFrac, S(EdgeMargin));
                    }
                }
                else
                {
                    return ScreenHelper.ComputeAnchoredBounds(scr, DockEdge.Left, new Size(cw, ch), settings.OffsetFrac, S(EdgeMargin));
                }
                return new Rectangle(x, y, cw, ch);
            }

            if (expanded)
            {
                Size fs = new Size(S(FullBaseW), Math.Min(cachedFullH, wa.Height - S(16)));
                int margin = (settings.Edge == DockEdge.Left || settings.Edge == DockEdge.Right) ? 0 : S(EdgeMargin);
                if (settings.Mode == GlanceMode.Pill) return ScreenHelper.ComputeAnchoredBounds(scr, DockEdge.Top, fs, 0.5, S(8));
                return ScreenHelper.ComputeAnchoredBounds(scr, settings.Edge, fs, settings.OffsetFrac, margin);
            }

            if (IsPeekView())
            {
                Size ps = new Size(S(PeekBaseW), S(PeekBaseH));
                return ScreenHelper.ComputeAnchoredBounds(scr, settings.Edge, ps, settings.OffsetFrac, 0);
            }

            switch (settings.Mode)
            {
                case GlanceMode.Peek:
                    return ScreenHelper.ComputeAnchoredBounds(scr, settings.Edge,
                        IsHorizontalEdge(settings.Edge) ? new Size(S(StripBaseH), S(StripBaseW)) : new Size(S(StripBaseW), S(StripBaseH)),
                        settings.OffsetFrac, 0);
                case GlanceMode.Drawer:
                    return ScreenHelper.ComputeAnchoredBounds(scr, settings.Edge,
                        IsHorizontalEdge(settings.Edge) ? new Size(S(DrawerBaseH), S(DrawerBaseW)) : new Size(S(DrawerBaseW), S(DrawerBaseH)),
                        settings.OffsetFrac, 0);
                case GlanceMode.Rail:
                    return ScreenHelper.ComputeAnchoredBounds(scr, settings.Edge,
                        new Size(S(RailBaseW), Math.Min(S(RailBaseH), wa.Height - S(24))),
                        settings.OffsetFrac, 0);
                case GlanceMode.Pill:
                    return ScreenHelper.ComputeAnchoredBounds(scr, DockEdge.Top,
                        new Size(Math.Min(S(PillBaseW), wa.Width - S(24)), S(PillBaseH)),
                        0.5, S(8));
                case GlanceMode.Corner:
                    DockEdge ce = settings.Edge;
                    if (ce == DockEdge.Left) ce = DockEdge.TopLeft;
                    else if (ce == DockEdge.Right) ce = DockEdge.TopRight;
                    else if (ce == DockEdge.Top) ce = DockEdge.TopLeft;
                    return ScreenHelper.ComputeAnchoredBounds(scr, ce, new Size(S(CornerBaseW), S(CornerBaseH)), 0, S(EdgeMargin));
                default:
                    return ScreenHelper.ComputeAnchoredBounds(scr, settings.Edge, new Size(S(StripBaseW), S(StripBaseH)), settings.OffsetFrac, 0);
            }
        }

        static bool IsHorizontalEdge(DockEdge edge)
        {
            return edge == DockEdge.Top;
        }

        void ApplyClickThroughState()
        {
            if (!IsHandleCreated) return;
            bool calmStrip = !IsExpandedView() && !IsPeekView() && (settings.Mode == GlanceMode.Peek || settings.Mode == GlanceMode.Drawer);
            bool wantThrough = settings.ClickThroughManual || (settings.ClickThroughCalm && calmStrip);
            if (wantThrough == appliedClickThrough) return;
            appliedClickThrough = wantThrough;
            IntPtr style = GetWindowLongPtrW(Handle, -20);
            long s = style.ToInt64();
            if (wantThrough) s |= 0x20L;    // WS_EX_TRANSPARENT
            else s &= ~0x20L;
            SetWindowLongPtrW(Handle, -20, new IntPtr(s));
        }

        void UpdateRoundedRegion()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            int r = S(10);
            if (!IsExpandedView() && !IsPeekView())
            {
                if (settings.Mode == GlanceMode.Pill) r = Height / 2;
                else if (settings.Mode == GlanceMode.Peek || settings.Mode == GlanceMode.Drawer) r = S(3);
                else r = S(8);
            }
            if (lastRegionSize == Size && lastRegionRadius == r) return;
            lastRegionSize = Size;
            lastRegionRadius = r;
            IntPtr hrgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, r * 2, r * 2);
            if (hrgn != IntPtr.Zero) SetWindowRgn(Handle, hrgn, true);
        }

        Snapshot CurrentSnapshot()
        {
            lock (gate) return current;
        }

        void OnUiTick(object sender, EventArgs e)
        {
            Snapshot snap = CurrentSnapshot();
            double dt = lastFrame == DateTime.MinValue ? 0.016 : (DateTime.UtcNow - lastFrame).TotalSeconds;
            lastFrame = DateTime.UtcNow;
            if (dt < 0) dt = 0;
            if (dt > 0.25) dt = 0.25;

            Remember(snap);
            Follow(snap, dt);
            EvaluateAlerts(snap);
            PollHover();

            bool expanded = IsExpandedView();
            if (expanded && !nativeMoving)
            {
                int need = MeasureFullHeight(snap);
                if (Math.Abs(need - cachedFullH) > S(2))
                {
                    cachedFullH = need;
                    if (!animatingBounds) SyncTargetBounds(false);
                }
            }

            if (animatingBounds && !nativeMoving)
            {
                double elapsed = (DateTime.UtcNow - animStartUtc).TotalMilliseconds;
                double t = animDurationMs <= 1 ? 1.0 : elapsed / animDurationMs;
                if (t >= 1.0)
                {
                    t = 1.0;
                    animatingBounds = false;
                }
                double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                int nx = (int)Math.Round(animStartBounds.X + (animTargetBounds.X - animStartBounds.X) * ease);
                int ny = (int)Math.Round(animStartBounds.Y + (animTargetBounds.Y - animStartBounds.Y) * ease);
                int nw = (int)Math.Round(animStartBounds.Width + (animTargetBounds.Width - animStartBounds.Width) * ease);
                int nh = (int)Math.Round(animStartBounds.Height + (animTargetBounds.Height - animStartBounds.Height) * ease);
                if (nw < 4) nw = 4;
                if (nh < 24) nh = 24;
                SetWindowPos(Handle, IntPtr.Zero, nx, ny, nw, nh, 0x0004 | 0x0010); // SWP_NOZORDER | SWP_NOACTIVATE
                UpdateRoundedRegion();
            }

            // Determine hover section for in-place Top-5 overlay
            if (expanded && !nativeMoving)
            {
                POINT pt;
                if (GetCursorPos(out pt))
                {
                    Point cl = PointToClient(new Point(pt.X, pt.Y));
                    hoverSection = HitSection(cl);
                }
            }
            else hoverSection = -1;

            bool movingOverlay = false;
            for (int i = 0; i < openEase.Length; i++)
            {
                double target = (i == hoverSection) ? 1 : 0;
                openEase[i].TowardFast(target, dt);
                if (Math.Abs(openEase[i].Value - target) > 0.01) movingOverlay = true;
            }

            if (uiTimer != null) uiTimer.Interval = (animatingBounds || movingOverlay) ? 10 : 32;
            Invalidate();
        }

        void PollHover()
        {
            if (nativeMoving || settings.Mode == GlanceMode.Classic) return;
            if (settingsDialog != null && !settingsDialog.IsDisposed) return;

            POINT pt;
            if (!GetCursorPos(out pt)) return;
            Point p = new Point(pt.X, pt.Y);
            Rectangle hot = Bounds;
            if (!IsExpandedView() && (settings.Mode == GlanceMode.Peek || settings.Mode == GlanceMode.Drawer))
                hot.Inflate(S(4), S(4));

            bool inside = hot.Contains(p);
            DateTime now = DateTime.UtcNow;

            if (inside)
            {
                hoverLeaveUtc = DateTime.MinValue;
                if (!mouseInside)
                {
                    mouseInside = true;
                    hoverEnterUtc = now;
                }
                if (!IsExpandedView() && !settings.Pinned && (now - hoverEnterUtc).TotalMilliseconds >= 120)
                {
                    userExpanded = true;
                    SyncTargetBounds(true);
                    ApplyClickThroughState();
                }
            }
            else
            {
                mouseInside = false;
                hoverEnterUtc = DateTime.MinValue;
                if (userExpanded && !settings.Pinned)
                {
                    if (hoverLeaveUtc == DateTime.MinValue) hoverLeaveUtc = now;
                    else if ((now - hoverLeaveUtc).TotalMilliseconds >= 260)
                    {
                        if (menu == null || !menu.Visible)
                        {
                            userExpanded = false;
                            SyncTargetBounds(true);
                            ApplyClickThroughState();
                        }
                    }
                }
            }
        }

        void EvaluateAlerts(Snapshot snap)
        {
            if (snap.TakenUtc == DateTime.MinValue)
            {
                alertActive = false;
                return;
            }
            AlertInfo info = new AlertInfo();
            bool triggered = false;
            bool crit = false;

            if (settings.PeekHung && snap.Hung != null && snap.Hung.Count > 0)
            {
                triggered = true;
                crit = true;
                info.Headline = AppLabels.Hung + ": " + snap.Hung.Count.ToString(CultureInfo.InvariantCulture);
                info.Detail = snap.Hung[0];
                info.Ratio = 1.0;
                info.Accent = Palette.Bad;
            }
            else if (settings.PeekTemp && snap.HasTemp && snap.Temp >= 85)
            {
                triggered = true;
                crit = true;
                info.Headline = "GPU " + snap.Temp.ToString(CultureInfo.InvariantCulture) + " °C";
                info.Detail = TopLabel(snap.Ranks.Rows[2], AppLabels.Gpu);
                info.Ratio = Math.Min(1.0, snap.Temp / 100.0);
                info.Accent = Palette.Bad;
            }
            else if (settings.PeekCpu && snap.HasCpu && snap.Cpu >= 85)
            {
                triggered = true;
                crit = snap.Cpu >= 92;
                info.Headline = AppLabels.Cpu + " " + Pct(snap.Cpu);
                info.Detail = TopLabel(snap.Ranks.Rows[0], "Высокая нагрузка");
                info.Ratio = Math.Min(1.0, snap.Cpu / 100.0);
                info.Accent = crit ? Palette.Bad : Palette.Warn;
            }
            else if (settings.PeekGpu && snap.HasGpu && snap.Gpu >= 85)
            {
                triggered = true;
                crit = snap.Gpu >= 92;
                info.Headline = AppLabels.Gpu + " " + Pct(snap.Gpu);
                info.Detail = TopLabel(snap.Ranks.Rows[2], "Высокая нагрузка");
                info.Ratio = Math.Min(1.0, snap.Gpu / 100.0);
                info.Accent = crit ? Palette.Bad : Palette.Warn;
            }
            else if (settings.PeekVram && snap.HasVram && snap.VramPct >= 85)
            {
                triggered = true;
                crit = snap.VramPct >= 95;
                info.Headline = "Видеопамять " + Pct(snap.VramPct);
                info.Detail = TopLabel(snap.Ranks.Rows[3], Gb(snap.VramUsed) + " / " + Gb(snap.VramTotal) + " ГБ");
                info.Ratio = Math.Min(1.0, snap.VramPct / 100.0);
                info.Accent = crit ? Palette.Bad : Palette.Warn;
            }
            else if (settings.PeekNet && snap.HasNet && (snap.Down >= 5 || snap.Up >= 5))
            {
                triggered = true;
                bool isDown = snap.Down >= snap.Up;
                double rate = isDown ? snap.Down : snap.Up;
                double max = isDown ? EffectiveDownMax(snap) : EffectiveUpMax(snap);
                info.Headline = (isDown ? "↓ " : "↑ ") + Num(rate) + " Мбит/с";
                if (snap.Flows != null && snap.Flows.Count > 0) info.Detail = snap.Flows[0].Name;
                else info.Detail = isDown ? AppLabels.NetDown : AppLabels.NetUp;
                info.Ratio = max > 0 ? NetFillRatio(rate, max) : 0.45;
                info.Accent = isDown ? Palette.NetDown : Palette.NetUp;
            }

            DateTime now = DateTime.UtcNow;
            bool wasActive = alertActive;
            if (triggered)
            {
                alertInfo = info;
                alertInfo.Active = true;
                alertInfo.Critical = crit;
                alertActive = true;
                alertHoldUntil = now.AddSeconds(4.0);
            }
            else if (alertActive && now >= alertHoldUntil)
            {
                alertActive = false;
                alertInfo = new AlertInfo();
            }

            if (settings.Mode == GlanceMode.Peek && !IsExpandedView() && wasActive != alertActive)
            {
                SyncTargetBounds(true);
                ApplyClickThroughState();
            }
        }

        static string TopLabel(List<Rank> rows, string fallback)
        {
            if (rows != null && rows.Count > 0 && !string.IsNullOrEmpty(rows[0].Text))
                return rows[0].Text;
            return fallback;
        }

        double EffectiveDownMax(Snapshot snap)
        {
            if (settings.NetDownMaxMbps.HasValue && settings.NetDownMaxMbps.Value > 0)
                return settings.NetDownMaxMbps.Value;
            return snap.NetLinkMbps > 0 ? snap.NetLinkMbps : 0;
        }

        double EffectiveUpMax(Snapshot snap)
        {
            if (settings.NetUpMaxMbps.HasValue && settings.NetUpMaxMbps.Value > 0)
                return settings.NetUpMaxMbps.Value;
            return snap.NetLinkMbps > 0 ? snap.NetLinkMbps : 0;
        }

        double NetFillRatio(double rate, double max)
        {
            if (max <= 0 || rate <= 0) return 0;
            double r = rate / max;
            if (r > 1) r = 1;
            if (settings.NetSqrtScale) return Math.Sqrt(r);
            return r;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (IsExpandedView() || settings.Mode == GlanceMode.Classic)
                {
                    if (closeRect.Contains(e.Location))
                    {
                        if (settings.Mode == GlanceMode.Classic) Close();
                        else
                        {
                            userExpanded = false;
                            settings.Pinned = false;
                            settings.Save();
                            SyncTargetBounds(true);
                            ApplyClickThroughState();
                        }
                        return;
                    }
                    if (pinRect.Contains(e.Location))
                    {
                        settings.Pinned = !settings.Pinned;
                        if (settings.Pinned) userExpanded = true;
                        settings.Save();
                        Invalidate();
                        return;
                    }
                    if (gearRect.Contains(e.Location))
                    {
                        OpenSettings();
                        return;
                    }
                }
                else
                {
                    userExpanded = true;
                    SyncTargetBounds(true);
                    ApplyClickThroughState();
                    return;
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hand = (IsExpandedView() && (closeRect.Contains(e.Location) || pinRect.Contains(e.Location) || gearRect.Contains(e.Location)))
                        || (!IsExpandedView() && settings.Mode != GlanceMode.Classic);
            bool move = CanDragCurrentState() && gripRect.Contains(e.Location) && !hand;
            Cursor = hand ? Cursors.Hand : (move ? Cursors.SizeAll : Cursors.Default);
            base.OnMouseMove(e);
        }

        int HitSection(Point p)
        {
            for (int i = 0; i < listHit.Length; i++)
                if (!listHit[i].IsEmpty && listHit[i].Contains(p)) return i;
            for (int i = 0; i < barHit.Length; i++)
                if (!barHit[i].IsEmpty && barHit[i].Contains(p)) return i;
            return -1;
        }

        Color WorstStripe(Snapshot snap)
        {
            if (snap.Hung != null && snap.Hung.Count > 0) return Palette.Bad;
            double worst = 0;
            if (snap.HasCpu && cpuEase.Value > worst) worst = cpuEase.Value;
            if (snap.HasRam && ramEase.Value > worst) worst = ramEase.Value;
            if (snap.HasGpu && gpuEase.Value > worst) worst = gpuEase.Value;
            if (snap.HasVram && vramEase.Value > worst) worst = vramEase.Value;
            if (snap.HasDisk && diskEase.Value > worst) worst = diskEase.Value;
            if (snap.HasTemp && tempEase.Value >= 85) worst = 100;
            Color c = Palette.Level(worst);
            if (worst < 75 && snap.HasNet && (snap.Down >= 5 || snap.Up >= 5))
                c = Palette.NetDown;
            return c;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Palette.Bg);
            if (titleFont == null) return;

            Snapshot snap = CurrentSnapshot();
            Color stripe = WorstStripe(snap);

            closeRect = Rectangle.Empty;
            pinRect = Rectangle.Empty;
            gearRect = Rectangle.Empty;
            gripRect = Rectangle.Empty;

            if (IsExpandedView() || Width >= S(300) && Height >= S(300))
            {
                DrawFullPanel(g, snap, stripe);
            }
            else if (IsPeekView())
            {
                DrawPeekCard(g, snap);
            }
            else if (settings.Mode == GlanceMode.Rail)
            {
                DrawRail(g, snap, stripe);
            }
            else if (settings.Mode == GlanceMode.Pill)
            {
                DrawPill(g, snap, stripe);
            }
            else if (settings.Mode == GlanceMode.Corner)
            {
                DrawCorner(g, snap, stripe);
            }
            else
            {
                DrawStrip(g, stripe);
            }
        }

        void DrawStrip(Graphics g, Color stripe)
        {
            using (SolidBrush b = new SolidBrush(stripe))
                g.FillRectangle(b, 0, 0, Width, Height);
            if (settings.Mode == GlanceMode.Drawer && Width > S(6))
            {
                using (SolidBrush grip = new SolidBrush(Color.FromArgb(120, 236, 238, 244)))
                {
                    int gw = Math.Max(2, S(2));
                    int gh = Math.Min(Height - S(16), S(48));
                    g.FillRectangle(grip, (Width - gw) / 2, (Height - gh) / 2, gw, gh);
                }
            }
        }

        void DrawPeekCard(Graphics g, Snapshot snap)
        {
            Color accent = alertInfo.Accent;
            using (SolidBrush b = new SolidBrush(accent))
                g.FillRectangle(b, 0, 0, S(5), Height);

            int x = S(16);
            int w = Width - S(26);
            DrawUi(g, alertInfo.Critical ? "ТРЕВОГА" : "АВТО-ШТОРКА", tinyFont, new Rectangle(x, S(12), w, S(16)), accent);
            DrawUi(g, alertInfo.Headline, titleFont, new Rectangle(x, S(30), w, S(28)), Palette.Text);

            Rectangle barRect = new Rectangle(x, S(64), w, S(6));
            using (SolidBrush bb = new SolidBrush(Palette.BarBg)) FillRound(g, bb, barRect, S(3));
            int fw = (int)Math.Round(barRect.Width * Math.Max(0.06, Math.Min(1.0, alertInfo.Ratio)));
            using (SolidBrush fb = new SolidBrush(accent)) FillRound(g, fb, new Rectangle(barRect.X, barRect.Y, fw, barRect.Height), S(3));

            DrawUi(g, alertInfo.Detail, smallFont, new Rectangle(x, S(78), w, S(24)), Palette.Text);
            DrawUi(g, "Наведи для подробностей", tinyFont, new Rectangle(x, Height - S(28), w, S(18)), Palette.Muted);
            DrawBorder(g);
        }

        void DrawRail(Graphics g, Snapshot snap, Color stripe)
        {
            gripRect = new Rectangle(0, 0, Width, Height);
            using (SolidBrush b = new SolidBrush(stripe))
                g.FillRectangle(b, 0, 0, S(4), Height);

            int x = S(8);
            int w = Width - S(14);
            int y = S(10);
            int step = Math.Max(S(56), (Height - S(20)) / 7);

            y = DrawRailCell(g, x, y, w, step, "CPU", snap.HasCpu ? Pct(cpuEase.Value) : "—", snap.HasCpu ? cpuEase.Value : 0, Palette.Level(cpuEase.Value));
            y = DrawRailCell(g, x, y, w, step, "RAM", snap.HasRam ? Pct(ramEase.Value) : "—", snap.HasRam ? ramEase.Value : 0, Palette.Level(ramEase.Value));
            y = DrawRailCell(g, x, y, w, step, "GPU", snap.HasGpu ? Pct(gpuEase.Value) : "—", snap.HasGpu ? gpuEase.Value : 0, Palette.Level(gpuEase.Value));
            Color tCol = (snap.HasTemp && tempEase.Value >= 85) ? Palette.Bad : (snap.HasTemp && tempEase.Value >= 72 ? Palette.Warn : Palette.Text);
            y = DrawRailCell(g, x, y, w, step, "°C", snap.HasTemp ? ((int)Math.Round(tempEase.Value)).ToString(CultureInfo.InvariantCulture) + "°" : "—", snap.HasTemp ? tempEase.Value : 0, tCol);
            y = DrawRailCell(g, x, y, w, step, "VRAM", snap.HasVram ? Pct(vramEase.Value) : "—", snap.HasVram ? vramEase.Value : 0, Palette.Level(vramEase.Value));
            double dMax = EffectiveDownMax(snap);
            double netPct = dMax > 0 ? NetFillRatio(downEase.Value, dMax) * 100.0 : 0;
            y = DrawRailCell(g, x, y, w, step, "↓ NET", snap.HasNet ? Num(downEase.Value) : "—", netPct, Palette.NetDown);

            bool hasHung = snap.Hung != null && snap.Hung.Count > 0;
            Rectangle badge = new Rectangle(x, Height - S(32), w, S(22));
            using (SolidBrush bb = new SolidBrush(Color.FromArgb(40, hasHung ? Palette.Bad : Palette.Ok)))
                FillRound(g, bb, badge, S(5));
            DrawUiCenter(g, hasHung ? ("HUNG " + snap.Hung.Count) : "OK", railLblFont, badge, hasHung ? Palette.Bad : Palette.Ok);
            DrawBorder(g);
        }

        int DrawRailCell(Graphics g, int x, int y, int w, int step, string lbl, string val, double pct, Color c)
        {
            DrawUi(g, lbl, railLblFont, new Rectangle(x, y, w, S(13)), Palette.Muted);
            DrawUi(g, val, railNumFont, new Rectangle(x, y + S(13), w, S(19)), c);
            Rectangle br = new Rectangle(x, y + S(34), w, S(4));
            using (SolidBrush bb = new SolidBrush(Palette.BarBg)) FillRound(g, bb, br, S(2));
            int fw = (int)Math.Round(br.Width * Math.Max(0, Math.Min(100, pct)) / 100.0);
            if (fw > 0)
            {
                using (SolidBrush fb = new SolidBrush(c))
                    FillRound(g, fb, new Rectangle(br.X, br.Y, Math.Max(S(3), fw), br.Height), S(2));
            }
            return y + step;
        }

        void DrawPill(Graphics g, Snapshot snap, Color stripe)
        {
            gripRect = new Rectangle(0, 0, Width, Height);
            using (SolidBrush dot = new SolidBrush(stripe))
                g.FillEllipse(dot, S(14), (Height - S(8)) / 2, S(8), S(8));

            string s = "CPU " + (snap.HasCpu ? Pct(cpuEase.Value) : "—")
                     + "   RAM " + (snap.HasRam ? Pct(ramEase.Value) : "—")
                     + "   GPU " + (snap.HasGpu ? Pct(gpuEase.Value) : "—")
                     + (snap.HasTemp ? (" " + ((int)Math.Round(tempEase.Value)).ToString(CultureInfo.InvariantCulture) + "°") : "")
                     + "   ↓ " + (snap.HasNet ? Num(downEase.Value) : "—");
            bool hasHung = snap.Hung != null && snap.Hung.Count > 0;
            int rightPad = hasHung ? S(74) : S(14);
            DrawUi(g, s, smallFont, new Rectangle(S(30), 0, Width - S(30) - rightPad, Height), Palette.Text);
            if (hasHung)
            {
                Rectangle hb = new Rectangle(Width - S(68), S(8), S(56), Height - S(16));
                using (SolidBrush b = new SolidBrush(Color.FromArgb(50, Palette.Bad))) FillRound(g, b, hb, S(9));
                DrawUiCenter(g, "HUNG " + snap.Hung.Count, tinyFont, hb, Palette.Bad);
            }
            DrawBorder(g);
        }

        void DrawCorner(Graphics g, Snapshot snap, Color stripe)
        {
            gripRect = new Rectangle(0, 0, Width, Height);
            using (SolidBrush b = new SolidBrush(stripe))
                g.FillRectangle(b, 0, 0, S(4), Height);

            int pad = S(14);
            int colW = (Width - pad * 2 - S(10)) / 2;
            DrawCornerCell(g, pad, S(10), colW, AppLabels.Cpu, snap.HasCpu ? Pct(cpuEase.Value) : "—", Palette.Level(cpuEase.Value));
            DrawCornerCell(g, pad + colW + S(10), S(10), colW, AppLabels.Gpu,
                (snap.HasGpu ? Pct(gpuEase.Value) : "—") + (snap.HasTemp ? (" " + ((int)Math.Round(tempEase.Value)).ToString(CultureInfo.InvariantCulture) + "°") : ""),
                (snap.HasTemp && tempEase.Value >= 85) ? Palette.Bad : Palette.Level(gpuEase.Value));
            DrawCornerCell(g, pad, S(50), colW, "ОЗУ", snap.HasRam ? Pct(ramEase.Value) : "—", Palette.Level(ramEase.Value));
            DrawCornerCell(g, pad + colW + S(10), S(50), colW, AppLabels.Net, snap.HasNet ? ("↓ " + Num(downEase.Value)) : "—", Palette.NetDown);

            bool hasHung = snap.Hung != null && snap.Hung.Count > 0;
            DrawUi(g, hasHung ? ("⚠ " + snap.Hung[0]) : (AppLabels.Hung + ": " + AppLabels.HungNone),
                tinyFont, new Rectangle(pad, Height - S(26), Width - pad * 2, S(18)), hasHung ? Palette.Bad : Palette.Ok);
            DrawBorder(g);
        }

        void DrawCornerCell(Graphics g, int x, int y, int w, string lbl, string val, Color c)
        {
            DrawUi(g, lbl, tinyFont, new Rectangle(x, y, w, S(14)), Palette.Muted);
            DrawUi(g, val, smallFont, new Rectangle(x, y + S(14), w, S(22)), c);
        }

        int MeasureFullHeight(Snapshot snap)
        {
            int y = S(68) + S(74) * 5 + S(76);
            if (snap.Flows != null && snap.Flows.Count > 0)
                y += S(6) + Math.Min(3, snap.Flows.Count) * S(22);
            y += S(28); // separator + padding
            y += S(18) + Math.Max(1, snap.Hung == null ? 0 : Math.Min(3, snap.Hung.Count)) * S(20) + S(18);
            y += S(18) + Math.Max(1, snap.TopName == null ? 0 : Math.Min(4, snap.TopName.Count)) * S(20) + S(18);
            y += S(18) + Math.Max(1, snap.MemName == null ? 0 : Math.Min(4, snap.MemName.Count)) * S(20) + S(18);
            return y;
        }

        void DrawFullPanel(Graphics g, Snapshot snap, Color stripe)
        {
            using (SolidBrush b = new SolidBrush(stripe))
                g.FillRectangle(b, 0, 0, S(5), Height);

            int x = S(18);
            int w = Width - S(34);
            gripRect = new Rectangle(0, 0, Width, S(58));

            DrawUi(g, AppLabels.Title, titleFont, new Rectangle(x, S(12), w - S(96), S(26)), Palette.Text);

            int btnSize = S(24);
            int bx = Width - S(16) - btnSize;
            closeRect = new Rectangle(bx, S(14), btnSize, btnSize);
            bx -= btnSize + S(6);
            gearRect = new Rectangle(bx, S(14), btnSize, btnSize);
            bx -= btnSize + S(6);
            pinRect = new Rectangle(bx, S(14), btnSize, btnSize);

            DrawHeaderBtn(g, pinRect, settings.Pinned ? Palette.Ok : Palette.Muted, settings.Pinned, 0);
            DrawHeaderBtn(g, gearRect, Palette.Muted, false, 1);
            DrawHeaderBtn(g, closeRect, Palette.Muted, false, 2);

            string ageText;
            Color ageColor = Palette.Muted;
            if (snap.TakenUtc == DateTime.MinValue) ageText = AppLabels.StatusWarmup;
            else
            {
                double age = (DateTime.UtcNow - snap.TakenUtc).TotalSeconds;
                if (age > 3) { ageText = AppLabels.StatusStalePrefix + ((int)age).ToString(CultureInfo.InvariantCulture) + AppLabels.StatusStaleSuffix; ageColor = Palette.Bad; }
                else ageText = AppLabels.StatusActive;
            }
            if (DateTime.UtcNow < hintUntil) ageText = hint;
            DrawUi(g, ageText, tinyFont, new Rectangle(x, S(38), w, S(16)), ageColor);

            int y = S(68);
            y = DrawMetric(g, x, y, w, AppLabels.Cpu, snap.HasCpu ? Pct(cpuEase.Value) : "н/д",
                snap.HasCpu ? (double?)cpuEase.Value : null, cpuRing, Palette.Text, 0);

            string ramVal = snap.HasRam ? Pct(ramEase.Value) + "   " + Gb(ramUsedEase.Value) + " / " + Gb(snap.RamTotal) + " ГБ" : "н/д";
            y = DrawMetric(g, x, y, w, AppLabels.Ram, ramVal, snap.HasRam ? (double?)ramEase.Value : null, ramRing, Palette.Text, 1);

            string gpuLabel = string.IsNullOrEmpty(snap.GpuName) ? AppLabels.Gpu : (AppLabels.Gpu + "  ·  " + snap.GpuName);
            string gpuVal = "н/д";
            if (snap.HasGpu)
            {
                gpuVal = Pct(gpuEase.Value);
                if (snap.HasTemp) gpuVal += "   " + ((int)Math.Round(tempEase.Value)).ToString(CultureInfo.InvariantCulture) + " °C";
            }
            y = DrawMetric(g, x, y, w, gpuLabel, gpuVal, snap.HasGpu ? (double?)gpuEase.Value : null, gpuRing, Palette.Text, 2);

            string vramVal = snap.HasVram ? Pct(vramEase.Value) + "   " + Gb(vramUsedEase.Value) + " / " + Gb(snap.VramTotal) + " ГБ" : "н/д";
            y = DrawMetric(g, x, y, w, AppLabels.Vram, vramVal, snap.HasVram ? (double?)vramEase.Value : null, null, Palette.Text, 3);

            string diskVal = snap.HasDisk ? Pct(diskEase.Value) + "   " + Num(diskIoEase.Value) + " МБ/с" : "н/д";
            y = DrawMetric(g, x, y, w, AppLabels.Disk, diskVal, snap.HasDisk ? (double?)diskEase.Value : null, diskRing, Palette.Text, 4);

            y = DrawNetworkPills(g, x, y, w, snap);

            if (snap.Flows != null && snap.Flows.Count > 0)
            {
                y += S(6);
                int limit = Math.Min(3, snap.Flows.Count);
                for (int i = 0; i < limit; i++)
                {
                    FlowHit f = snap.Flows[i];
                    double d = f.Down, u = f.Up;
                    string key = f.Pid.ToString(CultureInfo.InvariantCulture);
                    Ease ed, eu;
                    if (flowDownEase.TryGetValue(key, out ed) && ed.On) d = ed.Value;
                    if (flowUpEase.TryGetValue(key, out eu) && eu.On) u = eu.Value;
                    DrawUi(g, FlowText(f.Name, d, u), smallFont, new Rectangle(x, y, w, S(20)), Palette.Warn);
                    y += S(22);
                }
            }

            y += S(12);
            using (Pen sep = new Pen(Palette.Line, 1f)) g.DrawLine(sep, x, y, x + w, y);
            y += S(14);

            bool hasHung = snap.Hung != null && snap.Hung.Count > 0;
            string hungTitle = hasHung ? (AppLabels.Hung + "  " + snap.Hung.Count.ToString(CultureInfo.InvariantCulture)) : AppLabels.Hung;
            DrawUi(g, hungTitle, labelFont, new Rectangle(x, y, w, S(16)), hasHung ? Palette.Bad : Palette.Muted);
            y += S(18);
            if (!hasHung)
            {
                DrawUi(g, AppLabels.HungNone, smallFont, new Rectangle(x, y, w, S(19)), Palette.Ok);
                y += S(20);
            }
            else
            {
                int limit = Math.Min(3, snap.Hung.Count);
                for (int i = 0; i < limit; i++)
                {
                    DrawUi(g, snap.Hung[i], smallFont, new Rectangle(x, y, w, S(19)), Palette.Bad);
                    y += S(20);
                }
            }

            y += S(16);
            DrawUi(g, AppLabels.TopCpu, labelFont, new Rectangle(x, y, w, S(16)), Palette.Muted);
            y += S(18);
            if (snap.TopName == null || snap.TopName.Count == 0)
            {
                DrawUi(g, AppLabels.NoLeader, smallFont, new Rectangle(x, y, w, S(19)), Palette.Muted);
                y += S(20);
            }
            else
            {
                int limit = Math.Min(4, snap.TopName.Count);
                for (int i = 0; i < limit; i++)
                {
                    string row = Pct(snap.TopPct[i]) + "   " + snap.TopName[i];
                    DrawUi(g, row, smallFont, new Rectangle(x, y, w, S(19)), Palette.Level(snap.TopPct[i]));
                    y += S(20);
                }
            }

            y += S(16);
            DrawUi(g, AppLabels.TopRam, labelFont, new Rectangle(x, y, w, S(16)), Palette.Muted);
            y += S(18);
            if (snap.MemName == null || snap.MemName.Count == 0)
            {
                DrawUi(g, AppLabels.NoLeader, smallFont, new Rectangle(x, y, w, S(19)), Palette.Muted);
            }
            else
            {
                int limit = Math.Min(4, snap.MemName.Count);
                for (int i = 0; i < limit; i++)
                {
                    double share = snap.RamTotal > 0.1 ? snap.MemMb[i] / (snap.RamTotal * 1024.0) * 100.0 : 0;
                    string row = MemText(snap.MemMb[i]) + "   " + snap.MemName[i];
                    DrawUi(g, row, smallFont, new Rectangle(x, y, w, S(19)), Palette.Level(share));
                    y += S(20);
                }
            }

            DrawOverlays(g, snap);
            DrawBorder(g);
        }

        void DrawHeaderBtn(Graphics g, Rectangle r, Color fg, bool active, int kind)
        {
            using (SolidBrush bg = new SolidBrush(active ? Color.FromArgb(42, Palette.Ok) : Palette.ControlBg))
                FillRound(g, bg, r, S(6));
            using (Pen p = new Pen(fg, Math.Max(1.3f, scale)))
            {
                int cx = r.X + r.Width / 2;
                int cy = r.Y + r.Height / 2;
                if (kind == 0) // Pin dot/circle
                {
                    if (active)
                    {
                        using (SolidBrush b = new SolidBrush(fg)) g.FillEllipse(b, cx - S(4), cy - S(4), S(8), S(8));
                    }
                    else g.DrawEllipse(p, cx - S(4), cy - S(4), S(8), S(8));
                }
                else if (kind == 1) // Gear circle + spokes
                {
                    g.DrawEllipse(p, cx - S(4), cy - S(4), S(8), S(8));
                    g.DrawLine(p, cx - S(6), cy, cx - S(4), cy);
                    g.DrawLine(p, cx + S(4), cy, cx + S(6), cy);
                    g.DrawLine(p, cx, cy - S(6), cx, cy - S(4));
                    g.DrawLine(p, cx, cy + S(4), cx, cy + S(6));
                }
                else // Close X
                {
                    int m = S(7);
                    g.DrawLine(p, r.Left + m, r.Top + m, r.Right - m, r.Bottom - m);
                    g.DrawLine(p, r.Right - m, r.Top + m, r.Left + m, r.Bottom - m);
                }
            }
        }

        int DrawMetric(Graphics g, int x, int y, int w, string label, string value, double? bar, Ring ring, Color valueColor, int section)
        {
            DrawUi(g, label, labelFont, new Rectangle(x, y, w, S(16)), Palette.Muted);
            int sparkW = S(82);
            int valueW = (ring != null && ring.N > 1) ? w - sparkW - S(8) : w;
            DrawUi(g, value, valueFont, new Rectangle(x, y + S(16), valueW, S(28)), valueColor);
            if (ring != null && ring.N > 1)
            {
                Color c = bar.HasValue ? Palette.Level(bar.Value) : Palette.Muted;
                DrawSpark(g, new Rectangle(x + w - sparkW, y + S(18), sparkW, S(24)), ring, c);
            }
            int barY = y + S(46);
            Rectangle barRect = new Rectangle(x, barY, w, S(7));
            using (SolidBrush bb = new SolidBrush(Palette.BarBg)) FillRound(g, bb, barRect, S(3));
            if (bar.HasValue)
            {
                double pct = Math.Max(0, Math.Min(100, bar.Value));
                int fill = (int)Math.Round(barRect.Width * (pct / 100.0));
                if (fill > 0)
                {
                    using (SolidBrush fb = new SolidBrush(Palette.Level(pct)))
                        FillRound(g, fb, new Rectangle(barRect.X, barRect.Y, Math.Max(fill, S(6)), barRect.Height), S(3));
                }
            }

            RegisterOverlay(barRect, bar.HasValue ? Palette.Level(Math.Max(0, bar.Value)) : valueColor, section);
            return y + S(74);
        }

        int DrawNetworkPills(Graphics g, int x, int y, int w, Snapshot snap)
        {
            double maxD = EffectiveDownMax(snap);
            double maxU = EffectiveUpMax(snap);
            string limText = "";
            if (maxD > 0 && maxU > 0)
            {
                if (Math.Abs(maxD - maxU) < 0.5) limText = "из " + ScreenHelper.FormatSpeedLimit(maxD);
                else limText = "из " + ScreenHelper.FormatSpeedLimit(maxD) + " / " + ScreenHelper.FormatSpeedLimit(maxU);
            }
            else if (maxD > 0) limText = "↓ из " + ScreenHelper.FormatSpeedLimit(maxD);
            else if (maxU > 0) limText = "↑ из " + ScreenHelper.FormatSpeedLimit(maxU);
            if (!string.IsNullOrEmpty(snap.NetName))
                limText = snap.NetName + (limText.Length > 0 ? "  ·  " + limText : "");

            int halfW = (w - S(16)) / 2;
            DrawUi(g, AppLabels.Net, labelFont, new Rectangle(x, y, S(60), S(16)), Palette.Muted);
            if (limText.Length > 0)
            {
                StringFormat rf = new StringFormat(textFormat);
                rf.Alignment = StringAlignment.Far;
                using (SolidBrush mb = new SolidBrush(Palette.Muted))
                    g.DrawString(limText, tinyFont, mb, new Rectangle(x + S(60), y, w - S(60), S(16)), rf);
                rf.Dispose();
            }

            double dRate = snap.HasNet ? downEase.Value : 0;
            double uRate = snap.HasNet ? upEase.Value : 0;
            double fD = NetFillRatio(dRate, maxD);
            double fU = NetFillRatio(uRate, maxU);
            Color cD = fD > 0.85 ? Palette.NetDownHot : Palette.NetDown;
            Color cU = fU > 0.85 ? Palette.NetUpHot : Palette.NetUp;

            string dStr = snap.HasNet ? ("↓ " + Num(dRate) + " Мбит/с") : "↓ н/д";
            string uStr = snap.HasNet ? ("↑ " + Num(uRate) + " Мбит/с") : "↑ н/д";

            DrawUi(g, dStr, smallFont, new Rectangle(x, y + S(20), halfW, S(22)), snap.HasNet && dRate >= 5 ? Palette.NetDownHot : Palette.Text);
            DrawUi(g, uStr, smallFont, new Rectangle(x + halfW + S(16), y + S(20), halfW, S(22)), snap.HasNet && uRate >= 5 ? Palette.NetUpHot : Palette.Text);

            using (Pen div = new Pen(Palette.Line, 1f))
                g.DrawLine(div, x + halfW + S(8), y + S(22), x + halfW + S(8), y + S(56));

            Rectangle bD = new Rectangle(x, y + S(46), halfW, S(8));
            Rectangle bU = new Rectangle(x + halfW + S(16), y + S(46), halfW, S(8));
            using (SolidBrush bb = new SolidBrush(Palette.BarBg))
            {
                FillRound(g, bb, bD, S(4));
                FillRound(g, bb, bU, S(4));
            }
            if (snap.HasNet && dRate > 0.05)
            {
                int fw = Math.Max(S(6), (int)Math.Round(bD.Width * fD));
                using (SolidBrush fb = new SolidBrush(cD)) FillRound(g, fb, new Rectangle(bD.X, bD.Y, Math.Min(fw, bD.Width), bD.Height), S(4));
            }
            if (snap.HasNet && uRate > 0.05)
            {
                int fw = Math.Max(S(6), (int)Math.Round(bU.Width * fU));
                using (SolidBrush fb = new SolidBrush(cU)) FillRound(g, fb, new Rectangle(bU.X, bU.Y, Math.Min(fw, bU.Width), bU.Height), S(4));
            }

            Rectangle hitFull = new Rectangle(x, y + S(46), w, S(8));
            RegisterOverlay(hitFull, (dRate >= 5 || uRate >= 5) ? Palette.NetDown : Palette.Muted, 5);
            return y + S(76);
        }

        void RegisterOverlay(Rectangle barRect, Color accent, int section)
        {
            Snapshot snap = CurrentSnapshot();
            Rectangle hit = barRect;
            hit.Inflate(0, S(12));
            barHit[section] = hit;
            listHit[section] = Rectangle.Empty;
            overlayOn[section] = false;
            double open = openEase[section].Value;
            int full = RevealFull(snap, section);
            if (open > 0.01 && full > 0)
            {
                int vis = Math.Max(1, Math.Min(full, (int)Math.Round(full * open)));
                Rectangle box = new Rectangle(barRect.X, barRect.Bottom + S(8), barRect.Width, full);
                int maxBottom = Height - S(8);
                if (box.Bottom > maxBottom && maxBottom - box.Y < full)
                    box.Y = Math.Max(S(8), maxBottom - full);
                overlayBox[section] = box;
                overlayOn[section] = true;
                overlayAccent[section] = accent;
                Rectangle list = new Rectangle(box.X, box.Y - S(12), box.Width, vis + S(12));
                listHit[section] = list;
            }
        }

        void DrawOverlays(Graphics g, Snapshot snap)
        {
            for (int i = 0; i < overlayOn.Length; i++)
            {
                if (!overlayOn[i]) continue;
                double open = openEase[i].Value;
                int full = overlayBox[i].Height;
                int vis = Math.Max(1, Math.Min(full, (int)Math.Round(full * open)));
                List<Rank> rows = snap.Ranks == null ? null : snap.Ranks.Rows[i];
                int count = rows == null ? 0 : Math.Min(5, rows.Count);
                Rectangle clip = overlayBox[i];
                clip.Height = vis + S(6);
                clip.Inflate(S(6), 0);
                g.SetClip(clip);
                DrawReveal(g, overlayBox[i], rows, count, overlayAccent[i]);
                g.ResetClip();
            }
        }

        int RevealFull(Snapshot snap, int section)
        {
            List<Rank> rows = snap.Ranks == null ? null : snap.Ranks.Rows[section];
            int count = rows == null ? 0 : Math.Min(5, rows.Count);
            int rowsH = count == 0 ? S(26) : count * S(24);
            return rowsH + S(20);
        }

        void DrawReveal(Graphics g, Rectangle box, List<Rank> rows, int count, Color accent)
        {
            Rectangle shade = box;
            shade.Offset(0, S(4));
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(130, 0, 0, 0)))
                FillRound(g, shadow, shade, S(10));
            using (SolidBrush back = new SolidBrush(Palette.Surface))
                FillRound(g, back, box, S(10));
            using (SolidBrush mark = new SolidBrush(accent))
                g.FillRectangle(mark, box.X + S(2), box.Y + S(10), S(3), Math.Max(0, box.Height - S(20)));
            int ry = box.Top + S(10);
            if (count == 0)
            {
                DrawUi(g, AppLabels.EmptyRank, smallFont, new Rectangle(box.X + S(16), ry, box.Width - S(24), S(22)), Palette.Muted);
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    Rank row = rows[i];
                    Color c = row.Share < 0 ? Palette.Text : Palette.Level(row.Share);
                    DrawUi(g, row.Text, smallFont, new Rectangle(box.X + S(16), ry, box.Width - S(26), S(22)), c);
                    ry += S(24);
                }
            }
        }

        void DrawBorder(Graphics g)
        {
            using (Pen p = new Pen(Palette.Line, 1f))
                g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }

        void DrawSpark(Graphics g, Rectangle r, Ring ring, Color color)
        {
            if (ring.N < 2) return;
            using (Pen p = new Pen(color, Math.Max(1.3f, scale)))
            {
                PointF[] pts = new PointF[ring.N];
                for (int i = 0; i < ring.N; i++)
                {
                    int idx = (ring.I - ring.N + i + ring.V.Length) % ring.V.Length;
                    float t = Math.Max(0f, Math.Min(1f, ring.V[idx] / 100f));
                    pts[i] = new PointF(
                        r.Left + (r.Width - 1) * (i / (float)(ring.N - 1)),
                        r.Bottom - 1 - t * (r.Height - 2));
                }
                g.DrawLines(p, pts);
            }
        }

        void DrawUi(Graphics g, string s, Font font, Rectangle r, Color color)
        {
            if (string.IsNullOrEmpty(s) || font == null) return;
            using (SolidBrush brush = new SolidBrush(color))
                g.DrawString(s, font, brush, r, textFormat);
        }

        void DrawUiCenter(Graphics g, string s, Font font, Rectangle r, Color color)
        {
            if (string.IsNullOrEmpty(s) || font == null) return;
            using (SolidBrush brush = new SolidBrush(color))
                g.DrawString(s, font, brush, r, centerFormat);
        }

        static void FillRound(Graphics g, Brush brush, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 2) { g.FillRectangle(brush, r); return; }
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
        }

        void Follow(Snapshot snap, double dt)
        {
            if (snap.HasCpu) cpuEase.Toward(snap.Cpu, dt);
            if (snap.HasRam) { ramEase.Toward(snap.RamPct, dt); ramUsedEase.Toward(snap.RamUsed, dt); }
            if (snap.HasGpu) gpuEase.Toward(snap.Gpu, dt);
            if (snap.HasTemp) tempEase.Toward(snap.Temp, dt);
            if (snap.HasVram) { vramEase.Toward(snap.VramPct, dt); vramUsedEase.Toward(snap.VramUsed, dt); }
            if (snap.HasDisk) { diskEase.Toward(snap.DiskBusy, dt); diskIoEase.Toward(snap.DiskMBs, dt); }
            if (snap.HasNet) { downEase.Toward(snap.Down, dt); upEase.Toward(snap.Up, dt); }

            Dictionary<string, bool> seen = new Dictionary<string, bool>();
            if (snap.Flows != null)
            {
                for (int i = 0; i < snap.Flows.Count; i++)
                {
                    FlowHit f = snap.Flows[i];
                    string key = f.Pid.ToString(CultureInfo.InvariantCulture);
                    seen[key] = true;
                    Ease ed, eu;
                    if (!flowDownEase.TryGetValue(key, out ed))
                    {
                        ed = new Ease(); eu = new Ease();
                        flowDownEase[key] = ed; flowUpEase[key] = eu;
                    }
                    else if (!flowUpEase.TryGetValue(key, out eu))
                    {
                        eu = new Ease(); flowUpEase[key] = eu;
                    }
                    ed.Toward(f.Down, dt);
                    eu.Toward(f.Up, dt);
                }
            }
            if (seen.Count != flowDownEase.Count)
            {
                List<string> drop = new List<string>();
                foreach (KeyValuePair<string, Ease> kv in flowDownEase)
                    if (!seen.ContainsKey(kv.Key)) drop.Add(kv.Key);
                for (int i = 0; i < drop.Count; i++)
                {
                    flowDownEase.Remove(drop[i]);
                    flowUpEase.Remove(drop[i]);
                }
            }
        }

        void Remember(Snapshot snap)
        {
            if (snap.TakenUtc == DateTime.MinValue || snap.TakenUtc == lastHist) return;
            lastHist = snap.TakenUtc;
            if (snap.HasCpu) cpuRing.Push((float)snap.Cpu);
            if (snap.HasRam) ramRing.Push((float)snap.RamPct);
            if (snap.HasGpu) gpuRing.Push((float)snap.Gpu);
            if (snap.HasDisk) diskRing.Push((float)snap.DiskBusy);
        }

        void WorkerLoop()
        {
            Sampler sampler = new Sampler();
            int tick = 0;
            while (!stop)
            {
                try
                {
                    bool processes = (tick % 2) == 0;
                    tick++;
                    Snapshot snap = sampler.Collect(processes);
                    lock (gate) current = snap;
                }
                catch (Exception ex) { AppLog.Write("collect " + ex.GetType().Name + " " + ex.Message); }
                for (int i = 0; i < 5 && !stop; i++) System.Threading.Thread.Sleep(100);
            }
        }

        static string Pct(double v) { return ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + "%"; }
        static string Gb(double v) { return v.ToString("0.0", Ru); }
        static string Num(double v) { return v.ToString("0.0", Ru); }
        static string MemText(double mb) { return mb >= 1024 ? (mb / 1024.0).ToString("0.0", Ru) + " ГБ" : ((int)Math.Round(mb)).ToString(CultureInfo.InvariantCulture) + " МБ"; }
        static string FlowText(string name, double down, double up)
        {
            if (string.IsNullOrEmpty(name)) name = "Процесс";
            if (down >= 5 && up >= 5) return name + "   ↓ " + Num(down) + "   ↑ " + Num(up) + " Мбит/с";
            if (down >= up) return name + "   ↓ " + Num(down) + " Мбит/с";
            return name + "   ↑ " + Num(up) + " Мбит/с";
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}

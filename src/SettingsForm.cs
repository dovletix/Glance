using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace Glance
{
    public sealed class SettingsForm : Form
    {
        sealed class MonitorChoice
        {
            public string DeviceName;
            public string Label;
        }

        readonly AppSettings draft;
        readonly Updater updater;
        readonly Snapshot snapshot;
        readonly Action<AppSettings> onApply;
        readonly List<Font> ownedFonts = new List<Font>();

        float scale = 1f;
        int contentWidth;

        Panel scrollPanel;
        Panel content;
        ComboBox cmbMode;
        ComboBox cmbMonitor;
        ComboBox cmbEdge;
        CheckBox chkTopMost;
        CheckBox chkClickThrough;
        CheckBox chkPinned;
        CheckBox chkAutostart;
        CheckBox chkPeekHung;
        CheckBox chkPeekCpu;
        CheckBox chkPeekGpu;
        CheckBox chkPeekTemp;
        CheckBox chkPeekVram;
        CheckBox chkPeekNet;
        Label lblNetInfo;
        TextBox txtDownMax;
        TextBox txtUpMax;
        ComboBox cmbNetScale;
        Label lblVersion;
        CheckBox chkAutoUpdate;
        Button btnCheckUpdate;
        Button btnInstall;
        Label lblUpdateStatus;
        Button btnApply;
        Button btnSave;
        Button btnCancel;

        public SettingsForm(AppSettings settings, Updater updater, Snapshot latestSnapshot, Action<AppSettings> onApply)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            if (updater == null) throw new ArgumentNullException("updater");
            if (onApply == null) throw new ArgumentNullException("onApply");
            draft = settings;
            this.updater = updater;
            snapshot = latestSnapshot != null ? latestSnapshot : new Snapshot();
            this.onApply = onApply;

            Text = "Настройки";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Palette.Bg;
            ForeColor = Palette.Text;
            AutoScaleMode = AutoScaleMode.None;

            AppFonts.Load();
            using (Graphics g = CreateGraphics())
            {
                scale = g.DpiX / 96f;
                if (scale < 1f) scale = 1f;
            }

            int formW = S(480);
            int formH = S(680);
            ClientSize = new Size(formW, formH);
            contentWidth = formW - S(32);

            BuildUi();
            LoadDraftToUi();
            RefreshUpdateUi();
            updater.Changed += OnUpdaterChanged;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            updater.Changed -= OnUpdaterChanged;
            for (int i = 0; i < ownedFonts.Count; i++)
            {
                try { ownedFonts[i].Dispose(); } catch { }
            }
            ownedFonts.Clear();
            base.OnFormClosed(e);
        }

        void BuildUi()
        {
            scrollPanel = new Panel();
            scrollPanel.Dock = DockStyle.Fill;
            scrollPanel.AutoScroll = true;
            scrollPanel.BackColor = Palette.Bg;
            scrollPanel.Padding = new Padding(S(16));
            Controls.Add(scrollPanel);

            content = new Panel();
            content.AutoSize = true;
            content.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            content.BackColor = Palette.Bg;
            content.Width = contentWidth;
            content.Location = new Point(0, 0);
            scrollPanel.Controls.Add(content);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = S(52);
            bottom.BackColor = Palette.Surface;
            bottom.Padding = new Padding(S(12), S(10), S(12), S(10));
            Controls.Add(bottom);

            btnCancel = MakeButton("Отмена", false);
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            btnCancel.Click += delegate { Close(); };

            btnSave = MakeButton("Сохранить", true);
            btnSave.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            btnSave.Click += delegate { if (TryCommit()) { Close(); } };

            btnApply = MakeButton("Применить", false);
            btnApply.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            btnApply.Click += delegate { TryCommit(); };

            int gap = S(8);
            int btnH = S(30);
            int btnW = S(100);
            btnCancel.Size = new Size(btnW, btnH);
            btnSave.Size = new Size(btnW, btnH);
            btnApply.Size = new Size(btnW, btnH);
            bottom.Resize += delegate { LayoutBottomBar(bottom, gap); };
            bottom.Controls.Add(btnApply);
            bottom.Controls.Add(btnSave);
            bottom.Controls.Add(btnCancel);
            LayoutBottomBar(bottom, gap);

            int y = 0;
            y = AddSectionTitle(content, y, "Вид и расположение");
            cmbMode = AddLabeledCombo(content, y, "Режим", BuildModeItems()); y += RowHeight();
            cmbMonitor = AddLabeledCombo(content, y, "Монитор", BuildMonitorItems()); y += RowHeight();
            cmbEdge = AddLabeledCombo(content, y, "Край / угол", BuildEdgeItems()); y += RowHeight();
            chkTopMost = AddCheck(content, y, "Поверх всех окон"); y += CheckHeight();
            chkClickThrough = AddCheck(content, y, "Клики сквозь в покое"); y += CheckHeight();
            chkPinned = AddCheck(content, y, "Закрепить раскрытой"); y += CheckHeight();
            chkAutostart = AddCheck(content, y, "Запускать с Windows"); y += CheckHeight();
            y = AddHint(content, y, "Ctrl+Alt+M — раскрыть/свернуть · Ctrl+Alt+G — клики сквозь · в раскрытом виде можно перетащить мышкой к краю");
            y += S(8);

            y = AddSectionTitle(content, y, "Авто-шторка (когда выезжать сама)");
            chkPeekHung = AddCheck(content, y, "Не отвечают"); y += CheckHeight();
            chkPeekCpu = AddCheck(content, y, "Процессор ≥ 85%"); y += CheckHeight();
            chkPeekGpu = AddCheck(content, y, "Графика ≥ 85%"); y += CheckHeight();
            chkPeekTemp = AddCheck(content, y, "Температура GPU ≥ 85 °C"); y += CheckHeight();
            chkPeekVram = AddCheck(content, y, "Память видеокарты ≥ 85%"); y += CheckHeight();
            chkPeekNet = AddCheck(content, y, "Сеть ≥ 5 Мбит/с"); y += CheckHeight();
            y += S(8);

            y = AddSectionTitle(content, y, "Сеть (полоски загрузки и отдачи)");
            lblNetInfo = AddInfoLabel(content, y);
            y += S(40);
            txtDownMax = AddLabeledText(content, y, "↓ Макс (Мбит/с)"); y += RowHeight();
            txtUpMax = AddLabeledText(content, y, "↑ Макс (Мбит/с)"); y += RowHeight();
            cmbNetScale = AddLabeledCombo(content, y, "Шкала полос", BuildScaleItems()); y += RowHeight();
            y += S(8);

            y = AddSectionTitle(content, y, "Обновления");
            lblVersion = AddInfoLabel(content, y);
            lblVersion.Height = S(22);
            y += S(26);
            chkAutoUpdate = AddCheck(content, y, "Автообновление (каждые 12 ч)"); y += CheckHeight();

            FlowLayoutPanel updateRow = new FlowLayoutPanel();
            updateRow.Location = new Point(0, y);
            updateRow.Width = contentWidth;
            updateRow.Height = S(34);
            updateRow.WrapContents = false;
            updateRow.BackColor = Palette.Bg;
            btnCheckUpdate = MakeButton("Проверить обновления", false);
            btnCheckUpdate.AutoSize = true;
            btnCheckUpdate.Margin = new Padding(0, 0, S(8), 0);
            btnCheckUpdate.Click += delegate { updater.CheckInBackground(); RefreshUpdateUi(); };
            btnInstall = MakeButton("Установить", true);
            btnInstall.AutoSize = true;
            btnInstall.Margin = new Padding(0);
            btnInstall.Click += OnInstallClick;
            updateRow.Controls.Add(btnCheckUpdate);
            updateRow.Controls.Add(btnInstall);
            content.Controls.Add(updateRow);
            y += S(38);

            lblUpdateStatus = AddInfoLabel(content, y);
            lblUpdateStatus.AutoSize = false;
            lblUpdateStatus.Height = S(48);
            y += S(52);

            content.Height = y;
        }

        void LayoutBottomBar(Panel bottom, int gap)
        {
            int x = bottom.ClientSize.Width - bottom.Padding.Right;
            x -= btnCancel.Width;
            btnCancel.Location = new Point(x, S(10));
            x -= gap + btnSave.Width;
            btnSave.Location = new Point(x, S(10));
            x -= gap + btnApply.Width;
            btnApply.Location = new Point(x, S(10));
        }

        int RowHeight() { return S(54); }
        int CheckHeight() { return S(26); }

        int S(int v) { return (int)Math.Round(v * scale); }

        Font UiFont(float px, FontStyle style)
        {
            Font f = AppFonts.Make(px * scale, style);
            ownedFonts.Add(f);
            return f;
        }

        void StyleControl(Control c)
        {
            c.BackColor = Palette.ControlBg;
            c.ForeColor = Palette.Text;
            if (c is ComboBox)
            {
                ((ComboBox)c).FlatStyle = FlatStyle.Flat;
            }
            if (c is TextBox)
            {
                ((TextBox)c).BorderStyle = BorderStyle.FixedSingle;
            }
        }

        Button MakeButton(string text, bool accent)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Palette.Line;
            b.BackColor = accent ? Palette.Ok : Palette.ControlBg;
            b.ForeColor = accent ? Color.FromArgb(14, 16, 22) : Palette.Text;
            b.Font = UiFont(13f, accent ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.AutoSize = true;
            b.Padding = new Padding(S(10), S(4), S(10), S(4));
            b.MinimumSize = new Size(S(88), S(28));
            return b;
        }

        Label MakeLabel(string text, bool muted)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = muted ? Palette.Muted : Palette.Text;
            l.BackColor = Palette.Bg;
            l.Font = UiFont(muted ? 11.5f : 12.5f, FontStyle.Regular);
            l.AutoSize = true;
            return l;
        }

        int AddSectionTitle(Control parent, int y, string text)
        {
            Label l = MakeLabel(text, false);
            l.Font = UiFont(13.5f, FontStyle.Bold);
            l.Location = new Point(0, y);
            l.MaximumSize = new Size(contentWidth, 0);
            parent.Controls.Add(l);
            return y + S(26);
        }

        int AddHint(Control parent, int y, string text)
        {
            Label l = MakeLabel(text, true);
            l.MaximumSize = new Size(contentWidth, 0);
            l.Location = new Point(0, y);
            parent.Controls.Add(l);
            return y + l.Height + S(4);
        }

        Label AddInfoLabel(Control parent, int y)
        {
            Label l = MakeLabel("", true);
            l.MaximumSize = new Size(contentWidth, 0);
            l.Location = new Point(0, y);
            parent.Controls.Add(l);
            return l;
        }

        CheckBox AddCheck(Control parent, int y, string text)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.ForeColor = Palette.Text;
            c.BackColor = Palette.Bg;
            c.Font = UiFont(12.5f, FontStyle.Regular);
            c.AutoSize = true;
            c.Location = new Point(0, y);
            parent.Controls.Add(c);
            return c;
        }

        ComboBox AddLabeledCombo(Control parent, int y, string label, object[] items)
        {
            Label l = MakeLabel(label, true);
            l.Location = new Point(0, y);
            parent.Controls.Add(l);
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Font = UiFont(12.5f, FontStyle.Regular);
            StyleControl(c);
            c.Location = new Point(0, y + S(18));
            c.Width = contentWidth;
            c.Height = S(24);
            if (items != null)
            {
                for (int i = 0; i < items.Length; i++) c.Items.Add(items[i]);
            }
            parent.Controls.Add(c);
            return c;
        }

        TextBox AddLabeledText(Control parent, int y, string label)
        {
            Label l = MakeLabel(label, true);
            l.Location = new Point(0, y);
            parent.Controls.Add(l);
            TextBox t = new TextBox();
            t.Font = UiFont(12.5f, FontStyle.Regular);
            StyleControl(t);
            t.Location = new Point(0, y + S(18));
            t.Width = contentWidth;
            t.Height = S(24);
            parent.Controls.Add(t);
            return t;
        }

        object[] BuildModeItems()
        {
            return new object[]
            {
                new ComboItem(AppLabels.ModeName(GlanceMode.Peek), GlanceMode.Peek),
                new ComboItem(AppLabels.ModeName(GlanceMode.Drawer), GlanceMode.Drawer),
                new ComboItem(AppLabels.ModeName(GlanceMode.Rail), GlanceMode.Rail),
                new ComboItem(AppLabels.ModeName(GlanceMode.Pill), GlanceMode.Pill),
                new ComboItem(AppLabels.ModeName(GlanceMode.Corner), GlanceMode.Corner),
                new ComboItem(AppLabels.ModeName(GlanceMode.Classic), GlanceMode.Classic)
            };
        }

        object[] BuildEdgeItems()
        {
            return new object[]
            {
                new ComboItem(AppLabels.EdgeName(DockEdge.Left), DockEdge.Left),
                new ComboItem(AppLabels.EdgeName(DockEdge.Right), DockEdge.Right),
                new ComboItem(AppLabels.EdgeName(DockEdge.Top), DockEdge.Top),
                new ComboItem(AppLabels.EdgeName(DockEdge.TopLeft), DockEdge.TopLeft),
                new ComboItem(AppLabels.EdgeName(DockEdge.TopRight), DockEdge.TopRight),
                new ComboItem(AppLabels.EdgeName(DockEdge.BottomLeft), DockEdge.BottomLeft),
                new ComboItem(AppLabels.EdgeName(DockEdge.BottomRight), DockEdge.BottomRight)
            };
        }

        object[] BuildScaleItems()
        {
            return new object[]
            {
                new ComboItem("Плавная (√)", true),
                new ComboItem("Линейная", false)
            };
        }

        object[] BuildMonitorItems()
        {
            List<object> list = new List<object>();
            list.Add(new MonitorChoice { DeviceName = "", Label = "Авто (крайний левый)" });
            Screen[] screens = Screen.AllScreens;
            Screen left = LeftmostScreen(screens);
            Screen right = RightmostScreen(screens);
            for (int i = 0; i < screens.Length; i++)
            {
                Screen sc = screens[i];
                MonitorChoice mc = new MonitorChoice();
                mc.DeviceName = sc.DeviceName;
                mc.Label = FormatScreenLabel(sc, left, right);
                list.Add(mc);
            }
            return list.ToArray();
        }

        static Screen LeftmostScreen(Screen[] screens)
        {
            if (screens == null || screens.Length == 0) return Screen.PrimaryScreen;
            Screen best = screens[0];
            for (int i = 1; i < screens.Length; i++)
            {
                if (screens[i].Bounds.Left < best.Bounds.Left) best = screens[i];
            }
            return best;
        }

        static Screen RightmostScreen(Screen[] screens)
        {
            if (screens == null || screens.Length == 0) return Screen.PrimaryScreen;
            Screen best = screens[0];
            for (int i = 1; i < screens.Length; i++)
            {
                if (screens[i].Bounds.Right > best.Bounds.Right) best = screens[i];
            }
            return best;
        }

        static string FormatScreenLabel(Screen sc, Screen left, Screen right)
        {
            List<string> parts = new List<string>();
            if (sc == left) parts.Add("Левый");
            if (sc.Primary) parts.Add("Основной");
            if (sc == right) parts.Add("Правый");
            string role = parts.Count > 0 ? string.Join(" / ", parts.ToArray()) : "Монитор";
            Rectangle b = sc.Bounds;
            return role + " · " + b.Width.ToString() + "×" + b.Height.ToString();
        }

        void LoadDraftToUi()
        {
            SelectComboByTag(cmbMode, draft.Mode);
            SelectMonitor(draft.MonitorDevice);
            SelectComboByTag(cmbEdge, draft.Edge);
            chkTopMost.Checked = draft.TopMost;
            chkClickThrough.Checked = draft.ClickThroughCalm;
            chkPinned.Checked = draft.Pinned;
            chkAutostart.Checked = Autostart.IsAutostart();
            chkPeekHung.Checked = draft.PeekHung;
            chkPeekCpu.Checked = draft.PeekCpu;
            chkPeekGpu.Checked = draft.PeekGpu;
            chkPeekTemp.Checked = draft.PeekTemp;
            chkPeekVram.Checked = draft.PeekVram;
            chkPeekNet.Checked = draft.PeekNet;
            txtDownMax.Text = draft.NetDownMaxMbps.HasValue ? FormatMbps(draft.NetDownMaxMbps.Value) : "";
            txtUpMax.Text = draft.NetUpMaxMbps.HasValue ? FormatMbps(draft.NetUpMaxMbps.Value) : "";
            SelectComboByTag(cmbNetScale, draft.NetSqrtScale);
            lblVersion.Text = "Текущая версия: " + AppMeta.VersionString;
            chkAutoUpdate.Checked = draft.AutoUpdate;

            string netName = snapshot.NetName ?? "";
            if (netName.Length == 0) netName = "н/д";
            string autoLim = ScreenHelper.FormatSpeedLimit(snapshot.NetLinkMbps);
            lblNetInfo.Text = "Адаптер: " + netName + " · авто: " + autoLim;
        }

        static string FormatMbps(double v)
        {
            if (v <= 0) return "";
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        void SelectMonitor(string deviceName)
        {
            string want = deviceName ?? "";
            for (int i = 0; i < cmbMonitor.Items.Count; i++)
            {
                MonitorChoice mc = cmbMonitor.Items[i] as MonitorChoice;
                if (mc != null && string.Equals(mc.DeviceName ?? "", want, StringComparison.OrdinalIgnoreCase))
                {
                    cmbMonitor.SelectedIndex = i;
                    return;
                }
            }
            cmbMonitor.SelectedIndex = 0;
        }

        static void SelectComboByTag(ComboBox cmb, object tagValue)
        {
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                ComboItem item = cmb.Items[i] as ComboItem;
                if (item != null && object.Equals(item.Tag, tagValue))
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        static object GetComboTag(ComboBox cmb)
        {
            ComboItem item = cmb.SelectedItem as ComboItem;
            if (item != null) return item.Tag;
            return null;
        }

        bool TryParseMbps(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }
            string s = text.Trim().Replace(',', '.');
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                MessageBox.Show(this, "Введите положительное число в Мбит/с или оставьте поле пустым для авто.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (value <= 0 || value > 100000)
            {
                MessageBox.Show(this, "Значение должно быть больше 0 и не больше 100000 Мбит/с.", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        bool TryCommit()
        {
            draft.Mode = (GlanceMode)GetComboTag(cmbMode);
            MonitorChoice mon = cmbMonitor.SelectedItem as MonitorChoice;
            draft.MonitorDevice = mon != null ? (mon.DeviceName ?? "") : "";
            draft.Edge = (DockEdge)GetComboTag(cmbEdge);
            draft.TopMost = chkTopMost.Checked;
            draft.ClickThroughCalm = chkClickThrough.Checked;
            draft.Pinned = chkPinned.Checked;
            draft.PeekHung = chkPeekHung.Checked;
            draft.PeekCpu = chkPeekCpu.Checked;
            draft.PeekGpu = chkPeekGpu.Checked;
            draft.PeekTemp = chkPeekTemp.Checked;
            draft.PeekVram = chkPeekVram.Checked;
            draft.PeekNet = chkPeekNet.Checked;
            draft.AutoUpdate = chkAutoUpdate.Checked;

            double down;
            if (!TryParseMbps(txtDownMax.Text, out down)) return false;
            double up;
            if (!TryParseMbps(txtUpMax.Text, out up)) return false;
            draft.NetDownMaxMbps = string.IsNullOrWhiteSpace(txtDownMax.Text) ? (double?)null : down;
            draft.NetUpMaxMbps = string.IsNullOrWhiteSpace(txtUpMax.Text) ? (double?)null : up;
            object scaleTag = GetComboTag(cmbNetScale);
            draft.NetSqrtScale = (scaleTag is bool) ? (bool)scaleTag : true;

            try
            {
                Autostart.SetAutostart(chkAutostart.Checked);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            draft.Save();
            onApply(draft.Clone());
            return true;
        }

        void OnUpdaterChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate { RefreshUpdateUi(); });
            }
            catch { }
        }

        void RefreshUpdateUi()
        {
            UpdateStatus st = updater.GetStatus();
            string state = st.State ?? "";
            btnInstall.Enabled = state == "available";
            if (state == "checking")
                lblUpdateStatus.Text = "Проверяю…";
            else if (state == "downloading")
                lblUpdateStatus.Text = "Скачиваю…";
            else if (state == "installing")
                lblUpdateStatus.Text = "Устанавливаю…";
            else if (state == "available")
                lblUpdateStatus.Text = "Доступна версия " + (st.Latest ?? "");
            else if (state == "uptodate")
                lblUpdateStatus.Text = "У вас последняя версия.";
            else if (state == "error")
                lblUpdateStatus.Text = string.IsNullOrEmpty(st.Error) ? "Ошибка проверки обновлений." : st.Error;
            else
                lblUpdateStatus.Text = "";
        }

        void OnInstallClick(object sender, EventArgs e)
        {
            btnInstall.Enabled = false;
            lblUpdateStatus.Text = "Скачиваю…";
            updater.InstallInBackground(delegate(string msg)
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (!string.IsNullOrEmpty(msg))
                            lblUpdateStatus.Text = msg;
                        RefreshUpdateUi();
                    });
                }
                catch { }
            });
        }

        sealed class ComboItem
        {
            public readonly string Text;
            public readonly object Tag;

            public ComboItem(string text, object tag)
            {
                Text = text;
                Tag = tag;
            }

            public override string ToString()
            {
                return Text;
            }
        }
    }
}
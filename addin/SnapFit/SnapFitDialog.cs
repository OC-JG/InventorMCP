using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SnapFit
{
    /// <summary>
    /// Laid out like Inventor's own Snap Fit dialog: type buttons down the left,
    /// Shape / Beam / Hook tabs, pick buttons, a preview tick, OK and Cancel.
    /// It knows nothing of Inventor: the add-in fills in Want and ShowPreview.
    /// </summary>
    public sealed class SnapFitDialog : Form
    {
        public SnapSpec Spec { get; private set; }
        public bool Accepted { get; private set; }

        /// <summary>What the next click in the model should pick: 'f' face, 'e' edge, '-' nothing. The flag is "annular".</summary>
        public Action<char, bool> Want = (what, ring) => { };
        /// <summary>Build this in the model, replacing the last preview; null just removes it. Returns what went wrong, or null.</summary>
        public Func<SnapSpec, string> ShowPreview = spec => null;

        static readonly string[] TypeNames = { "Cantilever hook", "U-shaped", "L-shaped", "Loop (mating catch)", "Annular bead", "Torsion rocker" };

        readonly List<MaterialRow> materials;
        readonly float s;   // screen scale: sizes below are written for 96 dpi
        readonly ToolTip tips = new ToolTip();
        readonly RadioButton[] types = new RadioButton[6];
        readonly Button faceButton, edgeButton;
        readonly Label faceLabel = Caption(""), edgeLabel = Caption("");
        readonly ComboBox material = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox flip = Tick("Flip hook direction");
        readonly CheckBox taper = Tick("Taper thickness to half at the hook");
        readonly CheckBox remote = Tick("Bead is far from the end (forces x3)");
        readonly CheckBox inner = Tick("Elastic part is the hollow shaft, not the hub");
        readonly CheckBox twoBars = Tick("Torsion bar on both sides of the lever");
        readonly CheckBox repeated = Tick("Taken apart often (use 60 % of the strain)");
        readonly CheckBox preview = new CheckBox { Checked = true, Margin = new Padding(3, 3, 6, 3) };
        readonly Label note = new Txt { AutoSize = true };
        readonly Label results = new Txt { AutoSize = true };
        readonly Label status = new Txt { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly Button ok = new Button { Text = "OK" };
        readonly Timer later = new Timer { Interval = 350 };
        readonly Label lWidth, lFromEdge, lAlongEdge, lRoot, lClear, cHook;
        readonly Field clearance;
        readonly CheckBox beadInBore = Tick("Bead is in the bore, not on the shaft");
        readonly CheckBox bothFlex = Tick("Mating part gives about as much (each takes half)");
        readonly Field t, l1, l2, gap, hook, width, lead, ret, fromEdge, alongEdge, root, modulus, strain, mu, nu;
        readonly List<Field> fields = new List<Field>();
        readonly Diagram beamPicture, hookPicture;
        readonly Label cT, cL1, cL2, cGap;
        TableLayoutPanel table;   // the section Row() is filling
        FlowLayoutPanel column, ticks;
        Label lastBand, hookBand;
        readonly Label typeName = new Txt { AutoSize = true, Margin = new Padding(0, 1, 0, 1) };
        char target = '-';
        bool haveFace, haveEdge, havePoint, hadExt, shownCurrent, loading = true;
        SnapSpec drawn;   // the snap fit as the diagrams last drew it: unflipped, at the edge
        Button pointButton;
        Field ext;
        readonly Label pointLabel = Caption("Point (optional)");
        readonly CheckBox hookIn = Tick("Hook faces in, towards the main leg");
        string buildError;
        bool arrange;   // a new joint type: put each value box on the side of the diagram its dimension is on

        public SnapFitDialog(SnapSpec start, List<MaterialRow> materialRows, bool dark = false)
        {
            Look.Use(dark);
            Spec = start.Clone();
            materials = materialRows;
            s = DeviceDpi / 96f;
            Text = "Snap Fit XL";
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(1);   // a one-pixel edge, drawn by the form's own colour showing round the column
            using (var autodesk = new Font("Artifakt Element", 8.4f))
                Font = autodesk.Name == "Artifakt Element" ? new Font("Artifakt Element", 8.4f)   // Inventor's own face, where it is installed,
                                                           : new Font(Font.FontFamily, 8.4f);        // and its size, measured off the Hole panel
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = Look.Edge;
            ForeColor = Look.Text;
            int wide = Px(340);
            note.MaximumSize = results.MaximumSize = status.MaximumSize = new Size(wide - Px(16), 0);
            note.ForeColor = Look.Dim;
            status.MinimumSize = new Size(wide - Px(16), 0);
            status.Margin = new Padding(Px(8), 6, 3, 6);

            column = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0), BackColor = Look.Back };
            Controls.Add(column);

            var strip_ = new Panel { Size = new Size(wide, Px(26)), BackColor = Look.Strip, Margin = new Padding(0) };
            var tab = new Txt { Text = "Properties", AutoSize = false, Size = new Size(Px(96), Px(26)), TextAlign = ContentAlignment.MiddleLeft, BackColor = Look.Back, Padding = new Padding(Px(8), 0, 0, 0) };
            var cross = new Txt { Text = "\u2715", AutoSize = false, Size = new Size(Px(26), Px(26)), TextAlign = ContentAlignment.MiddleCenter, ForeColor = Look.Dim, Dock = DockStyle.Right };
            cross.Click += (sender, e) => Close();
            cross.MouseEnter += (sender, e) => cross.ForeColor = Look.Text;
            cross.MouseLeave += (sender, e) => cross.ForeColor = Look.Dim;
            strip_.Controls.Add(tab); strip_.Controls.Add(cross);
            // With no title bar of Windows' own, the strip is what the panel is dragged by.
            MouseEventHandler drag = (sender, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } };
            strip_.MouseDown += drag; tab.MouseDown += drag;
            column.Controls.Add(strip_);
            column.SizeChanged += (sender, e) => { if (strip_.Width != column.Width) strip_.Width = column.Width; };

            // The command's name, underlined, with the preview eye at the far end: the top of every 2027 panel.
            var name = new Txt { Text = "Snap Fit XL", AutoSize = true, ForeColor = Look.Accent, Anchor = AnchorStyles.Left, Margin = new Padding(Px(8), 6, 3, 6) };
            name.Font = new Font(Font, FontStyle.Underline);
            preview.Appearance = Appearance.Button;
            preview.AutoSize = false;
            preview.Text = "";
            preview.Size = new Size(Px(28), Px(22));
            preview.FlatStyle = FlatStyle.Flat;
            preview.FlatAppearance.BorderSize = 0;
            preview.FlatAppearance.CheckedBackColor = preview.FlatAppearance.MouseOverBackColor = preview.FlatAppearance.MouseDownBackColor = Look.Back;
            preview.Anchor = AnchorStyles.Right;
            preview.AccessibleName = "Preview";
            preview.Paint += (sender, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Color ink = preview.Checked ? Look.Text : Look.Dim;
                using (var pen = new Pen(ink, 1.5f * s))
                using (var fill = new SolidBrush(ink))
                using (var eye = new GraphicsPath())
                {
                    eye.AddBezier(4 * s, 11 * s, 9 * s, 4 * s, 19 * s, 4 * s, 24 * s, 11 * s);
                    eye.AddBezier(24 * s, 11 * s, 19 * s, 18 * s, 9 * s, 18 * s, 4 * s, 11 * s);
                    e.Graphics.DrawPath(pen, eye);
                    e.Graphics.FillEllipse(fill, 11 * s, 8 * s, 6 * s, 6 * s);
                    if (!preview.Checked) e.Graphics.DrawLine(pen, 6 * s, 18 * s, 22 * s, 4 * s);
                }
            };
            tips.SetToolTip(preview, "Preview");
            var top = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, MinimumSize = new Size(wide, 0), Margin = new Padding(0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.Controls.Add(name); top.Controls.Add(preview);
            column.Controls.Add(top);

            Section("Input Geometry", wide);
            faceButton = PickButton('f');
            edgeButton = PickButton('e');
            table.Controls.Add(faceLabel); table.Controls.Add(faceButton);
            table.Controls.Add(edgeLabel); table.Controls.Add(edgeButton);
            pointButton = PickButton('p');
            table.Controls.Add(pointLabel); table.Controls.Add(pointButton);
            tips.SetToolTip(pointButton, "A sketch point, work point or corner on the face to stand it on, instead of the middle of the edge. The edge then only says which way it is turned.");
            lFromEdge = Row("", fromEdge = Num(-500, 500, Spec.FromEdge));
            lAlongEdge = Row("Along the edge from its middle", alongEdge = Num(-500, 500, Spec.AlongEdge));

            Section("Type", wide);
            // Not allowed to wrap: asked how tall it would be in a narrow column, it reserved a second row it never used.
            var strip = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            for (int i = 0; i < types.Length; i++)
            {
                var button = types[i] = new RadioButton
                {
                    Appearance = Appearance.Button, Size = new Size(Px(32), Px(32)), Margin = new Padding(0, 0, Px(4), 0),
                    Image = TypeIcon((SnapType)i, Px(24)), AccessibleName = TypeNames[i], FlatStyle = FlatStyle.Flat,
                };
                button.FlatAppearance.BorderColor = Look.Back;
                button.FlatAppearance.CheckedBackColor = Look.Chosen;
                tips.SetToolTip(button, TypeNames[i]);
                button.CheckedChanged += (sender, e) =>
                {
                    button.FlatAppearance.BorderColor = button.Checked ? Look.Accent : Look.Back;
                    if (button.Checked) Recalculate(true);
                };
                strip.Controls.Add(button);
            }
            Wide(strip);
            typeName.ForeColor = Look.Dim;
            Wide(typeName);
            // In a flow of their own: the ones another joint type hides then leave no gap.
            ticks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
            foreach (var box in new[] { flip, taper, remote, inner, twoBars }) ticks.Controls.Add(box);
            Wide(ticks);
            flip.Checked = Spec.Flip; taper.Checked = Spec.Taper; remote.Checked = Spec.Remote;
            inner.Checked = Spec.Inner; twoBars.Checked = Spec.TwoBars; hookIn.Checked = Spec.HookIn;
            hookIn.CheckedChanged += (sender, e) => { arrange = true; Recalculate(false); };

            // Beam and Hook: the profile as it will be built, each value box led to what it sizes.
            Section("Beam", wide);
            Wide(beamPicture = new Diagram(this, wide - Px(22), Px(210)));
            cT = beamPicture.Slot(t = Num(0.1, 100, Spec.T), 0);
            cL1 = beamPicture.Slot(l1 = Num(0.1, 2000, Spec.L1), 1);
            cL2 = beamPicture.Slot(l2 = Num(0.1, 500, Spec.L2), 2);
            cGap = beamPicture.Slot(gap = Num(0, 100, Spec.Gap), 3);
            lWidth = Row("", width = Num(0.1, 500, Spec.Width));
            lRoot = Row("Root fillet radius (0 for none)", root = Num(0, 50, Spec.Root));
            lClear = Row("Clearance, on diameter", clearance = Num(0, 50, Spec.Clearance));
            tips.SetToolTip(clearance, "How much bigger the bore is than the shaft. It comes off the interference: a 0.3 mm bead is 0.6 mm on diameter, less this.");

            Section("Hook", wide);
            hookBand = lastBand;
            Wide(hookPicture = new Diagram(this, wide - Px(22), Px(160)));
            cHook = hookPicture.Slot(hook = Num(0.05, 50, Spec.Hook), 0);
            hookPicture.Slot(lead = Num(5, 85, Spec.LeadDeg, "deg"), 1).Text = "Lead-in angle";
            hookPicture.Slot(ret = Num(5, 90, Spec.ReturnDeg, "deg"), 3).Text = "Return angle";
            hookPicture.Slot(ext = Num(0, 200, Spec.Ext), 2).Text = "Extension";

            Section("Calculation", wide, false);
            material.Width = Px(150);
            material.Anchor = AnchorStyles.Right;
            material.FlatStyle = FlatStyle.Flat;
            material.BackColor = Look.Input;
            material.ForeColor = Look.Text;
            foreach (var m in materials) material.Items.Add(m);
            Row("Material", material);
            Wide(note);
            Row("Modulus E", modulus = Num(1, 500000, Spec.E, "MPa"));
            Row("Allowable strain, single assembly", strain = Num(0.05, 50, Spec.StrainAllow * 100, "%"));
            Wide(repeated);
            repeated.Checked = Spec.Repeated;
            Row("Friction coefficient", mu = Num(0, 2, Spec.Mu, ""));
            Row("Poisson's ratio", nu = Num(0, 0.49, Spec.Nu, ""));
            Wide(results);

            column.Controls.Add(status);

            // A filled OK and an outlined Cancel, bottom left, as on Inventor's panels.
            var cancel = new Button { Text = "Cancel", FlatStyle = FlatStyle.Flat, BackColor = Look.Back, ForeColor = Look.Text };
            cancel.FlatAppearance.BorderColor = Look.Dim;
            ok.FlatStyle = FlatStyle.Flat;
            ok.BackColor = Look.OkFill;
            ok.ForeColor = Color.White;
            ok.FlatAppearance.BorderSize = 0;
            ok.Size = cancel.Size = new Size(Px(84), Px(26));
            ok.Margin = cancel.Margin = new Padding(Px(8), 4, 0, Px(8));
            var bottom = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            bottom.Controls.Add(ok); bottom.Controls.Add(cancel);
            column.Controls.Add(bottom);
            AcceptButton = ok;
            CancelButton = cancel;

            ok.Click += (sender, e) => Accept();
            cancel.Click += (sender, e) => Close();
            later.Tick += (sender, e) => Redraw();
            preview.CheckedChanged += (sender, e) => { preview.Invalidate(); Stale(); };
            beadInBore.Checked = Spec.BeadInBore; bothFlex.Checked = Spec.BothFlex;
            foreach (var box in new[] { flip, taper, remote, inner, twoBars, repeated, beadInBore, bothFlex })
                box.CheckedChanged += (sender, e) => Recalculate(false);
            material.SelectedIndexChanged += (sender, e) => UseMaterial(!loading);
            Shown += (sender, e) => Aim('f');
            FormClosed += (sender, e) => later.Stop();

            // The first time, take the part's own material. After that keep whatever
            // numbers were last used, typed-over ones included.
            int remembered = materials.FindIndex(m => m.Name == Spec.MaterialName);
            if (remembered >= 0) material.SelectedIndex = remembered;
            else if (materials.Count > 0 && materials[0].Name.StartsWith("Part: ")) { material.SelectedIndex = 0; UseMaterial(true); }
            types[(int)Spec.Type].Checked = true;
            Smooth(this);
            loading = false;
            Recalculate(true);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        /// <summary>Labels and buttons draw their text with GDI+, which spaces Inventor's typeface as designed; plain GDI spreads its letters apart.</summary>
        static void Smooth(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is ButtonBase) ((ButtonBase)c).UseCompatibleTextRendering = true;
                Smooth(c);
            }
        }

        /// <summary>The add-in calls this when the user has clicked a face or an edge in the model.</summary>
        public void Picked(char what)
        {
            if (what == 'f') { haveFace = true; haveEdge = havePoint = false; Aim('e'); }
            else if (what == 'p') { havePoint = true; haveEdge = true; Aim('-'); }   // the add-in chose the nearest edge if none was picked
            else { haveEdge = true; Aim('-'); }
            Placing();
            Recalculate(false);
        }

        /// <summary>The two offsets are from the edge's middle, or from the point once one is picked.</summary>
        void Placing()
        {
            lFromEdge.Text = Ring ? "Bead start, from the end" : havePoint ? "Across, from the point" : "In from the edge";
            lAlongEdge.Text = havePoint ? "Along, from the point" : "Along the edge from its middle";
            pointButton.Invalidate();
        }

        int Px(int at96) { return (int)Math.Round(at96 * s); }
        bool Ring { get { return Spec.Type == SnapType.Annular; } }
        static CheckBox Tick(string text) { return new DarkTick { Text = text, AutoSize = true, Margin = new Padding(0, 1, 0, 1) }; }
        static Label Caption(string text) { return new Txt { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 3) }; }

        /// <summary>A band with the section's name that folds its rows away when clicked.</summary>
        void Section(string title, int wide, bool open = true)
        {
            var rows = table = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(Px(8), 3, Px(8), 5), Margin = new Padding(0), MinimumSize = new Size(wide, 0) };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var band = new Txt { Text = "\u25BC  " + title, AutoSize = false, Size = new Size(wide, Px(24)), TextAlign = ContentAlignment.MiddleLeft, BackColor = Look.Band, Padding = new Padding(Px(6), 0, 0, 0), Margin = new Padding(0) };
            band.Click += (sender, e) =>
            {
                rows.Visible = !rows.Visible;
                band.Text = (rows.Visible ? "\u25BC  " : "\u25B6  ") + title;
            };
            column.Controls.Add(band);
            column.Controls.Add(rows);
            lastBand = band;
            if (!open) { rows.Visible = false; band.Text = "\u25B6  " + title; }
            // Bands run the full width of the panel, whatever the widest row turns out to be.
            column.SizeChanged += (sender, e) => { if (band.Width != column.Width) band.Width = column.Width; };
        }

        Label Row(string caption, Control control)
        {
            Label label = Caption(caption);
            table.Controls.Add(label);
            table.Controls.Add(control);
            return label;
        }

        void Wide(Control control)
        {
            table.Controls.Add(control);
            table.SetColumnSpan(control, 2);
        }

        Field Num(double min, double max, double value, string unit = "mm")
        {
            var box = new Field(min, max, value, unit) { Width = Px(150), Anchor = AnchorStyles.Right, Margin = new Padding(3) };
            box.Changed += () => Recalculate(false);
            fields.Add(box);
            return box;
        }

        static void Set(Field box, double value) { box.Value = value; }

        // ---- picking and preview -------------------------------------------

        /// <summary>A selection box as on Inventor's panels: red arrow and "Select Face" until picked, underlined while it is the one being picked.</summary>
        Button PickButton(char what)
        {
            var button = new Button { Size = new Size(Px(150), Px(24)), Margin = new Padding(3), FlatStyle = FlatStyle.Flat, BackColor = Look.Input, Anchor = AnchorStyles.Right };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = button.FlatAppearance.MouseDownBackColor = Look.Input;
            button.Paint += (sender, e) =>
            {
                bool have = what == 'f' ? haveFace : what == 'p' ? havePoint : haveEdge;
                string thing = what == 'f' ? faceLabel.Text : what == 'p' ? "Point" : edgeLabel.Text;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float u = button.Height / 24f;
                var arrow = new[] { P(8, 4, u), P(8, 18, u), P(11.5f, 15, u), P(14, 20, u), P(16, 19, u), P(13.5f, 14, u), P(18, 13.5f, u) };
                using (var pen = new Pen(have ? Look.Text : Look.Bad, 1.4f * u)) e.Graphics.DrawPolygon(pen, arrow);
                e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                using (var ink = new SolidBrush(Look.Text))
                using (var middle = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center })
                    e.Graphics.DrawString(have ? "1 " + thing : "Select " + thing, Font, ink, new RectangleF(24 * u, 0, button.Width - 24 * u, button.Height), middle);
                if (target == what) using (var bar = new SolidBrush(Look.Accent)) e.Graphics.FillRectangle(bar, 0, button.Height - 2 * u, button.Width, 2 * u);
            };
            button.Click += (sender, e) =>
            {
                if (what == 'f') haveFace = haveEdge = havePoint = false;
                else if (what == 'p') havePoint = false;   // the edge stays: it still says which way it is turned
                else haveEdge = false;
                Placing();
                Aim(what);
                Recalculate(false);
            };
            return button;
        }

        static PointF P(float x, float y, float u) { return new PointF(x * u, y * u); }

        void Aim(char what)
        {
            target = what;
            shownCurrent = false;
            Want(what, Ring);
            faceButton.Invalidate(); edgeButton.Invalidate(); pointButton.Invalidate();
        }

        void Stale()
        {
            shownCurrent = false;
            later.Stop();
            later.Start();
        }

        /// <summary>Typing settles for a moment before the model is rebuilt.</summary>
        void Redraw()
        {
            later.Stop();
            buildError = null;
            if (!haveFace || !haveEdge || !preview.Checked || !ok.Enabled) ShowPreview(null);
            else
            {
                buildError = ShowPreview(Spec);
                shownCurrent = buildError == null;
            }
            Summarise();
        }

        void Accept()
        {
            later.Stop();
            if (!shownCurrent)
            {
                buildError = ShowPreview(Spec);
                if (buildError != null) { Summarise(); return; }
            }
            Accepted = true;
            Close();
        }

        // ---- pictures ------------------------------------------------------

        static Bitmap TypeIcon(SnapType type, int size)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
                Sketch(g, new SnapSpec { Type = type }.Profile(), new RectangleF(2, 2, size - 4, size - 4), false);
            return bitmap;
        }

        /// <summary>The profile as it is sketched on the part, scaled into a box. Returns how millimetres became pixels.</summary>
        internal static Func<double, double, PointF> SketchIn(Graphics g, List<double[]> profile, RectangleF box, double[] window) { return Sketch(g, profile, box, true, window); }

        static Func<double, double, PointF> Sketch(Graphics g, List<double[]> profile, RectangleF box, bool ground, double[] window = null)
        {
            double minX = double.MaxValue, maxX = double.MinValue, minY = 0, maxY = double.MinValue;
            foreach (double[] p in profile)
            {
                minX = Math.Min(minX, p[0]); maxX = Math.Max(maxX, p[0]);
                minY = Math.Min(minY, p[1]); maxY = Math.Max(maxY, p[1]);
            }
            // A window, in millimetres, looks at part of the profile instead of all of it.
            if (window != null) { minX = window[0]; maxX = window[1]; minY = window[2]; maxY = window[3]; }
            float scale = (float)Math.Min(box.Width / Math.Max(maxX - minX, 1e-6), box.Height / Math.Max(maxY - minY, 1e-6));
            float left = box.Left + (box.Width - (float)(maxX - minX) * scale) / 2;
            float lift = (box.Height - (float)(maxY - minY) * scale) / 2;   // a flat profile sits in the middle, not along the bottom
            Func<double, double, PointF> map = (x, y) => new PointF(left + (float)(x - minX) * scale, box.Bottom - lift - (float)(y - minY) * scale);
            if (g == null) return map;
            var points = profile.ConvertAll(p => map(p[0], p[1])).ToArray();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (window != null) g.SetClip(RectangleF.Inflate(box, 8, 8));
            using (var fill = new SolidBrush(Look.Shape)) g.FillPolygon(fill, points);
            using (var pen = new Pen(Look.ShapeEdge, 1.4f)) g.DrawPolygon(pen, points);
            if (ground)
            {
                // The part it stands on: a band under the face, hatched as a section is.
                var wall = new RectangleF(box.Left - 10, map(0, 0).Y, box.Width + 20, 12);
                using (var fill = new HatchBrush(HatchStyle.WideUpwardDiagonal, Look.ShapeEdge, Look.Band)) g.FillRectangle(fill, wall);
                using (var pen = new Pen(Look.ShapeEdge, 1.4f)) g.DrawLine(pen, wall.Left, wall.Top, wall.Right, wall.Top);
            }
            g.ResetClip();
            return map;
        }

        /// <summary>The Hook tab looks closely at the hook, as Inventor's does: the part of the profile its dimensions touch.</summary>
        internal double[] Window(Diagram which, List<double[]> profile)
        {
            List<Dim> dims = Dims(which, profile);
            if (which != hookPicture || dims.Count == 0) return null;
            var w = new[] { double.MaxValue, double.MinValue, double.MaxValue, double.MinValue };
            foreach (Dim d in dims)
            {
                w[0] = Math.Min(w[0], Math.Min(d.Ax, d.Bx)); w[1] = Math.Max(w[1], Math.Max(d.Ax, d.Bx));
                w[2] = Math.Min(w[2], Math.Min(d.Ay, d.By)); w[3] = Math.Max(w[3], Math.Max(d.Ay, d.By));
            }
            double margin = 0.8 * Spec.Hook;
            return new[] { w[0] - margin, w[1] + margin, w[2] - margin, w[3] + margin };
        }

        /// <summary>
        /// What each value box measures on the profile, in millimetres. A length runs from A to B, its dimension line
        /// pushed off the profile by Off pixels (sideways for a height, up or down for a width; none draws it in place).
        /// An angle sits at the hook's tip A, between the ramp to B and a line through the tip parallel to the beam, towards C:
        /// that is the side of the ramp with no material in it, where the arc can be seen.
        /// </summary>
        internal List<Dim> Dims(Diagram which, List<double[]> p)
        {
            var d = new List<Dim>();
            SnapSpec z = drawn;
            if (z == null) return d;
            Func<int, double> X = i => p[i][0], Y = i => p[i][1];
            // side: -1 the leader leaves to the left, +1 to the right, 0 whichever is clear.
            Action<Diagram, Field, double, double, double, double, int, int, int> length = (on, f, ax, ay, bx, by, ox, oy, side) =>
            { if (which == on) d.Add(new Dim { Box = f, Ax = ax, Ay = ay, Bx = bx, By = by, OffX = ox, OffY = oy, Side = side }); };
            Action<Field, double[], double[], double[]> angle = (f, tip, to, other) =>
            { if (which == hookPicture) d.Add(new Dim { Box = f, Angle = true, Ax = tip[0], Ay = tip[1], Bx = to[0], By = to[1], Cx = tip[0] + to[0] - other[0], Cy = tip[1] + to[1] - other[1] }); };
            Diagram B = beamPicture, H = hookPicture;
            const int o = 16;
            // The hook, wherever this type and its options put it: foot of the return ramp, tip, foot of the lead-in.
            double[] foot = null, tip = null, top = null, e0 = null, e1 = null;
            if (z.Type != SnapType.Loop && z.Type != SnapType.Annular)
            {
                foot = new[] { z.HookAt[0][0].V, z.HookAt[0][1].V }; tip = new[] { z.HookAt[1][0].V, z.HookAt[1][1].V }; top = new[] { z.HookAt[2][0].V, z.HookAt[2][1].V };
                if (z.ExtAt != null) { e0 = new[] { z.ExtAt[0][0].V, z.ExtAt[0][1].V }; e1 = new[] { z.ExtAt[1][0].V, z.ExtAt[1][1].V }; }
                angle(lead, tip, top, foot); angle(ret, tip, foot, top);
            }
            switch (z.Type)
            {
                case SnapType.Cantilever:
                    length(B, t, 0, z.L1 * 0.4, z.T, z.L1 * 0.4, 0, 0, -1);
                    length(B, l1, tip[0], 0, z.T, z.L1, o, 0, 0);
                    length(H, hook, top[0], top[1], tip[0], tip[1], 0, -o, 1);
                    if (e0 != null) length(H, ext, e0[0], e0[1], e1[0], e1[1], -o, 0, 0);
                    break;
                case SnapType.U:
                {
                    double inner = z.T + z.Gap, outer = 2 * z.T + z.Gap, end = z.L1 - z.L2 - (e0 != null ? z.Ext : 0);
                    length(B, t, 0, z.L1, z.T, z.L1, 0, -o, -1);
                    length(B, l1, 0, 0, 0, z.L1, -o, 0, 0);
                    length(B, l2, Math.Max(outer, tip[0]), foot[1], outer, z.L1, o, 0, 0);
                    length(B, gap, z.T, end, inner, end, 0, o, 1);
                    length(H, hook, top[0], top[1], tip[0], tip[1], 0, -o, 0);
                    if (e0 != null) length(H, ext, e0[0], e0[1], e1[0], e1[1], o, 0, 0);
                    break;
                }
                case SnapType.L:
                {
                    double reach = z.L2 + (e0 != null ? z.Ext : 0), under = z.L1, over = z.L1 + z.T;
                    length(B, t, reach, under, reach, over, o, 0, 0);
                    length(B, l1, reach, 0, reach, under, o, 0, 0);
                    length(B, l2, 0, over, z.L2, tip[1], 0, -o, -1);
                    length(H, hook, tip[0], tip[1], top[0], top[1], o, 0, 0);
                    if (e0 != null) length(H, ext, e0[0], e0[1], e1[0], e1[1], 0, o, 1);
                    break;
                }
                case SnapType.Loop:
                {
                    double x0 = double.MaxValue, x1 = double.MinValue, y1 = 0;
                    foreach (double[] q in p) { x0 = Math.Min(x0, q[0]); x1 = Math.Max(x1, q[0]); y1 = Math.Max(y1, q[1]); }
                    length(B, t, x0, y1, x1, y1, 0, -o, -1);
                    length(B, l1, x1, 0, x1, y1, o, 0, 0);
                    break;
                }
                case SnapType.Annular:
                    length(B, gap, X(3), Y(3), X(2), Y(2), 0, -o, 0);
                    length(H, hook, X(1), Y(1), X(2), Y(2), o, 0, 0);
                    angle(lead, p[3], p[0], p[1]); angle(ret, p[2], p[1], p[0]);
                    break;
                case SnapType.Torsion:
                    length(B, l2, (X(0) + top[0]) / 2, top[1], top[0], tip[1], 0, -o, 1);
                    length(B, gap, X(0), Y(0), X(0), top[1], -o, 0, 0);
                    length(H, hook, tip[0], tip[1], top[0], top[1], o, 0, 0);
                    if (e0 != null) length(H, ext, e0[0], e0[1], e1[0], e1[1], 0, o, 1);
                    break;
            }
            return d;
        }

        /// <summary>The profile the diagrams draw: this snap fit, unflipped and at the edge, so it does not jump about.</summary>
        internal List<double[]> Drawn(Diagram which)
        {
            if (Spec.Validate() != null) return null;
            SnapSpec shape = Spec.Clone();
            shape.Flip = false; shape.FromEdge = 0;
            // The Hook view of a bead is about its height and two ramps: a long land between them only
            // squashes the picture flat, so there it is drawn no longer than the bead is high.
            if (which == hookPicture && shape.Type == SnapType.Annular) shape.Gap = Math.Min(shape.Gap, shape.Hook);
            drawn = shape;
            return shape.Profile();
        }

        // ---- numbers -------------------------------------------------------

        void UseMaterial(bool fill)
        {
            var m = material.SelectedItem as MaterialRow;
            if (m == null) return;
            note.Text = m.Note;
            if (!fill) return;
            Set(modulus, m.E); Set(strain, m.StrainPct); Set(mu, m.Mu); Set(nu, m.Nu);
        }

        void Recalculate(bool typeChanged)
        {
            if (loading) return;
            var kind = (SnapType)Array.FindIndex(types, b => b.Checked);
            bool wasRing = Ring;
            if (typeChanged)
            {
                int k = (int)kind;
                bool loop = kind == SnapType.Loop, ring = kind == SnapType.Annular, rocker = kind == SnapType.Torsion;
                cT.Text = new[] { "Beam thickness", "Leg thickness", "Arm thickness", "Strap thickness", "Wall thickness", "Bar radius" }[k];
                cL1.Text = new[] { "Beam length", "Outer height", "Clearance under arm", "Overall height", "Joint diameter", "Bar length / side" }[k];
                cL2.Text = new[] { "", "Return leg length", "Arm length", "", "", "Lever arm" }[k];
                cGap.Text = new[] { "", "Gap between legs", "", "Post / bar size", "Land length", "Lever thickness" }[k];
                lWidth.Text = loop ? "Window width" : rocker ? "Lever width" : "Width";
                pointLabel.Visible = pointButton.Visible = !ring;
                if (ring) havePoint = false;
                Placing();
                typeName.Text = TypeNames[k];
                faceLabel.Text = ring ? "Cylinder" : "Face";
                faceButton.Invalidate(); edgeButton.Invalidate();
                edgeLabel.Text = ring ? "End edge" : "Edge";
                tips.SetToolTip(faceButton, ring ? "The cylindrical face the bead goes round: outside of a shaft or inside of a bore" : "The flat face the snap fit stands on");
                tips.SetToolTip(edgeButton, ring ? "The circular edge at the end the bead is measured from" : "A straight edge of that face: the snap fit sits at its midpoint, width along the edge");
                Display(cL2, l2, cL2.Text != "");
                Display(cGap, gap, cGap.Text != "");
                // A loop has no hook of its own: the whole section goes.
                hookBand.Visible = hookPicture.Parent.Visible = !loop;
                foreach (Control c in hookPicture.Controls) c.Visible = !loop;
                hook.Used = lead.Used = ret.Used = !loop;
                ext.Used = !loop && !ring;
                hookPicture.Show(ext, ext.Used);   // its caption with it
                arrange = true;
                Display(lWidth, width, !ring);
                Display(lClear, clearance, ring);
                cHook.Text = ring ? "Bead height (radial)" : "Undercut";
                Display(lAlongEdge, alongEdge, !ring);
                Display(lRoot, root, k <= (int)SnapType.L);
                // Taken out rather than hidden: a hidden tick box still held its place in the panel.
                ticks.Controls.Clear();
                if (!loop && !ring) ticks.Controls.Add(flip);
                if (kind == SnapType.U) ticks.Controls.Add(hookIn);
                if (kind == SnapType.Cantilever) ticks.Controls.Add(taper);
                if (ring) { ticks.Controls.Add(remote); ticks.Controls.Add(inner); ticks.Controls.Add(beadInBore); ticks.Controls.Add(bothFlex); }
                if (rocker) ticks.Controls.Add(twoBars);
            }

            Spec.Type = kind;
            Spec.T = t.Value; Spec.L1 = l1.Value; Spec.L2 = l2.Value;
            Spec.Gap = gap.Value; Spec.Hook = hook.Value; Spec.Width = width.Value;
            Spec.LeadDeg = lead.Value; Spec.ReturnDeg = ret.Value;
            Spec.FromEdge = fromEdge.Value; Spec.AlongEdge = alongEdge.Value;
            Spec.Root = root.Value;
            Spec.Ext = ext.Used ? ext.Value : 0;
            Spec.HookIn = hookIn.Checked;
            if (Spec.Ext > 0 != hadExt) { hadExt = Spec.Ext > 0; arrange = true; }   // its dimension has come or gone
            Spec.Flip = flip.Checked; Spec.Taper = taper.Checked; Spec.Repeated = repeated.Checked;
            Spec.Remote = remote.Checked; Spec.Inner = inner.Checked; Spec.TwoBars = twoBars.Checked;
            Spec.Clearance = clearance.Used ? clearance.Value : 0; Spec.BeadInBore = beadInBore.Checked; Spec.BothFlex = bothFlex.Checked;
            Spec.E = modulus.Value; Spec.StrainAllow = strain.Value / 100;
            Spec.Mu = mu.Value; Spec.Nu = nu.Value;
            var chosen = material.SelectedItem as MaterialRow;
            Spec.MaterialName = chosen == null ? null : chosen.Name;

            // A flat face cannot carry a bead, nor a cylinder a hook: pick again.
            if (Ring != wasRing && Visible) { haveFace = haveEdge = havePoint = false; Aim('f'); }

            buildError = null;
            if (arrange && Spec.Validate() == null) { arrange = false; beamPicture.Arrange(); hookPicture.Arrange(); }
            beamPicture.Invalidate(); hookPicture.Invalidate();
            Summarise();
            Stale();
        }

        /// <summary>The figures on the Calculation tab, and the one line under the tabs that is always in view.</summary>
        void Summarise()
        {
            string problem = fields.Exists(f => f.Used && !f.Valid) ? "A value in red is not a number in its range." : Spec.Validate();
            ok.Enabled = problem == null && haveFace && haveEdge;
            faceButton.Invalidate(); edgeButton.Invalidate();
            results.ForeColor = status.ForeColor = Look.Text;
            if (problem != null) { results.ForeColor = status.ForeColor = Look.Bad; results.Text = status.Text = problem; return; }

            SnapResult r = Spec.Solve();
            string advice = "";
            foreach (string line in Spec.Advice(r)) advice += "\nNote: " + line;
            bool over = r != null && r.Strain > Spec.Allowable;
            if (r == null) results.Text = "A loop carries no deflection: size its window to the hook it catches." + advice;
            else
            {
                if (over) results.ForeColor = Look.Bad;
                // A bead's height is radial but its strain comes from the interference on diameter, so say which is which.
                string from = Ring
                    ? "Interference on diameter: " + r.Interference.ToString("0.###") + " mm  (2 x " + Spec.Hook.ToString("0.###") + " bead - "
                        + Spec.Clearance.ToString("0.###") + " clearance)\nStrain over the " + Spec.FlexDiameter.ToString("0.##") + " mm "
                        + (Spec.Inner ? "shaft" : "bore") + (Spec.BothFlex ? ", taking half: " : ": ")
                    : "Strain at " + Spec.Hook.ToString("0.##") + " mm deflection: ";
                results.Text =
                    from + (r.Strain * 100).ToString("0.00") + " %  (allowable "
                        + (Spec.Allowable * 100).ToString("0.0#") + " %" + (over ? " - OVER)" : ")") + "\n" +
                    (Ring ? "Tallest bead at allowable strain: " : "Most it can deflect at allowable strain: ") + r.MaxDeflection.ToString("0.00") + " mm\n" +
                    (Spec.Type == SnapType.Torsion ? "Twist of the bar: " + r.TwistDeg.ToString("0.0") + " deg\n" : "") +
                    "Deflection force: " + Newtons(r.DeflectionForce, "") + "\n" +
                    "Mating force: " + Newtons(r.MatingForce, "will not push on - lead-in too steep") + "\n" +
                    "Separation force: " + Newtons(r.SeparationForce, "locks (does not release)") + advice;
            }

            if (buildError != null) { status.ForeColor = Look.Bad; status.Text = "Cannot build it here: " + buildError; }
            else if (!haveFace) status.Text = Ring ? "Pick the cylindrical face the bead goes round." : "Pick the flat face the snap fit stands on.";
            else if (!haveEdge) status.Text = Ring ? "Pick the circular edge at the end it is measured from." : "Pick a straight edge of that face.";
            else if (r == null) status.Text = "";
            else
            {
                if (over) status.ForeColor = Look.Bad;
                status.Text = "Strain " + (r.Strain * 100).ToString("0.00") + " % of " + (Spec.Allowable * 100).ToString("0.0#") + " % allowable"
                    + (over ? " - OVER" : "") + ".  Mating force " + Newtons(r.MatingForce, "none: too steep") + ".";
            }
        }

        static void Display(Control label, Field box, bool visible) { label.Visible = box.Visible = box.Used = visible; }

        static string Newtons(double force, string ifInfinite)
        {
            return double.IsInfinity(force) ? ifInfinite : force.ToString("0.0") + " N";
        }
    }

    /// <summary>Inventor 2027's panel colours, for its dark theme and its light one.</summary>
    static class Look
    {
        public static bool Dark;
        public static Color Back, Band, Input, Text, Dim, Accent, OkFill, Shape, ShapeEdge, Line, Bad, Strip, Edge, Chosen;

        static Look() { Use(false); }

        public static void Use(bool dark)
        {
            Dark = dark;
            Back = dark ? Color.FromArgb(59, 68, 83) : Color.FromArgb(245, 245, 245);
            Band = dark ? Color.FromArgb(75, 85, 100) : Color.FromArgb(220, 222, 226);
            Input = dark ? Color.FromArgb(44, 50, 62) : Color.White;
            Strip = dark ? Color.FromArgb(34, 41, 51) : Color.FromArgb(222, 224, 228);
            Edge = dark ? Color.FromArgb(26, 31, 39) : Color.FromArgb(160, 160, 160);
            Chosen = dark ? Color.FromArgb(56, 88, 105) : Color.FromArgb(205, 232, 246);
            Text = dark ? Color.FromArgb(244, 244, 244) : Color.FromArgb(30, 30, 30);
            Dim = dark ? Color.FromArgb(169, 177, 189) : Color.FromArgb(105, 105, 105);
            Accent = dark ? Color.FromArgb(58, 167, 224) : Color.FromArgb(6, 150, 215);
            OkFill = dark ? Color.FromArgb(36, 100, 135) : Color.FromArgb(6, 150, 215);
            Shape = dark ? Color.FromArgb(217, 217, 217) : Color.FromArgb(170, 190, 212);
            ShapeEdge = dark ? Color.FromArgb(140, 146, 156) : Color.FromArgb(60, 80, 105);
            Line = dark ? Color.FromArgb(236, 236, 236) : Color.FromArgb(50, 50, 50);
            Bad = dark ? Color.FromArgb(255, 107, 107) : Color.Firebrick;
        }
    }

    /// <summary>
    /// A label that draws its own text: unhinted and with the typeface's true spacing, as Inventor's panels do.
    /// Windows' own label drawing fits each letter to the pixel grid, which spreads this face's letters apart.
    /// </summary>
    sealed class Txt : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            var box = new RectangleF(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical);
            string where = TextAlign.ToString();
            using (var ink = new SolidBrush(ForeColor))
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.LineAlignment = where.StartsWith("Middle") ? StringAlignment.Center : where.StartsWith("Bottom") ? StringAlignment.Far : StringAlignment.Near;
                format.Alignment = where.EndsWith("Center") ? StringAlignment.Center : where.EndsWith("Right") ? StringAlignment.Far : StringAlignment.Near;
                e.Graphics.DrawString(Text, Font, ink, box, format);
            }
        }
    }

    /// <summary>Inventor's tick box: a dark square with a pale edge and a pale tick, not Windows' white one.</summary>
    sealed class DarkTick : CheckBox
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            float s = DeviceDpi / 96f;
            e.Graphics.Clear(Look.Back);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float side = 14 * s, top = (Height - side) / 2;
            using (var fill = new SolidBrush(Look.Input)) e.Graphics.FillRectangle(fill, 1, top, side, side);
            using (var edge = new Pen(Focused ? Look.Accent : Look.Dim)) e.Graphics.DrawRectangle(edge, 1, top, side, side);
            if (Checked)
                using (var tick = new Pen(Look.Text, 1.8f * s))
                    e.Graphics.DrawLines(tick, new[] { new PointF(1 + side * 0.2f, top + side * 0.5f), new PointF(1 + side * 0.42f, top + side * 0.74f), new PointF(1 + side * 0.82f, top + side * 0.24f) });
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using (var ink = new SolidBrush(Enabled ? Look.Text : Look.Dim))
            using (var middle = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center })
                e.Graphics.DrawString(Text, Font, ink, new RectangleF(side + 7 * s, 0, Width, Height), middle);
        }
    }

    struct Dim { public Field Box; public bool Angle; public double Ax, Ay, Bx, By, Cx, Cy; public int OffX, OffY, Side; }

    /// <summary>Where a dimension's leader starts, and which way it leaves.</summary>
    struct Anchor { public PointF At, P, Q; public int Side; }

    /// <summary>
    /// A value box the way Inventor shows one: "1.5 mm", red while it is not a number in range. A frame round a
    /// borderless text box, because a bordered one cannot sit its text in the middle of its height.
    /// </summary>
    sealed class Field : Panel
    {
        readonly TextBox text = new TextBox { BorderStyle = BorderStyle.None };
        readonly double min, max;
        readonly string unit;
        double value;
        bool writing;
        public bool Valid = true;
        /// <summary>False while the box belongs to another joint type: it is hidden and not held against the user.</summary>
        public bool Used = true;
        public event Action Changed = () => { };

        public Field(double min, double max, double value, string unit)
        {
            this.min = min; this.max = max; this.unit = unit;
            BackColor = text.BackColor = Look.Input;
            Height = (int)Math.Round(24 * DeviceDpi / 96f);
            Controls.Add(text);
            text.TextChanged += (sender, e) => Typed();
            text.Enter += (sender, e) => Lit();
            text.Leave += (sender, e) => { if (Valid) Value = this.value; Lit(); };   // tidies "2" back to "2 mm"
            Click += (sender, e) => text.Focus();
            Value = value;
        }

        public override bool Focused { get { return text.Focused; } }
        public override string Text { get { return text.Text; } set { text.Text = value; } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int inset = Math.Max(4, Height / 5);
            text.SetBounds(inset, (Height - text.Height) / 2 - 1, Width - 2 * inset, text.Height);
        }

        /// <summary>The frame, and Inventor's blue line under the box being typed in.</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (text.Focused) using (var bar = new SolidBrush(Look.Accent)) e.Graphics.FillRectangle(bar, 0, Height - 2, Width, 2);
        }

        void Lit()
        {
            Invalidate();
            if (Parent is Diagram) Parent.Invalidate();
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public double Value
        {
            get { return value; }
            set
            {
                this.value = Math.Min(max, Math.Max(min, value));
                Valid = true;
                text.ForeColor = Look.Text;
                writing = true;
                text.Text = this.value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + (unit == "" ? "" : " " + unit);
                writing = false;
            }
        }

        void Typed()
        {
            if (writing) return;
            string number = text.Text.Trim().Replace(',', '.');
            int end = 0;
            while (end < number.Length && (char.IsDigit(number[end]) || number[end] == '.' || (end == 0 && number[end] == '-'))) end++;
            double typed;
            Valid = double.TryParse(number.Substring(0, end), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out typed)
                && typed >= min && typed <= max;
            text.ForeColor = Valid ? Look.Text : Look.Bad;
            if (Valid) value = typed;
            Changed();
        }
    }

    /// <summary>The profile in the middle, value boxes down both sides, a red dimension and leader for each.</summary>
    sealed class Diagram : Panel
    {
        readonly SnapFitDialog owner;
        readonly float s;

        public Diagram(SnapFitDialog owner, int width, int height)
        {
            this.owner = owner;
            s = owner.DeviceDpi / 96f;
            Size = new Size(width, height);
            BackColor = Look.Back;
            DoubleBuffered = true;
            Margin = new Padding(0, 0, 0, 4);
        }

        readonly List<Field> boxes = new List<Field>();
        readonly Dictionary<Field, Label> captions = new Dictionary<Field, Label>();

        RectangleF Area { get { float side = 100 * s; return new RectangleF(side, 30 * s, Width - 2 * side, Height - 62 * s); } }

        /// <summary>
        /// Draws one dimension (or, with no graphics, only works out where it is) and says where its leader starts:
        /// the middle of a height or an arc, the outer end of a width, on the side with nothing in the way.
        /// </summary>
        Anchor Draw(Graphics g, Dim d, Func<double, double, PointF> map)
        {
            PointF a = map(d.Ax, d.Ay), b = map(d.Bx, d.By);
            float centre = Area.Left + Area.Width / 2;
            Color ink = d.Box.Focused ? Look.Accent : Look.Line;   // the one being typed in stands out
            float weight = (d.Box.Focused ? 1.8f : 1.2f) * s;
            using (var line = new Pen(ink, weight))
            using (var witness = new Pen(d.Box.Focused ? Look.Accent : Look.Dim, 1f * s))
            using (var both = new Pen(ink, weight) { CustomEndCap = new AdjustableArrowCap(3, 4), CustomStartCap = new AdjustableArrowCap(3, 4) })
            using (var one = new Pen(ink, weight) { CustomEndCap = new AdjustableArrowCap(3, 4) })
            {
                if (d.Angle)
                {
                    PointF c = map(d.Cx, d.Cy);
                    double from = Math.Atan2(b.Y - a.Y, b.X - a.X), to = Math.Atan2(c.Y - a.Y, c.X - a.X), sweep = to - from;
                    while (sweep > Math.PI) sweep -= 2 * Math.PI;
                    while (sweep < -Math.PI) sweep += 2 * Math.PI;
                    float reach = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    float r = Math.Max(14 * s, Math.Min(30 * s, reach * 0.7f));
                    if (g != null)
                    {
                        // A construction line through the tip, parallel to the beam, then the arc between it and the ramp.
                        using (var construction = new Pen(Look.Dim, 1f * s) { DashStyle = DashStyle.Dash })
                            g.DrawLine(construction, a.X, a.Y, a.X + (float)Math.Cos(to) * (r + 8 * s), a.Y + (float)Math.Sin(to) * (r + 8 * s));
                        g.DrawArc(line, a.X - r, a.Y - r, 2 * r, 2 * r, (float)(from * 180 / Math.PI), (float)(sweep * 180 / Math.PI));
                    }
                    double mid = from + sweep / 2;
                    var on = new PointF(a.X + (float)Math.Cos(mid) * r, a.Y + (float)Math.Sin(mid) * r);
                    int towards = on.X < a.X ? -1 : 1;
                    return new Anchor { At = on, P = on, Q = on, Side = Clear(on, towards) || !Clear(on, -towards) ? towards : -towards };
                }

                // Pushed off the profile: both ends carried out to one line by witness lines.
                PointF p = a, q = b;
                if (d.OffX != 0)
                {
                    float x = (d.OffX < 0 ? Math.Min(a.X, b.X) : Math.Max(a.X, b.X)) + d.OffX * s;
                    p = new PointF(x, a.Y); q = new PointF(x, b.Y);
                }
                else if (d.OffY != 0)
                {
                    float y = (d.OffY < 0 ? Math.Min(a.Y, b.Y) : Math.Max(a.Y, b.Y)) + d.OffY * s;
                    p = new PointF(a.X, y); q = new PointF(b.X, y);
                }
                float length = (float)Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                bool tight = length <= 24 * s;   // too short for arrowheads inside: they point in from outside, as on a drawing
                float ux = length > 0.5f ? (q.X - p.X) / length : 1, uy = length > 0.5f ? (q.Y - p.Y) / length : 0, tail = 14 * s;
                if (g != null && length > 0.5f)
                {
                    if (d.OffX != 0 || d.OffY != 0)
                    {
                        float past = 4 * s, wx = Math.Sign(p.X - a.X), wy = Math.Sign(p.Y - a.Y);
                        if (wx != 0 || wy != 0) g.DrawLine(witness, a.X + wx * 2 * s, a.Y + wy * 2 * s, p.X + wx * past, p.Y + wy * past);
                        wx = Math.Sign(q.X - b.X); wy = Math.Sign(q.Y - b.Y);
                        if (wx != 0 || wy != 0) g.DrawLine(witness, b.X + wx * 2 * s, b.Y + wy * 2 * s, q.X + wx * past, q.Y + wy * past);
                    }
                    if (!tight) g.DrawLine(both, p, q);
                    else
                    {
                        g.DrawLine(one, p.X - ux * tail, p.Y - uy * tail, p.X, p.Y);
                        g.DrawLine(one, q.X + ux * tail, q.Y + uy * tail, q.X, q.Y);
                        g.DrawLine(line, p, q);
                    }
                }

                var middle = new PointF((p.X + q.X) / 2, (p.Y + q.Y) / 2);
                if (Math.Abs(q.Y - p.Y) > Math.Abs(q.X - p.X))   // a height: out sideways from its middle
                    return new Anchor { At = middle, P = p, Q = q, Side = d.OffX != 0 ? Math.Sign(d.OffX) : d.Side != 0 ? d.Side : middle.X < centre ? -1 : 1 };
                // A width: on from one end, the nearer side unless the profile is in the way there.
                Func<int, PointF> end = way => { PointF e = (p.X < q.X) == (way < 0) ? p : q; return new PointF(e.X + way * (tight ? tail : 0), e.Y); };
                int side = d.Side != 0 ? d.Side : middle.X < centre ? -1 : 1;
                if (d.Side == 0 && !Clear(end(side), side) && Clear(end(-side), -side)) side = -side;
                return new Anchor { At = end(side), P = p, Q = q, Side = side };
            }
        }

        int full;   // the height it was given: the most it will take
        PointF[] outline = new PointF[0];   // the profile as last drawn, in pixels

        /// <summary>True when a leader leaving this point sideways meets none of the profile.</summary>
        bool Clear(PointF from, int side)
        {
            for (int i = 0; i < outline.Length; i++)
            {
                PointF p = outline[i], q = outline[(i + 1) % outline.Length];
                if ((p.Y - from.Y) * (q.Y - from.Y) >= 0) continue;
                float x = p.X + (from.Y - p.Y) / (q.Y - p.Y) * (q.X - p.X);
                if (x < Area.Left - 8 * s || x > Area.Right + 8 * s) continue;   // off the picture (the Hook view shows only part): not in the way
                if ((x - from.X) * side > 1.5f) return false;
            }
            return true;
        }

        /// <summary>Adds a box in slot 0..3: left, right, left, right, top to bottom. Returns its caption.</summary>
        public Label Slot(Field box, int slot)
        {
            var caption = new Txt { AutoSize = true, BackColor = Color.Transparent, ForeColor = Look.Dim, Font = new Font(owner.Font.FontFamily, owner.Font.Size * 0.85f) };
            caption.SizeChanged += (sender, e) => Place(box, box.Left < Width / 2 ? 0 : 1, box.Top);
            boxes.Add(box);
            captions[box] = caption;
            box.Width = (int)(76 * s);   // narrower than a row's box: the picture needs the room
            box.Margin = new Padding(0);
            Controls.Add(box);
            Controls.Add(caption);
            Place(box, slot % 2, (int)((slot / 2 == 0 ? 26 : Height / s - 34) * s));
            return caption;
        }

        /// <summary>Shows or hides a box together with its caption.</summary>
        public void Show(Field box, bool visible) { box.Visible = captions[box].Visible = visible; }

        void Place(Field box, int side, int y)
        {
            Label caption = captions[box];
            box.Location = new Point(side == 0 ? (int)(6 * s) : Width - box.Width - (int)(6 * s), y);
            caption.Location = new Point(side == 0 ? box.Left : Width - caption.Width - (int)(6 * s), y - caption.Height - 1);   // clear of the box: it was biting a corner off it
        }

        /// <summary>Each box goes beside its own dimension, on the side the leader leaves by, so no leader has the profile to cross.</summary>
        public void Arrange()
        {
            List<double[]> profile = owner.Drawn(this);
            if (profile == null) return;
            if (full == 0) full = Height;
            double[] w = owner.Window(this, profile);
            if (w == null)
            {
                w = new[] { double.MaxValue, double.MinValue, 0, double.MinValue };
                foreach (double[] v in profile) { w[0] = Math.Min(w[0], v[0]); w[1] = Math.Max(w[1], v[0]); w[2] = Math.Min(w[2], v[1]); w[3] = Math.Max(w[3], v[1]); }
            }

            // Twice: first at full height to learn which side each box goes, then at the height that needs.
            var at = new Dictionary<Field, Anchor>();
            var columns = new[] { new List<Field>(), new List<Field>() };
            Height = full;
            for (int pass = 0; pass < 2; pass++)
            {
                var map = SnapFitDialog.SketchIn(null, profile, Area, owner.Window(this, profile));
                outline = profile.ConvertAll(v => map(v[0], v[1])).ToArray();
                at.Clear();
                foreach (Dim d in owner.Dims(this, profile)) at[d.Box] = Draw(null, d, map);
                columns[0].Clear(); columns[1].Clear();
                foreach (Field f in boxes) if (f.Used && at.ContainsKey(f)) columns[at[f].Side < 0 ? 0 : 1].Add(f);
                // Boxes with nothing to point at go above the others, in the emptier column.
                foreach (Field f in boxes) if (f.Used && !at.ContainsKey(f)) columns[columns[0].Count <= columns[1].Count ? 0 : 1].Add(f);
                if (pass == 1) break;
                // As tall as the profile needs at the width there is, and as its boxes need: a long flat
                // bead or lever gets a short picture, not a tall one that is mostly empty.
                int most = Math.Max(1, Math.Max(columns[0].Count, columns[1].Count));
                float tall = (float)(Area.Width * (w[3] - w[2]) / Math.Max(w[1] - w[0], 1e-6));
                float forBoxes = 20 * s + most * boxes[0].Height + (most - 1) * 24 * s + 6 * s;
                Height = (int)Math.Min(full, Math.Max(forBoxes, tall + 62 * s + 8 * s));
            }

            for (int side = 0; side < 2; side++)
            {
                List<Field> column = columns[side];
                if (column.Count == 0) continue;
                Func<Field, float> wanted = f => at.ContainsKey(f) ? at[f].At.Y - f.Height / 2f : float.MinValue;
                column.Sort((p, q) => wanted(p).CompareTo(wanted(q)));
                float step = column[0].Height + 24 * s, top = 18 * s, bottom = Height - column[0].Height - 3 * s;
                var y = new float[column.Count];
                for (int i = 0; i < y.Length; i++) y[i] = Math.Max(Math.Min(wanted(column[i]), bottom), i == 0 ? top : y[i - 1] + step);
                for (int i = y.Length - 1; i >= 0; i--) y[i] = Math.Min(y[i], i == y.Length - 1 ? bottom : y[i + 1] - step);
                for (int i = 0; i < y.Length; i++) Place(column[i], side, (int)y[i]);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            List<double[]> profile = owner.Drawn(this);
            if (profile == null) return;
            var map = SnapFitDialog.SketchIn(e.Graphics, profile, Area, owner.Window(this, profile));
            outline = profile.ConvertAll(v => map(v[0], v[1])).ToArray();
            var drawn = new List<KeyValuePair<Dim, Anchor>>();
            foreach (Dim d in owner.Dims(this, profile))
                if (d.Box.Used) drawn.Add(new KeyValuePair<Dim, Anchor>(d, Draw(e.Graphics, d, map)));
            using (var leader = new Pen(Look.Dim, 1f * s))
                foreach (var one in drawn)
                {
                    // Straight out sideways, clear of the profile, then up or down the margin to the box.
                    Field box = one.Key.Box;
                    PointF from = one.Value.At;
                    bool left = box.Left < Width / 2;
                    // Each box down a column turns a little further out than the one above, so two leaders never share a line.
                    int below = 0;
                    foreach (var other in drawn) if ((other.Key.Box.Left < Width / 2) == left && other.Key.Box.Top < box.Top) below++;
                    float boxY = box.Top + box.Height / 2f, boxX = left ? box.Right : box.Left, turn = boxX + (left ? 1 : -1) * (7 + 6 * below) * s, y = from.Y;
                    // An upright dimension line in the way is stepped over, above its top end, not crossed.
                    foreach (var other in drawn)
                    {
                        Anchor o = other.Value;
                        if (other.Key.Box == box || Math.Abs(o.P.X - o.Q.X) > 1 || Math.Abs(o.P.Y - o.Q.Y) < 1) continue;
                        float top = Math.Min(o.P.Y, o.Q.Y) - 5 * s, bottom = Math.Max(o.P.Y, o.Q.Y) + 5 * s;
                        if ((o.P.X - from.X) * (o.P.X - turn) < 0 && from.Y > top && from.Y < bottom) y = Math.Min(y, top - 4 * s);
                    }
                    // Hemmed in on both sides (a hook inside the U): straight down until the way out is clear, then across.
                    if (y == from.Y && !Clear(from, left ? -1 : 1))
                        for (float drop = 6 * s; from.Y + drop < Area.Bottom + 20 * s; drop += 6 * s)
                            if (Clear(new PointF(from.X, from.Y + drop), left ? -1 : 1)) { y = from.Y + drop; break; }
                    var path = new List<PointF> { from };
                    if (y != from.Y) path.Add(new PointF(from.X, y));
                    path.Add(new PointF(turn, y)); path.Add(new PointF(turn, boxY)); path.Add(new PointF(boxX, boxY));
                    e.Graphics.DrawLines(leader, path.ToArray());
                }
        }
    }
}

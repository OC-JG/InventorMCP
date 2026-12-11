// The Inventor side: a ribbon button, two picks, and sketches turned into features.
//
// Inventor's own SnapFitFeatures collection is read-only in the API (see
// docs/FEATURE_COVERAGE.md), so this builds ordinary sketches, extrusions and
// revolves that show up in the browser like anything else.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Inventor;

namespace SnapFit
{
    [Guid("6B1F3D52-8C0E-4B7A-9E55-2A4D7C31F0A8")]
    [ComVisible(true)]
    public class SnapFitAddIn : ApplicationAddInServer
    {
        const string ClientId = "{6B1F3D52-8C0E-4B7A-9E55-2A4D7C31F0A8}";
        const string PanelId = "SnapFit.Panel";
        const double Cm = 0.1;   // the dialog is in mm, the API in cm

        Inventor.Application app;
        ButtonDefinition button;
        SnapSpec last = new SnapSpec();

        public void Activate(ApplicationAddInSite site, bool firstTime)
        {
            app = site.Application;
            object small = null, large = null;
            // Drawn at the screen's real pixel size: a 32-pixel picture stretched for a 175 % display is a blurred one.
            float scale = 1;
            try { using (var g = System.Drawing.Graphics.FromHwnd((IntPtr)app.MainFrameHWND)) scale = Math.Max(1, g.DpiX / 96f); }
            catch { /* no window to ask: plain sizes */ }
            try { small = Icon((int)Math.Round(16 * scale)); large = Icon((int)Math.Round(32 * scale)); }
            catch { /* a button without a picture still works */ }
            button = app.CommandManager.ControlDefinitions.AddButtonDefinition(
                "Snap Fit XL", "SnapFit.Command", CommandTypesEnum.kShapeEditCmdType, ClientId,
                "Add a cantilever, U, L, loop, annular or torsion snap fit, with strain and force figures", "Snap Fit XL",
                small ?? Type.Missing, large ?? Type.Missing);
            button.OnExecute += OnExecute;

            RibbonTab tab = app.UserInterfaceManager.Ribbons["Part"].RibbonTabs["id_TabModel"];
            RibbonPanel panel;
            try { panel = tab.RibbonPanels[PanelId]; }
            catch { panel = tab.RibbonPanels.Add("Snap Fit XL", PanelId, ClientId); }
            if (panel.CommandControls.Count == 0) panel.CommandControls.AddButton(button, true);
        }

        // Drawn rather than shipped as image files, in the manner of Inventor 2027's own feature icons:
        // the part in pale grey, the feature the command adds in blue.
        static object Icon(int size)
        {
            float u = size / 16f;
            var bitmap = new System.Drawing.Bitmap(size, size);
            using (var g = System.Drawing.Graphics.FromImage(bitmap))
            using (var part = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(226, 230, 235)))
            using (var feature = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(46, 155, 224)))
            using (var edge = new System.Drawing.Pen(System.Drawing.Color.FromArgb(96, 108, 124), Math.Max(1f, u * 0.6f)))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Func<float, float, System.Drawing.PointF> at = (x, y) => new System.Drawing.PointF(x * u, y * u);
                var wall = new[] { at(1, 11.5f), at(15, 11.5f), at(15, 15), at(1, 15) };
                var hook = new[] { at(4, 11.5f), at(4, 1), at(8, 1), at(12.5f, 5.5f), at(7.5f, 5.5f), at(7.5f, 11.5f) };
                g.FillPolygon(part, wall); g.DrawPolygon(edge, wall);
                g.FillPolygon(feature, hook); g.DrawPolygon(edge, hook);
            }
            return PictureHost.From(bitmap);
        }

        // The only public route from a .NET image to the COM picture Inventor wants is a protected AxHost method.
        sealed class PictureHost : System.Windows.Forms.AxHost
        {
            PictureHost() : base("") { }
            public static object From(System.Drawing.Image image) => GetIPictureDispFromPicture(image);
        }

        public void Deactivate()
        {
            try { app.UserInterfaceManager.Ribbons["Part"].RibbonTabs["id_TabModel"].RibbonPanels[PanelId].Delete(); }
            catch { /* already gone */ }
            button = null;
            app = null;
        }

        public void ExecuteCommand(int commandId) { }
        public object Automation { get { return null; } }

        void OnExecute(NameValueMap context)
        {
            try
            {
                var doc = app.ActiveDocument as PartDocument;
                if (doc == null) { Say("Open a part first."); return; }

                Face face = null;
                Edge edge = null;
                object standOn = null;   // a sketch point, work point or corner to stand it on, instead of the edge's middle
                Transaction shown = null;   // the preview: the real features, in a transaction not yet ended
                InteractionEvents interaction = app.CommandManager.CreateInteractionEvents();
                SelectEvents select = interaction.SelectEvents;
                select.SingleSelectEnabled = true;

                System.Windows.Forms.Application.EnableVisualStyles();
                bool dark = false;
                try { dark = app.ThemeManager.ActiveTheme.Name.Contains("Dark"); }
                catch { /* an Inventor without themes is a light one */ }
                using (var dialog = new SnapFitDialog(last, Materials(doc), dark))
                {
                    Action clear = () =>
                    {
                        if (shown == null) return;
                        shown.Abort();
                        shown = null;
                        Refresh();
                    };
                    dialog.Want = (what, ring) =>
                    {
                        clear();   // picks are made on the part as it was, not on the preview
                        select.ResetSelections();
                        select.ClearSelectionFilter();
                        if (what == 'f') select.AddSelectionFilter(ring ? SelectionFilterEnum.kPartFaceCylindricalFilter : SelectionFilterEnum.kPartFacePlanarFilter);
                        if (what == 'e') select.AddSelectionFilter(ring ? SelectionFilterEnum.kPartEdgeCircularFilter : SelectionFilterEnum.kPartEdgeLinearFilter);
                        if (what == 'p')
                        {
                            standOn = null;
                            select.AddSelectionFilter(SelectionFilterEnum.kSketchPointFilter);
                            select.AddSelectionFilter(SelectionFilterEnum.kWorkPointFilter);
                            select.AddSelectionFilter(SelectionFilterEnum.kPartVertexFilter);
                        }
                        interaction.StatusBarText =
                            what == 'f' ? (ring ? "Pick the cylindrical face the bead goes round" : "Pick the flat face the snap fit stands on")
                          : what == 'e' ? (ring ? "Pick the circular edge at the end the bead is measured from" : "Pick a straight edge of that face")
                          : what == 'p' ? "Pick a sketch point, work point or corner on that face to stand it on"
                          : "Snap Fit XL";
                    };
                    select.OnSelect += (picked, device, point, viewPoint, view) =>
                    {
                        // Only note the pick here. Changing the selection filter from inside Inventor's own
                        // selection callback brought Inventor down, so the dialog reacts once this has returned.
                        object one = picked[1];
                        if (one is Face) { face = (Face)one; edge = null; standOn = null; dialog.BeginInvoke((Action)(() => dialog.Picked('f'))); }
                        else if (one is SketchPoint || one is WorkPoint || one is Vertex)
                        {
                            if (face == null) return;
                            // It has to be on the face, and with no edge chosen yet the nearest straight one turns it.
                            Point at = (Point)(one is SketchPoint ? (object)((SketchPoint)one).Geometry3d : one is WorkPoint ? (object)((WorkPoint)one).Point : ((Vertex)one).Point);
                            double[] spot = Xyz(at), normal = new double[3];
                            face.Evaluator.GetNormalAtPoint(ref spot, ref normal);
                            Edge nearest = edge;
                            double best = double.MaxValue;
                            if (nearest == null)
                                foreach (Edge own in face.Edges)
                                {
                                    if (own.GeometryType != CurveTypeEnum.kLineSegmentCurve) continue;
                                    double[] a = Xyz(own.StartVertex.Point), b = Xyz(own.StopVertex.Point), ab = Minus(b, a);
                                    double along = Math.Max(0, Math.Min(1, Dot(Minus(spot, a), ab) / Dot(ab, ab)));
                                    double[] gap = Minus(spot, Plus(a, Scale(ab, along)));
                                    if (Dot(gap, gap) < best) { best = Dot(gap, gap); nearest = own; }
                                }
                            bool onFace = Math.Abs(Dot(normal, Minus(spot, Xyz(face.PointOnFace)))) < 1e-6;
                            if (!onFace || nearest == null)
                            {
                                interaction.StatusBarText = onFace ? "That face has no straight edge to turn the snap fit by" : "That point is not on the chosen face: pick one that is";
                                dialog.BeginInvoke((Action)(() => select.ResetSelections()));
                                return;
                            }
                            standOn = one; edge = nearest;
                            dialog.BeginInvoke((Action)(() => dialog.Picked('p')));
                        }
                        else if (one is Edge)
                        {
                            // An edge of some other face (one hidden behind, offered by Select Other) cannot place it.
                            bool onFace = false;
                            foreach (Edge own in face.Edges) if (own.TransientKey == ((Edge)one).TransientKey) onFace = true;
                            if (!onFace) { interaction.StatusBarText = "That edge is not on the chosen face: pick one of the face's own edges"; dialog.BeginInvoke((Action)(() => select.ResetSelections())); return; }   // cleared after this callback returns, never inside it
                            edge = (Edge)one;
                            dialog.BeginInvoke((Action)(() => dialog.Picked('e')));
                        }
                    };
                    dialog.ShowPreview = spec =>
                    {
                        clear();
                        if (spec == null) return null;
                        shown = app.TransactionManager.StartTransaction((_Document)doc, "Snap Fit XL");
                        try
                        {
                            if (spec.Type == SnapType.Annular) BuildAnnular(doc.ComponentDefinition, spec, face, edge);
                            else BuildOnFace(doc.ComponentDefinition, spec, face, edge, standOn);
                            Refresh();
                            return null;
                        }
                        catch (Exception ex)
                        {
                            clear();
                            LastFailure = ex.ToString();
                            return (ex.InnerException ?? ex).Message;
                        }
                    };
                    // Starting any other command ends ours, as it does Inventor's own dialogs.
                    interaction.OnTerminate += () => { if (dialog.Visible) dialog.Close(); };

                    interaction.Start();
                    // Top left of the model window, as Inventor's own dialogs open. Asked of Windows rather than
                    // of the view's Left and Top, which are in pixels this process may not be counting in.
                    Rect over;
                    View front = app.ActiveView;   // none while the Home tab is in front
                    if (front != null && GetWindowRect((IntPtr)front.HWND, out over)) dialog.Location = new System.Drawing.Point(over.Left + 12, over.Top + 12);
                    dialog.Show(new Owner { Handle = (IntPtr)app.MainFrameHWND });
                    // ponytail: our own message loop while the dialog is up, so Tab and Enter work in it
                    // and the model stays free to orbit. Inventor's keyboard shortcuts wait until it closes.
                    while (dialog.Visible)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        // Sleeps until a message arrives, but never past 50 ms: a bare WaitMessage slept through the preview timer.
                        if (dialog.Visible) MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 50, 0x04FF);
                    }

                    if (dialog.Accepted && shown != null) { shown.End(); shown = null; last = dialog.Spec; }
                    clear();
                    interaction.Stop();
                }
            }
            catch (Exception ex) { Say(ex.Message); }
        }

        /// <summary>Redraws the model window, when there is one: with Inventor's Home tab in front there is not.</summary>
        void Refresh()
        {
            View view = app.ActiveView;
            if (view != null) view.Update();
        }

        [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint count, IntPtr handles, bool waitAll, uint milliseconds, uint wakeMask);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
        struct Rect { public int Left, Top, Right, Bottom; }

        sealed class Owner : System.Windows.Forms.IWin32Window { public IntPtr Handle { get; set; } }

        /// <summary>How the add-in speaks. A field so the live check can listen instead of clicking OK.</summary>
/// <summary>The whole of the last error a preview met, for whoever is looking into it.</summary>
        internal static string LastFailure = "";

                internal static Action<string> Say = text => System.Windows.Forms.MessageBox.Show(text, "Snap Fit XL");

        // ---- materials -------------------------------------------------------

        /// <summary>The part's own material first, then Inventor's thermoplastics, then the guide's presets.</summary>
        List<MaterialRow> Materials(PartDocument doc)
        {
            var rows = new List<MaterialRow>();
            try
            {
                MaterialRow own = Row((MaterialAsset)doc.ActiveMaterial, false);
                if (own != null) { own.Name = "Part: " + own.Name; rows.Add(own); }
            }
            catch { /* a part with no readable material still gets the lists below */ }
            try
            {
                foreach (AssetLibrary library in app.AssetLibraries)
                {
                    if (library.DisplayName != "Inventor Material Library") continue;
                    foreach (MaterialAsset material in library.MaterialAssets)
                    {
                        MaterialRow row = Row(material, true);
                        if (row != null) rows.Add(row);
                    }
                }
            }
            catch { /* library missing or renamed: the presets still work */ }
            rows.AddRange(MaterialData.Presets());
            return rows;
        }

        /// <summary>Inventor holds modulus and yield in kPa (ABS Plastic reads 2240000).</summary>
        static MaterialRow Row(MaterialAsset material, bool plasticsOnly)
        {
            double modulus = 0, yield = 0, nu = 0;
            string subclass = "";
            foreach (AssetValue value in material.PhysicalPropertiesAsset)
            {
                switch (value.Name)
                {
                    case "structural_Young_modulus": modulus = Convert.ToDouble(((dynamic)value).Value) / 1000; break;
                    case "structural_Minimum_yield_stress": yield = Convert.ToDouble(((dynamic)value).Value) / 1000; break;
                    case "structural_Poisson_ratio": nu = Convert.ToDouble(((dynamic)value).Value); break;
                    case "structural_subclass": subclass = Convert.ToString(((dynamic)value).Value); break;
                }
            }
            // Under 1 MPa is a placeholder (Inventor's "Generic"), not a material to size a joint with.
            if (modulus < 1 || (plasticsOnly && subclass != "Thermoplastic")) return null;
            return MaterialData.FromInventor(material.DisplayName, modulus, yield, nu);
        }

        // ---- geometry --------------------------------------------------------
        //
        // Every snap fit gets its own user parameters (Snap1_Length, ...). Sketches
        // are dimensioned from them, work features hang off the picked face and
        // edge, and so the part's own edits and a change in fx both carry through.

        /// <summary>The first "SnapN_" no parameter in this part uses yet.</summary>
        static string FreePrefix(PartComponentDefinition def)
        {
            for (int n = 1; ; n++)
            {
                string prefix = "Snap" + n + "_";
                bool used = false;
                foreach (Parameter p in def.Parameters) if (p.Name.StartsWith(prefix)) { used = true; break; }
                if (!used) return prefix;
            }
        }

        static void AddParameters(PartComponentDefinition def, SnapSpec spec)
        {
            spec.Prefix = FreePrefix(def);
            foreach (Param p in spec.Parameters())
                def.Parameters.UserParameters.AddByExpression(spec.Prefix + p.Name, p.Text, p.Unit);
        }

        static void Name(PartFeature feature, SnapSpec spec, string role)
        {
            try { feature.Name = spec.Prefix.TrimEnd('_') + " " + role; } catch { /* a clash keeps Inventor's name */ }
        }

        /// <summary>
        /// On a flat face, from the middle of one of its edges, or from a point on the face (a sketch point,
        /// work point or corner) with the edge only saying which way the snap fit is turned.
        /// </summary>
        void BuildOnFace(PartComponentDefinition def, SnapSpec spec, Face face, Edge edge, object point = null)
        {
            AddParameters(def, spec);

            // A plane square to the edge, one offset along the edge, and an axis standing
            // off the face: the sketch's origin and its "up".
            WorkPoint edgeMiddle = def.WorkPoints.AddByMidPoint(edge, false);
            WorkPlane square = def.WorkPlanes.AddByNormalToCurve(edge, edgeMiddle, false);
            edgeMiddle.Visible = false; square.Visible = false;
            WorkPoint mid = edgeMiddle;
            if (point != null)
            {
                // The same plane carried to the picked point, so the snap fit follows the point wherever it goes.
                mid = point as WorkPoint;
                if (mid == null) { mid = def.WorkPoints.AddByPoint(point, false); mid.Visible = false; }
                square = def.WorkPlanes.AddByPlaneAndPoint(square, mid, false);
                square.Visible = false;
            }
            WorkPlane plane = def.WorkPlanes.AddByPlaneAndOffset(square, spec.Prefix + "AlongEdge", false);
            WorkAxis upright = def.WorkAxes.AddByNormalToSurface(face, mid, false);
            plane.Visible = false; upright.Visible = false;

            // Local frame: e along the edge, n out of the face, d across the face.
            UnitVector along = square.Plane.Normal;
            double[] e = { along.X, along.Y, along.Z };
            double[] o = Xyz(mid.Point);
            double[] n = new double[3];
            face.Evaluator.GetNormalAtPoint(ref o, ref n);
            if (Math.Abs(Dot(e, n)) > 1e-6)
                throw new InvalidOperationException("That edge does not lie in the face you picked.");
            double[] d = Cross(n, e);
            // Across the face away from the edge. A picked point is measured the same way, unless it is on the edge itself.
            double[] inward = Minus(o, Xyz(edgeMiddle.Point));
            if (Math.Abs(Dot(d, inward)) < 1e-6) inward = Minus(Xyz(face.PointOnFace), o);
            if (Dot(d, inward) < 0) d = Scale(d, -1);
            o = Plus(o, Scale(e, spec.AlongEdge * Cm));

            Func<double, double, Point> place = (x, y) => At(Plus(o, Plus(Scale(d, x * Cm), Scale(n, y * Cm))));
            foreach (Solid solid in spec.Solids())
            {
                PlanarSketch sketch = def.Sketches.AddWithOrientation(plane, upright, true, false, mid, false);
                ExtrudeDefinition extrude = def.Features.ExtrudeFeatures.CreateExtrudeDefinition(
                    Draw(sketch, mid, solid, place),
                    solid.Cut ? PartFeatureOperationEnum.kCutOperation : PartFeatureOperationEnum.kJoinOperation);
                extrude.SetDistanceExtent(solid.Width.S, PartFeatureExtentDirectionEnum.kSymmetricExtentDirection);
                Name((PartFeature)def.Features.ExtrudeFeatures.Add(extrude), spec, solid.Name);
            }

            var skipped = new List<string>();
            foreach (Fillet fillet in spec.Fillets())
            {
                EdgeCollection edges = app.TransientObjects.CreateEdgeCollection();
                foreach (SurfaceBody body in def.SurfaceBodies)
                    foreach (Edge candidate in body.Edges)
                        if (Crosses(candidate, fillet, o, d, n, e, spec.Width / 2)) edges.Add(candidate);
                // ponytail: which corners exist is decided now. A root built flush with
                // the part's side has no outside corner to round, and does not gain a
                // fillet if it is later moved in from the edge: add that one by hand.
                if (edges.Count == 0) continue;
                try { Name((PartFeature)def.Features.FilletFeatures.AddSimple(edges, fillet.Radius.S), spec, fillet.Name); }
                catch { skipped.Add(fillet.Name.ToLower()); }
            }
            if (skipped.Count > 0)
                Say("Built without these fillets, which Inventor could not fit: " + string.Join(", ", skipped) + ".");
        }

        /// <summary>A straight edge running the snap fit's width through one of the fillet's corners.</summary>
        static bool Crosses(Edge edge, Fillet fillet, double[] o, double[] d, double[] n, double[] e, double halfWidth)
        {
            if (edge.GeometryType != CurveTypeEnum.kLineSegmentCurve) return false;
            double[] a = Scale(Minus(Xyz(edge.StartVertex.Point), o), 1 / Cm), b = Scale(Minus(Xyz(edge.StopVertex.Point), o), 1 / Cm);
            const double tol = 1e-4;
            if (Math.Abs(Dot(a, d) - Dot(b, d)) > tol || Math.Abs(Dot(a, n) - Dot(b, n)) > tol) return false;
            if (Math.Abs(Dot(a, e)) > halfWidth + tol || Math.Abs(Dot(b, e)) > halfWidth + tol) return false;
            foreach (Ex[] corner in fillet.Corners)
                if (Math.Abs(Dot(a, d) - corner[0].V) < tol && Math.Abs(Dot(a, n) - corner[1].V) < tol) return true;
            return false;
        }

        void BuildAnnular(PartComponentDefinition def, SnapSpec spec, Face face, Edge edge)
        {
            AddParameters(def, spec);
            var cylinder = (Cylinder)face.Geometry;
            double radius = cylinder.Radius;
            double[] axis = { cylinder.AxisVector.X, cylinder.AxisVector.Y, cylinder.AxisVector.Z };
            double[] end = Xyz((Point)((dynamic)edge.Geometry).Center);   // a Circle, or an Arc3d on a split face

            // The cylinder's own axis, a point on the picked rim, and the plane
            // through both: the bead follows the cylinder's size and its end.
            WorkAxis centre = def.WorkAxes.AddByRevolvedFace(face, false);
            WorkPoint rim = def.WorkPoints.AddByPoint(edge.StartVertex, false);
            WorkAxis through = def.WorkAxes.AddByLineAndPoint(centre, rim, false);
            WorkPlane plane = def.WorkPlanes.AddByTwoLines(centre, through, false);
            centre.Visible = false; rim.Visible = false; through.Visible = false; plane.Visible = false;

            // Along the axis into the cylinder, and radially out to the rim point.
            Box box = face.Evaluator.RangeBox;
            double[] middle = Scale(Plus(Xyz(box.MinPoint), Xyz(box.MaxPoint)), 0.5);
            if (Dot(Minus(middle, end), axis) < 0) axis = Scale(axis, -1);
            double[] toRim = Minus(Xyz(rim.Point), end);
            double[] radial = Scale(Minus(toRim, Scale(axis, Dot(toRim, axis))), 1 / radius);
            double[] on = Xyz(face.PointOnFace);
            double[] normal = new double[3];
            face.Evaluator.GetNormalAtPoint(ref on, ref normal);
            double[] outFromAxis = Minus(Minus(on, end), Scale(axis, Dot(Minus(on, end), axis)));
            double outward = Dot(normal, outFromAxis) > 0 ? 1 : -1;   // a shaft grows a bead outwards, a bore inwards

            Func<double, double, Point> place = (x, y) =>
                At(Plus(end, Plus(Scale(axis, x * Cm), Scale(radial, radius + outward * y * Cm))));
            PlanarSketch sketch = def.Sketches.AddWithOrientation(plane, centre, true, true, rim, false);
            Profile bead = Draw(sketch, rim, new Solid { Outline = spec.Outline() }, place);
            Name((PartFeature)def.Features.RevolveFeatures.AddFull(bead, centre, PartFeatureOperationEnum.kJoinOperation), spec, "Bead");

            // The figures need to know which part carries the bead: say so if the pick disagrees with the tick.
            if ((outward < 0) != spec.BeadInBore)
                Say("The bead was built " + (outward < 0 ? "in a bore" : "on a shaft") + ", but the figures were worked for one "
                    + (spec.BeadInBore ? "in a bore" : "on a shaft") + ". Change that tick and read them again.");

            double diameter = 2 * radius / Cm;
            if (Math.Abs(diameter - spec.L1) > 0.01 * spec.L1)
                Say("Bead built on a " + diameter.ToString("0.##") + " mm diameter. The strain and forces in the dialog were for "
                    + spec.L1.ToString("0.##") + " mm, so run them again with the real diameter.");
        }

        /// <summary>
        /// Draws the shape and constrains it fully: axis-aligned lines are made
        /// horizontal or vertical, and each distinct x and y is dimensioned once
        /// with the expression it was computed from.
        ///
        /// Heights are dimensioned from the projected origin. Positions across are
        /// dimensioned from a datum point a fixed 100 mm behind it, because "in
        /// from the edge" is usually 0 and can go negative, and a sketch dimension
        /// can be neither: measured from the datum it is 100 mm + x, which stays
        /// positive and keeps its side however the parameter is later changed.
        /// </summary>
        Profile Draw(PlanarSketch sketch, WorkPoint originPoint, Solid solid, Func<double, double, Point> place)
        {
            const double Behind = 100;
            var origin = (SketchPoint)sketch.AddByProjectingEntity(originPoint);
            SketchPoint datum = sketch.SketchPoints.Add(sketch.ModelToSketchSpace(place(-Behind, 0)), false);
            sketch.GeometricConstraints.AddHorizontalAlign(origin, datum);
            Dimension(sketch, origin, datum, Ex.Mm(Behind), true);
            Action<SketchPoint, Ex> across = (point, x) => Dimension(sketch, datum, point, Ex.Mm(Behind) + x, true);
            Action<SketchPoint, Ex> up = (point, y) =>
            {
                if (y.IsZero) sketch.GeometricConstraints.AddHorizontalAlign(origin, point);
                else Dimension(sketch, origin, point, y, false);
            };

            if (solid.Circle != null)
            {
                SketchCircle circle = sketch.SketchCircles.AddByCenterRadius(
                    sketch.ModelToSketchSpace(place(solid.Circle[0].V, solid.Circle[1].V)), solid.Circle[2].V * Cm);
                across(circle.CenterSketchPoint, solid.Circle[0]);
                up(circle.CenterSketchPoint, solid.Circle[1]);
                Point2d c = circle.CenterSketchPoint.Geometry;
                sketch.DimensionConstraints.AddDiameter((SketchEntity)circle,
                    app.TransientGeometry.CreatePoint2d(c.X + 0.3, c.Y + 0.3), false).Parameter.Expression = "2 ul * (" + solid.Circle[2].S + ")";
                return sketch.Profiles.AddForSolid();
            }

            List<Ex[]> p = solid.Outline;
            int count = p.Count;
            var points = new SketchPoint[count];
            var lines = new SketchLine[count];
            lines[0] = sketch.SketchLines.AddByTwoPoints(
                sketch.ModelToSketchSpace(place(p[0][0].V, p[0][1].V)), sketch.ModelToSketchSpace(place(p[1][0].V, p[1][1].V)));
            points[0] = lines[0].StartSketchPoint; points[1] = lines[0].EndSketchPoint;
            for (int i = 2; i < count; i++)
            {
                lines[i - 1] = sketch.SketchLines.AddByTwoPoints(points[i - 1], sketch.ModelToSketchSpace(place(p[i][0].V, p[i][1].V)));
                points[i] = lines[i - 1].EndSketchPoint;
            }
            lines[count - 1] = sketch.SketchLines.AddByTwoPoints(points[count - 1], points[0]);

            // Corners joined by a vertical line share an x, by a horizontal one a y.
            int[] sameX = new int[count], sameY = new int[count];
            for (int i = 0; i < count; i++) sameX[i] = sameY[i] = i;
            for (int i = 0; i < count; i++)
            {
                int j = (i + 1) % count;
                if (p[i][0].S == p[j][0].S) { sketch.GeometricConstraints.AddVertical((SketchEntity)lines[i]); Join(sameX, i, j); }
                else if (p[i][1].S == p[j][1].S) { sketch.GeometricConstraints.AddHorizontal((SketchEntity)lines[i]); Join(sameY, i, j); }
            }
            for (int i = 0; i < count; i++)
            {
                if (Find(sameX, i) == i) across(points[i], p[i][0]);
                if (Find(sameY, i) == i) up(points[i], p[i][1]);
            }
            return sketch.Profiles.AddForSolid();
        }

        static int Find(int[] group, int i) { while (group[i] != i) i = group[i]; return i; }
        static void Join(int[] group, int i, int j) { group[Find(group, i)] = Find(group, j); }

        void Dimension(PlanarSketch sketch, SketchPoint from, SketchPoint to, Ex value, bool horizontal)
        {
            Point2d a = from.Geometry, b = to.Geometry;
            sketch.DimensionConstraints.AddTwoPointDistance(from, to,
                horizontal ? DimensionOrientationEnum.kHorizontalDim : DimensionOrientationEnum.kVerticalDim,
                app.TransientGeometry.CreatePoint2d((a.X + b.X) / 2 + (horizontal ? 0 : 0.3), (a.Y + b.Y) / 2 + (horizontal ? 0.3 : 0)), false)
                .Parameter.Expression = value.S;
        }

        // ---- vectors ---------------------------------------------------------

        Point At(double[] p) { return app.TransientGeometry.CreatePoint(p[0], p[1], p[2]); }
        static double[] Xyz(Point p) { return new[] { p.X, p.Y, p.Z }; }
        static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
        static double[] Plus(double[] a, double[] b) { return new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] }; }
        static double[] Minus(double[] a, double[] b) { return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] }; }
        static double[] Scale(double[] a, double k) { return new[] { a[0] * k, a[1] * k, a[2] * k }; }

        static double[] Cross(double[] a, double[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }
    }
}

// dotnet run --project addin/SnapFit/live
// Builds every joint type in a running Inventor, in invisible parts that are
// closed unsaved, and holds the volume each adds to what its sketch says.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Inventor;
using SnapFit;

static class Program
{
    [DllImport("ole32.dll")] static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string id, out Guid clsid);
    [DllImport("oleaut32.dll", PreserveSig = false)] static extern void GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object obj);

    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static Inventor.Application app;
    static SnapFitAddIn addin = new SnapFitAddIn();
    static int failures;

    static void Check(string what, bool ok, string detail = "")
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what + (detail == "" ? "" : "  " + detail));
        if (!ok) failures++;
    }

    static readonly List<string> said = new List<string>();

    [STAThread]
    static int Main()
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);   // as Inventor is, so the panel is as sharp here as there
        if (System.Environment.GetCommandLineArgs().Length > 2) { Shots(System.Environment.GetCommandLineArgs()[2]); return 0; }
        Guid clsid; CLSIDFromProgID("Inventor.Application", out clsid);
        object running; GetActiveObject(ref clsid, IntPtr.Zero, out running);
        app = (Inventor.Application)running;
        typeof(SnapFitAddIn).GetField("app", Hidden).SetValue(addin, app);
        typeof(SnapFitAddIn).GetField("Say", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, (Action<string>)(text => said.Add(text)));

        if (System.Environment.GetCommandLineArgs().Length > 1) { ByHand(); return 0; }
        PreviewThenKeep();
        foreach (SnapType type in new[] { SnapType.Cantilever, SnapType.U, SnapType.L, SnapType.Loop, SnapType.Torsion })
            foreach (bool flip in new[] { false, true })
                OnBlock(new SnapSpec { Type = type, FromEdge = 15, AlongEdge = 4, Flip = flip });
        OnBlock(new SnapSpec { Type = SnapType.Cantilever, Taper = true, FromEdge = 15 }, "tapered ");
        OnBlock(new SnapSpec { Type = SnapType.U, HookIn = true, Gap = 4, FromEdge = 15 }, "hook-in ");
        foreach (SnapType type in new[] { SnapType.Cantilever, SnapType.U, SnapType.L, SnapType.Torsion })
            OnBlock(new SnapSpec { Type = type, Ext = 2, FromEdge = 15 }, "extended ");
        OnPoint();
        FlushWithTheEdge();
        OnBlock(new SnapSpec { Type = SnapType.L, FromEdge = 2, Flip = true, L2 = 14 }, "overhanging ");
        OnCylinder(false);
        OnCylinder(true);
        Materials();
        Console.WriteLine(failures == 0 ? "all ok" : failures + " failed");
        return failures;
    }

    static PartDocument NewPart()
    {
        said.Clear();
        return (PartDocument)app.Documents.Add(DocumentTypeEnum.kPartDocumentObject, "", false);
    }

    static void Set(PartComponentDefinition def, string name, string expression)
    {
        foreach (Parameter p in def.Parameters) if (p.Name == name) { p.Expression = expression; return; }
        def.Parameters.UserParameters.AddByExpression(name, expression, expression.EndsWith("deg") ? "deg" : "mm");
    }

    static double Area(List<double[]> p)
    {
        double twice = 0;
        for (int i = 0; i < p.Count; i++) twice += p[i][0] * p[(i + 1) % p.Count][1] - p[(i + 1) % p.Count][0] * p[i][1];
        return Math.Abs(twice / 2);
    }

    /// <summary>An 80 x 60 block whose height is the parameter BlockH, and a snap fit on its top face.</summary>
    static PartComponentDefinition Block(PartDocument doc, SnapSpec spec)
    {
        Face top; Edge front;
        PartComponentDefinition def = Base(doc, out top, out front);
        typeof(SnapFitAddIn).GetMethod("BuildOnFace", Hidden).Invoke(addin, new object[] { def, spec, top, front, null });
        return def;
    }

    static PartComponentDefinition Base(PartDocument doc, out Face top, out Edge front)
    {
        PartComponentDefinition def = doc.ComponentDefinition;
        TransientGeometry tg = app.TransientGeometry;
        Set(def, "BlockH", "10 mm");
        PlanarSketch sketch = def.Sketches.Add(def.WorkPlanes[3], false);
        sketch.SketchLines.AddAsTwoPointRectangle(tg.CreatePoint2d(0, 0), tg.CreatePoint2d(8, 6));
        ExtrudeDefinition e = def.Features.ExtrudeFeatures.CreateExtrudeDefinition(sketch.Profiles.AddForSolid(), PartFeatureOperationEnum.kNewBodyOperation);
        e.SetDistanceExtent("BlockH", PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        def.Features.ExtrudeFeatures.Add(e);

        top = null; front = null;
        foreach (Face f in def.SurfaceBodies[1].Faces)
            if (f.SurfaceType == SurfaceTypeEnum.kPlaneSurface && Math.Abs(f.PointOnFace.Z - 1) < 1e-6) top = f;
        foreach (Edge edge in top.Edges)
            if (Math.Abs(edge.StartVertex.Point.Y) < 1e-6 && Math.Abs(edge.StopVertex.Point.Y) < 1e-6) front = edge;
        return def;
    }

    /// <summary>Placed on a point: a work point at the edge's middle gives what the edge alone gives, a sketch point elsewhere the same solid moved, and it follows that point.</summary>
    static void OnPoint()
    {
        PartDocument doc = NewPart();
        try
        {
            var spec = new SnapSpec { Type = SnapType.Cantilever, FromEdge = 15 };
            PartDocument plain = NewPart();
            double byEdge = Added(Block(plain, spec));
            plain.Close(true);

            Face top; Edge front;
            PartComponentDefinition def = Base(doc, out top, out front);
            MethodInfo build = typeof(SnapFitAddIn).GetMethod("BuildOnFace", Hidden);
            WorkPoint middle = def.WorkPoints.AddByMidPoint(front, false);
            build.Invoke(addin, new object[] { def, spec, top, front, middle });
            string why;
            Check("on a work point at the edge's middle it equals one placed by the edge", Math.Abs(Added(def) - byEdge) < 1e-6 && Healthy(def, out why), Added(def) + " vs " + byEdge);
            doc.Close(true);

            doc = NewPart();
            def = Base(doc, out top, out front);
            PlanarSketch marks = def.Sketches.Add(top, false);
            SketchPoint spot = marks.SketchPoints.Add(marks.ModelToSketchSpace(app.TransientGeometry.CreatePoint(5, 3, 1)), false);
            marks.DimensionConstraints.AddTwoPointDistance(marks.SketchPoints.Add(marks.ModelToSketchSpace(app.TransientGeometry.CreatePoint(0, 3, 1)), false), spot,
                DimensionOrientationEnum.kAlignedDim, marks.ModelToSketchSpace(app.TransientGeometry.CreatePoint(2, 4, 1)), false).Parameter.Name = "SpotX";
            build.Invoke(addin, new object[] { def, new SnapSpec { Type = SnapType.Cantilever }, top, front, spot });
            Check("on a sketch point it is the same solid, standing on the face", Math.Abs(Added(def) - byEdge) < 1e-6 && def.SurfaceBodies.Count == 1, Added(def) + " vs " + byEdge);
            Set(def, "SpotX", "30 mm");
            doc.Update();
            Check("it follows the sketch point when that moves", Math.Abs(Added(def) - byEdge) < 1e-6 && def.SurfaceBodies.Count == 1 && Math.Abs(def.SurfaceBodies[1].RangeBox.MaxPoint.X - 8) < 1e-6, Added(def) + " vs " + byEdge);
        }
        catch (Exception ex) { Check("placed on a point", false, (ex.InnerException ?? ex).Message); }
        finally { doc.Close(true); }
    }

    /// <summary>What the dialog's preview does: build, undo, build again on the same picked face and edge, keep.</summary>
    static void PreviewThenKeep()
    {
        PartDocument doc = NewPart();
        try
        {
            Face top; Edge front;
            PartComponentDefinition def = Base(doc, out top, out front);
            MethodInfo build = typeof(SnapFitAddIn).GetMethod("BuildOnFace", Hidden);
            Transaction first = app.TransactionManager.StartTransaction((_Document)doc, "Snap Fit");
            build.Invoke(addin, new object[] { def, new SnapSpec { Type = SnapType.U, FromEdge = 15 }, top, front, null });
            first.Abort();
            Check("an abandoned preview leaves the part as it was", Math.Abs(Added(def)) < 1e-6 && def.Parameters.UserParameters.Count == 1, Added(def) + " mm3");
            Transaction second = app.TransactionManager.StartTransaction((_Document)doc, "Snap Fit");
            build.Invoke(addin, new object[] { def, new SnapSpec { Type = SnapType.Cantilever, FromEdge = 15 }, top, front, null });
            second.End();
            double kept = Added(def);
            PartDocument fresh = NewPart();
            double direct = Added(Block(fresh, new SnapSpec { Type = SnapType.Cantilever, FromEdge = 15 }));
            fresh.Close(true);
            string why;
            Check("a snap fit kept after a preview equals one built directly", Math.Abs(kept - direct) < 1e-6 && Healthy(def, out why), kept + " vs " + direct);
        }
        catch (Exception ex) { Check("preview then keep", false, (ex.InnerException ?? ex).Message); }
        finally { doc.Close(true); }
    }

    /// <summary>shots &lt;folder&gt;: the panel for every joint type, drawn to PNG files without touching Inventor's window.</summary>
    static void Shots(string folder)
    {
        System.Windows.Forms.Application.EnableVisualStyles();
        var shown = new Dictionary<string, SnapSpec>();
        foreach (SnapType type in Enum.GetValues(typeof(SnapType))) shown[type.ToString()] = new SnapSpec { Type = type };
        shown["U-in-ext"] = new SnapSpec { Type = SnapType.U, HookIn = true, Ext = 2, Gap = 4 };
        shown["Cantilever-ext"] = new SnapSpec { Type = SnapType.Cantilever, Ext = 3 };
        shown["Annular-clear"] = new SnapSpec { Type = SnapType.Annular, L1 = 20, Hook = 0.3, Clearance = 0.2 };
        shown["L-ext"] = new SnapSpec { Type = SnapType.L, Ext = 3 };
        foreach (var one in shown)
            using (var dialog = new SnapFitDialog(one.Value, MaterialData.Presets(), true))
            {
                dialog.Location = new System.Drawing.Point(-4000, -4000);
                dialog.Show();
                System.Windows.Forms.Application.DoEvents();
                using (var picture = new System.Drawing.Bitmap(dialog.Width, dialog.Height))
                {
                    dialog.DrawToBitmap(picture, new System.Drawing.Rectangle(0, 0, dialog.Width, dialog.Height));
                    picture.Save(System.IO.Path.Combine(folder, one.Key + ".png"));
                }
            }
    }

    /// <summary>--dialog: the real command on a visible block, to be driven by hand. Closed unsaved afterwards.</summary>
    static void ByHand()
    {
        var doc = (PartDocument)app.Documents.Add(DocumentTypeEnum.kPartDocumentObject, "", true);
        try
        {
            Face top; Edge front;
            PartComponentDefinition def = Base(doc, out top, out front);
            PlanarSketch marks = def.Sketches.Add(top, false);   // a point in the middle of the face, to try placing on
            marks.SketchPoints.Add(marks.ModelToSketchSpace(app.TransientGeometry.CreatePoint(4, 3, 1)), true);
            app.ActiveView.GoHome();
            typeof(SnapFitAddIn).GetMethod("OnExecute", Hidden).Invoke(addin, new object[] { null });
            Console.WriteLine("added " + Added(doc.ComponentDefinition).ToString("0.###") + " mm3; said: " + string.Join(" | ", said));
            Console.WriteLine("last failure: " + typeof(SnapFitAddIn).GetField("LastFailure", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null));
            if (System.Environment.GetCommandLineArgs().Length > 2) System.Threading.Thread.Sleep(8000);
        }
        finally { doc.Close(true); }
    }

    static double Added(PartComponentDefinition def, double blockHeight = 10) { return def.MassProperties.Volume * 1000 - 80 * 60 * blockHeight; }

    static bool Healthy(PartComponentDefinition def, out string why)
    {
        why = "";
        foreach (PartFeature f in def.Features)
            if (f.HealthStatus != HealthStatusEnum.kUpToDateHealth) why += f.Name + " " + f.HealthStatus + "; ";
        foreach (PlanarSketch s in def.Sketches)
            if (s.Name != "Sketch1" && s.ConstraintStatus != ConstraintStatusEnum.kFullyConstrainedConstraintStatus) why += s.Name + " " + s.ConstraintStatus + "; ";
        return why == "";
    }

    /// <summary>What the sketches and fillets say the snap fit weighs, for the shapes simple enough to say.</summary>
    static double Want(SnapSpec spec, int roots)
    {
        double v = 0, k = 1 - Math.PI / 4;
        foreach (Solid s in spec.Solids()) v += (s.Cut ? -1 : 1) * Area(s.Outline.ConvertAll(q => new[] { q[0].V, q[1].V })) * s.Width.V;
        foreach (Fillet f in spec.Fillets())
            v += (f.Name == "Root" ? roots : f.Name == "Bend inside" ? 2 : -2) * k * f.Radius.V * f.Radius.V * spec.Width;
        return v;
    }

    static SnapSpec Edited(SnapSpec a)
    {
        SnapSpec b = a.Clone();
        b.T = 1.6; b.Gap = 3.4; b.L1 = a.L1 * 1.1; b.L2 = a.L2 + 1; b.Hook = 1.2; b.Width = 8;
        b.FromEdge = a.FromEdge + 3; b.AlongEdge = -6; b.LeadDeg = 35; b.ReturnDeg = 60; b.Root = 0.9;
        return b;
    }

    static void OnBlock(SnapSpec spec, string label = "")
    {
        string name = label + spec.Type + (spec.Flip ? " flipped" : "");
        PartDocument doc = NewPart(), fresh = null;
        try
        {
            PartComponentDefinition def = Block(doc, spec);
            double added = Added(def);
            string why;
            Check(name + " is one healthy body, every sketch fully constrained", Healthy(def, out why) & def.SurfaceBodies.Count == 1, why);
            Check(name + " fitted every fillet", said.Count == 0, string.Join(" | ", said));
            if (spec.Type != SnapType.Torsion && !spec.Taper)
            {
                double want = Want(spec, spec.Type == SnapType.L ? 3 : 2);
                Check(name + " adds the volume its sketch and fillets say", Math.Abs(added - want) < 1e-4 * want,
                    added.ToString("0.000") + " vs " + want.ToString("0.000") + " mm3");
            }

            // Raise the face it stands on: the snap fit has to go up with it, unchanged.
            Set(def, "BlockH", "14 mm");
            doc.Update();
            Check(name + " rides up with the face it stands on",
                Math.Abs(Added(def, 14) - added) < 1e-6 * added && Healthy(def, out why), Added(def, 14).ToString("0.000") + " mm3 " + why);

            // Change every parameter in fx: the result has to be what building it that size gives.
            SnapSpec edited = Edited(spec);
            foreach (Param p in edited.Parameters()) Set(def, spec.Prefix + p.Name, p.Text);
            doc.Update();
            fresh = NewPart();
            double rebuilt = Added(Block(fresh, edited));
            Check(name + " edited in fx matches one built at that size",
                Math.Abs(Added(def, 14) - rebuilt) < 1e-6 * rebuilt && Healthy(def, out why) && def.SurfaceBodies.Count == 1,
                Added(def, 14).ToString("0.000") + " vs " + rebuilt.ToString("0.000") + " mm3 " + why);
        }
        catch (Exception ex) { Check(name + " builds", false, (ex.InnerException ?? ex).Message); }
        finally { doc.Close(true); if (fresh != null) fresh.Close(true); }
    }

    /// <summary>"In from the edge" left at 0 is the common case, and a zero dimension is the awkward one.</summary>
    static void FlushWithTheEdge()
    {
        PartDocument doc = NewPart(), fresh = null;
        try
        {
            var spec = new SnapSpec { Type = SnapType.U };
            PartComponentDefinition def = Block(doc, spec);
            string why;
            Check("U flush with the edge is healthy and fully constrained", Healthy(def, out why) && def.SurfaceBodies.Count == 1, why);
            Set(def, spec.Prefix + "FromEdge", "5 mm");
            doc.Update();
            fresh = NewPart();
            // Built flush there was no outside root corner to round, so it has one root fillet where a fresh one has two.
            double rebuilt = Added(Block(fresh, new SnapSpec { Type = SnapType.U, FromEdge = 5 })) - (1 - Math.PI / 4) * spec.Root * spec.Root * spec.Width;
            Check("U built flush can be moved in from the edge afterwards", Math.Abs(Added(def) - rebuilt) < 1e-6 * rebuilt && Healthy(def, out why),
                Added(def).ToString("0.000") + " vs " + rebuilt.ToString("0.000") + " mm3 " + why);
        }
        catch (Exception ex) { Check("U flush with the edge builds", false, (ex.InnerException ?? ex).Message); }
        finally { doc.Close(true); if (fresh != null) fresh.Close(true); }
    }

    static void OnCylinder(bool bore)
    {
        PartDocument doc = NewPart();
        string name = bore ? "Annular bead in a bore" : "Annular bead on a shaft";
        try
        {
            PartComponentDefinition def = doc.ComponentDefinition;
            TransientGeometry tg = app.TransientGeometry;
            // A 20 mm shaft 30 long; the bore version has a 14 mm hole down it. Both sizes are parameters.
            Set(def, "ShaftD", "20 mm"); Set(def, "BoreD", "14 mm"); Set(def, "ShaftL", "30 mm");
            foreach (string size in bore ? new[] { "ShaftD", "BoreD" } : new[] { "ShaftD" })
            {
                PlanarSketch sketch = def.Sketches.Add(def.WorkPlanes[3], false);
                SketchCircle circle = sketch.SketchCircles.AddByCenterRadius(tg.CreatePoint2d(0, 0), size == "ShaftD" ? 1 : 0.7);
                sketch.GeometricConstraints.AddGround((SketchEntity)circle.CenterSketchPoint);
                sketch.DimensionConstraints.AddDiameter((SketchEntity)circle, tg.CreatePoint2d(1.5, 1.5), false).Parameter.Expression = size;
                ExtrudeDefinition e = def.Features.ExtrudeFeatures.CreateExtrudeDefinition(sketch.Profiles.AddForSolid(),
                    size == "ShaftD" ? PartFeatureOperationEnum.kNewBodyOperation : PartFeatureOperationEnum.kCutOperation);
                e.SetDistanceExtent("ShaftL", PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
                def.Features.ExtrudeFeatures.Add(e);
            }
            double radius = bore ? 0.7 : 1;
            Face wall = null; Edge rim = null;
            foreach (Face f in def.SurfaceBodies[1].Faces)
                if (f.SurfaceType == SurfaceTypeEnum.kCylinderSurface && Math.Abs(((Cylinder)f.Geometry).Radius - radius) < 1e-6) wall = f;
            foreach (Edge edge in wall.Edges)
                if (Math.Abs(edge.StartVertex.Point.Z - 3) < 1e-6) rim = edge;

            var spec = new SnapSpec { BeadInBore = bore, Type = SnapType.Annular, L1 = radius * 20, FromEdge = 5, Gap = 1, Hook = 0.8, ReturnDeg = 45 };
            Func<double> solid = () => def.MassProperties.Volume * 1000;
            double before = solid();
            typeof(SnapFitAddIn).GetMethod("BuildAnnular", Hidden).Invoke(addin, new object[] { def, spec, wall, rim });

            // Pappus: the trapezoid's area times the distance its centroid travels.
            Func<SnapSpec, double, double> pappus = (s, r) =>
            {
                List<double[]> p = s.Profile();
                double a = p[1][0] - p[0][0], b = p[2][0] - p[3][0], h = s.Hook;
                double centroid = h * (a + 2 * b) / (3 * (a + b));
                return Area(p) * 2 * Math.PI * (r + (bore ? -centroid : centroid));
            };
            string why;
            Check(name + " adds the volume Pappus says", Math.Abs(solid() - before - pappus(spec, radius * 10)) < 1e-4 * pappus(spec, radius * 10),
                (solid() - before).ToString("0.000") + " vs " + pappus(spec, radius * 10).ToString("0.000") + " mm3");
            Check(name + " is one healthy body, sketch fully constrained", Healthy(def, out why) && def.SurfaceBodies.Count == 1, why);

            // Resize and lengthen the cylinder: the bead has to stay on its surface, the same distance from the end.
            string grown = bore ? "BoreD" : "ShaftD";
            Set(def, grown, bore ? "16 mm" : "24 mm"); Set(def, "ShaftL", "40 mm");
            doc.Update();
            double tube = Math.PI * 40 * (bore ? 100 - 64 : 144);
            double newRadius = bore ? 8 : 12;
            Check(name + " follows the cylinder when it is resized and lengthened",
                Math.Abs(solid() - tube - pappus(spec, newRadius)) < 1e-4 * pappus(spec, newRadius) && Healthy(def, out why),
                (solid() - tube).ToString("0.000") + " vs " + pappus(spec, newRadius).ToString("0.000") + " mm3 " + why);
            Check(name + " is still measured from the end", Math.Abs(def.RangeBox.MaxPoint.Z - 4) < 1e-6);

            SnapSpec edited = spec.Clone();
            edited.Hook = 1.1; edited.Gap = 2; edited.FromEdge = 8; edited.LeadDeg = 25; edited.ReturnDeg = 60;
            foreach (Param p in edited.Parameters()) Set(def, spec.Prefix + p.Name, p.Text);
            doc.Update();
            Check(name + " edited in fx is the bead those numbers describe",
                Math.Abs(solid() - tube - pappus(edited, newRadius)) < 1e-4 * pappus(edited, newRadius) && Healthy(def, out why),
                (solid() - tube).ToString("0.000") + " vs " + pappus(edited, newRadius).ToString("0.000") + " mm3 " + why);
        }
        catch (Exception ex) { Check(name + " builds", false, (ex.InnerException ?? ex).Message); }
        finally { doc.Close(true); }
    }

    static void Materials()
    {
        PartDocument doc = NewPart();
        try
        {
            // A COM picture cannot cross processes, so only the conversion is checked here, not Inventor taking it.
            Check("the button icon converts to a COM picture",
                typeof(SnapFitAddIn).GetMethod("Icon", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { 32 }) != null);

            var rows = (List<MaterialRow>)typeof(SnapFitAddIn).GetMethod("Materials", Hidden).Invoke(addin, new object[] { doc });
            Check("a part on the placeholder Generic material offers no part row", !rows[0].Name.StartsWith("Part: "), rows[0].Name);
            doc.ActiveMaterial = (Asset)((dynamic)app.AssetLibraries)["Inventor Material Library"].MaterialAssets["ABS Plastic"];
            rows = (List<MaterialRow>)typeof(SnapFitAddIn).GetMethod("Materials", Hidden).Invoke(addin, new object[] { doc });
            Check("the part's own material comes first", rows[0].Name == "Part: ABS Plastic" && Math.Abs(rows[0].E - 2240) < 1, rows[0].Name + " " + rows[0].E);
            MaterialRow abs = rows.Find(r => r.Name == "ABS Plastic");
            Check("Inventor's ABS Plastic reads 2240 MPa", abs != null && Math.Abs(abs.E - 2240) < 1, abs == null ? "missing" : abs.E + " MPa, nu " + abs.Nu);
            Check("metals are left out", rows.Find(r => r.Name == "Steel, Mild") == null);
            foreach (SnapType type in Enum.GetValues(typeof(SnapType)))
                using (var dialog = new SnapFitDialog(new SnapSpec { Type = type }, rows))
                {
                    dialog.CreateControl();
                    Check("dialog opens on " + type + " with valid numbers", dialog.Spec.Type == type && dialog.Spec.Validate() == null);
                }
            Console.WriteLine("     " + rows.Count + " materials: " + string.Join(", ", rows.ConvertAll(r => r.Name + " " + r.E.ToString("0") + "/" + r.StrainPct + "%")));
        }
        catch (Exception ex) { Check("materials read", false, (ex.InnerException ?? ex).Message); }
        finally { doc.Close(true); }
    }
}

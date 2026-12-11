// Geometry and joint maths for the snap fits. No Inventor types in here, so
// check/ can run it with no CAD seat.
//
// "The guide" throughout is Bayer's "Snap-Fit Joints for Plastics - A Design Guide".
using System;
using System.Collections.Generic;
using System.Globalization;

namespace SnapFit
{
    public enum SnapType { Cantilever, U, L, Loop, Annular, Torsion }

    /// <summary>
    /// A length that knows how it was worked out: its value in mm, and the same
    /// thing as an Inventor expression over the snap fit's parameters. The outline
    /// is computed once in these, so the sketch dimensions and the numbers the
    /// checks see cannot drift apart.
    /// </summary>
    public struct Ex
    {
        public readonly double V;
        public readonly string S;
        public Ex(double v, string s) { V = v; S = s; }

        static string N(double v) { return v.ToString("0.############", CultureInfo.InvariantCulture); }
        public static Ex Mm(double v) { return new Ex(v, N(v) + " mm"); }
        public static Ex Num(double v) { return new Ex(v, N(v) + " ul"); }
        public static readonly Ex Zero = Mm(0);
        public bool IsZero { get { return S == "0 mm"; } }

        public static Ex operator +(Ex a, Ex b)
        {
            return a.IsZero ? b : b.IsZero ? a : new Ex(a.V + b.V, a.S + " + " + b.S);
        }
        public static Ex operator -(Ex a, Ex b)
        {
            return b.IsZero ? a : new Ex(a.V - b.V, a.S + " - (" + b.S + ")");
        }
        public static Ex operator *(Ex a, Ex b) { return new Ex(a.V * b.V, "(" + a.S + ") * (" + b.S + ")"); }
        public static Ex operator /(Ex a, Ex b) { return new Ex(a.V / b.V, "(" + a.S + ") / (" + b.S + ")"); }
        public static Ex Max(Ex a, Ex b) { return new Ex(Math.Max(a.V, b.V), "max(" + a.S + "; " + b.S + ")"); }
    }

    /// <summary>One sketch and the feature made from it.</summary>
    public sealed class Solid
    {
        public string Name;
        public List<Ex[]> Outline;   // closed polygon, or
        public Ex[] Circle;          // centre x, centre y, radius
        public Ex Width;             // extruded symmetrically about the sketch plane
        public bool Cut;
    }

    /// <summary>Edges to round, found by where they cross the sketch plane.</summary>
    public sealed class Fillet
    {
        public string Name;
        public List<Ex[]> Corners;
        public Ex Radius;
    }

    /// <summary>A user parameter the snap fit is driven by.</summary>
    public sealed class Param
    {
        public string Name, Text, Unit;
    }

    /// <summary>Everything the dialog collects. Lengths in mm, angles in degrees, E in MPa.</summary>
    public sealed class SnapSpec
    {
        public SnapType Type = SnapType.U;

        // What each means depends on the type; SnapFitDialog labels them, and
        // Names is what each is called as an Inventor parameter.
        //            T               L1                    L2                 Gap
        // Cantilever beam thickness  beam length           -                  -
        // U          leg thickness   outer height          return leg length  gap between legs
        // L          arm thickness   clearance under arm   arm length         -
        // Loop       strap thickness overall height        -                  post / bar size
        // Annular    wall thickness  joint diameter        -                  bead land length
        // Torsion    bar radius      bar length, each side lever arm to hook  lever thickness
        public double T = 1.5, L1 = 15, L2 = 10, Gap = 3;
        static readonly string[][] Names =
        {
            new[] { "Thickness", "Length", null, null },
            new[] { "Thickness", "Height", "ReturnLeg", "Gap" },
            new[] { "Thickness", "Clearance", "ArmLength", null },
            new[] { "Thickness", "Height", null, "PostSize" },
            new[] { null, null, null, "Land" },             // wall and diameter only feed the figures
            new[] { "BarRadius", "BarLength", "LeverArm", "LeverThickness" },
        };

        public double Hook = 1;      // undercut, which is also the deflection needed to assemble
        public double Width = 6;     // along the picked edge (the loop's window, the torsion lever)
        public double LeadDeg = 30, ReturnDeg = 90;
        public double FromEdge, AlongEdge;
        public double Root = 0.75;   // fillet where the beam meets the part; HP suggests half the thickness
        public bool Flip;
        public bool Taper;      // cantilever: thickness runs down to T/2 at the hook (the guide's design 2)
        public bool Remote;     // annular: bead further than 1.8.sqrt(d.t) from the end, forces x3
        public bool Inner;      // annular: the elastic part is the hollow shaft, not the hub round it
        public bool TwoBars = true;   // torsion: a bar each side of the lever
        // Annular, for the figures only (the bead is modelled at the height asked for either way):
        public double Clearance;   // how much bigger the bore is than the shaft, on diameter, before the bead
        public bool BeadInBore;    // the bead stands in the hub's bore rather than on the shaft
        public bool BothFlex;      // the mating part is about as flexible: each takes half the interference
        public bool HookIn;     // U: the hook faces the main leg, into the gap, instead of away from it
        public double Ext;      // how far the beam carries on past the hook (a tab to release it by); 0 for none

        /// <summary>Where the last outline put the hook: the foot of its return ramp, its tip, the foot of its lead-in ramp.</summary>
        public Ex[][] HookAt = new Ex[3][];
        /// <summary>The two ends of the extension along the beam's surface in the last outline, or null when there is none.</summary>
        public Ex[][] ExtAt;

        public string MaterialName;
        public double E = 2300, StrainAllow = 0.02, Mu = 0.5, Nu = 0.35;
        public bool Repeated;   // taken apart and rejoined often: the guide allows 60 % of the strain

        /// <summary>Goes in front of every parameter name, "Snap3_" say, so two snap fits in one part do not collide.</summary>
        public string Prefix = "";

        /// <summary>
        /// Annular: what the guide calls the undercut y, which is on diameter (its example has a 1 mm bead as
        /// "y = 2 x 1 mm"). A bead of radial height h makes the crest 2h across the diameter bigger (or the bore
        /// smaller); whatever clearance the two parts start with comes off that.
        /// </summary>
        public double Interference { get { return 2 * Hook - Clearance; } }
        double ShaftDiameter { get { return BeadInBore ? L1 - Clearance : L1; } }   // L1 is the surface the bead stands on
        double BoreDiameter { get { return BeadInBore ? L1 : L1 + Clearance; } }
        /// <summary>The diameter of the part that stretches or squeezes to let the bead by.</summary>
        public double FlexDiameter { get { return Inner ? ShaftDiameter : BoreDiameter; } }

        public double Allowable { get { return StrainAllow * (Repeated ? 0.6 : 1); } }
        bool HasRoot { get { return Type == SnapType.Cantilever || Type == SnapType.U || Type == SnapType.L; } }

        public SnapSpec Clone() { return (SnapSpec)MemberwiseClone(); }

        static double Cot(double deg) { return deg >= 90 ? 0 : 1 / Math.Tan(deg * Math.PI / 180); }

        /// <summary>Axial length the hook takes up: return ramp plus lead-in.</summary>
        double HookRun { get { return Hook * (Cot(LeadDeg) + Cot(ReturnDeg)); } }

        // ---- the same numbers as expressions ---------------------------------

        Ex Sym(string name, double value) { return new Ex(value, Prefix + name); }
        Ex eT { get { return Sym(Names[(int)Type][0], T); } }
        Ex eL1 { get { return Sym(Names[(int)Type][1], L1); } }
        Ex eL2 { get { return Sym(Names[(int)Type][2], L2); } }
        Ex eGap { get { return Sym(Names[(int)Type][3], Gap); } }
        Ex eHook { get { return Sym("Undercut", Hook); } }
        Ex eExt { get { return Sym("Extension", Ext); } }
        bool HasExt { get { return Ext > 0 && (Type == SnapType.Cantilever || Type == SnapType.U || Type == SnapType.L || Type == SnapType.Torsion); } }
        Ex eWidth { get { return Sym("Width", Width); } }
        Ex eFrom { get { return Sym(Type == SnapType.Annular ? "FromEnd" : "FromEdge", FromEdge); } }
        Ex LeadRun { get { return eHook * new Ex(Cot(LeadDeg), "1 ul / tan(" + Prefix + "LeadAngle)"); } }
        Ex ReturnRun { get { return eHook * new Ex(Cot(ReturnDeg), "1 ul / tan(" + Prefix + "ReturnAngle)"); } }

        // ponytail: the torsion joint's supports are sized from the bar and the hook
        // rather than asked for. Make them inputs if a design needs different posts.
        Ex BarHeightEx { get { return eGap / Ex.Num(2) + Ex.Num(1.5) * eHook; } }   // bar axis above the face: the hook end can drop its full travel
        Ex PostAcross { get { return Ex.Num(2) * eT + Ex.Mm(2); } }
        Ex PostAlong { get { return Ex.Max(Ex.Mm(2), Ex.Num(2) * eT); } }
        public double BarHeight { get { return BarHeightEx.V; } }

        /// <summary>The user parameters this snap fit is driven by, without the prefix.</summary>
        public List<Param> Parameters()
        {
            var p = new List<Param>();
            string[] names = Names[(int)Type];
            double[] values = { T, L1, L2, Gap };
            for (int i = 0; i < 4; i++) if (names[i] != null) p.Add(Length(names[i], values[i]));
            if (Type != SnapType.Loop)
            {
                p.Add(Length("Undercut", Hook));
                p.Add(new Param { Name = "LeadAngle", Text = Ex.Num(LeadDeg).S.Replace(" ul", " deg"), Unit = "deg" });
                p.Add(new Param { Name = "ReturnAngle", Text = Ex.Num(ReturnDeg).S.Replace(" ul", " deg"), Unit = "deg" });
            }
            if (Type != SnapType.Annular) { p.Add(Length("Width", Width)); p.Add(Length("AlongEdge", AlongEdge)); }
            p.Add(Length(eFrom.S.Substring(Prefix.Length), FromEdge));
            if (HasRoot && Root > 0) p.Add(Length("RootRadius", Root));
            if (HasExt) p.Add(Length("Extension", Ext));
            return p;
        }

        static Param Length(string name, double value) { return new Param { Name = name, Text = Ex.Mm(value).S, Unit = "mm" }; }

        /// <summary>Null when the numbers describe a buildable snap fit, otherwise why not.</summary>
        public string Validate()
        {
            if (T <= 0 || L1 <= 0 || Width <= 0) return "Sizes must be above zero.";
            if (Type == SnapType.Loop)
            {
                if (Gap <= 0 || Gap >= L1) return "Post / bar size must be above zero and less than the height.";
                return null;
            }
            if (Hook <= 0) return "Undercut must be above zero.";
            if (LeadDeg < 5 || LeadDeg > 85) return "Lead angle must be 5 to 85 degrees.";
            if (ReturnDeg < 5 || ReturnDeg > 90) return "Return angle must be 5 to 90 degrees.";
            if (E <= 0 || StrainAllow <= 0 || Mu < 0 || Nu < 0 || Nu >= 0.5) return "Material values are out of range.";
            if (Root < 0) return "Root radius cannot be negative.";
            if (Ext < 0) return "Extension cannot be negative.";
            switch (Type)
            {
                case SnapType.U:
                    if (Gap <= 0) return "Gap must be above zero.";
                    if (Gap < Hook) return "Gap is smaller than the undercut: the leg cannot deflect far enough.";
                    if (L2 <= 0 || L2 >= L1) return "Return leg must be shorter than the outer height, or it hits the face.";
                    if (L1 - L2 + HookRun > L1 - T - Gap / 2) return "The hook does not fit on the return leg below the bend: lengthen it or steepen the angles.";
                    if (L2 + Ext >= L1) return "The return leg and its extension reach the face: shorten one of them.";
                    if (HookIn && Gap <= Hook) return "A hook facing into the gap needs a gap wider than the undercut.";
                    if (Root > Gap) return "Root radius is larger than the gap it sits in.";
                    break;
                case SnapType.L:
                    if (L1 < Hook) return "Clearance under the arm is less than the undercut: it cannot deflect far enough.";
                    if (L2 - HookRun <= T) return "The hook does not fit on the arm: lengthen it or steepen the angles.";
                    if (Root > L1) return "Root radius is larger than the clearance under the arm.";
                    break;
                case SnapType.Annular:
                    if (Gap < 0) return "Bead land cannot be negative.";
                    if (Clearance < 0) return "Clearance cannot be negative.";
                    if (Interference <= 0) return "The clearance is as big as the bead across the diameter: nothing would catch.";
                    if (ShaftDiameter <= 0) return "The clearance leaves no shaft.";
                    if (Inner && ShaftDiameter - 2 * T <= 0) return "Wall thickness leaves no bore in the shaft.";
                    break;
                case SnapType.Torsion:
                    if (L2 <= 0 || Gap <= 0) return "Sizes must be above zero.";
                    if (Hook >= L2) return "Undercut must be less than the lever arm.";
                    if (Gap < 2 * T) return "Lever thickness must be at least the bar diameter.";
                    if (L2 - HookRun <= PostAcross.V / 2) return "The hook does not fit on the lever: lengthen it or steepen the angles.";
                    break;
            }
            return null;
        }

        /// <summary>Things worth knowing that do not stop the build.</summary>
        public List<string> Advice(SnapResult r)
        {
            var a = new List<string>();
            if (r != null && !double.IsInfinity(r.MatingForce) && r.MatingForce > 100 && Type != SnapType.Annular)
                a.Add("Mating force is above the 50-100 N a finger manages (HP).");
            if (HasRoot && Root == 0) a.Add("No root fillet: the root is where a hook breaks.");
            else if (HasRoot && Root < 0.38) a.Add("Root radius is under 0.38 mm, the guide's minimum.");
            bool printed = MaterialName != null && (MaterialName.Contains("printed") || MaterialName.Contains("MJF"));
            if (printed && Type != SnapType.Annular && (T < 1 || (Type != SnapType.Loop && Hook < 1)))
                a.Add("HP's minimum for MJF prints is 1 mm thickness and 1 mm undercut.");
            if (Type == SnapType.Annular && LeadDeg > 30) a.Add("An annular lead angle is usually 30 degrees or less.");
            return a;
        }

        static Ex[] P(Ex x, Ex y) { return new[] { x, y }; }

        /// <summary>
        /// The main closed outline. On a flat face x runs across the face away from
        /// the picked edge and y stands off it. For the annular bead x runs along
        /// the axis from the picked end and y is height above the cylinder.
        /// </summary>
        public List<Ex[]> Outline()
        {
            Ex O = Ex.Zero, t = eT, h = eHook, two = Ex.Num(2);
            var p = new List<Ex[]>();
            Ex foot = t;   // the footprint a flip mirrors within, so the root stays put
            // ponytail: an extension is a corner more in the outline, so whether there is one is fixed when
            // the snap fit is built. Its length can be changed in fx afterwards, but not to or from nothing.
            Ex ext = HasExt ? eExt : O;
            ExtAt = null;
            switch (Type)
            {
                case SnapType.Cantilever:
                {
                    Ex l = eL1, heel = l + ReturnRun, top = heel + LeadRun;
                    p.Add(P(O, O)); p.Add(P(t, O)); p.Add(P(t, l));
                    p.Add(P(t + h, heel));
                    p.Add(P(t, top));
                    HookAt = new[] { P(t, l), P(t + h, heel), P(t, top) };
                    if (HasExt) { p.Add(P(t, top + ext)); ExtAt = new[] { P(O, top), P(O, top + ext) }; }
                    p.Add(P(Taper ? t / two : O, top + ext));
                    break;
                }
                case SnapType.U:
                {
                    Ex height = eL1, under = height - t, inner = t + eGap, outer = two * t + eGap;
                    Ex foot_ = height - eL2, end = foot_ - ext, heel = foot_ + ReturnRun, top = heel + LeadRun;   // the extension hangs below the hook
                    foot = outer;
                    p.Add(P(O, O)); p.Add(P(t, O)); p.Add(P(t, under)); p.Add(P(inner, under));
                    if (HookIn)
                    {
                        // Down the inside of the return leg: lead-in, tip in the gap, return face, then any extension.
                        p.Add(P(inner, top)); p.Add(P(inner - h, heel)); p.Add(P(inner, foot_));
                        if (HasExt) p.Add(P(inner, end));
                        p.Add(P(outer, end));
                        HookAt = new[] { P(inner, foot_), P(inner - h, heel), P(inner, top) };
                    }
                    else
                    {
                        p.Add(P(inner, end)); p.Add(P(outer, end));
                        if (HasExt) p.Add(P(outer, foot_));
                        p.Add(P(outer + h, heel)); p.Add(P(outer, top));
                        HookAt = new[] { P(outer, foot_), P(outer + h, heel), P(outer, top) };
                    }
                    if (HasExt) ExtAt = new[] { P(outer, end), P(outer, foot_) };
                    p.Add(P(outer, height)); p.Add(P(O, height));
                    break;
                }
                case SnapType.L:
                {
                    Ex under = eL1, top = under + t, tip = eL2, crest = tip - LeadRun;
                    p.Add(P(O, O)); p.Add(P(t, O)); p.Add(P(t, under)); p.Add(P(tip + ext, under)); p.Add(P(tip + ext, top));
                    if (HasExt) { p.Add(P(tip, top)); ExtAt = new[] { P(tip, under), P(tip + ext, under) }; }
                    p.Add(P(crest, top + h));
                    p.Add(P(crest - ReturnRun, top));
                    p.Add(P(O, top));
                    HookAt = new[] { P(crest - ReturnRun, top), P(crest, top + h), P(tip, top) };
                    break;
                }
                case SnapType.Loop:
                    return Rect(eFrom, eT, eL1);
                case SnapType.Annular:
                {
                    // Lead-in faces the end of the tube, which goes in first.
                    Ex crest = eFrom + LeadRun, shoulder = crest + eGap;
                    p.Add(P(eFrom, O)); p.Add(P(shoulder + ReturnRun, O));
                    p.Add(P(shoulder, h)); p.Add(P(crest, h));
                    return p;
                }
                case SnapType.Torsion:
                {
                    // A rocker: hook at one end, the other end is pressed to release it.
                    Ex half = eGap / two, top = BarHeightEx + half, bottom = BarHeightEx - half;
                    Ex centre = eFrom + PostAcross / two, arm = eL2, crest = arm - LeadRun, heel = crest - ReturnRun;
                    Func<Ex, Ex> x = v => Flip ? centre - v : centre + v;
                    p.Add(P(Flip ? centre + arm : centre - arm, bottom)); p.Add(P(x(arm + ext), bottom)); p.Add(P(x(arm + ext), top));
                    if (HasExt) { p.Add(P(x(arm), top)); ExtAt = new[] { P(x(arm), bottom), P(x(arm + ext), bottom) }; }
                    p.Add(P(x(crest), top + h));
                    p.Add(P(x(heel), top));
                    p.Add(P(Flip ? centre + arm : centre - arm, top));
                    HookAt = new[] { P(x(heel), top), P(x(crest), top + h), P(x(arm), top) };
                    return p;
                }
            }
            foreach (var q in p) q[0] = Across(q[0], foot);
            foreach (var q in HookAt) q[0] = Across(q[0], foot);
            if (ExtAt != null) foreach (var q in ExtAt) q[0] = Across(q[0], foot);
            return p;
        }

        /// <summary>A hook's own x, measured from its root, into x across the face.</summary>
        Ex Across(Ex x, Ex foot) { return eFrom + (Flip ? foot - x : x); }

        /// <summary><see cref="Outline"/> as plain millimetres.</summary>
        public List<double[]> Profile() { return Outline().ConvertAll(q => new[] { q[0].V, q[1].V }); }

        /// <summary>Everything to extrude on a flat face, in order. Not used for the annular bead, which is revolved.</summary>
        public List<Solid> Solids()
        {
            var s = new List<Solid>();
            if (Type == SnapType.Loop)
            {
                s.Add(new Solid { Name = "Strap", Outline = Outline(), Width = eWidth + Ex.Num(2) * eGap });
                s.Add(new Solid { Name = "Window", Outline = Rect(eFrom, eT, eL1 - eGap), Width = eWidth, Cut = true });
            }
            else if (Type == SnapType.Torsion)
            {
                // A block, its middle cut away to leave two posts, the bar between them, then the lever.
                Ex span = eWidth + Ex.Num(2) * eL1;
                Func<List<Ex[]>> post = () => Rect(eFrom, PostAcross, BarHeightEx + eT + Ex.Mm(1));
                s.Add(new Solid { Name = "Posts", Outline = post(), Width = span + Ex.Num(2) * PostAlong });
                s.Add(new Solid { Name = "Between posts", Outline = post(), Width = span, Cut = true });
                s.Add(new Solid { Name = "Torsion bar", Circle = new[] { eFrom + PostAcross / Ex.Num(2), BarHeightEx, eT }, Width = span + PostAlong });
                s.Add(new Solid { Name = "Lever", Outline = Outline(), Width = eWidth });
            }
            else s.Add(new Solid { Name = "Hook", Outline = Outline(), Width = eWidth });
            return s;
        }

        /// <summary>
        /// The corners to round once the hook is extruded: the root, where the guide
        /// says the strain peaks, and the U's bend, rounded to a constant-thickness arc.
        /// </summary>
        public List<Fillet> Fillets()
        {
            var f = new List<Fillet>();
            if (!HasRoot) return f;
            Ex O = Ex.Zero, t = eT;
            Ex foot = Type == SnapType.U ? Ex.Num(2) * t + eGap : t;
            Func<Ex, Ex, Ex[]> at = (x, y) => P(Across(x, foot), y);
            if (Root > 0)
            {
                var root = new List<Ex[]> { at(O, O), at(t, O) };
                if (Type == SnapType.L) root.Add(at(t, eL1));   // the knee is the arm's root
                f.Add(new Fillet { Name = "Root", Corners = root, Radius = Sym("RootRadius", Root) });
            }
            if (Type == SnapType.U)
            {
                Ex inner = eGap / Ex.Num(2), under = eL1 - t;
                f.Add(new Fillet { Name = "Bend inside", Radius = inner, Corners = new List<Ex[]> { at(t, under), at(t + eGap, under) } });
                f.Add(new Fillet { Name = "Bend outside", Radius = inner + t, Corners = new List<Ex[]> { at(O, eL1), at(foot, eL1) } });
            }
            return f;
        }

        static List<Ex[]> Rect(Ex x, Ex across, Ex height)
        {
            return new List<Ex[]> { P(x, Ex.Zero), P(x + across, Ex.Zero), P(x + across, height), P(x, height) };
        }

        /// <summary>
        /// Strain and forces at a deflection equal to the undercut, one mating part rigid.
        ///
        /// Cantilever: the guide's Table 1, y = 0.67.strain.L^2/t (constant section)
        /// or 1.09 (thickness tapered to half), and P = b.t^2.E.strain / (6.L).
        ///
        /// Annular: strain = y/d and P = y.d.E.X, X the guide's geometric factor for
        /// an elastic hub (XN) or an elastic hollow shaft (XW), three times that
        /// when the bead is remote from the end. y is the interference on diameter
        /// (twice the bead's height, less the clearance), halved when both parts give
        /// about equally, and d is the diameter of the part that gives.
        ///
        /// Torsion: sin(twist) = y / lever arm, shear strain = twist.r / bar length,
        /// allowable shear strain = (1 + nu) x allowable strain, G = E / (2(1 + nu)),
        /// and P.arm = shear strain.G.Ip / r, doubled for a bar each side.
        ///
        /// U and L: the guide gives no formula, so these are straight-beam bending
        /// along the centre line by Castigliano, deflection = P.K/(E.I), worst
        /// moment = P.arm:
        ///   U   K = (2.l2^3 + (l1-l2)^3) / 3   arm = max(l2, l1-l2)
        ///   L   K = l2^3/3 + l2^2.l1           arm = l2
        ///
        /// ponytail: no root stress concentration, no flex in the wall or the
        /// torsion lever, no compliance in the U bend, and E taken as constant.
        /// Good for sizing; a part near its limit wants the secant modulus at that
        /// strain and a test.
        /// </summary>
        public SnapResult Solve()
        {
            if (Type == SnapType.Loop) return null;
            var r = new SnapResult();
            double k, arm;
            switch (Type)
            {
                case SnapType.Cantilever:
                    double c = Taper ? 1.09 : 2.0 / 3;
                    r.Strain = Hook * T / (c * L1 * L1);
                    r.MaxDeflection = Allowable * c * L1 * L1 / T;
                    r.DeflectionForce = Width * T * T * E * r.Strain / (6 * L1);
                    return Ramps(r);
                case SnapType.Annular:
                    double d = FlexDiameter, share = BothFlex ? 0.5 : 1, y = Interference * share;
                    double q = Inner ? d / (d - 2 * T) : (d + 2 * T) / d;
                    double x = 0.62 * Math.Sqrt((q - 1) / (q + 1)) / ((q * q + 1) / (q * q - 1) + (Inner ? -Nu : Nu));
                    r.Interference = Interference;
                    r.Strain = y / d;
                    r.MaxDeflection = (Allowable * d / share + Clearance) / 2;   // the tallest bead the allowable strain lets by
                    r.DeflectionForce = y * d * E * x * (Remote ? 3 : 1);
                    return Ramps(r);
                case SnapType.Torsion:
                    double twist = Math.Asin(Hook / L2);
                    double shear = twist * T / L1;
                    r.TwistDeg = twist * 180 / Math.PI;
                    r.Strain = shear / (1 + Nu);
                    r.MaxDeflection = L2 * Math.Sin(Math.Min(Math.PI / 2, (1 + Nu) * Allowable * L1 / T));
                    double polar = Math.PI * T * T * T * T / 2;
                    r.DeflectionForce = shear * (E / (2 * (1 + Nu))) * polar / (T * L2) * (TwoBars ? 2 : 1);
                    return Ramps(r);
                case SnapType.U:
                    double u1 = L1 - T / 2, u2 = L2 - T / 2, a = u1 - u2;
                    k = (2 * u2 * u2 * u2 + a * a * a) / 3; arm = Math.Max(u2, a);
                    break;
                default:
                    double l1 = L1 + T / 2, l2 = L2 - T / 2;
                    k = l2 * l2 * l2 / 3 + l2 * l2 * l1; arm = l2;
                    break;
            }
            double inertia = Width * T * T * T / 12;
            r.Strain = Hook * arm * T / (2 * k);
            r.MaxDeflection = Allowable * 2 * k / (arm * T);
            r.DeflectionForce = Hook * E * inertia / k;
            return Ramps(r);
        }

        SnapResult Ramps(SnapResult r)
        {
            r.MatingForce = r.DeflectionForce * Ramp(LeadDeg);
            r.SeparationForce = r.DeflectionForce * Ramp(ReturnDeg);
            return r;
        }

        /// <summary>Push needed along the insertion axis per unit of transverse force; infinite when the ramp self-locks.</summary>
        double Ramp(double deg)
        {
            if (deg >= 90) return double.PositiveInfinity;
            double tan = Math.Tan(deg * Math.PI / 180);
            return Mu * tan >= 1 ? double.PositiveInfinity : (Mu + tan) / (1 - Mu * tan);
        }
    }

    /// <summary>Strain as a fraction, deflection in mm, forces in newtons.</summary>
    public sealed class SnapResult
    {
        public double Strain, MaxDeflection, DeflectionForce, MatingForce, SeparationForce, TwistDeg;
        /// <summary>Annular only: the interference on diameter the strain was worked from. For that type MaxDeflection is the tallest bead, radially.</summary>
        public double Interference;
    }

    /// <summary>One line of the dialog's material list. E in MPa, strain in percent.</summary>
    public sealed class MaterialRow
    {
        public string Name, Note;
        public double E, StrainPct, Mu, Nu = 0.35;
        public override string ToString() { return Name; }
    }

    /// <summary>
    /// What a material's own data does not carry: the strain a snap fit may see and
    /// the friction. Strain for PC and PC/ABS is the guide's Table 2 (single
    /// assembly, 23 C); friction is its Table 3 mid-range times the same-material
    /// factor. Everything else is a typical figure to start from, and says so.
    /// </summary>
    public static class MaterialData
    {
        const string Guide = "Strain and friction from the Bayer guide.";
        const string Typical = "Strain is a typical figure, not from the guide: check your grade.";

        //                              name contains    strain %  friction  from the guide
        static readonly object[][] Known =
        {
            new object[] { "PC/ABS",        2.5, 0.60, true },
            new object[] { "Polycarbonate", 4.0, 0.60, true },
            new object[] { "ABS",           2.0, 0.70, false },
            new object[] { "Polypropylene", 4.0, 0.40, false },
            new object[] { "Acetal",        3.5, 0.40, false },
            new object[] { "Nylon",         3.0, 0.35, false },
        };

        /// <summary>A row for an Inventor material, given what Inventor holds for it.</summary>
        public static MaterialRow FromInventor(string name, double modulus, double yield, double nu)
        {
            var row = new MaterialRow { Name = name, E = modulus, Nu = nu > 0 && nu < 0.5 ? nu : 0.35 };
            foreach (var k in Known)
            {
                if (name.IndexOf((string)k[0], StringComparison.OrdinalIgnoreCase) < 0) continue;
                row.StrainPct = (double)k[1]; row.Mu = (double)k[2];
                row.Note = "E and Poisson's ratio from Inventor. " + ((bool)k[3] ? Guide : Typical);
                return row;
            }
            // The guide allows an amorphous plastic about 70 % of its yield strain. Yield / E
            // understates the real yield strain (the curve bends over), so this errs safe.
            row.StrainPct = modulus > 0 && yield > 0 ? Math.Round(70 * yield / modulus, 2) : 2;
            row.Mu = 0.5;
            row.Note = "E, yield and Poisson's ratio from Inventor. Strain estimated as 0.7 x yield / E, which is cautious; friction assumed.";
            return row;
        }

        // ponytail: E here is a datasheet modulus, which overstates force at high
        // strain; the guide wants the secant modulus at the working strain (PC is
        // 1815 MPa at 2 %).
        public static List<MaterialRow> Presets()
        {
            return new List<MaterialRow>
            {
                new MaterialRow { Name = "Guide: PC",           E = 2350, StrainPct = 4.0, Mu = 0.6, Note = Guide },
                new MaterialRow { Name = "Guide: PC/ABS",       E = 2400, StrainPct = 2.5, Mu = 0.6, Note = Guide },
                new MaterialRow { Name = "Guide: PC 10% glass", E = 3800, StrainPct = 2.2, Mu = 0.6, Note = Guide },
                new MaterialRow { Name = "Guide: PC 20% glass", E = 5500, StrainPct = 2.0, Mu = 0.6, Note = Guide },
                new MaterialRow { Name = "PETG, printed",       E = 2000, StrainPct = 2.0, Mu = 0.4, Note = Typical },
                new MaterialRow { Name = "PLA, printed",        E = 3300, StrainPct = 1.2, Mu = 0.4, Note = Typical },
            };
        }
    }
}

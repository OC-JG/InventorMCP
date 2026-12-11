// dotnet run --project addin/SnapFit/check
// The joint maths against hand calculations and the Bayer guide's own worked
// examples, and every profile closed and the right way round.
using System;
using System.Collections.Generic;
using SnapFit;

static class Program
{
    static int failures;

    static void Near(string what, double got, double want, double tolerance = 1e-3)
    {
        if (Math.Abs(got - want) <= tolerance * Math.Abs(want)) return;
        failures++;
        Console.WriteLine("FAIL " + what + ": got " + got + ", want " + want);
    }

    static void True(string what, bool ok)
    {
        if (ok) return;
        failures++;
        Console.WriteLine("FAIL " + what);
    }

    static int Main()
    {
        // 2 x 6 mm beam, 20 long, 1.5 mm deflection, E 2300, mu 0.5, 30 degree lead-in:
        //   strain = 1.5 * 2 * 1.5 / 20^2            = 0.01125
        //   P      = 2300 * 6 * 2^3 * 1.5 / (4*20^3) = 5.175 N
        //   W      = P * (0.5 + tan30) / (1 - 0.5*tan30) = 7.838 N
        var c = new SnapSpec { Type = SnapType.Cantilever, T = 2, L1 = 20, Hook = 1.5, Width = 6, E = 2300, Mu = 0.5, LeadDeg = 30, ReturnDeg = 90 };
        var r = c.Solve();
        Near("cantilever strain", r.Strain, 0.01125);
        Near("cantilever force", r.DeflectionForce, 5.175);
        Near("cantilever mating force", r.MatingForce, 7.838);
        Near("cantilever max deflection", r.MaxDeflection, 0.02 * 400 / 3);
        True("a 90 degree return locks", double.IsInfinity(r.SeparationForce));

        // The guide's calculation example I: tapered PC hook, 19 long, 9.5 wide,
        // 2.4 undercut, 3.28 thick -> 2 % strain, P = 32.5 N, W = 58.5 N.
        var bayer = new SnapSpec { Type = SnapType.Cantilever, Taper = true, T = 3.28, L1 = 19, Hook = 2.4, Width = 9.5, E = 1815, Mu = 0.6, LeadDeg = 30 };
        Near("guide example I strain", bayer.Solve().Strain, 0.02, 0.01);
        Near("guide example I deflection force", bayer.Solve().DeflectionForce, 32.5, 0.01);
        Near("guide example I mating force", bayer.Solve().MatingForce, 58.5, 0.01);
        True("repeated assembly allows 60 % of the deflection",
            Math.Abs(new SnapSpec { Repeated = true }.Solve().MaxDeflection / new SnapSpec().Solve().MaxDeflection - 0.6) < 1e-9);

        // HP's MJF handbook example: PA12, E 1800, L 8.5, 1.5 x 9.5 section, 1 mm overhang -> 23.49 N, 3 %.
        var hp = new SnapSpec { Type = SnapType.Cantilever, T = 1.5, L1 = 8.5, Hook = 1, Width = 9.5, E = 1800 };
        Near("HP example force", hp.Solve().DeflectionForce, 23.49);
        Near("HP example strain", hp.Solve().Strain, 0.03, 0.05);

        // An L with no foot is a cantilever: centre-line foot = L1 + T/2 = 0, arm = L2 - T/2 = 20.
        var l = new SnapSpec { Type = SnapType.L, T = 2, L1 = -1, L2 = 21, Hook = 1.5, Width = 6, E = 2300 };
        Near("L reduces to a cantilever", l.Solve().DeflectionForce, 5.175);

        // A U with equal legs carries the load on two beams in series: half the stiffness.
        var u = new SnapSpec { Type = SnapType.U, T = 2, L1 = 21, L2 = 21, Hook = 1.5, Width = 6, E = 2300 };
        Near("U with equal legs is half as stiff", u.Solve().DeflectionForce, 5.175 / 2);
        Near("U with equal legs, same strain as one leg at half the deflection", u.Solve().Strain, 0.01125 / 2);

        // The guide's annular example: 200 mm lamp cover, 2.5 wall, a 1 mm bead ("y = 2 x 1 mm" on
        // diameter), cover and housing about equally stiff so each gives half of it, Es 2200, mu 0.6,
        // 30 degrees -> strain 0.5 %, X = 1.7e-3, P = 748 N, W = 1346 N.
        var ring = new SnapSpec { Type = SnapType.Annular, L1 = 200, T = 2.5, Hook = 1, BothFlex = true, E = 2200, Nu = 0.35, Mu = 0.6, LeadDeg = 30 };
        Near("guide annular undercut is on diameter", ring.Interference, 2);
        Near("guide annular strain", ring.Solve().Strain, 0.005);
        Near("guide annular transverse force", ring.Solve().DeflectionForce, 748, 0.015);
        Near("guide annular mating force", ring.Solve().MatingForce, 1346, 0.015);

        // Machine Design's motor housing: plug 66, hub 71 outside, 1.5 mm interference on diameter
        // (66 stator in a 64.5 housing), Es 991, nu 0.45, mu 0.45, 35 degree lead -> 1384 N to assemble.
        // The article works the force on the 66 mm plug diameter, so that is the joint diameter here,
        // with the 1.5 mm as a 0.75 mm bead and no clearance.
        var motor = new SnapSpec { Type = SnapType.Annular, L1 = 66, T = 2.5, Hook = 0.75, E = 991, Nu = 0.45, Mu = 0.45, LeadDeg = 35 };
        Near("motor housing assembly force", motor.Solve().MatingForce, 1384, 0.01);
        // Its strain is (stator - housing) / housing = (66 - 64.5) / 64.5 = 2.3 %: a 63 mm shaft with a
        // 1.5 mm bead (66 across the crest) in a 64.5 mm bore, so 1.5 mm of clearance before the bead.
        var housing = new SnapSpec { Type = SnapType.Annular, L1 = 63, T = 2.5, Hook = 1.5, Clearance = 1.5 };
        Near("motor housing strain is over the housing's own bore", housing.Solve().Strain, 1.5 / 64.5, 1e-9);

        // A rigid 20 mm shaft with a 0.30 mm bead in a flexible 20 mm bore: the crest is 20.60 across, the
        // bore has to open 0.60, and that is 3 % strain. Reading the bead's height as the undercut gave 1.5 %.
        var bead = new SnapSpec { Type = SnapType.Annular, L1 = 20, T = 1.5, Hook = 0.30 };
        Near("a 0.30 mm bead on a 20 mm shaft is 0.60 mm on diameter", bead.Solve().Interference, 0.60, 1e-12);
        Near("and strains a 20 mm bore 3 %", bead.Solve().Strain, 0.03, 1e-12);
        Near("the tallest bead 3 % allows there is 0.30 mm", new SnapSpec { Type = SnapType.Annular, L1 = 20, Hook = 0.30, StrainAllow = 0.03 }.Solve().MaxDeflection, 0.30, 1e-12);
        // Clearance comes off the interference, and the strain is over whichever part gives.
        var loose = new SnapSpec { Type = SnapType.Annular, L1 = 20, T = 1.5, Hook = 0.30, Clearance = 0.20 };
        Near("0.20 mm of clearance leaves 0.40 mm, over the 20.20 mm bore", loose.Solve().Strain, 0.40 / 20.20, 1e-12);
        loose.Inner = true;
        Near("or over the 20 mm shaft when the shaft is the part that gives", loose.Solve().Strain, 0.40 / 20.00, 1e-12);
        loose.BeadInBore = true;   // now 20 is the bore the bead stands in, and the shaft is 19.80
        Near("or the 19.80 mm shaft when the bead is in a 20 mm bore", loose.Solve().Strain, 0.40 / 19.80, 1e-12);
        loose.Inner = false;
        Near("and the 20 mm bore itself when that gives", loose.Solve().Strain, 0.40 / 20.00, 1e-12);
        bead.BothFlex = true;
        Near("parts of equal stiffness each take half", bead.Solve().Strain, 0.015, 1e-12);
        True("a bead no taller than the clearance is rejected", new SnapSpec { Type = SnapType.Annular, L1 = 20, Hook = 0.30, Clearance = 0.60 }.Validate() != null);
        True("the bead's modelled height is still what was asked for",
            Math.Abs(new SnapSpec { Type = SnapType.Annular, Hook = 0.30, Clearance = 0.20 }.Profile()[2][1] - 0.30) < 1e-12);

        // Torsion, by hand: bar r 1.5 x 15 long each side, 10 mm lever, 1 mm undercut, E 2300, nu 0.35.
        //   twist = asin(0.1) = 0.100167 rad; shear = twist * 1.5 / 15 = 0.0100167; strain = shear / 1.35
        //   G = 2300 / 2.7 = 851.85; Ip = pi * 1.5^4 / 2 = 7.9522
        //   P = 2 * shear * G * Ip / (1.5 * 10) = 9.047 N
        var rocker = new SnapSpec { Type = SnapType.Torsion, T = 1.5, L1 = 15, L2 = 10, Gap = 3, Hook = 1, E = 2300, Nu = 0.35 };
        Near("torsion strain", rocker.Solve().Strain, 0.0100167 / 1.35);
        Near("torsion force", rocker.Solve().DeflectionForce, 9.047);
        Near("torsion twist", rocker.Solve().TwistDeg, 5.739);
        rocker.TwoBars = false;
        Near("one torsion bar carries half", rocker.Solve().DeflectionForce, 9.047 / 2);

        foreach (SnapType type in Enum.GetValues(typeof(SnapType)))
        {
            var spec = new SnapSpec { Type = type, Taper = true };
            True(type + " defaults are valid: " + spec.Validate(), spec.Validate() == null);
            double area = Area(spec.Profile());
            True(type + " profile is closed and counter-clockwise", area > 0);
            spec.Flip = true;
            bool flips = type != SnapType.Loop && type != SnapType.Annular;
            True(type + " flipped is the same shape mirrored", !flips || Math.Abs(Area(spec.Profile()) + area) < 1e-9);
            if (type != SnapType.Annular)
                foreach (Solid solid in spec.Solids())
                    True(type + " solids each have a shape and a width", solid.Width.V > 0 && (solid.Circle != null) != (solid.Outline != null));
        }
        // Every coordinate's expression has to say what its number says, or the sketch
        // Inventor solves is not the one that was checked. Evaluate each with the
        // parameters' own values and compare.
        foreach (SnapType type in Enum.GetValues(typeof(SnapType)))
            foreach (bool flip in new[] { false, true })
            foreach (int variant in new[] { 0, 1, 2 })   // plain; with an extension; with the hook facing in as well
            {
                var spec = new SnapSpec { Type = type, Flip = flip, Taper = true, FromEdge = 4, ReturnDeg = 50, Prefix = "Snap1_", Ext = variant > 0 ? 2 : 0, HookIn = variant == 2 };
                if (spec.Validate() != null) { True(type + " variant " + variant + ": " + spec.Validate(), false); continue; }
                var all = new List<Ex>();
                foreach (Ex[] q in spec.Outline()) all.AddRange(q);
                if (type != SnapType.Annular)
                    foreach (Solid solid in spec.Solids())
                    {
                        all.Add(solid.Width);
                        if (solid.Circle != null) all.AddRange(solid.Circle);
                        else foreach (Ex[] q in solid.Outline) all.AddRange(q);
                    }
                foreach (Fillet f in spec.Fillets()) { all.Add(f.Radius); foreach (Ex[] q in f.Corners) all.AddRange(q); }
                foreach (Ex ex in all)
                    if (Math.Abs(Evaluate(ex.S, spec) - ex.V) > 1e-9)
                    { True(type + ": " + ex.S + " should be " + ex.V + ", evaluates to " + Evaluate(ex.S, spec), false); break; }
            }
        // An extension adds its own length of beam and nothing else; a hook turned in keeps its size and stays inside the U.
        foreach (SnapType type in new[] { SnapType.Cantilever, SnapType.U, SnapType.L, SnapType.Torsion })
        {
            double thick = type == SnapType.Torsion ? new SnapSpec { Type = type }.Gap : new SnapSpec { Type = type }.T;
            Near(type + " extension adds its length times the beam's thickness",
                Area(new SnapSpec { Type = type, Ext = 2 }.Profile()) - Area(new SnapSpec { Type = type }.Profile()), 2 * thick);
            True(type + " with an extension asks for a parameter to drive it", new SnapSpec { Type = type, Ext = 2 }.Parameters().Exists(p => p.Name == "Extension"));
        }
        var turnedIn = new SnapSpec { Type = SnapType.U, HookIn = true };
        Near("a U hook turned in is the same size", Area(turnedIn.Profile()), Area(new SnapSpec { Type = SnapType.U }.Profile()));
        double widest = 0;
        foreach (double[] q in turnedIn.Profile()) widest = Math.Max(widest, q[0]);
        Near("a U hook turned in stays within the legs", widest, 2 * turnedIn.T + turnedIn.Gap);
        True("a U hook turned in needs a gap wider than the undercut", new SnapSpec { Type = SnapType.U, HookIn = true, Gap = 1 }.Validate() != null);

        True("a snap fit with a root radius asks for a parameter to drive it",
            new SnapSpec { Type = SnapType.Cantilever }.Parameters().Exists(p => p.Name == "RootRadius"));
        True("the U rounds its bend to a constant thickness",
            Math.Abs(new SnapSpec().Fillets()[2].Radius.V - new SnapSpec().Fillets()[1].Radius.V - 1.5) < 1e-9);

        True("a return leg as long as the U is rejected", new SnapSpec { Type = SnapType.U, L2 = 15 }.Validate() != null);

        // Inventor's ABS Plastic: 2240 MPa, 20 MPa yield, nu 0.38.
        var abs = MaterialData.FromInventor("ABS Plastic", 2240, 20, 0.38);
        True("a known plastic takes the table's strain and Inventor's modulus", abs.StrainPct == 2.0 && abs.E == 2240 && abs.Nu == 0.38);
        True("PC/ABS is not mistaken for ABS", MaterialData.FromInventor("PC/ABS Plastic", 2780, 54, 0.38).StrainPct == 2.5);
        Near("an unknown plastic gets 0.7 x yield / E", MaterialData.FromInventor("PBT Plastic", 1930, 40, 0.4).StrainPct, 70 * 40.0 / 1930, 0.01);

        Console.WriteLine(failures == 0 ? "ok" : failures + " failed");
        return failures;
    }

    /// <summary>Works out an Inventor expression the way Inventor would, from the spec's own parameters.</summary>
    static double Evaluate(string expression, SnapSpec spec)
    {
        string text = expression;
        var named = spec.Parameters();
        named.Sort((a, b) => b.Name.Length - a.Name.Length);   // longest first, so Height is not eaten inside another name
        foreach (Param p in named)
        {
            string value = p.Text.Replace(" mm", "").Replace(" deg", "");
            if (p.Unit == "deg") value = (double.Parse(value, System.Globalization.CultureInfo.InvariantCulture) * Math.PI / 180).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            text = text.Replace(spec.Prefix + p.Name, "(" + value + ")");
        }
        text = text.Replace(" mm", "").Replace(" ul", "");
        return new Parser(text).Sum();
    }

    /// <summary>Just enough arithmetic for the expressions Ex writes: + - * /, brackets, tan and max.</summary>
    sealed class Parser
    {
        readonly string s; int i;
        public Parser(string text) { s = text.Replace(" ", ""); }
        public double Sum()
        {
            double v = Product();
            while (i < s.Length && (s[i] == '+' || s[i] == '-')) v = s[i++] == '+' ? v + Product() : v - Product();
            return v;
        }
        double Product()
        {
            double v = Atom();
            while (i < s.Length && (s[i] == '*' || s[i] == '/')) v = s[i++] == '*' ? v * Atom() : v / Atom();
            return v;
        }
        double Atom()
        {
            if (s[i] == '(') { i++; double v = Sum(); i++; return v; }
            if (s.Substring(i).StartsWith("tan(")) { i += 4; double v = Math.Tan(Sum()); i++; return v; }
            if (s.Substring(i).StartsWith("max(")) { i += 4; double a = Sum(); i++; double b = Sum(); i++; return Math.Max(a, b); }
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'E' || (s[i] == '-' && i > start && s[i - 1] == 'E'))) i++;
            return double.Parse(s.Substring(start, i - start), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    static double Area(List<double[]> p)
    {
        double twice = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var a = p[i]; var b = p[(i + 1) % p.Count];
            twice += a[0] * b[1] - b[0] * a[1];
        }
        return twice / 2;
    }
}

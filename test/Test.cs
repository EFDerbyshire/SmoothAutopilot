// Flies the real control laws against a simplified airframe behind a copy of the game's fly-by-wire. Exits 1 on a failed check.
using System;
using System.Collections.Generic;
using System.Linq;
using SmoothAutopilot;
using static UnityEngine.Mathf;

const float dt = 0.02f, D = 57.29578f;
float navBank = 0;
int failed = 0, runs = 0;
void Check(bool ok, string what) { runs++; if (!ok) { failed++; Console.WriteLine("FAIL " + what); } }

// lift response (1/s), elevator power, stability, pitch damping, roll rate at full aileron, roll lag
var frames = new Dictionary<string, float[]> {
	["fighter"] = new[] { 1.2f, 15f, 5f, 3f, 4f, 0.3f }, ["medium"] = new[] { 0.8f, 5f, 2f, 1.5f, 2f, 0.5f }, ["heavy"] = new[] { 0.5f, 1.8f, 0.6f, 1f, 0.8f, 0.8f } };
bool verbose = args.Length > 0 && (args[0] != "land" || args.Length > 1), quick = args.Length > 1;

(float over, float altEnd, float trkOver, float trkEnd, float maxG, float minG, float swing, float spdErr) Fly(float[] f, float[] a, float mult, float altStep, float turn, float speedStep, float maxSlope = 10f, float bankLim = 30f, float seconds = 240, Func<FlightState, UnityEngine.Vector2, float> nav = null, VerticalMode mode = VerticalMode.Altitude, float rate = 0, Action<FlightState, VerticalLaw, float> watch = null, Func<float, float> speedAt = null)
{
	float gl = f[0], cor = f[1], mrs = f[2], mpv = f[3], mrv = f[4], pF = f[5], iF = f[6], dF = f[7], rtr = f[8], rtl = f[9], tight = f[10];
	float V = cor * mult, h = 2000, g = 0, ph = 0, chi = 0, q = 0, p = 0, eng = 0.4f, adj = 0, integ = 0, prev = 0, rt = 0;
	float al = (Laws.G / V) / (a[0] * mult);
	float hT = h + altStep, cT = turn / D, vT = V + speedStep, A = 6f, drag0 = 0.4f * A / (V * V);
	var law = new PlaneLaw(); var sl = new SpeedLaw();
	FlightState S() => new FlightState { Speed = V, Altitude = h, ClimbRate = V * Sin(g), Pitch = g + al * Cos(ph), Bank = ph, PitchRate = q, RollRate = p, Track = chi };
	// let the fly-by-wire find its trim first
	adj = Clamp(a[2] * al / a[1], -1, 1);
	law.Reset(S()); sl.Reset(V, 0.4f); var vert = new VerticalLaw(); vert.Select(mode, S()); if (mode == VerticalMode.VerticalSpeed) vert.ClimbRate = rate; if (mode == VerticalMode.Pitch) vert.Pitch += rate;
	float over = 0, tover = 0, gmax = 1, gmin = 1, blo = 9, bhi = -9, lo = 1e9f, hi = -1e9f; int n = (int)(seconds / dt); var pos = new UnityEngine.Vector2(0, 0);
	for (int k = 0; k < n; k++)
	{
		if (speedAt != null) vT = speedAt(k * dt); var s = S(); if (nav != null) cT = nav(s, pos); pos += new UnityEngine.Vector2(Sin(chi), Cos(chi)) * (V * Cos(g) * dt); float mach = V / cor;
		var au = new Authority { PitchRate = Laws.StickPitchRate(V, 1, gl, cor, mpv, 1), RollRate = Laws.StickRollRate(V, 1, cor, mrv, mrs, tight) };
		float slope = V * Sin(maxSlope / D);
		float ps = vert.Step(law, s, au, hT, vT, slope, slope, V * Sin(45 / D), dt); var (rs, _) = law.Track(s, au, cT, navBank > 0 ? navBank : bankLim / D, dt);
		if (vert.Mode == VerticalMode.LevelChange) sl.MoveTo(hT > h ? 0.89f : 0.01f, V, A, dt); else sl.Cruise(V, vT, A, A / 1.5f, 0.89f, dt);
		watch?.Invoke(s, vert, sl.Throttle);
		// fly-by-wire, in nose-up and right-positive signs
		float n2 = mach * mach, remap = 1f / Max(n2, 1f);
		float tq = ps * gl * 9.81f / Max(V, cor * 0.75f); if (n2 < 1) tq *= Clamp(n2, 0.3f, 1f);
		float e = Clamp(q - tq, -0.25f, 0.25f); integ = Clamp(integ + e * dt, -0.2f, 0.2f);
		float de = (e - prev) / dt; prev = e;
		adj = Clamp(adj + Clamp(-(e * pF + integ * iF + de * dF) * remap, -2, 2) * dt, -1, 1);
		float n10 = -p + rs * mrv * Clamp(n2 / mrs, 0.5f, 1f);
		if (Abs(q) < 0.1f) rt = Clamp(rt + Clamp(Clamp(n10, -0.1f, 0.1f), -rtr * dt, rtr * dt), -rtl, rtl);
		float ail = Clamp(Lerp(rs, n10 * tight, remap) + rt * remap, -1, 1);
		// airframe
		float lift = a[0] * mach * al; // path rate from lift, rad/s
		float cg = Laws.G / V;
		q += (n2 * (a[1] * adj - a[2] * al) - a[3] * mach * q) * dt;
		p += (a[4] * mach * ail - p) * dt * mach / a[5];
		float gd = lift * Cos(ph) - cg * Cos(g);
		al += (q - (lift - cg * Cos(ph))) * dt;
		g += gd * dt; ph += p * dt; chi += lift * Sin(ph) * dt / Max(Cos(g), 0.3f);
		eng += (sl.Throttle - eng) * dt / 2f;
		V += (A * eng - drag0 * (sl.Throttle == 0 ? 1.8f : 1f) * V * V - Laws.G * Sin(g)) * dt; h += V * Sin(g) * dt;
		float ng = lift * V / Laws.G; gmax = Max(gmax, ng); gmin = Min(gmin, ng);
		over = Max(over, (h - hT) * Sign(altStep)); if (altStep == 0) over = Max(over, Abs(h - hT));
		tover = Max(tover, (chi - cT) * D * Sign(turn));
		if (k > n * 0.8) { lo = Min(lo, h); hi = Max(hi, h); blo = Min(blo, ph); bhi = Max(bhi, ph); }
		if (!float.IsFinite(h)) return (999, 999, 999, 999, 99, -99, 999, 999);
	}
	
	return (over, h - hT, tover, (chi - cT) * D, gmax, gmin, hi - lo, V - vT);
}

// Landings: name, plane in Data, landing speed, roll rate at full aileron, roll lag, wheels to centre, runway length. Lift is set so that the plane lands at a normal angle of attack.
var landers = new (string, int, float, float, float)[] { ("coin", 0, 45, 2, 0.5f), ("trainer", 8, 65, 2, 0.5f), ("jet", 1, 95, 2, 0.5f), ("multirole", 6, 75, 2, 0.5f), ("cargo", 2, 85, 2, 0.5f), ("bomber", 12, 85, 2, 0.5f), ("rocket", 1, 60, 2, 0.5f), ("heavy", 2, 80, 0.5f, 1.2f),
	("delta", 12, 119, 0.8f, 0.8f), ("slow roll", 12, 119, 0.5f, 1.2f), ("quick roll", 12, 119, 4, 0.3f) };

if (args.Length > 0 && args[0] == "way") { WaypointTest.Run(Check, frames, verbose); Console.WriteLine($"{runs - failed}/{runs} passed"); return failed; }
if (args.Length > 0 && args[0] == "slow") { SlowTest.Run(Check, verbose); Console.WriteLine($"{runs - failed}/{runs} passed"); return failed; }
if (args.Length > 0 && args[0] == "helo") { HeloTest.Run(Check, verbose); Console.WriteLine($"{runs - failed}/{runs} passed"); return failed; }
if (args.Length > 0 && args[0] == "probe") { TiltTest.Probe(); return 0; }
if (args.Length > 0 && args[0] == "tilt") { { TiltTest.Cross(Check, verbose); Console.WriteLine($"{runs - failed}/{runs} passed"); TiltTest.Run(Check, verbose); Console.WriteLine($"{runs - failed}/{runs} passed"); } return failed; }
if (args.Length > 0 && args[0] == "form") { FormationTest.Run(Check, frames, verbose); Console.WriteLine($"{runs - failed}/{runs} passed"); return failed; }
if (args.Length == 0 || args[0] != "terrain") foreach (bool overhead in new[] { false, true }) foreach (var upset in new[] { "", "strong engine", "weak engine", "gusts", "blocked", "no wire", "ship turns", "wrong deck speed", "wrong authority", "hill" })
foreach (var (name, plane, va, ra, rl2) in landers)
	foreach (float drag in new[] { 0.6f, 1.8f })
		foreach (var (px, py, start, height, fast, cross, deck, hook) in new[] {
			(0f, -30000f, 0f, 2000f, 1.6f, 0f, 0f, false), (15000f, 5000f, 200f, 3000f, 2.2f, 0f, 0f, false), (-9000f, -2000f, 90f, 600f, 1.4f, 8f, 0f, false), (0f, 0f, 0f, 1000f, 1.6f, -8f, 0f, false),
			(800f, -4000f, 180f, 1500f, 1.5f, 0f, 0f, false), (3000f, 20000f, 180f, 8000f, 2.5f, 0f, 0f, false), (0f, 2500f, 0f, 300f, 1.15f, 0f, 0f, false), (0f, -70000f, 0f, 5000f, 3f, 0f, 0f, false), (20000f, 60000f, 200f, 1500f, 3f, 0f, 0f, false), (-20000f, -10000f, 45f, 1500f, 1.8f, 0f, 14f, true), (5000f, 8000f, 270f, 900f, 1.5f, 5f, 14f, true),
			// From all around a carrier, slow and fast ships, more wind.
			(300f, -300f, 0f, 200f, 1.2f, 0f, 14f, true), (0f, 3000f, 0f, 300f, 1.3f, -6f, 8f, true), (-3000f, 0f, 180f, 400f, 1.6f, 0f, 14f, true), (4000f, -1000f, 350f, 600f, 2f, 8f, 0f, true), (0f, -40000f, 0f, 6000f, 3f, -8f, 18f, true), (-800f, -6000f, 20f, 250f, 1.7f, 3f, 14f, true) })
		{
			if (Environment.GetEnvironmentVariable("ONLY") is { } only && !only.Split(',').Contains(name)) continue;
			if (hook ? name is not ("coin" or "trainer" or "multirole") && !(overhead && name is "jet" or "slow roll" or "quick roll") || upset is "blocked" or "hill" : upset is "no wire" or "ship turns" or "wrong deck speed") continue;
			// A fast ship that never stops turning can't be caught up with from 40 km. The slow rolling jet can't follow such a deck at all.
			if (upset == "ship turns" && (deck == 18 || name == "slow roll")) continue;
			if (overhead && !hook || Environment.GetEnvironmentVariable("CASE") is { } wantedCase && (wantedCase == "1") != overhead) continue;
			float hd = 0, w = 0, floor = 0; var gust = new UnityEngine.Vector2(0, 0); int again = upset is "blocked" or "no wire" ? 1 : 0; Func<UnityEngine.Vector2, float> hills = x => upset == "hill" && x.x > 200 ? 600 : 0;
			var f = Data.Planes[plane]; float V = va * fast, vApp = va + 5, cor = f[1], h = height, g = 0, ph = 0, chi = start / D, q = 0, p = 0, eng = 0.4f, integ = 0, prev = 0, rt = 0, A = name == "rocket" ? 17f : plane == 2 ? 3f : 6f, guessA = upset == "strong engine" ? A / 1.6f : upset == "weak engine" ? A * 1.6f : A, eOff = 0, eSlow = 0, bt = 0; int opens = 0; bool open = false; int swings = 0; int crossings = 0; float off = 0, onSide = 0, wide = 0, side0 = 0, laps = 0, bearing0 = 0;
			float slopeL = Laws.G / va / (va / cor) / 0.15f, al = Laws.G / V / (slopeL * V / cor), pw = 5, st = 2, da = 1.5f, adj = Clamp(st * al / pw, -1, 1);
			var pos = new UnityEngine.Vector2(px, py); var wind = new UnityEngine.Vector2(cross, 0); var deckV = new UnityEngine.Vector2(0, deck); float len = hook ? 250 : va > 100 ? 2142 : 1800, pre = hook ? 0 : va > 100 ? 100 : 180;
			var land = new Landing(0, vApp, 30 / D, len, pre, hook ? 20 : 45, hook, overhead); var law = new PlaneLaw(); var sl = new SpeedLaw(); sl.Reset(V, 0.4f); bool gear = false, begun = false, down = false, wire = false; float t = 0, sink = 0, touchX = 0, touchY = 0, peakBank = 0, minV = 999, touchV = 0, crab = 0, topG = 0; string log = "";
			var last = LandingPhase.Pattern; bool onFinal = false; float shipTurn = 0;
			for (; t < 2400; t += dt)
			{
				if (upset == "gusts" && !down)
				{
					var before = gust; float wb = w; gust = new UnityEngine.Vector2(1.0f * Sin(t * 0.7f) + 0.5f * Sin(t * 1.9f), 3 * Sin(t * 0.5f + 1) + 1.5f * Sin(t * 1.3f)); w = 0.5f * Sin(t * 0.9f) + 0.3f * Sin(t * 2.3f);
					V -= UnityEngine.Vector2.Dot(gust - before, new UnityEngine.Vector2(Sin(chi), Cos(chi))); al += (w - wb) / V; wind = new UnityEngine.Vector2(cross, 0) + gust;
				}
				// The deck points 7.5 degrees left of the course. The ship turns freely until the plane is near, then slower and slower.
				onFinal |= land.Near(pos);
				if (upset == "ship turns" && !down) { shipTurn = MoveTowards(shipTurn, (onFinal ? 0.1f : 1) / D, dt / D / 30); hd += (cross > 0 ? -1 : 1) * shipTurn * dt; land.Heading = hd; }
				if (hook) deckV = new UnityEngine.Vector2(Sin(hd + 7.5f / D), Cos(hd + 7.5f / D)) * deck;
				var air = new UnityEngine.Vector2(Sin(chi), Cos(chi)) * (V * Cos(g)); var gv = down ? new UnityEngine.Vector2(Sin(chi), Cos(chi)) * V + deckV : air + wind; var rel = gv - deckV; float clear = h; UnityEngine.Vector2 fw = new(Sin(hd), Cos(hd)), rt2 = new(Cos(hd), -Sin(hd));
				if (upset == "hill" && land.Phase == LandingPhase.Pattern) { floor = 0; foreach (var x in land.Path(pos)) floor = Max(floor, hills(x) + 100); }
				var ls = new LandingState { Position = pos, Velocity = upset == "wrong deck speed" && !down ? gv : rel, Height = h, Clearance = clear, Airspeed = V, ClimbRate = down ? 0 : V * Sin(g) + w, GearDown = gear, Hooked = wire, Floor = floor, RunwayBlocked = upset == "blocked" && land.GoArounds == 0 };
				if (!begun) { begun = true; land.Start(ls, hills); law.Reset(new FlightState { Speed = V, Pitch = g + al }); }
				land.Step(ls, dt); gear |= land.Gear;
				if (land.Phase != last) { log += $" {last}@{t:F0}s({pos.x:F0},{pos.y:F0},{h:F0},{V:F0})"; last = land.Phase; if (last == LandingPhase.GoAround) log += "[" + land.Reason + "]"; }
				if (land.Phase is LandingPhase.Stopped or LandingPhase.GaveUp) break;
				if (down)
				{
					if (wire = hook && UnityEngine.Vector2.Dot(pos, fw) > 20 && (upset != "no wire" || land.GoArounds > 0) || wire) V = MoveTowards(V, 0, 25 * dt); else V += (land.FullPower ? A : -(1 + 4 * land.Brake)) * dt; V = Max(V, 0); float head = Laws.AngleError(chi, land.Track); chi += Clamp(head, -0.1f, 0.1f) * dt; pos += new UnityEngine.Vector2(Sin(chi), Cos(chi)) * (V * dt); touchX = Max(touchX, Abs(UnityEngine.Vector2.Dot(pos, rt2)));
					if (land.Phase is LandingPhase.GoAround) { down = false; var va2 = new UnityEngine.Vector2(Sin(chi), Cos(chi)) * V + deckV - wind; V = va2.magnitude; chi = Atan2(va2.x, va2.y); h = 0.5f; al = Laws.G / V / (slopeL * V / cor); g = 0.03f; ph = p = q = 0; law.Reset(new FlightState { Speed = V, Pitch = g + al }); }
					continue;
				}
				float speed = gv.magnitude; var s = new FlightState { Speed = speed, Altitude = h, ClimbRate = V * Sin(g) + w, Pitch = g + al * Cos(ph), Bank = ph, PitchRate = q, RollRate = p, Track = upset == "wrong deck speed" ? Atan2(gv.x, gv.y) : Atan2(rel.x, rel.y) }; float mach = V / cor;
				var au = new Authority { PitchRate = Laws.StickPitchRate(V, 1, f[0], cor, f[3], 1), RollRate = Laws.StickRollRate(V, 1, cor, f[4], f[2], f[10]) }; if (upset == "wrong authority") { au.PitchRate *= 1.7f; au.RollRate *= 0.5f; }
				float ps = land.UseClimb ? law.Climb(s, au, land.Climb, dt, land.ClimbAccel) : law.Altitude(s, au, land.Height, land.ClimbLimit(V, 0.17f), speed * 0.17f, dt); var (rs, _) = law.Track(s, au, land.Track, land.Bank(V), dt, land.TurnGain);
				if (land.FullPower) sl.MoveTo(0.89f, V, A, dt); else if (land.Idle) sl.MoveTo(0, V, A, dt); else sl.Approach(V, land.Speed, guessA, 0.89f, dt, land.OpenBrakes, land.ShutBrakes);
				if (land.Phase == LandingPhase.Final && pos.magnitude < 2000) { eOff = Max(eOff, V - land.Speed); eSlow = Max(eSlow, land.Speed - V); if (Abs(sl.Throttle - side0) > 0.03f) { swings++; side0 = sl.Throttle; } }
				if (land.Phase == LandingPhase.Final && hook) foreach (int m in new[] { 3000, 2000, 1050, 500, 200 }) if (!log.Contains($"D{m}:") && pos.magnitude < m) log += $" D{m}:{UnityEngine.Vector2.Dot(pos, rt2):F0}";
				if (land.Phase == LandingPhase.Final) { off = UnityEngine.Vector2.Dot(pos, rt2); if (off * onSide < 0 && Abs(off) > 2) { crossings++; } if (crossings > 0) wide = Max(wide, Abs(off)); if (Abs(off) > 2) onSide = off; }
				if (!land.Idle && open != (sl.Throttle == 0)) { open = !open; if (open) opens++; } if (open) bt += dt;
				float n2 = mach * mach, remap = 1f / Max(n2, 1f), tq = ps * f[0] * 9.81f / Max(V, cor * 0.75f); if (n2 < 1) tq *= Clamp(n2, 0.3f, 1f);
				float e = Clamp(q - tq, -0.25f, 0.25f); integ = Clamp(integ + e * dt, -0.2f, 0.2f); float de = (e - prev) / dt; prev = e; adj = Clamp(adj + Clamp(-(e * f[5] + integ * f[6] + de * f[7]) * remap, -2, 2) * dt, -1, 1);
				float n10 = -p + rs * f[4] * Clamp(n2 / f[2], 0.5f, 1f); if (Abs(q) < 0.1f) rt = Clamp(rt + Clamp(Clamp(n10, -0.1f, 0.1f), -f[8] * dt, f[8] * dt), -f[9], f[9]);
				float ail = Clamp(Lerp(rs, n10 * f[10], remap) + rt * remap, -1, 1), lift = slopeL * mach * al, cg = Laws.G / V;
				q += (n2 * (pw * adj - st * al) - da * mach * q) * dt; p += (ra * mach * ail - p) * dt * mach / rl2; al += (q - (lift - cg * Cos(ph))) * dt; g += (lift * Cos(ph) - cg * Cos(g)) * dt; ph += p * dt; chi += lift * Sin(ph) * dt / Max(Cos(g), 0.3f);
				eng += Clamp((sl.Throttle - eng) / 0.7f, -0.35f, 0.35f) * dt; V += (A * eng - (drag * (gear ? 1.3f : 1) + (sl.Throttle == 0 ? 1 : 0)) * V * V / (va * va) - Laws.G * Sin(g)) * dt; h += (V * Sin(g) + w) * dt; pos += rel * dt;
				peakBank = Max(peakBank, Abs(ph) * D); minV = Min(minV, V); topG = Max(topG, lift * V / Laws.G);
				if (h <= 0) { sink = -V * Sin(g) - w; down = true; touchV = V; touchY = UnityEngine.Vector2.Dot(pos, fw); crab = Abs(Laws.AngleError(chi, hd)) * D; h = 0; V = Vector2Along(rel, chi); chi = Atan2(rel.x, rel.y); g = 0; touchX = Abs(UnityEngine.Vector2.Dot(pos, rt2)); }
				if (!float.IsFinite(h)) break;
			}
			string line = $"landing{(overhead ? " case I" : "")} {upset} {name} drag {drag} from ({px:F0},{py:F0}) at {height} heading {start}, wind {cross}, deck {deck}: {land.Phase} in {t:F0} s, down at {touchY:F0} m, off centre {touchX:F1} m, sink {sink:F1} m/s, {touchV:F0} of {vApp:F0} m/s, slowest {minV:F0}, crab {crab:F1}, bank {peakBank:F0}, {land.GoArounds} go-arounds, final speed +{eOff:F1} -{eSlow:F1} throttle moves {swings}, airbrake {opens} times for {bt:F0} s, crosses the line {crossings} times by {wide:F0} m,{log}";
			Check(land.Phase == LandingPhase.Stopped && (land.GoArounds == again || upset is "ship turns" or "gusts" && land.GoArounds <= 1) && touchX < (hook ? name == "slow roll" ? 9 : 6 : 10) && sink < (hook ? va > 90 ? 9 : 7.5f : upset == "gusts" ? 4.7f : upset == "wrong authority" ? va > 100 ? 4.5f : 3 : 2) && touchY < (hook ? upset == "gusts" ? 70 : overhead && upset == "wrong authority" ? 45 : 20 : upset == "gusts" ? 850 : 400) && touchY > (upset is "gusts" or "wrong deck speed" ? -62 : overhead ? -32 : -12) && (pos.y < len - pre || overhead && va > 90) && minV > 0.9f * va && peakBank < (overhead ? 70 : 40), line); if (verbose) Console.WriteLine(line);
		}
if (args.Length == 0 || args[0] == "terrain" || args[0] != "land") { TerrainTest.Run(Check, frames, verbose); if (args.Length == 0 || args[0] != "terrain") { FormationTest.Run(Check, frames, verbose); WaypointTest.Run(Check, frames, verbose); } }
if (args.Length > 0 && args[0] == "terrain") { Console.WriteLine($"{runs - failed}/{runs} passed"); return failed; }
if (args.Length > 0 && args[0] == "land") { Console.WriteLine($"{runs - failed}/{runs} passed"); return failed; }
static float Vector2Along(UnityEngine.Vector2 v, float chi) => v.x * Sin(chi) + v.y * Cos(chi);

foreach (var (name, a) in frames)
	for (int i = 0; i < Data.Planes.Length; i++)
		foreach (float m in new[] { 0.85f, 1.2f, 1.7f })
			foreach (var (alt, turn, spd) in new[] { (300f, 0f, 0f), (-1000f, 0f, 0f), (0f, 90f, 0f), (500f, -120f, 15f), (0f, 5f, 0f) })
			{
				var r = Fly(Data.Planes[i], a, m, alt, turn, spd);
				bool ok = r.over < 20 && Abs(r.altEnd) < 3 && r.trkOver < 1.5f && Abs(r.trkEnd) < 0.6f && r.swing < 1 && r.maxG < 2.6f && r.minG > 0.1f && Abs(r.spdErr) < 2;
				Check(ok, $"{name} plane {i} x{m} alt {alt} turn {turn}: {r}");
				if (verbose) Console.WriteLine($"{name} plane {i} x{m} alt {alt} turn {turn}: {r}");
			}

// Vertical modes: how well each holds its own value on the way, and whether it levels off cleanly.
foreach (var (name, a) in frames)
	for (int i = 0; i < Data.Planes.Length; i++)
		foreach (float m in new[] { 0.85f, 1.2f, 1.7f })
			foreach (var (mode, rate, alt, spd) in new[] { (VerticalMode.VerticalSpeed, 8f, 1500f, 0f), (VerticalMode.VerticalSpeed, -30f, -1500f, 0f), (VerticalMode.Pitch, 0.12f, 1500f, 0f),
				(VerticalMode.LevelChange, 0f, 3000f, 0f), (VerticalMode.LevelChange, 0f, 3000f, 20f), (VerticalMode.LevelChange, 0f, -1500f, 0f), (VerticalMode.LevelChange, 0f, 1f, 0f) })
			{
				float V = Data.Planes[i][1] * m, t = 0, held = 0, slow = 0, fast = 0, power = -1, reached = 0;
				var r = Fly(Data.Planes[i], a, m, alt, 0, spd, seconds: 500, mode: mode, rate: rate, watch: (s, v, throttle) =>
				{
					t += dt; if (v.Mode != mode) { if (reached == 0) reached = t; return; }
					slow = Max(slow, V + Min(spd, 0) - s.Speed); fast = Max(fast, s.Speed - V - Max(spd, 0)); if (t > 10) power = throttle;
					if (t > 25) held = Max(held, mode == VerticalMode.VerticalSpeed ? Abs(s.ClimbRate - rate) : mode == VerticalMode.Pitch ? Abs(s.Pitch - v.Pitch) * D : 0);
				});
				bool change = mode == VerticalMode.LevelChange;
				string line = $"{mode} {rate} {name} plane {i} x{m} alt {alt} speed {spd}: held within {held:F2}, {slow:F1} slow, {fast:F1} fast, power {power:F2}, level at {reached:F0} s, {r}";
				Check(reached > 0 && held < Max(1.2f, 0.1f * Abs(rate)) && r.over < 25 && Abs(r.altEnd) < 4 && r.maxG < 2.2f && r.minG > 0.1f && Abs(r.spdErr) < 2 && (!change || slow < 8 && fast < 8), line);
				if (verbose) Console.WriteLine(line);
			}

// Slows down a lot in level flight: with the airbrakes, without opening them over and over, and without dropping far below the speed.
foreach (var (name, a) in frames)
	foreach (int i in new[] { 2, 7, 11 })
		foreach (float drop in new[] { 8f, 20f, 60f, 120f })
		{
			float V = Data.Planes[i][1] * 1.1f + drop, below = 0, t = 0, there = 0, braked = 0; int opens = 0; bool open = false;
			var r = Fly(Data.Planes[i], a, V / Data.Planes[i][1], 0, 0, -drop, seconds: 500, watch: (s, _, throttle) =>
			{
				t += dt; below = Max(below, V - drop - s.Speed); if (there == 0 && s.Speed < V - drop + 3) there = t;
				if (open != (throttle == 0)) { open = !open; if (open) opens++; } if (open) braked += dt;
			});
			string line = $"slow down {name} plane {i} by {drop}: in {there:F0} s, airbrake {opens} times for {braked:F0} s, {below:F1} too slow, {r}";
			Check(opens == (drop > 25 ? 1 : 0) && below < 5 && there < 60 && Abs(r.spdErr) < 1 && r.over < 25, line); if (verbose) Console.WriteLine(line);
		}

// Autothrottle: the pilot climbs, dives and turns hard by hand, the throttle keeps the speed as far as the engine can.
foreach (float A in new[] { 3f, 6f, 17f })
	foreach (float guess in new[] { 0.6f, 1f, 1.6f })
		foreach (float V0 in new[] { 80f, 150f, 250f })
		{
			var sl = new SpeedLaw(); float V = V0, vT = V0, eng = 0.4f, worst = 0, t = 0, low = 9; int opens = 0; bool open = false; sl.Reset(V, 0.4f);
			for (; t < 400; t += dt)
			{
				if (t > 200) vT = V0 + 40; if (t > 300) vT = V0 - 5;
				// Gravity along the path, up to a third of what the engine can give, and the drag of a hard turn.
				float push = t is > 30 and < 60 ? -A / 4 : t is > 90 and < 110 ? A / 4 : 0, turn = t is > 140 and < 160 ? 1.8f : 1;
				sl.Approach(V, vT, A * guess, 0.89f, dt, 10f);
				if (open != (sl.Throttle == 0)) { open = !open; if (open) opens++; }
				eng += Clamp((sl.Throttle - eng) / 0.7f, -0.35f, 0.35f) * dt; V += (A * eng - 0.4f * A * V * V / (V0 * V0) * turn * (open ? 1.8f : 1) + push) * dt;
				if (t < 200) worst = Max(worst, Abs(V - vT)); if (t is > 190 and < 200 or > 390) low = Min(low, 9 - Abs(V - vT));
			}
			string line = $"autothrottle engine {A} guess {guess} speed {V0}: worst {worst:F1}, airbrake {opens} times, settled within {9 - low:F2}";
			Check(worst < 2 + 0.6f * A && low > 8.5f && opens <= 2, line); if (verbose) Console.WriteLine(line);
		}

// Two speeds: climbs and descends at one, cruises at the other, and changes over once each way.
foreach (var (name, a) in frames)
	foreach (int i in new[] { 2, 7, 11 })
		foreach (var mode in new[] { VerticalMode.Altitude, VerticalMode.LevelChange, VerticalMode.VerticalSpeed })
			foreach (var (alt, clb, crz) in new[] { (2000f, 0f, 25f), (-1500f, 0f, 25f), (2000f, 20f, -10f), (250f, 30f, 0f), (-3000f, 0f, -20f) })
			{
				float V = Data.Planes[i][1] * 1.3f, off = 0, t = 0, at = 0, there = 0, faster = 0, rate = 0; bool climbing = false; int changes = 0;
				var r = Fly(Data.Planes[i], a, 1.3f, alt, 0, crz, seconds: 600, mode: mode, rate: 10 * Sign(alt), speedAt: _ => V + (climbing ? clb : crz), watch: (s, v, _) =>
				{
					t += dt; bool was = climbing; climbing = SpeedPlan.Climbing(climbing, 2000 + alt - s.Altitude); if (was != climbing) changes++; if (was && !climbing) { v.Capture(s); at = t; rate = Abs(s.ClimbRate); }
					if (at > 0) faster = Max(faster, Abs(s.ClimbRate) - rate); if (there == 0 && at > 0 && Abs(2000 + alt - s.Altitude) < 5) there = t - at;
					if (climbing && t > 60) off = Max(off, Abs(s.Speed - V - clb));
				});
				string line = $"two speeds {name} plane {i} {mode} alt {alt} climb {clb} cruise {crz}: {changes} changes, level {there:F0} s after the last, {faster:F1} m/s faster, climb speed within {off:F1}, {r}";
				Check(changes == (Abs(alt) > 335 ? 2 : 0) && there < 120 && (mode != VerticalMode.LevelChange || faster < 2) && off < 10 && r.over < 25 && Abs(r.altEnd) < 4 && Abs(r.spdErr) < 2, line); if (verbose) Console.WriteLine(line);
			}

// Ships: name, thrust/mass, forward drag, yaw drag, rudder acceleration, throttle lag, rudder lag. From BOTE's own prefabs.
var ships = new (string, float, float, float, float, float, float)[] {
	("Destroyer", .463f, .0055f, 43.6f, .0218f, 4, 1), ("Patrol", 2.514f, .012f, 10.3f, .3024f, .1f, .5f), ("SmallCarrier", .762f, .012f, 29.3f, .0142f, .5f, .5f), ("FleetCarrier", .347f, .0125f, 121, .0178f, 1, .5f),
	("Frigate", .477f, .0125f, 35.8f, .029f, .5f, .5f), ("Assault", .523f, .0065f, 82.8f, .0038f, .75f, .5f), ("Corvette", .754f, .0128f, 25.3f, .0535f, 2, 1) };
foreach (var (name, A, kz, kw, Y, tl, rl) in ships)
	foreach (float guess in new[] { 0.5f, 1f, 2f })
		foreach (float turn in new[] { 5f, 90f, -170f })
		{
			float v = 0.5f * Sqrt(A / kz), vT = 0.8f * Sqrt(A / kz), w = 0, c = 0, thr = 0, rud = 0, over = 0, lo = 1e9f, hi = -1e9f, vlo = 1e9f, vhi = 0, cT = turn / D, vmax = 0; var sl = new SpeedLaw(); sl.Reset(v, 0.25f);
			int n = (int)(900 / dt); var au = new Authority { Yaw = Y * guess };
			for (int k = 0; k < n; k++)
			{
				var s = new FlightState { Speed = v, Track = c, YawRate = w };
				float st = ShipLaw.Heading(s, au, cT); sl.Step(v, vT, A * guess, true, 0, 0.9f, dt);
				thr += (sl.Throttle - thr) * dt / tl; rud += (st - rud) * dt / rl;
				v += (A * thr - kz * v * v) * dt; w += (Y * (1 + 0.05f * v) * rud - kw * w * Abs(w)) * dt; c += w * dt;
				over = Max(over, (c - cT) * D * Sign(turn)); vmax = Max(vmax, v);
				if (k > n * 0.8) { lo = Min(lo, c); hi = Max(hi, c); vlo = Min(vlo, v); vhi = Max(vhi, v); }
			}
			string line = $"ship {name} guess x{guess} turn {turn}: over {over:F2} end {(c - cT) * D:F2} swing {(hi - lo) * D:F2} speed {v:F1}/{vT:F1} peak {vmax:F1} swing {vhi - vlo:F2}";
			Check(over < 3 && Abs(c - cT) * D < 1 && (hi - lo) * D < 1 && Abs(v - vT) < 0.7f && vmax < vT * 1.15f, line); if (verbose) Console.WriteLine(line);
		}
// A speed change during the first turn: it must keep its bank until it is nearly round, and the laps after it must still close.
foreach (var (name, a) in frames)
	foreach (int i in new[] { 2, 7, 11 })
		foreach (var (from, when, to) in new[] { (1.8f, 60f, 2.6f), (1.8f, 0f, 2.6f), (1.8f, 90f, 2.3f), (2.6f, 60f, 1.8f), (1.5f, 200f, 1.7f), (-113f, 0f, -154f), (-113f, 30f, -154f), (-113f, 60f, -154f) })
		{
			float C = Data.Planes[i][1] / 1.6f, least = 99, atFix = 0, t = 0; int laps = 0; bool round = false; var hold = new Hold { Inbound = 0 }; if (i == 2 || i == 11) C = 100; if (from < 0) C = -1; // 220 to 300 knots, as seen in the game.
			Fly(Data.Planes[i], a, from * C / Data.Planes[i][1], 0, 0, 0, 10, 30, 2400, (s, pos) =>
			{
				t += dt; bool was = hold.OnOutbound; float turnBank = Hold.TurnBank(s.Speed, 30 / D), target = hold.Track(pos, s.Track, s.Speed, s.Speed * s.Speed / (Laws.G * Tan(turnBank)), 60 * s.Speed, PlaneLaw.TurnGain, true);
				navBank = hold.RollingOut ? 30 / D : turnBank;
				round |= s.Track * D > 150; if (!round && s.Track * D > 20) least = Min(least, s.Bank * D);
				if (!was && hold.OnOutbound && ++laps > 2) atFix = Max(atFix, Abs(pos.x));
				return target;
			}, speedAt: t => (t < when ? from : to) * C);
			navBank = 0;
			string line = $"hold {name} plane {i} speed x{from} to x{to} at {when} s: least bank {least:F0}, laps {laps}, at fix {atFix:F0} m";
			Check(least > 18 && laps >= 3 && atFix < 400, line); if (verbose) Console.WriteLine(line);
		}
// The drawn racetrack: right turns, in on 270, out on 090, so the outbound leg lies north of the fix.
{
	var line = System.Linq.Enumerable.ToList(new Hold { Inbound = 270 / D }.Outline(1000, 5000));
	Check(line[0].magnitude < 1 && (line[^1] - line[0]).magnitude < 1 && (line[8] - new UnityEngine.Vector2(0, 2000)).magnitude < 1 && (line[4] - new UnityEngine.Vector2(-1000, 1000)).magnitude < 1
		&& (line[9] - new UnityEngine.Vector2(5000, 2000)).magnitude < 1 && (line[13] - new UnityEngine.Vector2(6000, 1000)).magnitude < 1, "outline " + string.Join(" ", line));
}
// Route: flies a square with sharp corners, then a point it can't turn tightly enough for.
{
	var points = new List<UnityEngine.Vector2> { new(0, 9000), new(9000, 9000), new(9000, 0), new(8500, 300), new(0, 0) };
	float V = 200, R = V * V / (9.81f * Tan(30 / D)), c = 0, b = 0; var pos = new UnityEngine.Vector2(0, 0); int total = points.Count; float t = 0;
	for (; t < 1200 && points.Count > 0; t += dt)
	{
		var vel = new UnityEngine.Vector2(Sin(c), Cos(c));
		if (Route.Passed(points[0] - pos, points.Count > 1 ? points[1] - pos : null, vel, R, 2 * V)) { points.RemoveAt(0); continue; }
		var to = points[0] - pos; float turn = 0.15f * Laws.AngleError(c, Atan2(to.x, to.y));
		b = MoveTowards(b, Clamp(Atan(V * turn / 9.81f), -30 / D, 30 / D), 0.3f * dt); c += 9.81f * Tan(b) / V * dt; pos += vel * (V * dt);
	}
	Check(points.Count == 0 && t < 400, $"route: {total - points.Count}/{total} points in {t:F0} s");
}
// Holds: joins from every side, then flies laps. Measures each lap after the first inbound leg.
if (!quick) foreach (var (name, a) in frames)
	for (int i = 0; i < Data.Planes.Length; i++)
		foreach (float m in new[] { 0.85f, 1.2f, 1.7f })
			foreach (var (inbound, right) in new[] { (0f, true), (180f, true), (290f, false) })
			{
				float V = Data.Planes[i][1] * m, bank = Min(30f / D, Acos(1f / Max(0.6f * Data.Planes[i][0], 1.1f))), R = V * V / (Laws.G * Tan(Hold.TurnBank(V, bank)));
				var hold = new Hold { Inbound = inbound / D, RightTurns = right }; int laps = 0; float t = 0, dip = 99, wide = 0, atFix = 0, level = 0, levelMin = 1e9f, levelMax = 0, far = 0;
				var r = Fly(Data.Planes[i], a, m, 0, 0, 0, 10, 30, 2400, (s, pos) =>
				{
					t += dt; bool was = hold.OnOutbound;
					float turnBank = Hold.TurnBank(s.Speed, bank), target = hold.Track(pos, s.Track, s.Speed, s.Speed * s.Speed / (Laws.G * Tan(turnBank)), 60 * s.Speed, PlaneLaw.TurnGain, true);
					navBank = hold.RollingOut ? bank : turnBank;
					float outside = -UnityEngine.Vector2.Dot(pos, hold.Across); far = Max(far, pos.magnitude);
					if (was && !hold.OnOutbound && laps > 0) { levelMin = Min(levelMin, level); levelMax = Max(levelMax, level); }
					if (!was && hold.OnOutbound) { laps++; level = 0; if (laps > 1) atFix = Max(atFix, Abs(outside)); }
					if (hold.OnOutbound && Abs(s.Bank) < 5 / D) level += dt;
					float th = Abs(Laws.AngleError(s.Track, hold.Inbound)) * D; if (laps > 1 && th > 40 && th < 140) dip = Min(dip, Abs(s.Bank) * D);
					if (laps > 0) wide = Max(wide, outside);
					return target;
				});
				navBank = 0;
				string line = $"hold {name} plane {i} x{m} in {inbound} right {right}: R {R:F0} laps {laps} at fix {atFix:F0} m, outside {wide:F0} m, level {levelMin:F0}-{levelMax:F0} s, dip {dip:F0} of {Hold.TurnBank(V, bank) * D:F0}, far {far / R:F1}R, alt {r.over:F0} g {r.minG:F1}-{r.maxG:F1}";
				Check(laps >= 3 && atFix < 0.03f * R && wide < 0.05f * R && dip > 15 && levelMin > 22 && levelMax < 75 && r.over < 25, line);
				if (verbose) Console.WriteLine(line);
			}
foreach (var (name, A, kz, kw, Y, tl, rl) in ships)
	foreach (float inbound in new[] { 0f, 90f, 180f, 270f })
	{
		float v = 0.8f * Sqrt(A / kz), w = 0, c = 0, rud = 0, wide = 0, atFix = 0, R = ShipLaw.TurnRadius(v, Y); int laps = 0; var pos = new UnityEngine.Vector2(0, 0); var hold = new Hold { Inbound = inbound / D };
		for (float t = 0; t < 7200; t += dt)
		{
			bool was = hold.OnOutbound; float target = hold.Track(pos, c, v, R, 60 * v, ShipLaw.TurnGain, false), outside = -UnityEngine.Vector2.Dot(pos, hold.Across);
			if (!was && hold.OnOutbound && ++laps > 1) atFix = Max(atFix, Abs(outside));
			if (laps > 0) wide = Max(wide, outside);
			float st = ShipLaw.Heading(new FlightState { Speed = v, Track = c, YawRate = w }, new Authority { Yaw = Y }, target);
			rud += (st - rud) * dt / rl; w += (Y * (1 + 0.05f * v) * rud - kw * w * Abs(w)) * dt; c += w * dt; pos += new UnityEngine.Vector2(Sin(c), Cos(c)) * (v * dt);
		}
		string line = $"hold ship {name} in {inbound}: R {R:F0} laps {laps} at fix {atFix:F0} outside {wide:F0}";
		Check(laps >= 3 && atFix < 0.12f * R && wide < 0.12f * R, line); if (verbose) Console.WriteLine(line);
	}
Console.WriteLine($"{runs - failed}/{runs} passed");
return failed == 0 ? 0 : 1;

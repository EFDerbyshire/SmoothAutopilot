// Joins and follows a leader that climbs, turns and changes speed.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SmoothAutopilot;
using UnityEngine;
using static UnityEngine.Mathf;

internal static class FormationTest
{
	private const float dt = 0.02f, D = 57.29578f;

	internal static void Run(Action<bool, string> check, Dictionary<string, float[]> frames, bool verbose)
	{
		void Check(bool ok, string line) { lock (frames) { check(ok, line); if (verbose) Console.WriteLine(line); } }
		var routes = new (string, Func<float, (float bank, float climb, float accel)>)[] {
			("straight", _ => (0, 0, 0)), ("turns", t => (t % 100 < 40 ? 30 : t % 100 is > 50 and < 90 ? -30 : 0, 0, 0)), ("steep turns", t => (t % 80 < 25 ? 55 : t % 80 is > 40 and < 65 ? -55 : 0, 0, 0)),
			("circle", _ => (25, 0, 0)), ("jitter", _ => (0, 0, 0)), ("climbs", t => (0, t % 80 < 30 ? 0.1f : t % 80 is > 40 and < 70 ? -0.1f : 0, 0)), ("speed", t => (0, 0, t % 100 < 15 ? 1.5f : t % 100 is > 50 and < 65 ? -1.5f : 0)) };
		Parallel.ForEach(frames.SelectMany(p => new[] { 0, 1, 2, 7, 11, 12 }.Select(i => (p.Key, p.Value, i))), job =>
		{
			var (name, a, i) = job; var f = Data.Planes[i];
			if (name == "heavy" && f[0] > 6.5f) return;
			foreach (float m in new[] { 1.1f, 1.5f })
				// A sluggish 4 G plane can't sustain steep turns.
				foreach (var (route, plan) in routes.Where(r => r.Item1 != "steep turns" || name != "heavy" || f[0] > 5))
					foreach (var (shape, right, spacing) in new[] { (FormationShape.Wedge, true, 150f), (FormationShape.Column, false, 150f), (FormationShape.Line, false, 100f), (FormationShape.Wedge, false, 50f) })
						foreach (var (x0, y0, h0, course, name0) in new[] { (300f, -600f, 0f, 0f, "near"), (-4000f, -6000f, 800f, 60f, "far"), (500f, 3000f, -300f, 180f, "head-on"), (0f, 600f, 100f, 0f, "ahead") })
						{
							float V = f[1] * m, A = f[0] < 5 ? 3 : 6, lv = V, lc = 0, lb = 0, lg = 0, bankLimit = Min(65 / D, Acos(1 / Max(0.6f * f[0], 1.1f)));
							var lead = new Vector3(0, 3000, 0); var x = new TerrainTest.Plane(f, a, V, 3000 + h0, 0, 0) { A = A * 1.4f, chi = course / D, pos = new Vector2(x0, y0) };
							var law = new FormationLaw(); law.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(V, 0.5f); var slot = FormationLaw.Slot(shape, right, spacing);
							float t = 0, joined = 0, worst = 0, closest = 9999, end = 0, top = 1, low = 1, slow = 999, turnover = 0, was = 0, calm = 0; var noise = Vector3.zero; int opens = 0; bool open = false; bool steep = bankLimit * D < 50 && route == "steep turns";
							for (; t < 420; t += dt)
							{
								var (bank, climb, accel) = joined > 0 || t > 200 ? plan(t) : (0, 0, 0);
								lb = MoveTowards(lb, Clamp(bank / D, -0.85f * bankLimit, 0.85f * bankLimit), 0.6f * dt); lg = MoveTowards(lg, climb * (A < 4 ? 0.5f : 1), Min(0.05f, 5 / lv) * dt); lv += accel * (A < 5 ? 0.4f : 1) * dt; lc += Laws.G * Tan(lb) / lv * dt;
								var v = new Vector3(Sin(lc) * Cos(lg), Sin(lg), Cos(lc) * Cos(lg)) * lv; lead += v * dt;
								var me = new Vector3(x.pos.x, x.h, x.pos.y); var s = x.State;
								if (route == "jitter" && (int)(t / dt) % 3 == 0) noise = new Vector3(Sin(t * 47), Sin(t * 31), Sin(t * 53)) * 0.4f;
								var (ps, rs, _) = law.Step(s, x.Stick, me, lead + noise, v + noise, slot, 0, 0.75f * f[1], 2.2f * f[1], FormationLaw.MaxBank(x.V, f[0], f[1]), dt);
								sl.Approach(x.V, law.Speed, x.A, 0.89f, dt, 6); x.Fly(ps, rs, sl.Throttle);
								if (open != (sl.Throttle == 0)) { open = !open; if (open && joined > 0) opens++; }
								closest = Min(closest, (me - lead).magnitude); slow = Min(slow, x.V); top = Max(top, x.load); low = Min(low, x.load);
								if (joined == 0 && law.Off < 0.15f * spacing) joined = t; if (joined > 0 && t > joined + 20) { worst = Max(worst, law.Off); if (t > 410) end = Max(end, law.Off); calm += Abs(x.p) * dt; }
							}
							Check(joined > 0 && joined < (f[0] < 5 ? 400 : 300) && closest > 35 && (worst < (route == "straight" ? 8 : 40 + 0.4f * spacing) || route == "steep turns" && (f[0] < 6.5f || worst < 90)) && slow > 0.65f * f[1] && low > -0.3f, $"formation {name} plane {i} x{m} ({V:F0} m/s) {route} {shape} {(right ? "right" : "left")} {spacing} from {name0}: joined in {joined:F0} s, then off by {worst:F1} m, {end:F1} at the end, closest {closest:F0} m, {low:F1} to {top:F1} G, slowest {slow:F0}, rolling {calm / Max(t - joined - 20, 1) * D:F2} deg/s, airbrake {opens}");
						}
		});

		// A leader in a turning fight close to the ground. Nobody can stay with that, but it must not fly into the ground.
		foreach (var (name, a) in frames)
			foreach (int i in new[] { 0, 1, 2, 7, 11, 12 })
				foreach (float m in new[] { 0.65f, 0.85f, 1.2f })
					foreach (float leadHeight in new[] { 40f, 80f, 150f })
						foreach (float every in new[] { 4f, 9f, 15f })
						{
							var f = Data.Planes[i]; if (name == "heavy" && f[0] > 6.5f || f[0] < 5 && m < 1) continue; float V = f[1] * m, lc = 0, lb = 0, t = 0, least = 9999, slowest = 0.55f * f[1], tight = 80 / D; int saves = 0; bool before = false;
							var lead = new Vector3(0, leadHeight, 0); var x = new TerrainTest.Plane(f, a, V, 200, 0, 0) { A = f[0] < 5 ? 4 : 9, pos = new Vector2(300, -900) }; var law = new FormationLaw(); law.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(V, 0.5f); var guard = new GuardLaw(); var slot = FormationLaw.Slot(FormationShape.Wedge, true, 150);
							for (int k = 0; t < 200; t += dt, k++)
							{
								lb = MoveTowards(lb, (int)(t / every) % 3 == 0 ? tight : (int)(t / every) % 3 == 1 ? -tight : 0, 2 * dt); lc += Laws.G * Tan(lb) / V * dt; var v = new Vector3(Sin(lc), 0, Cos(lc)) * V; lead += v * dt; var s = x.State;
								if (k % 5 == 0) guard.Check(s, x.Stick, f[0], f[1], 0.6f * f[1], TerrainFlight.Slope(x.A), false, _ => 0);
								if (guard.Active && !before) saves++; if (before && !guard.Active) law.Reset(s); before = guard.Active;
								var (ps, rs, _) = law.Step(s, x.Stick, new Vector3(x.pos.x, x.h, x.pos.y), lead, v, slot, 60, slowest, 2.2f * f[1], FormationLaw.MaxBank(x.V, f[0], f[1]), dt); if (guard.Active) (ps, rs) = GuardLaw.Recover(s, x.Stick, f[0], f[1]);
								sl.Approach(x.V, law.Speed, x.A, 0.89f, dt, 6); x.Fly(ps, rs, sl.Throttle); if (t > 5) least = Min(least, x.h); if (x.h < 0) break;
							}
							Check(least > 25 && saves <= 3, $"fight {name} plane {i} x{m} ({V:F0} m/s) leader at {leadHeight} m turning every {every} s: at least {least:F0} m up, {saves} saves");
						}
	}
}

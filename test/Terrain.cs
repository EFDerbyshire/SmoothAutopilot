// Ground collision avoidance and terrain following over made-up ground, with the same airframes and fly-by-wire as the other tests.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SmoothAutopilot;
using UnityEngine;
using static UnityEngine.Mathf;

internal static class TerrainTest
{
	private const float dt = 0.02f, D = 57.29578f;

	internal class Plane
	{
		internal float V, h, g, ph, chi, q, p, al, adj, integ, prev, rt, eng = 0.5f, load = 1, A = 6; internal Vector2 pos;
		private readonly float[] f, a; private float drag0;
		internal Plane(float[] f, float[] a, float speed, float height, float path, float bank)
		{
			this.f = f; this.a = a; V = speed; h = height; g = path; ph = bank; float m = V / f[1];
			al = Laws.G / V * Cos(g) / (a[0] * m); adj = Clamp(a[2] * al / a[1], -1, 1); drag0 = 0.4f * A / (V * V);
		}
		internal FlightState State => new() { Speed = V, Altitude = h, ClimbRate = V * Sin(g), Pitch = g + al * Cos(ph), Bank = ph, PitchRate = q, RollRate = p, Track = chi };
		internal Authority Stick => new() { PitchRate = Laws.StickPitchRate(V, 1, f[0], f[1], f[3], 1), RollRate = Laws.StickRollRate(V, 1, f[1], f[4], f[2], f[10]) };
		internal void Fly(float ps, float rs, float throttle)
		{
			float cor = f[1], mach = V / cor, n2 = mach * mach, remap = 1f / Max(n2, 1f), tq = ps * f[0] * 9.81f / Max(V, cor * 0.75f); if (n2 < 1) tq *= Clamp(n2, 0.3f, 1f);
			float e = Clamp(q - tq, -0.25f, 0.25f); integ = Clamp(integ + e * dt, -0.2f, 0.2f); float de = (e - prev) / dt; prev = e; adj = Clamp(adj + Clamp(-(e * f[5] + integ * f[6] + de * f[7]) * remap, -2, 2) * dt, -1, 1);
			float n10 = -p + rs * f[4] * Clamp(n2 / f[2], 0.5f, 1f); if (Abs(q) < 0.1f) rt = Clamp(rt + Clamp(Clamp(n10, -0.1f, 0.1f), -f[8] * dt, f[8] * dt), -f[9], f[9]);
			float ail = Clamp(Lerp(rs, n10 * f[10], remap) + rt * remap, -1, 1), cg = Laws.G / V;
			// The wings stall a little above the G limit at the corner speed.
			float lift = Clamp(a[0] * mach * al, -0.5f * f[0] * n2 * cg, 1.1f * f[0] * n2 * cg);
			q += (n2 * (a[1] * adj - a[2] * al) - a[3] * mach * q) * dt; p += (a[4] * mach * ail - p) * dt * mach / a[5];
			al += (q - (lift - cg * Cos(ph) * Cos(g))) * dt; g += (lift * Cos(ph) - cg * Cos(g)) * dt; ph += p * dt; chi += lift * Sin(ph) * dt / Max(Cos(g), 0.3f);
			eng += (throttle - eng) * dt / 2f; V = Max(V + (A * eng - drag0 * (throttle == 0 ? 1.8f : 1) * V * V - Laws.G * Sin(g)) * dt, 20);
			h += V * Sin(g) * dt; pos += new Vector2(Sin(chi), Cos(chi)) * (V * Cos(g) * dt); load = lift * V / Laws.G;
		}
	}

	internal static void Run(Action<bool, string> check, Dictionary<string, float[]> frames, bool verbose)
	{
		void Check(bool ok, string line) { lock (frames) { check(ok, line); if (verbose) Console.WriteLine(line); } }
		Func<Vector2, float> flat = _ => 0, ramp = x => Clamp(0.7f * (x.y - 6000), 0, 500), hill = x => 600 * Exp(-(x.y - 6000) * (x.y - 6000) / 2e6f);

		Parallel.ForEach(frames.SelectMany(p => Enumerable.Range(0,  Data.Planes.Length).Select(i => (p.Key, p.Value, i))), job =>
		{
			var (name, a, i) = job;
				foreach (float m in new[] { 0.85f, 1.2f, 1.7f })
					foreach (var (ground, where) in new[] { (flat, "flat"), (ramp, "ramp"), (hill, "hill") })
						foreach (var (dive, bank, hold) in new[] { (0f, 0f, 0f), (-10f, 0f, 0f), (-10f, 60f, 0f), (-25f, 0f, 0f), (-25f, 120f, 0f), (-45f, 0f, 0f), (-45f, 180f, 0f), (-70f, 45f, 0f), (-85f, 0f, 0f), (-10f, 0f, -0.3f), (0f, 70f, 0f) })
						{
							// Sluggish planes don't have the G limit of a fighter.
							var f = Data.Planes[i]; if (name == "heavy" && f[0] > 6.5f || name == "medium" && i == 5) continue; bool level = dive == 0 && bank == 0;
							var x = new Plane(f, a, f[1] * m, level ? 200 : dive < -40 ? 5000 : 1500, dive / D, bank / D); var guard = new GuardLaw(); float least = 9999, t = 0, at = 0, top = 1, turns = 0; int saves = 0; bool before = false;
							if (!level && where != "flat") x.pos.y = 3000;
							for (int k = 0; t < 60; t += dt, k++)
							{
								var s = x.State; var au = x.Stick; float under = x.h - ground(x.pos); least = Min(least, under); if (under < 0) break;
								if (k % 5 == 0) guard.Check(s, au, f[0], f[1], 0.6f * f[1], TerrainFlight.Slope(6), false, d => ground(x.pos + d));
								if (guard.Active && !before) { saves++; if (at == 0) at = t; }
								before = guard.Active;
								var (ps, rs) = guard.Active ? GuardLaw.Recover(s, au, f[0], f[1]) : at > 0 ? (0, 0) : (hold, 0);
								x.Fly(ps, rs, 0.6f); top = Max(top, x.load); turns = Max(turns, guard.Active ? Abs(x.p) : 0);
								if (at > 0 && t > at + 12) break;
							}
							bool needed = where != "flat" || dive < 0 || bank > 0;
							Check(least > 2 && (at > 0 || !needed || least > 15) && (needed || at == 0) && (at == 0 || least < (dive < -40 ? 1050 : 900)) && top < 1.2f * f[0] && saves <= 3, $"guard {name} plane {i} x{m} {where} dive {dive} bank {bank} stick {hold}: least {least:F0} m, pulled at {at:F1} s {saves} times, {top:F1} of {f[0]} G");
						}
		});

		// Low by hand over flat ground, also turning hard: must be left alone.
		foreach (var (name, a) in frames)
			for (int i = 0; i < Data.Planes.Length; i++)
				foreach (float m in new[] { 0.85f, 1.2f, 1.7f })
					foreach (var (height, bank, path) in new[] { (8f, 0f, 0f), (20f, 0f, 0f), (40f, 0f, -0.01f), (60f, 60f, 0f), (150f, 75f, 0f), (300f, 0f, -0.05f) })
					{
						var f = Data.Planes[i]; var x = new Plane(f, a, f[1] * m, height, path, bank / D); if (0.65f * f[0] * Min(m * m, 1) < 1 / Cos(bank / D)) continue;
						var s = x.State; s.PitchRate = (1 / Cos(bank / D) - Cos(bank / D)) * Laws.G / x.V; var guard = new GuardLaw(); guard.Check(s, x.Stick, f[0], f[1], 0.6f * f[1], TerrainFlight.Slope(6), false, flat);
						Check(!guard.Active, $"low {name} plane {i} x{m} at {height} m bank {bank} path {path}: {GuardLaw.Clearance(s, x.Stick, f[0], f[1], 0.6f * f[1], TerrainFlight.Slope(6), 0.25f, false, flat):F0} m clear");
					}

		var lands = new (string, Func<Vector2, float>)[] {
			("sea", _ => 0), ("rolling", x => 120 + 60 * Sin(x.y / 700) + 40 * Sin(x.y / 290 + 1) + 15 * Sin(x.y / 97)), ("ridges", x => 350 * Pow(Abs(Sin(x.y / 2500)), 4)),
			("alps", x => Max(900 * Sin(x.y / 3500) + 250 * Sin(x.y / 900), 0)), ("cliff", x => x.y % 16000 > 8000 ? 300 : 0), ("rough", x => 50 * Abs(Sin(x.y / 130)) + 30 * Abs(Sin(x.y / 57))) };
		Parallel.ForEach(frames.SelectMany(p => new[] { 0, 1, 2, 11, 12 }.Select(i => (p.Key, p.Value, i))), job =>
		{
			var (name, a, i) = job;
				foreach (float m in new[] { 0.85f, 1.3f, 2.1f })
					foreach (var (where, ground) in lands)
						foreach (var (clear, wrong) in new[] { (30f, 1f), (60f, 1f), (150f, 1f), (60f, 1.7f), (60f, 0.6f) })
						{
							var f = Data.Planes[i]; float V = f[1] * m; if (V > 420 || name == "heavy" && f[0] > 6.5f || f[0] < 3 && m < 1) continue;
							var x = new Plane(f, a, V, ground(Vector2.zero) + clear + 400, 0, 0) { A = f[0] < 5 ? 3 : 8 }; var law = new PlaneLaw(); law.Reset(x.State); var plan = new TerrainLaw(); plan.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(V, 0.5f); var guard = new GuardLaw();
							float least = 9999, sum = 0, lo = 1, hi = 1, slow = 0, rough = 0, was = 1, t = 0; int n = 0, saves = 0; bool before = false; var heights = new float[TerrainLaw.Count];
							for (int k = 0; t < 150; t += dt, k++)
							{
								var s = x.State; var au = x.Stick; au.PitchRate *= wrong; au.RollRate *= wrong; float under = x.h - ground(x.pos), pull = TerrainFlight.Pull(f[0], f[1], x.V);
								if (k % 20 == 0) { for (int j = 0; j < heights.Length; j++) heights[j] = Enumerable.Range(-1, 3).Max(e => ground(x.pos + new Vector2(0, (j - TerrainLaw.Behind + e / 3f) * TerrainLaw.Step * Max(x.V, 20)))) + clear; plan.Plan(heights, x.V, TerrainFlight.Push, pull, TerrainFlight.Slope(x.A)); }
								if (k % 5 == 0) guard.Check(s, au, f[0], f[1], 0.6f * f[1], TerrainFlight.Slope(x.A), true, d => ground(x.pos + d));
								if (guard.Active && !before) saves++; before = guard.Active;
								float ps = guard.Active ? GuardLaw.Recover(s, au, f[0], f[1]).pitch : plan.Steer(s, au, TerrainFlight.Push, pull, x.V * 0.7f, x.V * 0.17f, dt); if (guard.Active) plan.Reset(s);
								var (rs, _) = law.Track(s, au, 0, 0.5f, dt); sl.Cruise(x.V, V, x.A, x.A, 0.89f, dt); x.Fly(ps, rs, sl.Throttle);
								if (under < 0) { least = under; break; }
								if (t > 50) { least = Min(least, under - clear); sum += under - clear; n++; lo = Min(lo, x.load); hi = Max(hi, x.load); slow = Max(slow, V - x.V); rough += Abs(x.load - was); } was = x.load;
							}
							Check(least > (wrong == 1 ? -8 : -16) && saves <= (where == "alps" ? 2 : 0) && lo > -0.3f && hi < Min(4.2f, 0.95f * f[0]), $"follow {name} plane {i} x{m} ({V:F0} m/s) {where} at {clear}{(wrong == 1 ? "" : $" stick x{wrong}")}: {least:F0} m under, {sum / Max(n, 1):F0} m over on average, {lo:F1} to {hi:F1} G, wobble {rough / Max(n * dt, 1):F2} G/s, {slow:F0} slow, {saves} saves");
						}
		});

		// Sea skimming: turns from side to side at 9 m, and islands on the way.
		foreach (var (name, a) in frames)
			foreach (int i in new[] { 0, 1, 2, 11, 12 })
				foreach (float m in new[] { 1.3f, 2.1f })
					foreach (float bank in new[] { 0f, 30f, 60f })
						foreach (float wrong in new[] { 1f, 1.7f, 0.6f })
							foreach (float wing in new[] { 7f, 25f })
							{
								var f = Data.Planes[i]; float V = f[1] * m; if (V > 420 || name == "heavy" && f[0] > 6.5f || bank > 0 && 0.65f * f[0] < 1 / Cos(bank / D)) continue;
								Func<Vector2, float> ground = x => bank > 0 ? 0 : Max(120 * Sin(x.y / 2500) - 40, 0);
								var x = new Plane(f, a, V, 200, 0, 0) { A = f[0] < 5 ? 3 : 8 }; var law = new PlaneLaw(); law.Reset(x.State); var plan = new TerrainLaw(); plan.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(V, 0.5f); var guard = new GuardLaw(); float least = 999, t = 0, sum = 0; int n = 0, saves = 0; bool before = false; var heights = new float[TerrainLaw.Count];
								for (int k = 0; t < 150; t += dt, k++)
								{
									var s = x.State; var au = x.Stick; au.PitchRate *= wrong; au.RollRate *= wrong; float pull = TerrainFlight.Pull(f[0], f[1], x.V), target = (int)(t / 25) % 2 * 1.5f, banked = s.Bank, heading = s.Track, turn = Laws.G * Tan(bank / D) / x.V;
									if (k % 20 == 0)
									{
										for (int j = 0; j < heights.Length; j++)
										{
											heights[j] = Enumerable.Range(-1, 3).Max(e => ground(new Vector2(0, x.pos.y + (j - TerrainLaw.Behind + e / 3f) * TerrainLaw.Step * x.V))); heights[j] += TerrainFlight.Clear(9.1f, heights[j], wing, banked);
											if (j < TerrainLaw.Behind) continue; float rate = Clamp(PlaneLaw.TurnGain * Laws.AngleError(heading, target), -turn, turn); if (bank == 0) rate = 0; heading += rate * TerrainLaw.Step; banked = MoveTowards(banked, Atan(rate * x.V / Laws.G), 0.3f * TerrainLaw.Step);
										}
										plan.Plan(heights, x.V, TerrainFlight.Push, pull, TerrainFlight.Slope(x.A));
									}
									if (k % 5 == 0) guard.Check(s, au, f[0], f[1], 0.6f * f[1], TerrainFlight.Slope(x.A), true, d => ground(x.pos + d));
									if (guard.Active && !before) saves++; before = guard.Active;
									float ps = guard.Active ? GuardLaw.Recover(s, au, f[0], f[1]).pitch : plan.Steer(s, au, TerrainFlight.Push, pull, x.V * 0.7f, x.V * 0.17f, dt); if (guard.Active) plan.Reset(s);
									var (rs, _) = law.Track(s, au, bank == 0 ? 0 : target, Min(Max(bank, 20) / D, TerrainFlight.MaxBank(x.h - ground(x.pos), wing)), dt); sl.Cruise(x.V, V, x.A, x.A, 0.89f, dt); x.Fly(ps, rs, sl.Throttle);
									float tip = x.h - ground(x.pos) - wing * Abs(Sin(x.ph)); least = Min(least, tip); if (t > 40 && ground(x.pos) == 0) { sum += x.h; n++; }
									if (tip < 0) break;
								}
								Check(least > 0.5f && saves <= (bank == 0 || wrong < 1 ? 3 : 0), $"sea {name} plane {i} x{m} ({V:F0} m/s) bank {bank} wing {wing} stick x{wrong}: lower wing at least {least:F1} m up, {sum / Max(n, 1):F0} m high on average, {saves} saves");
							}
	}
}

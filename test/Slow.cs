// Slows down, hovers, climbs and turns on the nozzles, for the three jets that have them.
using System;
using System.Linq;
using SmoothAutopilot;
using UnityEngine;
using static UnityEngine.Mathf;

internal static class SlowTest
{
	internal const float dt = 0.02f, D = 57.29578f;

	// name, plane number, full thrust in N, engine spool per second, nozzle speed and end stop in degrees, lift fan, lost thrust at full swivel, landing speed, empty and full mass
	internal static readonly (string, int, float, float, float, float, float, float, float, float, float)[] Jets = {
		("VT-7", 9, 100e3f, 0.35f, 40f, 110f, 0f, 0f, 100f, 5200f, 10050f), ("EW-25", 0, 225e3f, 0.45f, 40f, 120f, 0f, 0f, 70f, 19040f, 26000f), ("FS-20", 7, 100e3f, 0.75f, 22.5f, 90f, 0.8f, 25e3f, 100f, 10700f, 16000f) };

	internal class Jet
	{
		internal Vector3 pos, v, wind, load; internal float pitch, bank, nose, p, q, r, rpm, angle, mass, throttle, alpha; internal readonly float[] f; internal bool hot;
		private readonly float full, spool, swing, end, fan, loss, lift, lag, strong; private readonly bool ducted;
		internal readonly float Flying, Alpha;
		internal Jet((string, int, float, float, float, float, float, float, float, float, float) j, float weight, float speed, float height, float lift, float lag, float strong)
		{
			f = Data.Planes[j.Item2]; full = j.Item3; spool = j.Item4; swing = j.Item5; end = j.Item6; fan = j.Item7; loss = j.Item8; ducted = fan == 0; mass = Lerp(j.Item10, j.Item11, weight); this.lift = lift; this.lag = lag; this.strong = strong;
			Flying = Sqrt(mass / j.Item11) * j.Item9; Alpha = 8 / D; v = new Vector3(0, 0, speed); pos = new Vector3(0, height, 0); rpm = 0.4f; pitch = Clamp(8f * Flying * Flying / Max(speed * speed, 1) - 2, 0, 8) / D;
		}
		private float Most => full * (ducted && mass > 15e3f ? Lerp(1, 0.67f, InverseLerp(80, 100, v.magnitude)) : 1) - loss * angle / 90;
		internal Jets Read => new() { Thrust = Most * Min(rpm + 0.075f, 1) / mass, MaxThrust = Most / mass, Angle = angle, MinAngle = ducted && (v - wind).magnitude < 60 ? 45 : 0, MaxAngle = end, Fan = fan };
		internal Vector3 Air => v - wind;
		internal FlightState State => new() { Speed = Air.magnitude, Altitude = pos.y, ClimbRate = v.y, Pitch = pitch, Bank = bank, PitchRate = q, RollRate = p, Track = Atan2(v.x, v.z) };
		internal Authority Stick { get { float s = Air.magnitude; return new() { PitchRate = Laws.StickPitchRate(s, 1, f[0], f[1], f[3], 0), RollRate = Laws.StickRollRate(s, 1, f[1], f[4], f[2], f[10]) }; } }
		internal void Fly(float ps, float rs, float ys, float power, float wantAngle)
		{
			throttle = Clamp01(power); rpm += Clamp(throttle - rpm, -spool, spool) * dt; float shake = angle;
			angle += Clamp(Max(wantAngle, Read.MinAngle) - angle, -swing * dt, swing * dt); shake = (angle - shake) / dt;
			var body = new Body(pitch, bank, nose); var air = body.ToBody(Air); float s = Max(air.magnitude, 0.1f), al = Atan2(-air.y, Max(air.z, 1)) * D, q2 = s * s * Clamp01(air.z / s); alpha = al;
			// 8 degrees carry the plane at 0.95 of the speed the game calls its slowest. The wings stall at 16.
			float cl = al < 16 ? al + 2 : Max(18 - (al - 16) * 0.7f, 6), wing = lift * cl / 10 * Laws.G * q2 / (0.9f * Flying * Flying), drag = (0.6f + 0.5f * angle / 90 + 0.012f * cl * cl) * q2 / 6000 ;
			var jet = Read; var a = body.ToWorld(new Vector3(-0.0008f * s * air.x * lift * 4, wing + jet.Thrust * Sin(angle / D) * (1 + fan), jet.Thrust * Cos(angle / D) - drag));
			load = a; a.y -= Laws.G; v += a * dt; pos += v * dt;
			float want = ps * Stick.PitchRate, rolls = rs * Stick.RollRate * strong, yaw = ys * 0.6f + 0.002f * s * Atan2(air.x, Max(air.z, 1)) * 5 * Min(s / 50, 1);
			// Swinging the nozzles pushes the nose about before the fly-by-wire catches it.
			q += ((want - q) / lag - 0.002f * shake) * dt; p += (rolls - p) / lag * dt; r += (yaw - r) / (2 * lag) * dt;
			pitch += (q * Cos(bank) - r * Sin(bank)) * dt; bank += p * dt; nose += (r * Cos(bank) + q * Sin(bank)) * dt;
		}
	}

	internal static void Run(Action<bool, string> check, bool verbose)
	{
		void Check(bool ok, string line) { check(ok, line); if (verbose) Console.WriteLine(line); }
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.35f, 0.7f, 1f })
				foreach (var (lift, lag, strong, wind) in new[] { (1f, 0.4f, 1f, 0f), (0.8f, 0.7f, 0.5f, 8f), (1.3f, 0.3f, 2f, 0f), (1f, 0.5f, 1f, -8f) })
					foreach (float slow in new[] { 60f, 30f, 0f })
					{
						var x = new Jet(kind, weight, 0, 300, lift, lag, strong); float start = 1.2f * x.Flying; x = new Jet(kind, weight, start, 300, lift, lag, strong) { wind = new Vector3(wind, 0, wind) }; x.v += x.wind;
						float limit = SlowLaw.Slowest(x.Flying, new Jets { MaxThrust = x.Read.MaxThrust * (1 - kind.Item8 / kind.Item3), Fan = kind.Item7 });
						float target = Max(slow, limit); var law = new SlowLaw(); law.Reset(x.State); float t = 0, high = 0, low = 0, tilt = 0, steepest = 0, there = 0, off = 0, side = 0, turned = 0, climbed = 0; float course = 0;
						for (; t < 240; t += dt)
						{
							// Slows down, then climbs 30 m at t = 120 and turns right by 90 degrees at t = 160.
							float height = t > 120 ? 330 : 300, spin = MoveTowards(course, t > 160 ? 90 / D : 0, 0.08f * dt); course = spin;
							var wanted = new Vector3(Sin(course), 0, Cos(course)) * target; wanted.y = Clamp(0.4f * (height - x.pos.y), -5, 5);
							var (ps, rs, ys) = law.Step(x.State, x.Stick, x.Read, x.v, wanted + x.wind, Vector3.zero, x.Air, x.nose, course, x.Alpha, dt);
							if (float.IsNaN(ps + rs + ys + law.Power + law.Angle)) { Check(false, "NaN"); return; }
							x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle);
							if (t < 118) { high = Max(high, x.pos.y - 300); low = Min(low, x.pos.y - 300); }
							if (there == 0 && Abs(x.Air.magnitude - target) < 2) there = t; if (t is > 100 and < 118) off = Max(off, (x.Air - new Vector3(0, x.Air.y, target)).magnitude);
							if (t is > 150 and < 158) climbed = Max(climbed, Abs(x.pos.y - 330)); if (t > 160) side = Max(side, Abs(x.pos.y - 330)); if (t > 230) turned = Max(turned, (x.Air - new Vector3(target, x.Air.y, 0)).magnitude);
							tilt = Max(tilt, Abs(x.bank) * D); steepest = Max(steepest, x.pitch * D); if (x.pos.y < 0) break;
							if (verbose && Environment.GetEnvironmentVariable("SHOW") is { } w && w == $"{kind.Item1} {weight} {lift} {slow}" && (int)(t / dt) % 100 == 0) Console.WriteLine($"  t {t:F0} h {x.pos.y:F1} v {x.Air.z:F1} {x.Air.x:F1} climb {x.v.y:F2} pitch {x.pitch * D:F1} alpha {x.alpha:F1} bank {x.bank * D:F1} nose {x.nose * D:F0} thr {x.throttle:F2} rpm {x.rpm:F2} angle {x.angle:F0}/{law.Angle:F0} load {law.Load:F2}");
						}
						Check(high < 8 && low > -8 && there > 0 && off < 4.5f && climbed < 5 && side < 6 && turned < 4.5f && tilt < 37 && steepest < 25, $"slow {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag} stick {strong} wind {wind}: {start:F0} to {target:F0} m/s in {there:F0} s, height +{high:F1} {low:F1} m, then {off:F1} m/s off, climb {climbed:F1} m off, turn {side:F1} m and {turned:F1} m/s off, tilt {tilt:F0}, pitch {steepest:F0}");
					}

		// Switched on in a hover, then speeds up until the wings carry it.
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0f, 0.35f, 0.7f })
				foreach (var (lift, lag, strong) in new[] { (1f, 0.4f, 1f), (0.8f, 0.7f, 0.5f), (1.3f, 0.3f, 2f) })
				{
					var x = new Jet(kind, weight, 0, 60, lift, lag, strong) { angle = 90, pitch = 0.05f }; x.rpm = 9.7f / x.Read.MaxThrust / (1 + kind.Item7) - 0.075f; var law = new SlowLaw(); law.Reset(x.State); float t = 0, high = 0, low = 0, off = 0, done = 0; if (SlowLaw.Slowest(x.Flying, x.Read) > 0) continue;
					for (; t < 160 && done == 0; t += dt)
					{
						float wantSpeed = t < 40 ? 0 : 1.4f * x.Flying; var wanted = new Vector3(0, Clamp(0.3f * (60 - x.pos.y), -5, 5), wantSpeed); var (ps, rs, ys) = law.Step(x.State, x.Stick, x.Read, x.v, wanted, Vector3.zero, x.Air, x.nose, 0, x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle);
						if (t > 5) { high = Max(high, x.pos.y - 60); low = Min(low, x.pos.y - 60); } if (t is > 30 and < 40) off = Max(off, x.v.magnitude); if (t > 40 && !SlowLaw.Use(true, x.Air.magnitude, wantSpeed, x.Flying, x.angle)) done = t - 40;
					}
					Check(done > 0 && high < 8 && low > -8 && off < 0.5f, $"depart {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag}: drifts {off:F2} m/s in the hover, on its wings after {done:F0} s at {x.v.z:F0} m/s, angle {x.angle:F0}, height +{high:F1} {low:F1} m");
				}

		// Joins a helicopter or tiltwing that flies, turns, speeds up, slows down and hovers, coming from normal flight.
		var leaders = new (string, Func<float, (float speed, float turn, float climb)>)[] {
			("steady", _ => (45, 0, 0)), ("turns", t => (45, t % 100 < 40 ? 0.08f : t % 100 is > 50 and < 90 ? -0.08f : 0, 0)), ("hovers", t => (t > 280 && t < 340 ? 0 : 40, 0, 0)), ("speeds", t => (t % 120 < 60 ? 55 : 30, 0, 0)), ("climbs", t => (40, 0, t % 80 < 30 ? 4 : t % 80 is > 40 and < 70 ? -4 : 0)), ("faster", t => (t > 280 && t < 400 ? 150 : 50, 0, 0)) };
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.35f, 0.7f })
				foreach (var (lift, lag, strong, wind) in new[] { (1f, 0.4f, 1f, 0f), (0.8f, 0.7f, 0.5f, 8f), (1.3f, 0.3f, 2f, -8f) })
					foreach (var (route, plan) in leaders.Where(l => Environment.GetEnvironmentVariable("ROUTE") is not { } only || l.Item1 == only))
						foreach (var (shape, right, spacing) in new[] { (FormationShape.Wedge, true, 150f), (FormationShape.Column, false, 100f), (FormationShape.Line, false, 80f) })
							foreach (var (x0, z0, name0) in new[] { (300f, -900f, "near"), (-3000f, -9000f, "far") })
							{
								var x = new Jet(kind, weight, 160, 500, lift, lag, strong) { wind = new Vector3(wind, 0, 0) }; x.pos = new Vector3(x0, 500, z0);
								float least = SlowLaw.Slowest(x.Flying, new Jets { MaxThrust = x.Read.MaxThrust * (1 - kind.Item8 / kind.Item3), Fan = kind.Item7 }); if (least > 25) continue;
								var form = new FormationLaw(); form.Reset(x.State); var law = new SlowLaw(); var sl = new SpeedLaw(); sl.Reset(160, 0.3f); var slot = FormationLaw.Slot(shape, right, spacing);
								var lead = new Vector3(0, 500, 0); float lv = plan(0).speed, lc = 0, lclimb = 0, lturn = 0, joined = 0, worst = 0, end = 0, closest = 9999, low = 9999, tilt = 0; int flips = 0; bool on = false;
								for (float t = 0; t < 700; t += dt)
								{
									var (speed, turn, climb) = joined > 0 || t > 250 ? plan(t) : (plan(0).speed, 0, 0); lv = MoveTowards(lv, speed, 1.5f * dt); lturn = MoveTowards(lturn, turn, 0.05f * dt); lclimb = MoveTowards(lclimb, climb, 1 * dt); lc += lturn * dt;
									var v = new Vector3(Sin(lc) * lv, lclimb, Cos(lc) * lv); lead += v * dt; var s = x.State; var ground = s; ground.Speed = x.v.magnitude;
									var (ps, rs, ys) = form.Step(ground, x.Stick, x.pos, lead, v, slot, 30, least, 1000, FormationLaw.MaxBank(s.Speed, x.f[0], x.f[1]), dt, new Vector3(Sin(lc), 0, Cos(lc))); bool was = on;
									on = SlowLaw.Use(on, s.Speed, form.Speed, x.Flying, x.angle); if (on != was) { flips++; if (on) law.Reset(s); else form.Reset(ground); }
									if (on) { (ps, rs, ys) = law.Step(s, x.Stick, x.Read, x.v, form.Wanted, form.Change, x.Air, x.nose, form.Heading, x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle); if (joined > 0) tilt = Max(tilt, Abs(x.bank) * D); }
									else { sl.Approach(x.v.magnitude, form.Speed, x.Read.MaxThrust, 0.89f, dt, 6); x.Fly(ps, rs, ys, sl.Throttle, 0); }
									float gap = (x.pos - lead).magnitude; closest = Min(closest, gap); low = Min(low, x.pos.y); if (joined == 0 && form.Off < 0.15f * spacing) joined = t;
									if (joined > 0 && t > joined + 25) worst = Max(worst, form.Off); if (t > 680) end = Max(end, form.Off); if (x.pos.y < 0 || float.IsNaN(gap)) { low = -1; break; }
									if (verbose && Environment.GetEnvironmentVariable("SHOW") is { } w && w == $"{kind.Item1} {weight} {lift} {route} {shape} {name0}" && (int)(t / dt) % 200 == 0) Console.WriteLine($"  t {t:F0} {(on ? "nozzles" : "wings")} off {form.Off:F0} along {-form.Ahead:F0} dh {x.pos.y - lead.y:F0} v {s.Speed:F0} want {form.Speed:F0} lead {lv:F0} pitch {x.pitch * D:F1} alpha {x.alpha:F1} bank {x.bank * D:F0} nose {(x.nose - lc) * D:F0} thr {x.throttle:F2} angle {x.angle:F0} load {law.Load:F2}");
								}
								Check(joined > 0 && joined < 300 && worst < (route == "steady" ? 10 : route == "faster" ? 900 : 70) && end < (route is "steady" or "hovers" ? 8 : route == "faster" ? 60 : 70) && closest > 35 && low > 100, $"follow {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag} stick {strong} wind {wind} {route} {shape} {spacing} from {name0}: joined in {joined:F0} s, then off by {worst:F1} m, {end:F1} at the end, closest {closest:F0} m, lowest {low:F0}, tilt {tilt:F0}, changes {flips}");
							}
	}
}

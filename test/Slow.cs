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
			Flying = Sqrt(mass / j.Item11) * j.Item9; Alpha = 8 / D; v = new Vector3(0, 0, speed); pos = new Vector3(0, height, 0); rpm = 0.4f; pitch = Clamp((Flying * Flying / Max(speed * speed, 1) - 0.4f) / 0.17f, 0, 8) / D;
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
			// Measured on the VT-7 in recorded flights: the flaps come down below about 120 m/s and double the lift. The wings stall at 16 degrees.
			float share = s / Flying, flaps = InverseLerp(1.35f, 1.1f, share), at = al < 16 ? Max(al, -16) : Max(16 - (al - 16) * 0.7f, 4), wing = lift * Laws.G * (Lerp(0.1f, 0.52f, flaps) + Lerp(0.155f, 0.178f, flaps) * at) * q2 / (Flying * Flying);
			float drag = (Lerp(1.1f, 2.6f, flaps) + 0.02f * at * at) * 1e-4f * 9216 * q2 / (Flying * Flying);
			var jet = Read; var a = body.ToWorld(new Vector3(-0.0015f * s * air.x * lift, wing + jet.Thrust * Sin(angle / D) * (1 + fan), jet.Thrust * Cos(angle / D) - drag));
			load = a; a.y -= Laws.G; v += a * dt; pos += v * dt;
			float want = ps * Stick.PitchRate, rolls = rs * Stick.RollRate * strong;
			// Also measured: rolling starts slowly, less so when fast, and the tail turns the nose into the wind, with little damping.
			float turning = 0.5f * strong * ys + 2.7e-4f * s * s * Atan2(air.x, Max(air.z, 1)) - (0.2f + 0.004f * s) * r;
			// Swinging the nozzles pushes the nose about before the fly-by-wire catches it.
			q += ((want - q) / lag - 0.002f * shake) * dt; p += (rolls - p) / Min(Lerp(2.5f, 1.4f, InverseLerp(90, 120, s)) * lag, 1.3f) * dt; r += turning * dt;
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

		// Steady at 25 m/s, then speeds up to a speed between hovering and flying. 0.8.0 swung up and down by 7 m/s there.
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.35f, 0.7f })
				foreach (var (lift, lag, strong) in new[] { (1f, 0.4f, 1f), (0.8f, 0.7f, 0.5f), (1.3f, 0.3f, 2f) })
				{
					var x = new Jet(kind, weight, 0, 60, lift, lag, strong) { angle = 90, pitch = 0.05f }; x.rpm = 9.7f / x.Read.MaxThrust / (1 + kind.Item7) - 0.075f; var law = new SlowLaw(); law.Reset(x.State); float high = 0, low = 0, swing = 0; if (SlowLaw.Slowest(x.Flying, x.Read) > 0) continue;
					for (float t = 0; t < 140; t += dt)
					{
						var wanted = new Vector3(0, Clamp(0.3f * (60 - x.pos.y), -5, 5), t < 40 ? 25 : 51); var (ps, rs, ys) = law.Step(x.State, x.Stick, x.Read, x.v, wanted, Vector3.zero, x.Air, x.nose, 0, x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle);
						if (t > 5) { high = Max(high, x.pos.y - 60); low = Min(low, x.pos.y - 60); } if (t > 90) swing = Max(swing, Abs(x.v.y));
					}
					Check(high < 8 && low > -8 && swing < 0.7f && Abs(x.v.z - 51) < 2, $"between {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag}: at {x.v.z:F0} m/s, height +{high:F1} {low:F1} m, still swings {swing:F2} m/s");
				}

		// Speeding up to flying speed with a small turn on the way. 0.8.0 rolled from side to side more and more.
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.35f, 0.8f })
				foreach (var (lift, lag, strong) in new[] { (1f, 0.4f, 1f), (0.8f, 0.7f, 0.5f), (1.3f, 0.3f, 2f) })
				{
					var x = new Jet(kind, weight, 0, 60, lift, lag, strong); x = new Jet(kind, weight, 0.55f * x.Flying, 60, lift, lag, strong) { angle = 60 }; x.rpm = 0.6f; var law = new SlowLaw(); law.Reset(x.State); float t = 0, high = 0, low = 0, late = 0, slip = 0, course = 0, done = 0;
					for (; t < 60; t += dt)
					{
						float speed = t < 10 ? 0.6f * x.Flying : 1.5f * x.Flying; course = MoveTowards(course, t > 12 ? 0.1f : 0, 0.03f * dt); var wanted = new Vector3(Sin(course) * speed, Clamp(0.3f * (60 - x.pos.y), -5, 5), Cos(course) * speed); var (ps, rs, ys) = law.Step(x.State, x.Stick, x.Read, x.v, wanted, Vector3.zero, x.Air, x.nose, course, x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle);
						if (t > 10) { high = Max(high, x.pos.y - 60); low = Min(low, x.pos.y - 60); } if (t > 24) { late = Max(late, Abs(x.bank) * D); slip = Max(slip, Abs(Atan2(new Body(x.pitch, x.bank, x.nose).ToBody(x.Air).x, x.Air.z)) * D); }
						if (t > 10 && done == 0 && x.Air.magnitude > 1.2f * x.Flying) done = t - 10;
						if (verbose && Environment.GetEnvironmentVariable("SHOW") == $"onward {kind.Item1} {weight} {lift}" && (int)(t / dt) % 50 == 0) Console.WriteLine($"  t {t:F0} h {x.pos.y:F1} v {x.Air.z:F1} climb {x.v.y:F2} pitch {x.pitch * D:F1} bank {x.bank * D:F1} r {x.r * D:F1} ys {ys:F2} thr {x.throttle:F2} angle {x.angle:F0}");
					}
					Check(high < 10 && low > -8 && late < 3 && slip < 1.5f && done > 0, $"onward {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag} stick {strong}: flying speed after {done:F0} s, height +{high:F1} {low:F1} m, then banks {late:F1} and slips {slip:F1} degrees");
				}

		// Told to speed up at 60 m towards a hill. It has to climb over it or wait, not fly into it. 0.8.0 hit it in the game.
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.35f, 0.8f })
				foreach (var (lift, lag, strong) in new[] { (1f, 0.4f, 1f), (0.8f, 0.7f, 0.5f), (1.3f, 0.3f, 2f) })
					foreach (var (rise, run) in new[] { (300f, 2500f), (300f, 900f), (400f, 500f), (150f, 200f) })
						foreach (var (first, near) in new[] { (0.3f, 700f), (0.3f, 1200f), (0.7f, 1000f), (0.7f, 1300f) })
						{
							var x = new Jet(kind, weight, 0, 60, lift, lag, strong); float least = SlowLaw.Slowest(x.Flying, new Jets { MaxThrust = x.Read.MaxThrust * (1 - kind.Item8 / kind.Item3), Fan = kind.Item7 }), begin = Max(first * x.Flying, least); x = new Jet(kind, weight, begin, 60, lift, lag, strong) { angle = 70 }; x.rpm = 0.7f; var law = new SlowLaw { Least = least }; law.Reset(x.State); float closest = 999, slow = 999, stall = 0, t = 0, climb = 0, pace = begin;
							float Ground(float z) => rise * (z < near ? 0 : z < near + run ? 0.5f - 0.5f * Cos(PI * (z - near) / run) : 1);
							for (; t < 200 && x.pos.z < near + run + 300; t += dt)
							{
								if ((int)(t / dt) % 25 == 0) (climb, pace) = SlowLaw.Clear(x.pos.y, x.Air.magnitude, 1.5f * x.Flying, least, s => Ground(x.pos.z + s * x.v.z));
								var wanted = new Vector3(0, Max(climb, SlowLaw.Closing(60 - x.pos.y, 0.3f, 1f)), pace); var (ps, rs, ys) = law.Step(x.State, x.Stick, x.Read, x.v, wanted, Vector3.zero, x.Air, x.nose, 0, x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle);
								closest = Min(closest, x.pos.y - Ground(x.pos.z)); slow = Min(slow, x.Air.magnitude); if (t > 5) stall = Max(stall, x.Air.magnitude > 30 ? x.alpha : 0);
								if (verbose && Environment.GetEnvironmentVariable("SHOW") == $"hill {kind.Item1} {weight} {lift} {rise} {run} {first} {near}" && (int)(t / dt) % 50 == 0) Console.WriteLine($"  t {t:F0} z {x.pos.z:F0} h {x.pos.y:F1} over {x.pos.y - Ground(x.pos.z):F0} v {x.v.z:F1} pace {pace:F0} climb {x.v.y:F2}/{wanted.y:F1} pitch {x.pitch * D:F1} alpha {x.alpha:F1} thr {x.throttle:F2} angle {x.angle:F0}");
								if (SlowLaw.Use(true, x.Air.magnitude, 1.5f * x.Flying, x.Flying, x.angle) == false) break;
							}
							// Jets too heavy to hover can't wait below a cliff. They only have to stay in the air.
							Check((closest > 10 || least > 0 && run < 2000) && slow > 0.85f * least && stall < 15 && t < 200, $"hill {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag}, {rise} m in {run} m, {near} m ahead, from {begin:F0} m/s: closest {closest:F0} m, slowest {slow:F0} m/s, angle of attack {stall:F0}, took {t:F0} s to z {x.pos.z:F0}");
						}

		// A ship like the Cursor, with its bridge on the left: come alongside on the right, also when coming from the left. One without: stay on this side.
		float Cursor(float right, float ahead) => right is < -20 or > 22 ? -9 : right < -12 ? 15 : 0;
		Check(Abs(PadLaw.Alongside(-500, 10, Cursor) - 35) < 1, $"alongside on the clear side: {PadLaw.Alongside(-500, 10, Cursor)}");
		foreach (float side in new[] { -1f, 1f }) { float at = PadLaw.Alongside(side * 500, 10, (r, _) => Abs(r) < 22 ? 0 : -9); Check(Abs(at - side * 35) < 1, $"alongside on the near side: {at}"); }

		// Vertical landings: straight in, from the wrong side, from close by, and on a ship that sails and turns.
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.1f, 0.5f })
				foreach (var (lift, lag, strong, wind) in new[] { (1f, 0.4f, 1f, 0f), (0.8f, 0.7f, 0.5f, 7f), (1.3f, 0.3f, 2f, -7f) })
					foreach (var (start, face, speed0, ship, spin) in new[] { (new Vector3(500, 600, -12000), 0f, 150f, 0f, 0f), (new Vector3(3000, 300, 9000), 1f, 180f, 0f, 0f), (new Vector3(-200, 200, -1500), 0f, 130f, 0f, 0f), (new Vector3(8000, 500, 3000), 2f, 160f, 12f, 0f), (new Vector3(0, 400, -9000), 0f, 150f, 10f, 0.004f), (new Vector3(100, 60, -400), 0f, 20f, 0f, 0f),
						(new Vector3(-500, 150, -1500), 0.5f, 130f, 10f, 0.004f), (new Vector3(-900, 100, -200), 0.5f, 60f, 10f, 0.004f), (new Vector3(-3000, 200, -6000), 0.5f, 130f, 12f, 0.004f), (new Vector3(-3000, 200, -6000), 0.5f, 130f, 12f, 0f), (new Vector3(-982, 150, -1172), 0.5f, 130f, 10f, 0.004f), (new Vector3(-463, 100, -431), 0.5f, 60f, 10f, 0.004f), (new Vector3(-4600, 300, -7700), 0.5f, 130f, 10f, 0.008f), (new Vector3(400, 100, 700), 0.5f, 15f, 10f, 0f), (new Vector3(1500, 200, 2500), 3.6f, 120f, 12f, 0.004f), (new Vector3(1500, 200, 2500), 3.6f, 120f, 12f, 0f), (new Vector3(-150, 60, 60), 0.5f, 15f, 8f, 0.004f), (new Vector3(150, 60, -60), 0.5f, 15f, 8f, 0f) })
					{
						var x = new Jet(kind, weight, speed0, start.y, lift, lag, strong) { wind = new Vector3(wind, 0, wind) }; if (x.Read.MaxThrust * (1 - kind.Item8 / kind.Item3) * (1 + kind.Item7) * 0.95f < Laws.G) continue;
						x.pos = start; x.nose = face; x.v = new Vector3(Sin(face), 0, Cos(face)) * speed0 + x.wind; if (speed0 < 50) { x.angle = 80; x.rpm = 0.8f; }
						var deck = Vector3.zero; float dc = 0.5f, over = 0, t = 0, down = 0, drift = 0, miss = 0, lowest = 999, tilt = 0, stall = 0, passed = 0; bool on = false; var law = new SlowLaw(); law.Reset(x.State); var plane = new PlaneLaw(); plane.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(speed0, 0.3f);
						// A control tower 30 m high and 50 m from the pad, on the way in. 0.9.0 flew into one at Opal Airport.
						float sill = 0, gap = 999, look = 0; Vector2 tower = new Vector2(start.x, start.z).normalized * 50; if (ship > 0) tower = new Vector2(-Sin(dc), -Cos(dc)) * 50;
						float Build(Vector2 p) => (p - tower).magnitude < 18 ? 30 : 0;
						var pad = new PadLaw(x.Flying, 30 / D, x.pos, ship > 0 ? dc : null) { Beside = ship == 0 ? 0 : spin > 0 ? 36 : -40, Bow = 80, Stern = 70 }; float close = 99, far = 0, cross = 9999, abeam = 0;
						for (; t < 900; t += dt)
						{
							dc += spin * dt; var moving = new Vector3(Sin(dc), 0, Cos(dc)) * ship; deck += moving * dt; var from = x.pos - deck; if (ship > 0) { pad.Turn(dc); tower = new Vector2(-Sin(dc), -Cos(dc)) * 50; }
							bool contact = from.y <= 0 && pad.Phase == PadPhase.Down; if ((look -= dt) <= 0) { look = 0.5f; sill = PadLaw.Floor(from, x.v, pad.Phase, Build); } if ((new Vector2(from.x, from.z) - tower).magnitude < (ship > 0 ? 22 : 26)) gap = Min(gap, from.y - 30); pad.Step(from, x.v, moving, 150, sill, contact, false, dt); if (contact) { down = -x.v.y; drift = new Vector2(x.v.x - moving.x, x.v.z - moving.z).magnitude; miss = new Vector2(from.x, from.z).magnitude; break; }
							var s = x.State; bool was = on; on = SlowLaw.Use(on, s.Speed, pad.Speed, x.Flying, x.angle); if (on != was) { if (on) law.Reset(s); else { plane.Reset(s); sl.Reset(s.Speed, x.throttle); } }
							if (on) { var (ps, rs, ys) = law.Step(s, x.Stick, x.Read, x.v, pad.Wanted, Vector3.zero, x.Air, x.nose, pad.Course, pad.Phase == PadPhase.Down ? PadLaw.Level : x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle); }
							else { var (rs, ys) = plane.Track(s, x.Stick, pad.Track, 30 / D, dt, PlaneLaw.TurnGain); float ps = plane.Altitude(s, x.Stick, pad.Height + deck.y, s.Speed * Sin(10 / D), s.Speed * Sin(10 / D), dt); sl.Approach(s.Speed, pad.Speed, x.Read.MaxThrust, 0.89f, dt, 5, -4); x.Fly(ps, rs, ys, sl.Throttle, 0); if (sl.Throttle <= 0) x.v -= 0.5f * dt * x.v.normalized; }
							if (pad.Phase != PadPhase.Down) lowest = Min(lowest, from.y); if (ship > 0) { far = Max(far, new Vector2(from.x, from.z).magnitude); float z = from.x * Sin(dc) + from.z * Cos(dc); float side = from.x * Cos(dc) - from.z * Sin(dc); if (z < -70 && abeam * side < 0) cross = Min(cross, -z); abeam = side; if (pad.Phase < PadPhase.Above && z > -60 && z < 70 && from.y < 45) close = Min(close, Abs(from.x * Cos(dc) - from.z * Sin(dc))); } if (on) { tilt = Max(tilt, Abs(x.bank) * D); stall = Max(stall, x.Air.magnitude > 30 ? x.alpha : 0); } if (ship == 0 && pad.Phase >= PadPhase.Approach) passed = Max(passed, Vector3.Dot(from, new Vector3(Sin(pad.Course), 0, Cos(pad.Course)))); if (x.pos.y < -5 || float.IsNaN(x.pos.x)) break;
							if (verbose && Environment.GetEnvironmentVariable("SHOW") == $"pad {kind.Item1} {weight} {lift} {start.x} {start.z}" && (int)(t / dt) % 200 == 0) Console.WriteLine($"  t {t:F0} {pad.Phase} {(on ? "nozzles" : "wings")} from {from.x:F0} {from.y:F0} {from.z:F0} v {s.Speed:F0} want {pad.Speed:F0} h {pad.Height:F0} climb {x.v.y:F1}/{pad.Wanted.y:F1} pitch {x.pitch * D:F1} alpha {x.alpha:F1} bank {x.bank * D:F0} nose {x.nose * D:F0} track {pad.Track * D:F0} thr {x.throttle:F2} angle {x.angle:F0}");
						}
						Check(down > 0 && down < 1.8f && drift < 1.2f && miss < 6 && x.pitch * D < 4.5f && lowest > 5 && tilt < 37 && stall < (ship > 0 ? 20 : 15) && passed < 40 && gap > 4 && close > 24 && (cross > 750 || cross > 0.7f * -(start.x * Sin(0.5f) + start.z * Cos(0.5f))) && far < new Vector2(start.x, start.z).magnitude + 2500, $"pad {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag} stick {strong} wind {wind} from {start} ship {ship}: down after {t:F0} s at {down:F1} m/s, drifting {drift:F1} m/s, {miss:F1} m off, nose {x.pitch * D:F1} up, lowest before {lowest:F0} m, tilt {tilt:F0}, angle of attack {stall:F0}, overshot {passed:F0} m, {gap:F0} m over the tower, {close:F0} m beside the ship, crossed {cross:F0} m behind it, never further than {far:F0} m");
					}

		// A recorded flight: switched on at 31 m/s, 50 m up, behind a Tarantula that climbs, speeds up to 77 m/s and more, then slows down. It shot 200 m above it.
		foreach (var kind in Jets)
			foreach (float weight in new[] { 0.35f, 0.85f })
				foreach (var (lift, lag, strong) in new[] { (1f, 0.4f, 1f), (0.6f, 0.7f, 0.5f), (1.3f, 0.3f, 2f) })
					foreach (var (climb, top, last) in new[] { (10f, 550f, 77f), (4f, 300f, 50f), (10f, 550f, 148f), (0f, 80f, 77f), (6f, 400f, 100f) })
					{
						var x = new Jet(kind, weight, 31, 50, lift, lag, strong) { angle = 65 }; x.rpm = Min(9.7f / x.Read.MaxThrust / (1 + kind.Item7) / 0.9f, 1) - 0.075f; x.pitch = 0.01f; if (SlowLaw.Slowest(x.Flying, x.Read) > 30) continue;
						var form = new FormationLaw(); form.Reset(x.State); var law = new SlowLaw(); law.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(31, 0.8f); var lead = new Vector3(150, 80, 410); float lv = 60, vy = 0, above = 0, worst = 0, joined = 0, steep = 0, late = 0; bool on = true; int flips = 0;
						for (float t = 0; t < 420; t += dt)
						{
							lv = MoveTowards(lv, t < 240 ? last : 45, 1 * dt); vy = MoveTowards(vy, Clamp(0.3f * (top - lead.y), -climb, climb), 1.5f * dt); var v = new Vector3(0, vy, lv); lead += v * dt; var s = x.State; var ground = s; ground.Speed = x.v.magnitude;
							var (ps, rs, ys) = form.Step(ground, x.Stick, x.pos, lead, v, FormationLaw.Slot(FormationShape.Wedge, true, 100), 25, 15, 1000, FormationLaw.MaxBank(s.Speed, x.f[0], x.f[1]), dt, Vector3.forward); bool was = on;
							on = SlowLaw.Use(on, s.Speed, form.Speed, x.Flying, x.angle); if (on != was) { flips++; if (on) law.Reset(s); else { form.Reset(ground); sl.Reset(ground.Speed, x.throttle); } }
							if (on) { (ps, rs, ys) = law.Step(s, x.Stick, x.Read, x.v, form.Wanted, form.Change, x.Air, x.nose, form.Heading, x.Alpha, dt); x.Fly(ps, rs, ys, law.Power - 0.075f, law.Angle); steep = Max(steep, x.pitch * D); }
							else { sl.Approach(x.v.magnitude, form.Speed, x.Read.MaxThrust, 0.89f, dt, 6); x.Fly(ps, rs, ys, sl.Throttle, 0); }
							above = Max(above, x.pos.y - lead.y); if (joined == 0 && form.Off < 15) joined = t; if (t is > 200 and < 240 or > 380) worst = Max(worst, form.Off); if (t > 240) late = Max(late, Abs(x.pos.y - lead.y)); if (x.pos.y < 0) break;
							if (verbose && Environment.GetEnvironmentVariable("SHOW") is { } w && w == $"{kind.Item1} {weight} {lift} {top} {last}" && (int)(t / dt) % 100 == 0) Console.WriteLine($"  t {t:F0} {(on ? "nozzles" : "wings")} along {-form.Ahead:F0} height {x.pos.y:F0} dh {x.pos.y - lead.y:F0} v {s.Speed:F0} want {form.Speed:F0} lead {lv:F0} climb {x.v.y:F1} want {form.Wanted.y:F1} pitch {x.pitch * D:F1} alpha {x.alpha:F1} thr {x.throttle:F2} angle {x.angle:F0} load {law.Load:F2}");
						}
						Check(above < 70 && joined > 0 && worst < 15 && late < 15 && steep < 26 && x.pos.y > 0, $"chase {kind.Item1} {x.mass:F0} kg lift {lift} lag {lag} to {top} m at {last} m/s: joined in {joined:F0} s, at most {above:F0} m above, then {worst:F1} m off, slowing down within {late:F1} m of its height, pitch {steep:F0}, changes {flips}");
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
									on = SlowLaw.Use(on, s.Speed, form.Speed, x.Flying, x.angle); if (on != was) { flips++; if (on) law.Reset(s); else { form.Reset(ground); sl.Reset(ground.Speed, x.throttle); } }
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

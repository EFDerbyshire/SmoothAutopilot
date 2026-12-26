// Flies the helicopters: hover, forward flight, climbs, turns, stops.
using System;
using System.Linq;
using SmoothAutopilot;
using UnityEngine;
using static UnityEngine.Mathf;

internal static class HeloTest
{
	private const float dt = 0.02f, D = 57.29578f;
	private static readonly string show = Environment.GetEnvironmentVariable("SHOW");

	private static Rotors Read(Craft x) => x.Tilt ? TiltTest.Read(x) : x.Rotors;
	private static float Axis(Craft x, HeloLaw law) => x.Tilt ? (law.Wing * D + 20) / 110 : law.Fan > 0 ? 0.53f + 0.47f * law.Fan : law.Fan < 0 ? 0.47f + 0.47f * law.Fan : 0.5f;
	private static readonly string[] kinds = Environment.GetEnvironmentVariable("KIND") is { } only ? new[] { only } : new[] { "Chicane", "Ibis", "Tarantula" };

	internal static void Run(Action<bool, string> check, bool verbose)
	{
		foreach (string kind in kinds.Where(k => k != "Tarantula"))
			foreach (float extra in kind == "Ibis" ? new[] { 300f, 3000f, 5500f, 8200f } : new[] { 300f, 1500f, 3000f })
				foreach (float wind in new[] { 0f, 8f })
				{
					var x = new Craft(kind, extra, 100, 0) { wind = new Vector3(wind, 0, wind) }; var law = new HeloLaw(); float speed = 0, course = 0, height = 100, worst = 0, off = 0, tilt = 0, least = 9; string late = "";
					for (float t = 0; t < 380; t += dt)
					{
						float top = float.Parse(Environment.GetEnvironmentVariable("TOP") ?? (kind == "Ibis" ? extra > 8000 ? "75" : "110" : "80")), target = t < 40 ? 0 : t < 100 ? 40 : t < 200 ? 65 : t < 260 ? top : 0, before = course; speed = MoveTowards(speed, target, 2 * dt); height = t > 70 ? 150 : 100; course = MoveTowards(course, t > 130 ? 1.57f : 0, Min(0.35f, 3.57f / Max(x.Air.magnitude, 5)) * dt);
						Vector3 wanted = new Vector3(Sin(course), 0, Cos(course)) * speed, push = speed * (course - before) / dt * new Vector3(Cos(course), 0, -Sin(course)); wanted.y = Clamp(SlowLaw.Closing(height - x.pos.y, 0.3f, 1), -6, 6);
						var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, wanted, push, x.Air, x.Nose, course, dt); x.Fly(ps, rs, ys, law.Collective, Axis(x, law));
						if (float.IsNaN(x.v.x) || x.pos.y < 0) { late = "CRASH"; break; }
						if (t > 15 && t < 70 || t > 100) worst = Max(worst, Abs(x.pos.y - height)); if (t is > 30 and < 40 or > 365 or > 185 and < 200 or > 250 and < 260) off = Max(off, (x.v - wanted).magnitude); if (t > 10) { tilt = Max(tilt, Abs(x.Bank) * D); least = Min(least, x.Rotors.Spin); }
						if (show == $"{kind} {extra} {wind}" && (int)(t / dt) % 100 == 0) Console.WriteLine($"  t {t:F0} h {x.pos.y:F1} v {Vector3.Dot(x.v, new Vector3(Sin(course), 0, Cos(course))):F1}/{speed:F0} side {Vector3.Dot(x.v, new Vector3(Cos(course), 0, -Sin(course))):F1} climb {x.v.y:F2} pitch {x.Pitch * D:F1} bank {x.Bank * D:F1} nose {x.Nose * D:F0}/{course * D:F0} thr {x.throttle:F2} fan {law.Fan:F2} spin {x.Rotors.Spin:F3} T {x.rotors[0].Thrust / x.mass:F1} vrs {x.rotors[0].Settle:F2} cyc {x.pitch:F2} {x.roll:F2} {x.yaw:F2}");
					}
					check(late == "" && worst < 6 && off < 1 && tilt < 35, $"helo {kind} {x.mass:F0} kg wind {wind}: {late} height within {worst:F1} m, hover off {off:F2} m/s, tilt {tilt:F0}, rotor at least {least:F2}");
					if (verbose) Console.WriteLine($"helo {kind} {x.mass:F0} kg wind {wind}: {late} height within {worst:F1} m, hover off {off:F2} m/s, tilt {tilt:F0}, rotor at least {least:F2}");
				}

		// Told to fly faster than it can, it settles at its top speed without nodding.
		foreach (string kind in kinds.Where(k => k != "Tarantula"))
			foreach (float extra in new[] { 1500f, 3000f })
			{
				var x = new Craft(kind, extra, 100, 50); var law = new HeloLaw(); float high = -99, low = 99, off = 0, slow = 999, fast = 0;
				for (float t = 0; t < 160; t += dt)
				{
					var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, new Vector3(0, Clamp(SlowLaw.Closing(100 - x.pos.y, 0.3f, 1), -6, 6), 154), Vector3.zero, x.Air, x.Nose, 0, dt); x.Fly(ps, rs, ys, law.Collective, Axis(x, law));
					if (t > 100) { high = Max(high, x.Pitch * D); low = Min(low, x.Pitch * D); slow = Min(slow, x.v.z); fast = Max(fast, x.v.z); } off = Max(off, Abs(x.pos.y - 100));
					if (show == $"top {kind} {extra}" && (int)(t / dt) % 50 == 0) Console.WriteLine($"  t {t:F0} h {x.pos.y:F1} v {x.v.z:F1} climb {x.v.y:F2} pitch {x.Pitch * D:F1} thr {x.throttle:F2} fan {law.Fan:F2} spin {x.Rotors.Spin:F3} cyc {x.pitch:F2}");
				}
				string line = $"helo top speed {kind} {x.mass:F0} kg: {slow:F1} to {fast:F1} m/s, nods {high - low:F1}, height within {off:F1} m"; check(high - low < 1.5f && fast - slow < 1.5f && off < 8, line); if (verbose) Console.WriteLine(line);
			}

		// Chasing a leader that is too fast and off to the side, it turns towards it and then flies calmly.
		foreach (string kind in kinds)
			foreach (float v0 in new[] { 0f, 40f })
			{
				var x = new Craft(kind, kind == "Tarantula" ? 8000 : 1500, 300, v0); var law = new HeloLaw(); var form = new FormationLaw(); form.Reset(x.State); var lead = new Vector3(-400, 300, 300); float swung = 0, turned = 0, was = 0, nod = 0, up = 0, lv = 30, low = 0; string late = "";
				for (float t = 0; t < 150; t += dt)
				{
					lv = MoveTowards(lv, 160, 4 * dt); var v = new Vector3(0, 0, lv); lead += v * dt; var s = x.State; s.Speed = x.v.magnitude;
					form.Step(s, new Authority { PitchRate = 0.5f, RollRate = 1.2f }, x.pos, lead, v, new Vector2(-100, -100), 30, 0, 1000, 0.5f, dt, Vector3.forward);
					var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, form.Wanted, form.Change, x.Air, x.Nose, form.Heading, dt); x.Fly(ps, rs, ys, law.Collective, Axis(x, law));
					float bank = x.Bank * D, pitch = x.Pitch * D; if (Abs(bank - turned) > 1 || (bank - turned) * was > 0) { swung += Abs(bank - turned); was = Sign(bank - turned); turned = bank; } if (t > 40) { if (Abs(pitch - up) > 0.5f) { if (t > 41) nod += Abs(pitch - up); up = pitch; } low = Max(low, Abs(x.pos.y - 350)); }
					if (float.IsNaN(x.v.x)) { late = "CRASH"; break; }
					if (show == $"chase {kind} {v0}" && (int)(t / dt) % 50 == 0) Console.WriteLine($"  t {t:F0} v {x.v.magnitude:F0}/{lv:F0} wanted {form.Wanted} h {x.pos.y:F0} climb {x.v.y:F1} pitch {pitch:F0} bank {bank:F0} nose {x.Nose * D:F0} thr {x.throttle:F2} fan {law.Fan:F2} spin {x.Rotors.Spin:F2}");
				}
				string line = $"helo chase {kind} from {v0} m/s: {late} rolls {swung:F0} deg in all, nods {nod:F0}, height within {low:F0} m"; check(late == "" && swung < (kind == "Tarantula" ? 220 : 120) && nod < 25 && low < 12, line); if (verbose) Console.WriteLine(line);
			}

		foreach (string kind in kinds)
			foreach (float ship in new[] { 0f, 8f })
				foreach (float wind in new[] { 0f, 8f })
					foreach (float from in new[] { 0f, 60f })
					{
						// From a hover or a cruise, 4 km away and 150 m higher, onto a pad or a moving ship that also turns.
						var x = new Craft(kind, kind == "Tarantula" ? 8000 : 1500, 150, from) { wind = new Vector3(wind, 0, -0.5f * wind) }; var law = new HeloLaw(); Vector3 spot = new(600, 0, 4000); float way = 0.5f, sink = 99, off = 99, tilt = 0, low = 99, t = 0, speed = from, drift = 0, nod = 0, turned = 0, was = 0, hand = 0; string late = "never";
						var pad = new PadLaw(40, 0.35f, x.pos - spot, ship > 0 ? way : null) { Beside = ship == 0 ? 0 : wind > 0 ? 36 : -40, Bow = 80, Stern = 70 }; float cruise = kind == "Tarantula" ? 90 : 72;
						for (; t < 500; t += dt)
						{
							way += ship > 0 ? 0.003f * dt : 0; var moving = ship * new Vector3(Sin(way), 0, Cos(way)); spot += moving * dt; if (ship > 0) pad.Turn(way);
							var rel = x.pos - spot; bool contact = rel.y < 0.05f; pad.Step(rel, x.v, moving, cruise, PadLaw.Floor(rel, x.v, pad.Phase, _ => 0), contact, false, dt);
							if (contact) { sink = moving.y - x.v.y; off = new Vector2(rel.x, rel.z).magnitude; tilt = Max(Abs(x.Bank), Abs(x.Pitch)) * D; drift = new Vector2(x.v.x - moving.x, x.v.z - moving.z).magnitude; late = ""; break; }
							if (pad.Phase != PadPhase.Down) low = Min(low, rel.y);
							var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, pad.Wanted, Vector3.zero, x.Air, x.Nose, pad.Course, dt); hand += (ps - hand) * dt / 0.2f; x.Fly(hand, rs, ys, law.Collective, Axis(x, law));
							// How far the nose swings back and forth in all: turning points of the pitch more than half a degree apart.
							float pitch = x.Pitch * D; if ((pitch - turned) * was < 0 ? Abs(pitch - turned) > 0.5f : was == 0) { nod += Abs(pitch - turned); was = Sign(pitch - turned); turned = pitch; } else if ((pitch - turned) * was > 0) { nod += Abs(pitch - turned); turned = pitch; }
							if (float.IsNaN(x.v.x)) { late = "CRASH"; break; }
							if (show == $"pad {kind} {ship} {wind} {from}" && (int)(t / dt) % 100 == 0) Console.WriteLine($"  t {t:F0} {pad.Phase} {rel} v {x.v} wanted {pad.Wanted} pitch {x.Pitch * D:F1} bank {x.Bank * D:F1} nose {x.Nose * D:F0}/{pad.Course * D:F0} thr {x.throttle:F2} fan {law.Fan:F2} vrs {x.Rotors.Spin:F2} wing {x.wing:F0}");
						}
						string line = $"helo pad {kind} ship {ship} wind {wind} from {from}: {late} {t:F0} s, sinks {sink:F1} m/s, {off:F1} m off, drifts {drift:F1} m/s, tilt {tilt:F0}, never below {low:F0} m, nods {nod:F0}";
						check(late == "" && sink < 1.5f && off < 4 && drift < 0.7f && tilt < 10 && low > 9 && nod < 260, line); if (verbose) Console.WriteLine(line);
					}

		// The ship is right behind it: it flies a turn instead of stopping first.
		foreach (string kind in kinds)
			foreach (float v0 in new[] { 45f, 60f })
				foreach (float side in new[] { 0f, 400f })
				{
					var x = new Craft(kind, kind == "Tarantula" ? 8000 : 1500, 150, v0); var law = new HeloLaw(); float slowest = 999, low = 999, bank = 0, t = 0, round = 0, nod = 0, turned = 0; var spot = new Vector3(side, 0, -4000); var pad = new PadLaw(40, 0.35f, x.pos - spot, 1) { Beside = 36, Bow = 80, Stern = 70 }; string late = "";
					for (; t < 300 && pad.Phase < PadPhase.Beside; t += dt)
					{
						var moving = 8 * new Vector3(Sin(1), 0, Cos(1)); spot += moving * dt; var rel = x.pos - spot; pad.Step(rel, x.v, moving, v0, PadLaw.Floor(rel, x.v, pad.Phase, _ => 0), false, false, dt);
						var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, pad.Wanted, Vector3.zero, x.Air, x.Nose, pad.Course, dt); x.Fly(ps, rs, ys, law.Collective, Axis(x, law));
						if (float.IsNaN(x.v.x) || x.pos.y < 0) { late = "CRASH"; break; }
						if (round == 0) { slowest = Min(slowest, x.v.magnitude); low = Min(low, x.pos.y); bank = Max(bank, Abs(x.Bank) * D); float pitch = x.Pitch * D; if (Abs(pitch - turned) > 0.5f) { nod += Abs(pitch - turned); turned = pitch; } if (Vector3.Dot(x.v.normalized, -rel.normalized) > 0.95f && t > 5) round = t; }
						if (show == $"back {kind} {v0} {side}" && (int)(t / dt) % 50 == 0) Console.WriteLine($"  t {t:F0} {pad.Phase} {rel} v {x.v} wanted {pad.Wanted} pitch {x.Pitch * D:F1} bank {x.Bank * D:F1} nose {x.Nose * D:F0}/{pad.Course * D:F0} thr {x.throttle:F2} wing {x.wing:F0}");
					}
					string line = $"helo turn back {kind} from {v0} m/s, ship {side} m aside: {late} round in {round:F0} s, slowest {slowest:F0} m/s, lowest {low:F0} m, bank {bank:F0}, nods {nod:F0}, alongside in {t:F0} s"; check(late == "" && round > 0 && slowest > 0.6f * v0 && low > 125 && t < 299, line); if (verbose) Console.WriteLine(line);
				}

		// Joins a leader that turns, climbs, speeds up and stops.
		var leaders = new (string, Func<float, (float speed, float turn, float climb)>)[] {
			("steady", _ => (45, 0, 0)), ("turns", t => (45, t % 100 < 40 ? 0.08f : t % 100 is > 50 and < 90 ? -0.08f : 0, 0)), ("hovers", t => (t > 200 && t < 300 ? 0 : 40, 0, 0)), ("speeds", t => (t % 120 < 60 ? 55 : 30, 0, 0)), ("climbs", t => (40, 0, t % 80 < 30 ? 4 : t % 80 is > 40 and < 70 ? -4 : 0)) };
		foreach (string kind in kinds)
			foreach (var (route, plan) in leaders)
				foreach (float wind in new[] { 0f, 8f })
					foreach (var (shape, spacing) in new[] { (FormationShape.Wedge, 100f), (FormationShape.Line, 60f) })
						foreach (var (x0, y0, z0, v0) in new[] { (100f, -60f, -500f, 0f), (-600f, 100f, -2500f, 50f) })
						{
							var x = new Craft(kind, kind == "Tarantula" ? 8000 : 1500, 300 + y0, v0) { wind = new Vector3(wind, 0, 0) }; x.pos.x = x0; x.pos.z = z0; var law = new HeloLaw(); var form = new FormationLaw(); form.Reset(x.State); var slot = FormationLaw.Slot(shape, true, spacing);
							var lead = new Vector3(0, 300, 0); float lv = plan(0).speed, lc = 0, lclimb = 0, lturn = 0, joined = 0, worst = 0, end = 0, closest = 999, tilt = 0;
							for (float t = 0; t < 420; t += dt)
							{
								var (speed, turn, climb) = joined > 0 ? plan(t) : (plan(0).speed, 0, 0); lv = MoveTowards(lv, speed, 1.5f * dt); lturn = MoveTowards(lturn, turn, 0.05f * dt); lclimb = MoveTowards(lclimb, climb, dt); lc += lturn * dt;
								var v = new Vector3(Sin(lc) * lv, lclimb, Cos(lc) * lv); lead += v * dt; var s = x.State; s.Speed = x.v.magnitude;
								form.Step(s, new Authority { PitchRate = 0.5f, RollRate = 1.2f }, x.pos, lead, v, slot, 30, 0, 1000, 0.5f, dt, new Vector3(Sin(lc), 0, Cos(lc)));
								var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, form.Wanted, form.Change, x.Air, x.Nose, form.Heading, dt); x.Fly(ps, rs, ys, law.Collective, Axis(x, law));
								closest = Min(closest, (x.pos - lead).magnitude); if (joined == 0 && form.Off < 10) joined = t; if (joined > 0) tilt = Max(tilt, Abs(x.Bank) * D); if (joined > 0 && t > joined + (kind == "Tarantula" ? 60 : 25)) worst = Max(worst, form.Off); if (t > 400) end = Max(end, form.Off);
								if (float.IsNaN(x.v.x) || x.pos.y < 0) { joined = 0; break; }
								if (show == $"follow {kind} {route} {wind} {shape} {v0}" && (int)(t / dt) % 200 == 0) Console.WriteLine($"  t {t:F0} off {form.Off:F0} ahead {form.Ahead:F0} dh {x.pos.y - lead.y:F0} v {x.v.magnitude:F0}/{lv:F0} climb {x.v.y:F1}/{form.Wanted.y:F1} pitch {x.Pitch * D:F0} bank {x.Bank * D:F0} nose {(x.Nose - lc) * D:F0} thr {x.throttle:F2} fan {law.Fan:F2} spin {x.Rotors.Spin:F2}");
							}
							string line = $"helo follow {kind} {route} wind {wind} {shape} from {v0} m/s: joined in {joined:F0} s, then off by {worst:F1} m, {end:F1} at the end, closest {closest:F0}, tilt {tilt:F0}";
							check(joined is > 0 and < 250 && worst < (route is "speeds" ? 185 : route is "climbs" ? 150 : 45) && end < (route is "steady" or "hovers" ? 5 : 45) && closest > 30, line); if (verbose) Console.WriteLine(line);
						}
	}
}

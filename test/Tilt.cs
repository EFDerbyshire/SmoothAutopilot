// Flies the Tarantula: hover, forward flight, back to a hover.
using System;
using SmoothAutopilot;
using UnityEngine;
using static UnityEngine.Mathf;

internal static class TiltTest
{
	private const float dt = 0.02f, D = 57.29578f;

	internal static Jets Jets(Craft x)
	{
		float thrust = 0, aoa = 0; foreach (var p in x.props) { thrust += p.Thrust / x.mass; aoa += p.aoa / 4; }
		return new() { Thrust = thrust, MaxThrust = Max(thrust * 6 / Max(aoa, 0.5f), 1), Angle = 90 - x.wing, MaxAngle = 110 };
	}

	private static readonly string show = Environment.GetEnvironmentVariable("SHOW");

	internal static void Run(Action<bool, string> check, bool verbose)
	{
		foreach (float extra in new[] { 300f, 8000f, 16000f, 24000f })
			foreach (float wind in new[] { 0f, 8f })
			{
				var x = new Craft("Tarantula", extra, 100, 0) { wind = new Vector3(wind, 0, wind) }; var law = new HeloLaw(); float speed = 0, course = 0, height = 100, worst = 0, off = 0, tilt = 0, nose = 0; string late = ""; float carry = 1.1f * Sqrt(2 * x.mass * 9.81f * 1.15f / (1.225f * 104 * 1.3f)) + wind;
				for (float t = 0; t < 420; t += dt)
				{
					float target = t < 40 ? 0 : t < 100 ? 40 : t < 200 ? carry : t < 280 ? 120 : 0, before = course; speed = MoveTowards(speed, target, 2 * dt); height = t > 70 ? 150 : 100; course = MoveTowards(course, t > 130 ? 1.57f : 0, Min(0.35f, 2.6f / Max(x.Air.magnitude, 5)) * dt);
					Vector3 wanted = new Vector3(Sin(course), 0, Cos(course)) * speed, push = speed * (course - before) / dt * new Vector3(Cos(course), 0, -Sin(course)); wanted.y = Clamp(SlowLaw.Closing(height - x.pos.y, 0.3f, 1), -6, 6);
					var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, wanted, push, x.Air, x.Nose, course, dt); x.Fly(ps, rs, ys, law.Collective, (law.Wing * D + 20) / 110);
					if (float.IsNaN(x.v.x) || x.pos.y < 0) { late = "CRASH"; break; }
					if (t > 15 && t < 70 || t > 100) worst = Max(worst, Abs(x.pos.y - height)); if (t is > 30 and < 40 or > 405 or > 185 and < 200 or > 265 and < 280) off = Max(off, (x.v - wanted).magnitude); if (t > 10) { tilt = Max(tilt, Abs(x.Bank) * D); nose = Max(nose, Abs(x.Pitch) * D); }
					if (show == $"{extra} {wind}" && (int)(t / dt) % 100 == 0) { var j = Jets(x); Console.WriteLine($"  t {t:F0} h {x.pos.y:F1} v {Vector3.Dot(x.v, new Vector3(Sin(course), 0, Cos(course))):F1}/{speed:F0} side {Vector3.Dot(x.v, new Vector3(Cos(course), 0, -Sin(course))):F1} climb {x.v.y:F2} pitch {x.Pitch * D:F1} bank {x.Bank * D:F1} nose {x.Nose * D:F0}/{course * D:F0} thr {x.throttle:F2} wing {x.wing:F0}/{law.Wing * D:F0} T {j.Thrust:F1} max {j.MaxThrust:F1} aoa {x.props[0].aoa:F1} rpm {x.props[0].rpm:F0} stick {x.pitch:F2} {x.roll:F2} {x.yaw:F2}"); }
				}
				string line = $"tilt {x.mass:F0} kg wind {wind}: {late} height within {worst:F1} m, off {off:F2} m/s, tilt {tilt:F0}, pitch {nose:F0}, carried from {carry:F0}";
				check(late == "" && worst < 7.5f && off < (x.mass > 50000 ? 3.5f : 1) && tilt < 35, line); if (verbose) Console.WriteLine(line);
			}
	}

	// As selected in the panel: the speed jumps, first up to where the wings take over, then faster, then back to the rotors.
	internal static void Cross(Action<bool, string> check, bool verbose)
	{
		foreach (bool slow in new[] { false, true })
			foreach (var (extra, wind) in new[] { (300f, 0f), (5700f, 4f), (8000f, 0f), (14000f, 4f) })
			{
				Craft.HeavyK = slow ? 2 : 1; Craft.FlapK = slow && extra < 14000 ? 0.5f : 1; float slack = slow ? 0.2f : 0;
				var x = new Craft("Tarantula", extra, 150, 0) { wind = new Vector3(wind, 0, -wind) }; var law = new HeloLaw(); float hand = 0, back = 0, worst = 0, off = 0, nose = 0, low = 0, turned = 0, nod = 0; string late = ""; float carry = 1.1f * Sqrt(2 * x.mass * 9.81f * 1.15f / (1.225f * 104 * 1.3f)) + wind * 1.4f;
				for (float t = 0; t < 400; t += dt)
				{
					float target = t < 10 ? 0 : t < 60 ? 45 : t < 160 ? Max(carry, 77) : t < 250 ? 128 : 45;
					var wanted = new Vector3(0, Clamp(SlowLaw.Closing(150 - x.pos.y, 0.3f, 1), -6, 6), target);
					var (ps, rs, ys) = law.Step(x.State, Read(x), x.throttle, x.v, wanted, Vector3.zero, x.Air, x.Nose, 0, dt); hand += (ps - hand) * Min(dt / Max(slack, dt), 1); x.Fly(hand, rs, ys, law.Collective, (law.Wing * D + 20) / 110);
					if (float.IsNaN(x.v.x) || x.pos.y < 0) { late = "CRASH"; break; }
					float pitch = x.Pitch * D; worst = Max(worst, Abs(x.pos.y - 150)); if (t is > 145 and < 160 or > 235 and < 250 or > 385) off = Max(off, Abs(x.v.z - target)); nose = Max(nose, pitch); low = Min(low, pitch); if (Abs(pitch - turned) > 0.5f) { nod += Abs(pitch - turned); if (t > 250) back += Abs(pitch - turned); turned = pitch; }
					if (show == $"cross {extra} {wind}" && (int)(t / dt) % 50 == 0) { var j = Jets(x); Console.WriteLine($"  t {t:F0} h {x.pos.y:F1} v {x.v.z:F1}/{target:F0} climb {x.v.y:F2} pitch {pitch:F1} bank {x.Bank * D:F1} thr {x.throttle:F2} wing {x.wing:F0}/{law.Wing * D:F0} T {j.Thrust:F1} max {j.MaxThrust:F1} aoa {x.props[0].aoa:F1} rpm {x.props[0].rpm:F0} stick {x.pitch:F2}"); }
				}
				string line = $"tilt cross {(slow ? "sluggish " : "")}{x.mass:F0} kg wind {wind}: {late} height within {worst:F1} m, off {off:F1} m/s, pitch {low:F0} to {nose:F0}, nods {nod:F0}, {back:F0} of it slowing down";
				check(late == "" && worst < 8 && off < 2 && nod < (slow ? 110 : 90), line); if (verbose) Console.WriteLine(line);
			}
		Craft.HeavyK = Craft.FlapK = 1;
	}

	internal static Rotors Read(Craft x) { var r = x.Rotors; var j = Jets(x); r.Tilts = true; r.Wing = x.wing / D; r.Thrust = j.Thrust; float aoa = 0; foreach (var p in x.props) aoa += p.aoa / 24; r.Share = aoa; r.Lift = 0.5f * 1.225f * x.Air.sqrMagnitude * 104 * 4.71f / x.mass; return r; }

	internal static void Probe()
	{
		foreach (float extra in new[] { 300f, 12000f, 24000f })
			foreach (float speed in new[] { 0f, 40f, 80f, 120f })
				foreach (float lever in new[] { 0.3f, 0.6f, 1f })
				{
					// Held still in the air, to read the props.
					var x = new Craft("Tarantula", extra, 1000, speed); float ax = speed > 60 ? 1 : 0.18f + speed / 100;
					var pos = x.pos; x.tiltAt = ax;
					for (float t = 0; t < 12; t += dt) { x.v = new(0, 0, speed); x.w = default; x.X = Vector3.right; x.Y = Vector3.up; x.Z = Vector3.forward; x.Fly(0, 0, 0, lever, ax); }
					var before = x.v; x.v = new(0, 0, speed); x.w = default; x.Fly(0, 0, 0, lever, ax); var a = (x.v - new Vector3(0, 0, speed)) / dt; var j = Jets(x);
					Console.WriteLine($"{x.mass:F0} kg v {speed} lever {lever} wing {x.wing:F0} thrust {j.Thrust:F2} max {j.MaxThrust:F1} aoa {x.props[0].aoa:F2} rpm {x.props[0].rpm:F0} lift+g {a.y + 9.81f:F1} forward {a.z:F1}");
				}
	}
}

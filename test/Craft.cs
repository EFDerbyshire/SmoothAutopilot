// The game's own flight model for its two helicopters and the Tarantula, as far as it can be read: blades, engines, parts and fly-by-wire.
using SmoothAutopilot;
using UnityEngine;
using static UnityEngine.Mathf;

internal class Craft
{
	// The real one answers more slowly than its parts suggest, so tests can also make it heavier to turn and its flaps weaker.
	internal static float FlapK = 1, HeavyK = 1;
	internal const float dt = 0.02f, D = 57.29578f;
	internal Vector3 pos, v, wind, X = Vector3.right, Y = Vector3.up, Z = Vector3.forward, w; // w: turning about its own axes, as Unity counts it
	internal float mass, throttle = 0.4f, axis, pitch, roll, yaw; // stick after the game's sign: pitch + is nose down
	internal readonly string Kind; internal readonly bool Tilt, Ibis;
	private readonly float[][] parts; private Vector3 inertia, center, comp, was; private float power, ask, governor, governing;
	internal float Pitch => Asin(Clamp(Z.y, -1, 1)); internal float Bank => Atan2(-X.y, Y.y); internal float Nose => Atan2(Z.x, Z.z); internal Vector3 Air => v - wind;
	internal FlightState State => new() { Speed = Air.magnitude, Altitude = pos.y, ClimbRate = v.y, Pitch = Pitch, Bank = Bank, PitchRate = -w.x, RollRate = -w.z, YawRate = w.y, Track = v.x * v.x + v.z * v.z < 64 ? Nose : Atan2(v.x, v.z) };
	internal Rotors Rotors => new() { PitchRate = Min(Max3.x, 9.81f * GLimit / Max(Air.magnitude, 10)), YawRate = Max3.y, RollRate = Max3.z, Spin = Tilt ? 1 : rotors[0].speed / rotors[0].nominal, Sink = 4, Fans = Ibis, Vane = D * 0.1f * (Tilt ? 0.1f : 0.4f) * Clamp01((v.magnitude - 40) / 20) };
	private Vector3 Max3 => Tilt ? new(0.5f, 0.8f, 0.8f) : Ibis ? new(0.8f, 0.8f, 1.2f) : new(0.8f, 1, 1.2f);
	private float GLimit => Ibis ? 4 : 3;

	internal Craft(string kind, float extra, float height, float speed)
	{
		Kind = kind; Ibis = kind == "Ibis"; Tilt = kind == "Tarantula"; parts = Tilt ? Parts.QuadVTOL1 : Ibis ? Parts.UtilityHelo1 : Parts.AttackHelo1; pos = new(0, height, 0); v = new(0, 0, speed);
		foreach (var p in parts) { mass += p[3]; center += p[3] * new Vector3(p[0], p[1], p[2]); }
		center /= mass;
		foreach (var p in parts) { var a = new Vector3(p[0], p[1], p[2]) - center; inertia += (p[3]) * new Vector3(a.y * a.y + a.z * a.z + 0.7f, a.x * a.x + a.z * a.z + 0.7f, a.x * a.x + a.y * a.y + 0.7f); }
		inertia *= HeavyK * (1 + 0.5f * extra / mass); mass += extra;
		rotors = Tilt ? new Rotor[0] : Ibis ? new[] { new Rotor(this, new(0, 2.11f, 0), new(0, 1, 0.04f), 1, 1), new Rotor(this, new(0, 1.05f, 0), new(0, 1, 0.04f), -1, 1) } : new[] { new Rotor(this, new(0, 2.06f, 0.1f), new(0.03f, 1, 0.03f), 1, 0) };
		props = Tilt ? new[] { new Prop(-8.16f, 1.88f, 6.77f, -1), new Prop(8.16f, 1.88f, 6.77f, 1), new Prop(-10.47f, 2.6f, -5.05f, 1), new Prop(10.47f, 2.6f, -5.05f, -1) } : new Prop[0];
		axis = Tilt ? 0.18f : 0.5f; wing = 0; power = (Tilt ? 4 * 4.725e6f : 3e6f) * 0.5f; ask = power; governor = 0.5f; tiltAt = axis;
	}

	internal Vector3 World(Vector3 b) => b.x * X + b.y * Y + b.z * Z;
	internal Vector3 Local(Vector3 a) => new(Vector3.Dot(a, X), Vector3.Dot(a, Y), Vector3.Dot(a, Z));

	internal readonly Rotor[] rotors; internal readonly Prop[] props; internal float wing, tiltAt; private readonly float[] wings = new float[4], flaps = new float[4]; private readonly float[] fans = new float[2];

	// Blades as in SwashRotor and RotorShaft, all in the aircraft's own axes.
	internal class Rotor
	{
		private readonly Craft c; private readonly Vector3 at, up, right, ahead; private readonly int dir; private readonly bool ibis; internal float speed; internal readonly float nominal; private float angle, sp, sr, sc, wash, vrs, thrust; private readonly float[] flap, flapSpeed; internal float Torque, FromEngine;
		private readonly float len, mass = 90, spring, lift, stall, drag0, dragX, cyclic, collective, min, lag, yawC, rate, inertiaR, limit, hub, vrsPower; internal float Settle => vrs; internal float Thrust => thrust; internal float Collective => sc;
		internal Rotor(Craft c, Vector3 at, Vector3 up, int dir, int kind)
		{
			this.c = c; this.at = at; this.up = up.normalized; right = Vector3.Cross(this.up, Vector3.forward).normalized; ahead = Vector3.Cross(right, this.up); this.dir = dir; ibis = kind == 1; int n = ibis ? 3 : 4; flap = new float[n]; flapSpeed = new float[n];
			(len, spring, lift, stall, drag0, dragX, cyclic, collective, min, lag, yawC, rate, limit, hub, nominal, vrsPower) = ibis ? (6.9f, 250e3f, 0.03f, 14f, 0.003f, 0.4f, 6f, 13f, -0.1f, dir > 0 ? -40f : 40f, dir > 0 ? -0.3f : 0.3f, 20f, 120e3f, 1.09f, 270 * 0.10472f, 10f) : (6.4f, 40e3f, 0.09f, 13f, 0.0015f, 0.85f, 10f, 12f, 0f, -50f, 0f, 3f, 130e3f, 0.7f, 280 * 0.10472f, 25f);
			speed = nominal; inertiaR = 0.33333f * n * mass * (len + hub) * (len + hub);
		}
		internal float Request => Clamp((ibis ? 1.7e6f : 3.2e6f) * (1 + (nominal - speed) / nominal * 30), 0, (ibis ? 1.7e6f : 3.2e6f) * 1.1f);
		internal (Vector3 f, Vector3 m) Step(float power, float height)
		{
			FromEngine = Min(power / Max(speed, 1), limit); speed += (FromEngine + Torque - 1500) * dt / inertiaR;
			sp += Clamp(c.pitch - sp, -rate * dt, rate * dt); sr += Clamp(c.roll - sr, -rate * dt, rate * dt); sc += Clamp(c.throttle + c.yaw * yawC - sc, -rate * dt, rate * dt); sc = Clamp(sc + min, min, 1.1f);
			Vector3 air = c.Local(c.wind) - (wash + vrs * vrsPower) * up, move = c.Local(c.v), force = default, moment = default, arm = at - c.center; float step = dt / 4;
			var move2 = move + Vector3.Cross(c.w, arm);
			for (int f = 0; f < 4; f++)
			{
				angle += speed * dir * step;
				for (int b = 0; b < flap.Length; b++)
				{
					float at0 = angle + b * 2 * PI / flap.Length; Vector3 hinge = Sin(at0) * right + Cos(at0) * ahead, side = Cos(at0) * right - Sin(at0) * ahead, go = side * dir;
					float swash = lag / D; Vector3 sf = Sin(swash) * right + Cos(swash) * ahead, sx = Cos(swash) * right - Sin(swash) * ahead;
					float set = -Vector3.Dot(hinge, sf) * sp * cyclic - Vector3.Dot(hinge, sx) * sr * cyclic + sc * collective, turn = 0;
					Vector3 span = Cos(flap[b]) * hinge + Sin(flap[b]) * up, over = Cos(flap[b]) * up - Sin(flap[b]) * hinge, all = default, twist = default;
					for (int i = 0; i < 3; i++)
					{
						float r = len * (i + 1) / 3, pace = speed * (r + hub) * Cos(flap[b]), inc = (set + 8 * (1 - r / len)) / D; var here = hub * hinge + r * span;
						var vel = pace * go - air + move2 + Vector3.Cross(c.w, here) + r * flapSpeed[b] * over;
						Vector3 chord = Cos(inc) * go + Sin(inc) * over, face = Cos(inc) * over - Sin(inc) * go; float a = -Atan2(Vector3.Dot(vel, face), Vector3.Dot(vel, chord)) * D, sq = vel.sqrMagnitude, cl = a * lift;
						if (Abs(a) > stall) cl = SmoothStep(cl, Sin(2 * a / D) * lift * stall, (Abs(a) - stall) * 0.1f);
						var push = Vector3.Cross(span, vel).normalized; if (Vector3.Dot(push, over) < 0) push = -push;
						// Lift stands across the air, on the side of the blade's top.
						var part = cl * sq * push - (drag0 + dragX - Cos(2 * a / D) * dragX) * sq * vel.normalized;
						part += mass / 3 * -9.81f * c.Local(Vector3.up) + mass / 3 * pace * pace / (r + hub) * hinge;
						turn += Vector3.Dot(part, over) * r; all += part; twist += Vector3.Cross(here, part);
					}
					all *= 1.225f; float stiff = spring * (Abs(flap[b]) > 0.5f ? 5 : 1); turn += -stiff * flap[b] - flapSpeed[b] * 16e3f;
					flapSpeed[b] += step * turn / (0.33333f * mass * len * len); flap[b] += step * flapSpeed[b]; float rest = turn / (len * 0.7f); all -= rest * over; twist -= Vector3.Cross((hub * hinge + len * span) * 0.7f, rest * over); force += all; moment += twist;
				}
			}
			force /= 4; moment /= 4; Torque = Vector3.Dot(moment, up); moment -= Torque * up; Torque *= dir; thrust = Vector3.Dot(force, up);
			float glide = Abs(Vector3.Dot(ahead, move)) + Abs(Vector3.Dot(right, move)), n6 = SmoothStep(1, 0, InverseLerp(glide, 8.2f, 12.3f)); wash = Lerp(wash, n6 * thrust * 0.015f / (PI * len * len), dt);
			vrs = Lerp(vrs, Clamp01(Min(Vector3.Dot(move, -up), 10) - (4 + glide * 0.4f)), 0.25f * dt);
			moment += speed * 0.5f * inertiaR * new Vector3(-c.w.x, 0, -c.w.z);
			return (force, moment + Vector3.Cross(arm, force));
		}
	}

	internal class Prop
	{
		internal readonly Vector3 at; private readonly int dir; internal float rpm = 600, set = 8, aoa = 3, Thrust; private float errBefore, sum; internal Prop(float x, float y, float z, int dir) { at = new(x, y, z); this.dir = dir; }
		internal float Request(float lever) => Clamp((lever + (1 - rpm / 600) * 5) * 4.725e6f, 0, 7.1e6f);
		// `axis` is the way it pulls.
		internal (Vector3 f, Vector3 m) Step(Craft c, float power, Vector3 way)
		{
			var arm = at - c.center; float ratio = rpm / 600, want = c.throttle * 6 + Min((ratio - 1) * 60, 0), along = Clamp(Vector3.Dot(way, c.Local(c.v)) * 0.01f, -1, 1), up = Clamp01(way.y);
			want = Lerp(Max(want, -1), -1.5f, Min(c.throttle - 0.3f, 0) * Max(along, 0) * 2) + c.roll * -at.x * up * 0.4f + c.pitch * -at.z * up;
			float err = want - aoa; sum += err * dt; float output = 2 * err + 0.001f * sum + 0.3f * (err - errBefore) / dt; errBefore = err; set = Clamp(set + Clamp(output, -10, 10) * dt, -7, 35);
			var flow = c.Local(c.Air) + Vector3.Cross(c.w, arm); Vector3 a1 = Vector3.Cross(way, Vector3.right).normalized; if (a1.sqrMagnitude < 0.5f) a1 = Vector3.forward; var a2 = Vector3.Cross(way, a1); Vector3 force = default; float hub = 0; aoa = 0;
			for (int b = 0; b < 7; b++)
			{
				float g = b * 2 * PI / 7; Vector3 span = Cos(g) * a1 + Sin(g) * a2, go = Vector3.Cross(way, span) * dir; var vel = flow + 4.9f * rpm * 0.1047f * 0.75f * go; float inc = set / D; Vector3 chord = Cos(inc) * go + Sin(inc) * way, face = Cos(inc) * way - Sin(inc) * go;
				float a = -Atan2(Vector3.Dot(vel, face), Vector3.Dot(vel, chord)) * D; aoa += a / 7; float m = vel.magnitude, fastS = Max((m - 300) / 30, 1); var drag = 1.225f * m * 0.007f * fastS * vel; var f = 1.225f * PI * 24 / 7 * m * 0.2f / fastS * -2 * Vector3.Dot(vel, face) * face - drag; hub += Vector3.Dot(f, go) * 4.9f * 0.75f; force += f;
			}
			float engine = Min(power * 9.5488f / Max(rpm, 1), Clamp(ratio * 5, 0.3f, 1) * 8e5f); rpm = Max(rpm + (engine + hub) / 8000 * dt * 9.5488f, 0); Thrust = Vector3.Dot(force, way);
			return (force, Vector3.Cross(arm, force) - hub * 0 * way);
		}
	}

	// Stick, nose up and right positive.
	internal void Fly(float stick, float rolls, float rudder, float lever, float axis1)
	{
		throttle = Clamp01(lever); axis = Clamp01(axis1); float s = Max(v.magnitude, 0.1f), glim = GLimit * 9.81f / Max(s, 10);
		// HeloFlyByWire.
		Vector3 direct = Tilt ? new(3, 3, 3) : Ibis ? new(0.8f, 0.8f, 0.8f) : new(0.7f, 0.7f, 0.7f), pf = Tilt ? new(2, 0, 0.2f) : Ibis ? new(10, 0.3f, 1) : new(2, 2, 2), df = Tilt ? new(0.03f, 0, 0.01f) : Ibis ? new(0.03f, 0.03f, 0.03f) : new(0.03f, 0.6f, 0.03f);
		var e = w - new Vector3(Clamp(-stick * Max3.x, -glim, glim), rudder * Max3.y, -rolls * Max3.z); var de = (e - was) / dt; was = e;
		if (s > 40) { var l = Local(v); e.y -= Atan2(l.x, l.z) * D * 0.1f * (Tilt ? 0.1f : 0.4f) * Clamp01((s - 40) / 20); }
		comp -= (Vector3.Scale(e, pf) + Vector3.Scale(de, df)) * dt; comp = new(Clamp(comp.x, -1, 1), Clamp(comp.y, -1, 1), Clamp(comp.z, -1, 1));
		pitch = Clamp(-e.x * direct.x + comp.x, -1, 1); yaw = Clamp(-e.y * direct.y + comp.y, -1, 1); roll = -Clamp(-e.z * direct.z + comp.z, -1, 1);

		Vector3 force = default, moment = default; float total = 0; foreach (var r in rotors) total += r.Request; foreach (var p in props) total += p.Request(throttle);
		float[] fan = { 0, 0 }; if (Ibis) for (int i = 0; i < 2; i++) { fan[i] = Clamp01((axis - 0.53f) / 0.47f) - Clamp01((0.47f - axis) / 0.47f) + yaw * (i == 0 ? 0.5f : -0.5f); total += Min(1.1e6f * Max(Abs(fan[i]), 0.025f), 1.1e6f); }
		float have = Tilt ? 4 * 4.725e6f : Ibis ? 4.52e6f : 3.44e6f; governor = SmoothDamp(governor, total / have, ref governing, Ibis ? 0.1f : 0.5f, 1000, dt); power = have * Clamp01(governor); float share = power / Max(total, 1); ask = share;
		foreach (var r in rotors) { var (f, m) = r.Step(r.Request * share, pos.y); force += f; moment += m; }
		if (Ibis) { for (int i = 0; i < 2; i++) { float p = Min(1.1e6f * Max(Abs(fan[i]), 0.025f), 1.1e6f) * share, t = Pow(2 * 1.225f * p * p, 0.3333f) * Sign(fan[i]); if (Abs(fan[i]) < 0.025f) t = 0; fans[i] += (t - fans[i]) * dt / 0.12f; var f = new Vector3(0, 0, fans[i]); force += f; moment += Vector3.Cross(new Vector3(i == 0 ? -2.11f : 2.11f, -0.45f, -5.98f) - center, f); } }
		else if (!Tilt) moment += new Vector3(0, Clamp(yaw * 14000, -17e3f, 17e3f) * 8.5f, 0);
		if (Tilt)
		{
			tiltAt += Clamp(axis - tiltAt, -0.08f * dt, 0.08f * dt); wing = 0;
			for (int i = 0; i < 4; i++)
			{
				float g = Lerp(-20, 90, (i % 2 == 0 ? 0.15f : -0.15f) * yaw * Clamp01(1 - wings[i] * 0.03f) + tiltAt); wings[i] += Clamp(g - wings[i], -20 * dt, 20 * dt); wing += wings[i] / 4; var way = new Vector3(0, Cos(wings[i] / D), Sin(wings[i] / D));
				var (f, m) = props[i].Step(this, props[i].Request(throttle) * share, way); force += f; moment += m;
			}
		}
		foreach (var p in parts)
		{
			var arm = new Vector3(p[0], p[1], p[2]) - center; var l = Local(Air) + Vector3.Cross(w, arm); float sq = l.sqrMagnitude; if (sq < 0.01f) continue; bool upright = p[7] > 0; float g = p[8] > 0 ? (wings[(p[0] > 0 ? 1 : 0) + (p[2] < 0 ? 2 : 0)] - 90) / D : 0; // the wing lies flat at 90
			Vector3 chord = new(0, -Sin(g), Cos(g)), face = upright ? Vector3.right : new Vector3(0, Cos(g), Sin(g)), span = upright ? Vector3.up : Vector3.right; float a = -Atan2(Vector3.Dot(l, face), Vector3.Dot(l, chord)), cl, cd;
			if (Tilt && p[8] > 0 && p[4] > 5 && p[4] < 7.5f)
			{
				// The flaps move slowly, and the wing before them turns their air by up to half a radian.
				int i = (p[0] > 0 ? 1 : 0) + (p[2] < 0 ? 2 : 0); float full = Clamp((p[2] > 0 ? -1 : 1) * pitch * 0.52f + (p[0] > 0 ? -1 : 1) * roll * 0.26f, -0.6f, 0.6f); flaps[i] = MoveTowards(flaps[i], full, 25 / D * dt); a = MoveTowards(a, 0, 0.5f) + FlapK * flaps[i];
			}
			// The inner wings are set at an angle, the front ones more.
			else if (Tilt && p[8] > 0 && p[4] > 11) a += (p[2] > 0 ? 0.14f : 0.052f);
			if (p[6] < 0) { cl = 1.8f * Sin(5 * a); cd = 1.5f * (1 - Cos(2 * a)) + 0.02f; } else if (Tilt) { float b = Abs(a), k = Clamp01(b - 0.5f); cl = Sign(a) * (b < 0.5f ? 3.81f * b * (1 - 2 * b) * (1 - 2 * b) + 1.5f * 4 * b * b * (3 - 4 * b) : 1.5f * (1 - k * k * (3 - 2 * k))); cd = 0.003f + 0.2f * SmoothStep(0, 1, b / 1.5f); } else { cl = Clamp(5 * a, -1, 1) * Clamp01((1.57f - Abs(a)) * 2); cd = Lerp(0.013f, 0.6f, Abs(a) / 1.5f); }
			var n = Vector3.Cross(l, span).normalized; if (Vector3.Dot(n, face) < 0) n = -n; var part = 0.5f * 1.225f * sq * (p[4] * cl * n - (p[4] * cd + 0.5f * p[5]) * l.normalized); force += part; moment += Vector3.Cross(arm, part);
		}
		v += (World(force) / mass - 9.81f * Vector3.up) * dt; pos += v * dt; var gyro = new Vector3((inertia.y - inertia.z) * w.y * w.z, (inertia.z - inertia.x) * w.z * w.x, (inertia.x - inertia.y) * w.x * w.y);
		moment += gyro; w += new Vector3(moment.x / inertia.x, moment.y / inertia.y, moment.z / inertia.z) * dt; var turn3 = World(w) * dt; X += Vector3.Cross(turn3, X); Z += Vector3.Cross(turn3, Z); Z = Z.normalized; X = (X - Vector3.Dot(X, Z) * Z).normalized; Y = Vector3.Cross(Z, X);
	}
}

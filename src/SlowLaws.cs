using UnityEngine;

namespace SmoothAutopilot;

// What the nozzles do now and can do. Thrust per tonne, so in m/s2. Angles in degrees, 0 is straight back.
internal struct Jets
{
	internal float Thrust, MaxThrust, Angle, MinAngle, MaxAngle;
	// How much a lift fan adds to the downward part of the thrust, and the share of its thrust the engine keeps at full swivel.
	internal float Fan;
}

// Turns vectors between the plane's own (right, up, ahead) and the world's. Unity's Quaternion does the same, but only runs inside the game.
internal readonly struct Body
{
	private readonly Vector3 right, up, ahead;

	internal Body(float pitch, float bank, float heading)
	{
		ahead = new(Mathf.Sin(heading) * Mathf.Cos(pitch), Mathf.Sin(pitch), Mathf.Cos(heading) * Mathf.Cos(pitch));
		Vector3 level = new(Mathf.Cos(heading), 0f, -Mathf.Sin(heading)), top = Vector3.Cross(ahead, level);
		right = Mathf.Cos(bank) * level - Mathf.Sin(bank) * top;
		up = Mathf.Cos(bank) * top + Mathf.Sin(bank) * level;
	}

	internal Vector3 ToWorld(Vector3 v) => v.x * right + v.y * up + v.z * ahead;
	internal Vector3 ToBody(Vector3 v) => new(Vector3.Dot(v, right), Vector3.Dot(v, up), Vector3.Dot(v, ahead));
}

// Flies slower than the wings can carry the plane: the thrust makes up what they lack. Vectors are (east, up, north).
// It measures what the wings do instead of knowing it, so it works the same from full flying speed down to a hover.
internal class SlowLaw
{
	private const float Smooth = 0.25f, MaxLean = 35f * Mathf.Deg2Rad;
	// Wings lift a little even level with the air. The part of the weight the thrust always keeps, so that it can also push less.
	private const float NoLift = 3f * Mathf.Deg2Rad, Reserve = 1.5f;

	private Vector3 before, measured, wings;
	private Vector2 pushed;
	private float bankCommand, pitchCommand, attack, wing, slope, noseBefore, turning;
	private bool started;

	internal float Angle { get; private set; }
	// Share of full thrust to ask for.
	internal float Power { get; private set; }
	// What the thrust has to carry, as a share of what it can carry at most.
	internal float Load { get; private set; }
	// The slowest it can fly. Climbing any slower would cost the speed that holds it up.
	internal float Least;

	internal void Reset(in FlightState s)
	{
		started = false;
		bankCommand = s.Bank;
		pitchCommand = s.Pitch;
	}

	// The lowest speed at which wings and thrust carry the plane with some reserve. `flying` is where the wings can do it alone.
	internal static float Slowest(float flying, in Jets jets)
	{
		float missing = 1f - 0.9f * jets.MaxThrust * (1f + jets.Fan) / Laws.G;
		return missing <= 0f ? 0f : flying * Mathf.Sqrt(Mathf.Min(1.6f * missing, 1f));
	}

	// Whether to fly on the nozzles. The wings take over again only once they carry the plane.
	internal static bool Use(bool on, float speed, float wanted, float flying, float angle) => on
		? wanted < 1.07f * flying || speed < 1.07f * flying || (angle > 20f && speed < 1.25f * flying)
		: speed < 0.9f * flying || (speed < 1.25f * flying && wanted < 0.97f * flying);

	internal static float Closing(float distance, float gain, float accel) =>
		Mathf.Sign(distance) * Mathf.Min(gain * Mathf.Abs(distance), Mathf.Sqrt(2f * accel * Mathf.Abs(distance)));

	private static float Steepest(float speed) => 3f + 0.2f * speed;

	// The climb rate and the speed that keep it over what lies ahead. `ground` gives the height of the ground in so many seconds.
	// Slows down when the ground rises faster than it can climb.
	internal static (float climb, float speed) Clear(float altitude, float speed, float wanted, float slowest, System.Func<float, float> ground)
	{
		float margin = 20f + 0.2f * speed, climb = float.MinValue, slope = 0f;
		for (float t = 0f; t <= 20f; t += 0.5f)
		{
			float rise = ground(t) + margin - altitude;
			if (t <= 10f) climb = Mathf.Max(climb, Closing(rise, 0.3f, 1f));
			// It takes about 3 seconds to get into the climb.
			float needed = rise / Mathf.Max(t - 3f, 1f);
			if (rise > 0f) climb = Mathf.Max(climb, needed);
			if (rise > 0f) slope = Mathf.Max(slope, rise / Mathf.Max((t - 3f) * speed, 20f));
		}
		// It can climb 3 m/s plus a fifth of its speed. The rest of that is reserve.
		float most = slope > 0.2f ? 3f / (slope - 0.2f) * 0.8f : float.MaxValue;
		return (Mathf.Min(climb, Steepest(speed)), Mathf.Max(Mathf.Min(wanted, most), slowest));
	}

	// `velocity` and `wanted` are against the ground, `push` is how the wanted velocity changes, `air` is the way the plane moves through the air,
	// `nose` and `heading` where it points and should point once it is too slow to fly nose first. `alpha` is the angle the wings like best.
	// Returns stick, nose up and right positive, and the turn rate for the rudder.
	internal (float pitch, float roll, float yaw) Step(in FlightState s, in Authority a, in Jets jets, Vector3 velocity, Vector3 wanted, Vector3 push, Vector3 air, float nose, float heading, float alpha, float dt)
	{
		var body = new Body(s.Pitch, s.Bank, nose);
		Vector3 ahead = new(Mathf.Sin(nose), 0f, Mathf.Cos(nose)), right = new(ahead.z, 0f, -ahead.x), gravity = Laws.G * Vector3.up;
		float now = jets.Angle * Mathf.Deg2Rad;
		var jet = jets.Thrust * new Vector2(Mathf.Cos(now), Mathf.Sin(now) * (1f + jets.Fan));
		if (!started)
		{
			started = true;
			before = velocity;
			measured = Vector3.zero;
			pushed = jet;
			wings = gravity - body.ToWorld(new Vector3(0f, jet.y, jet.x));
			wing = 0f;
			noseBefore = nose;
			turning = 0f;
			slope = Mathf.Asin(Mathf.Clamp(air.y / Mathf.Max(air.magnitude, 1f), -1f, 1f));
		}
		// Both smoothed the same way, so that their difference is only what the air does.
		measured += (Vector3.ClampMagnitude((velocity - before) / dt, 40f) - measured) * dt / Smooth;
		before = velocity;
		pushed += (jet - pushed) * dt / Smooth;
		wings += (measured + gravity - body.ToWorld(new Vector3(0f, pushed.y, pushed.x)) - wings) * dt / Smooth;

		float through = air.magnitude, steepest = Steepest(through);
		wanted.y = Mathf.Clamp(wanted.y, -steepest, steepest * (Least > 1f ? Mathf.InverseLerp(0.95f, 1.15f, through / Least) : 1f));
		var change = 0.5f * (wanted - velocity) + push;
		float forward = Mathf.Clamp(Vector3.Dot(change, ahead), -2.5f, Mathf.Lerp(3f, 6f, Mathf.InverseLerp(30f, 60f, air.magnitude)));
		// Leaning takes lift as well, so a heavy plane has to turn gently.
		float spare = Mathf.Max(wings.y, 0f) + 0.95f * jets.MaxThrust * (1f + jets.Fan), sideways = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(spare * spare - Laws.G * Laws.G, 0f)), 1f, Mathf.Lerp(2.5f, 6.5f, Mathf.InverseLerp(15f, 35f, new Vector2(air.x, air.z).magnitude)));
		// Gently when fast, because rolling takes a second and the plane would swing from side to side.
		float fast = Mathf.InverseLerp(12f, 35f, new Vector2(air.x, air.z).magnitude), aside = Mathf.Clamp(Vector3.Dot(Mathf.Lerp(0.5f, 0.3f, fast) * (wanted - velocity) + push, right), -sideways, sideways);
		float up = Mathf.Clamp(1.2f * (wanted.y - velocity.y) + push.y, -3f, 3f);

		var need = body.ToBody(forward * ahead + aside * right + (Laws.G + up) * Vector3.up - wings);
		float lift = 1f + jets.Fan, most = jets.MaxThrust, along = need.z;
		// Climbing must not use up the thrust that keeps the speed: a heavy plane then loses its wings' help and falls.
		float keep = Mathf.Clamp(along - Mathf.Max(forward - 1f, 0f), 0f, 0.5f * most);
		float down = Mathf.Clamp(need.y / lift, 0.02f * Laws.G, Mathf.Sqrt(most * most - keep * keep));
		Load = need.y / (lift * most);
		// Holding the height comes before changing the speed.
		float left = Mathf.Sqrt(Mathf.Max(most * most - down * down, 0f));
		along = Mathf.Clamp(along, -left, left);
		float angle = Mathf.Clamp(Mathf.Atan2(down, along) * Mathf.Rad2Deg, jets.MinAngle, jets.MaxAngle);
		Angle = angle;
		float sin = Mathf.Sin(angle * Mathf.Deg2Rad), cos = Mathf.Cos(angle * Mathf.Deg2Rad);
		Power = Mathf.Clamp01((angle <= jets.MinAngle || angle >= jets.MaxAngle ? Mathf.Max(down * sin + along * cos, down / Mathf.Max(sin, 0.3f)) : new Vector2(along, down).magnitude) / most);

		// The wings only lift what the thrust doesn't. If they lifted more, the plane would shoot up.
		float climbing = Mathf.Asin(Mathf.Clamp(air.y / Mathf.Max(through, 1f), -1f, 1f)), square = Mathf.Max(through * through, 100f), lifted = body.ToBody(wings).y, flown = s.Pitch - climbing + NoLift;
		if (flown > 0.03f || wing == 0f)
		{
			float lifting = Mathf.Max(lifted, 0f) / (square * Mathf.Max(flown, 0.03f));
			wing = wing == 0f ? lifting : wing + (lifting - wing) * dt / 1.5f;
		}
		// When speeding up, everything moves to the wings, except what nozzles that can't point straight back lift anyway.
		float reserve = Reserve * Mathf.InverseLerp(6f, 1f, new Vector2(wanted.x - velocity.x + air.x, wanted.z - velocity.z + air.z).magnitude - through);
		if (jets.MinAngle > 0f) reserve = Mathf.Clamp(need.z * Mathf.Tan(jets.MinAngle * Mathf.Deg2Rad), reserve, 0.7f * most);
		// Nozzles that turn past straight down only brake with thrust, and that lifts as well.
		if (need.z < 0f && jets.MaxAngle > 95f) reserve = Mathf.Max(reserve, Mathf.Min(-need.z * Mathf.Tan((180f - jets.MaxAngle) * Mathf.Deg2Rad), 0.6f * most));
		attack = Mathf.Clamp((need.y + lifted - reserve) / Mathf.Max(wing * square, 0.01f) - NoLift, -0.06f, alpha);

		// The nose stays a little above the way it should fly, which changes no faster than the plane can. Once slow, leaning back helps the nozzles brake.
		float bend = 3f / Mathf.Max(through, 15f) * dt;
		slope += (climbing - slope) * dt / 3f;
		slope = Mathf.MoveTowards(slope, Mathf.Asin(Mathf.Clamp((wanted.y - velocity.y + air.y) / Mathf.Max(through, 1f), -0.3f, 0.3f)), bend);
		float path = slope * Mathf.InverseLerp(15f, 45f, through);
		float brake = angle < jets.MaxAngle ? 0f : Mathf.Clamp((-along - down / Mathf.Tan(Mathf.PI - Mathf.Max(jets.MaxAngle, 90.01f) * Mathf.Deg2Rad)) / Laws.G, 0f, 0.12f) * Mathf.InverseLerp(70f, 40f, through);
		pitchCommand = Mathf.MoveTowards(pitchCommand, path + attack + brake, 0.15f * dt);
		float pitchRate = Mathf.Clamp(1.2f * (pitchCommand - s.Pitch), -0.2f, 0.2f);

		// Leans to the side it wants to go. When fast enough, the nose follows the turn, otherwise it points where it is told.
		float bank = Mathf.Clamp(Mathf.Atan2(aside, Laws.G + up), -MaxLean, MaxLean);
		bankCommand = Mathf.MoveTowards(bankCommand, bank, 0.4f * dt);
		float rate = Mathf.Clamp(1.2f * Laws.AngleError(s.Bank, bankCommand), -0.4f, 0.4f);
		float roll = Mathf.Clamp((rate + 5f * (rate - s.RollRate)) / a.RollRate, -1f, 1f);
		float turn = Laws.G * Mathf.Tan(s.Bank) / Mathf.Max(through, 20f) * fast;
		float point = Laws.AngleError(nose, Laws.AngleError(0f, heading + fast * Laws.AngleError(heading, Mathf.Atan2(air.x, air.z))));
		// The tail alone lets the nose swing from side to side for a long time.
		turning += (Laws.AngleError(noseBefore, nose) / dt - turning) * dt / 0.1f;
		noseBefore = nose;
		float yaw = Mathf.Clamp(turn + 0.8f * point, -0.5f, 0.5f);
		return (Mathf.Clamp((pitchRate + 0.5f * (pitchRate - s.PitchRate)) / a.PitchRate, -1f, 1f), roll, Mathf.Clamp(yaw + 1.5f * (yaw - turning), -1f, 1f));
	}
}

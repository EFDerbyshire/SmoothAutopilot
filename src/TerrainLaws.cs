using System;
using UnityEngine;

namespace SmoothAutopilot;

// Ground collision avoidance: flies the recovery ahead of time, and starts it when waiting any longer would come too close to the ground.
internal class GuardLaw
{
	private const float Step = 0.1f, Horizon = 12f, Margin = 20f, FollowMargin = 5f;
	// The recovery is planned with less than the plane can do. The rest makes up for heavy loads and slow controls.
	private const float PlannedPull = 0.75f, PlannedRoll = 0.38f, Steepest = 1f;

	internal bool Active { get; private set; }

	internal void Reset() => Active = false;

	private static float PathAngle(in FlightState s) => Mathf.Asin(Mathf.Clamp(s.ClimbRate / Mathf.Max(s.Speed, 1f), -1f, 1f));

	// `limit` is the G limit, which the wings reach at the corner speed.
	private static float Pull(float speed, float limit, float corner) => limit * Mathf.Min(speed * speed / (corner * corner), 1f);

	// How far above the ground the recovery stays if it starts after `delay` seconds. `climb` is the slope the engine can keep up at the
	// `slowest` speed. `ground` gives the height of the ground at a point
	// (east, north) from the plane.
	internal static float Clearance(in FlightState s, in Authority a, float limit, float corner, float slowest, float climb, float delay, bool following, Func<Vector2, float> ground)
	{
		float path = PathAngle(s), bank = s.Bank, track = s.Track, speed = Mathf.Max(s.Speed, 20f), height = s.Altitude, least = float.MaxValue;
		float energy = speed * speed + 2f * Laws.G * height, load = Mathf.Cos(bank) * Mathf.Cos(path) + s.PitchRate * speed / Laws.G;
		float rollRate = Mathf.Clamp(PlannedRoll * a.RollRate, 0.2f, 1.5f);
		// Big, heavy planes take longer to start pulling.
		float lag = Mathf.Lerp(1.9f, 1f, Mathf.InverseLerp(3f, 7f, limit)) * (following ? 0.5f : 1f);
		var position = Vector2.zero;
		for (float t = 0f; t < Horizon; t += Step)
		{
			if (t >= delay)
			{
				bank = Mathf.MoveTowards(bank, 0f, rollRate * Step);
				bool upright = Mathf.Cos(bank) > 0.3f || path < -1.2f;
				float wanted = !upright ? 0.5f : path < Steepest && speed > slowest ? PlannedPull * Pull(speed, limit, corner) : Mathf.Cos(path);
				load += (Mathf.Max(wanted, 0.5f) - load) * Step / lag;
			}
			float level = Mathf.Max(Mathf.Cos(path), 0.2f);
			track += load * Mathf.Sin(bank) * Laws.G / (speed * level) * Step;
			path = Mathf.Clamp(path + (load * Mathf.Cos(bank) - Mathf.Cos(path)) * Laws.G / speed * Step, -1.5f, Steepest);
			height += speed * Mathf.Sin(path) * Step;
			position += speed * Mathf.Cos(path) * Step * new Vector2(Mathf.Sin(track), Mathf.Cos(track));
			speed = Mathf.Sqrt(Mathf.Max(energy - 2f * Laws.G * height, slowest * slowest));
			// Out of speed, it can't climb steeply any more.
			if (speed <= slowest) path = Mathf.Min(path, climb);
			least = Mathf.Min(least, height - ground(position));
			if (least < -50f) break;
		}
		return least;
	}

	// Call about 10 times a second. Closer to the ground than the margin, the pilot is flying low on purpose.
	// Terrain following looks after itself, so there it only steps in when that fails.
	internal void Check(in FlightState s, in Authority a, float limit, float corner, float slowest, float climb, bool following, Func<Vector2, float> ground)
	{
		float margin = Mathf.Min(following ? FollowMargin : Margin, 0.5f * (s.Altitude - ground(Vector2.zero)));
		if (!Active) Active = Clearance(s, a, limit, corner, slowest, climb, 0.25f, following, ground) < margin;
		else if (s.ClimbRate > 0f && Mathf.Abs(s.Bank) < 0.5f)
		{
			// Lets go once it could coast on for a while.
			var coast = s;
			coast.PitchRate = 0f;
			Active = Clearance(coast, a, limit, corner, slowest, climb, 3f, following, ground) < margin + 5f;
		}
	}

	// Returns stick, nose up positive, and stick, right positive.
	internal static (float pitch, float roll) Recover(in FlightState s, in Authority a, float limit, float corner)
	{
		float path = PathAngle(s), speed = Mathf.Max(s.Speed, 20f);
		float rate = Mathf.Clamp(-2.5f * s.Bank, -1.5f, 1.5f);
		float roll = Mathf.Clamp((rate + 2f * (rate - s.RollRate)) / a.RollRate, -1f, 1f);
		if (Mathf.Cos(s.Bank) < 0.3f && path > -1.2f) return (0f, roll);
		float load = path < Steepest ? 0.85f * Pull(speed, limit, corner) : Mathf.Cos(path);
		float pitch = (load - Mathf.Cos(path) * Mathf.Cos(s.Bank)) * Laws.G / speed;
		return (Mathf.Clamp((pitch + 0.5f * (pitch - s.PitchRate)) / a.PitchRate, -1f, 1f), roll);
	}
}

// Bends the path up or down as asked, in m/s2, quicker than the normal modes do.
internal class LiftLaw
{
	private float climbBefore, bend;

	internal void Reset(in FlightState s)
	{
		climbBefore = s.ClimbRate;
		bend = 0f;
	}

	// Returns stick, nose up positive.
	internal float Step(in FlightState s, in Authority a, float wanted, float dt)
	{
		bend += ((s.ClimbRate - climbBefore) / dt - bend) * dt / 0.2f;
		climbBefore = s.ClimbRate;
		return PlaneLaw.Stick(s, a, (wanted + (wanted - bend)) / Mathf.Max(s.Speed, 20f), 1.2f, 3f);
	}
}

// Terrain following: draws the lowest smooth path over the ground ahead that the plane can fly, and follows it.
internal class TerrainLaw
{
	// Seconds between two points of the path, points behind the plane, and points in all.
	internal const float Step = 0.4f;
	internal const int Behind = 12, Count = 100;
	private readonly float[] lowest = new float[Count], valleys = new float[Count], path = new float[Count];
	private float age, spacing;

	// `heights` are the lowest allowed heights along the way. `push` and `pull` are how hard it may curve down and up, in m/s2.
	internal void Plan(float[] heights, float speed, float push, float pull, float slope)
	{
		spacing = Mathf.Max(speed, 20f) * Step;
		float down = push / (speed * speed), up = pull / (speed * speed);
		// A slope that starts as a curve.
		float Arc(float distance, float curve) => distance < slope / curve ? 0.5f * curve * distance * distance : slope * (distance - 0.5f * slope / curve);
		for (int i = 0; i < Count; i++)
		{
			lowest[i] = float.MinValue;
			for (int j = 0; j < Count; j++) lowest[i] = Mathf.Max(lowest[i], heights[j] - Arc(Mathf.Abs(i - j) * spacing, down));
		}
		for (int i = 0; i < Count; i++)
		{
			valleys[i] = float.MinValue;
			for (int j = 0; j < Count; j++) valleys[i] = Mathf.Max(valleys[i], lowest[j] - Arc(Mathf.Abs(i - j) * spacing, up));
		}
		for (int i = 0; i < Count; i++)
		{
			path[i] = float.MaxValue;
			for (int j = 0; j < Count; j++) path[i] = Mathf.Min(path[i], valleys[j] + Arc(Mathf.Abs(i - j) * spacing, up));
		}
		age = 0f;
	}

	private float At(float seconds)
	{
		float place = Mathf.Clamp(Behind + seconds / Step, 0f, Count - 1.001f);
		int i = (int)place;
		return Mathf.Lerp(path[i], path[i + 1], place - i);
	}

	internal void Reset(in FlightState s)
	{
		lift.Reset(s);
	}

	// Returns stick, nose up positive.
	internal float Steer(in FlightState s, in Authority a, float push, float pull, float maxClimb, float maxDescent, float dt)
	{
		const float half = 0.5f * Step;
		age += dt;
		float Slope(float at) => (At(at + half) - At(at - half)) / Step;
		// Looks ahead by the time the plane needs to start pulling.
		float ahead = age + 0.5f, error = At(age) - s.Altitude;
		float back = Mathf.Sign(error) * Mathf.Min(0.25f * Mathf.Abs(error), Mathf.Sqrt(0.7f * pull * Mathf.Abs(error)));
		float climb = Mathf.Clamp(Slope(age) + back, -maxDescent, maxClimb);
		float wanted = Mathf.Clamp((Slope(ahead + half) - Slope(ahead - half)) / Step + climb - s.ClimbRate, -1.4f * push, 1.4f * pull);
		return lift.Step(s, a, wanted, dt);
	}

	private readonly LiftLaw lift = new();
}

// The numbers that make terrain following sharper than the other modes, without changing those.
internal static class TerrainFlight
{
	internal const float Push = 5f;

	// The lowest height above land, where hills and slopes need some room. Only the flat sea allows less, as long as the lower wing stays clear.
	private const float OverLand = 30f, WingMargin = 7f;

	// `wing` is half the wingspan.
	internal static float Clear(float height, float ground, float wing, float bank) =>
		Mathf.Max(height, ground > 0.5f ? OverLand : WingMargin + wing * Mathf.Abs(Mathf.Sin(bank)));

	// Rolls no further than the lower wing has room for, until it has climbed to the height for the turn.
	internal static float MaxBank(float above, float wing) => Mathf.Min(Mathf.Asin(Mathf.Clamp((above - 0.75f * WingMargin) / Mathf.Max(wing, 1f), 0.05f, 0.95f)),
		// Steep turns lose height in sluggish planes.
		Mathf.Lerp(0.7f, 1.3f, Mathf.InverseLerp(OverLand, 2f * OverLand, above)));

	internal static float Pull(float limit, float corner, float speed) => Mathf.Clamp(0.45f * (limit * Mathf.Min(speed * speed / (corner * corner), 1f) - 1f), 0.2f, 1.5f) * Laws.G;

	// As steep as the engine can keep up.
	internal static float Slope(float accel) => Mathf.Clamp(0.5f * accel / Laws.G, 0.12f, 0.36f);
}

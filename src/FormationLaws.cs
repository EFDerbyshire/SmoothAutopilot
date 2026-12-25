using UnityEngine;

namespace SmoothAutopilot;

internal enum FormationShape { Wedge, Column, Line }

// Flies a fixed place beside or behind another aircraft. Vectors are (east, up, north).
internal class FormationLaw
{
	private const float Pull = 14f, Push = 6f;

	private readonly LiftLaw lift = new();
	private Vector3 before, acceleration;
	private float turn, bankCommand, trim;
	private bool started;

	// The speed to fly, the distance to the place in the formation, and how far ahead of it the plane is.
	internal float Speed { get; private set; }
	internal float Off { get; private set; }
	internal float Ahead { get; private set; }
	// For planes that hang on their nozzles: the velocity to fly, how it changes, and which way to point.
	internal Vector3 Wanted { get; private set; }
	internal Vector3 Change { get; private set; }
	internal float Heading { get; private set; }

	internal void Reset(in FlightState s)
	{
		lift.Reset(s);
		started = false;
		bankCommand = s.Bank;
		trim = 0f;
	}

	// (right, ahead) of the leader.
	internal static Vector2 Slot(FormationShape shape, bool right, float spacing)
	{
		float side = right ? spacing : -spacing;
		return shape switch { FormationShape.Column => new(0f, -spacing), FormationShape.Line => new(side, 0f), _ => new(side, -spacing) };
	}

	// Quicker while it is still far behind or ahead, the same as ever in formation and when changing its shape.
	private static float CatchUp(float distance) => Mathf.Sign(distance) * Mathf.Min(Mathf.Max(0.1f * Mathf.Abs(distance), 0.2f * Mathf.Abs(distance) - 5f), Mathf.Sqrt(2.4f * Mathf.Abs(distance)));

	// No steeper than it can hold its height in at this speed.
	internal static float MaxBank(float speed, float limit, float corner) =>
		Mathf.Min(65f * Mathf.Deg2Rad, Mathf.Acos(1f / Mathf.Max(0.6f * limit * Mathf.Min(speed * speed / (corner * corner), 1f), 1.1f)));

	// `floor` is the lowest safe height, `facing` is where the leader's nose points, for when it hovers. Returns stick, nose up and right positive, and the turn rate for the rudder.
	internal (float pitch, float roll, float yaw) Step(in FlightState s, in Authority a, Vector3 me, Vector3 leader, Vector3 velocity, Vector2 slot, float floor, float slowest, float fastest, float maxBank, float dt, Vector3 facing = default)
	{
		float pace = Mathf.Max(new Vector2(velocity.x, velocity.z).magnitude, 1f), speed = Mathf.Max(s.Speed, 20f);
		if (!started) before = velocity;
		var change = Vector3.ClampMagnitude((velocity - before) / dt, 80f);
		acceleration = started ? acceleration + (change - acceleration) * dt / 0.4f : Vector3.zero;
		before = velocity;
		started = true;
		float hovering = facing == default ? 0f : Mathf.InverseLerp(15f, 5f, pace);
		Vector3 ahead = Vector3.Normalize(new Vector3(velocity.x, 0f, velocity.z) / pace + 3f * hovering * facing), right = new(ahead.z, 0f, -ahead.x);
		turn = Mathf.Clamp(Vector3.Dot(acceleration, right) / pace, -0.4f, 0.4f) * (1f - hovering);

		var way = leader + slot.x * right + slot.y * ahead - me;
		float across = Vector3.Dot(way, right), along = Vector3.Dot(way, ahead), apart = Mathf.Sqrt(across * across + along * along), spacing = slot.magnitude;
		// Joins from above, so that it can't meet the leader on the way, and also climbs whenever it is about to come too close.
		Vector2 between = new(me.x - leader.x, me.z - leader.z), drift = speed * new Vector2(Mathf.Sin(s.Track), Mathf.Cos(s.Track)) - new Vector2(velocity.x, velocity.z);
		float meet = Mathf.Clamp(-Vector2.Dot(between, drift) / Mathf.Max(drift.sqrMagnitude, 1f), 0f, 6f), nearest = (between + meet * drift).magnitude;
		float above = Mathf.Max(Mathf.InverseLerp(0.4f, 1f, apart / Mathf.Max(spacing, 100f)), Mathf.InverseLerp(0.7f, 0.5f, nearest / spacing));
		float height = Mathf.Max(way.y + 50f * above, floor - me.y);
		Off = way.magnitude;
		Ahead = -along;

		var place = velocity + turn * (slot.y * right - slot.x * ahead);
		var wanted = place + SlowLaw.Closing(across, 0.15f, 1.5f) * right + CatchUp(along) * ahead;
		Wanted = place + SlowLaw.Closing(across, 0.15f, 0.8f) * right + SlowLaw.Closing(along, 0.12f, 0.6f) * ahead + SlowLaw.Closing(height, 0.3f, 1f) * Vector3.up;
		Change = Vector3.ClampMagnitude(acceleration, 4f);
		Heading = Mathf.Atan2(ahead.x, ahead.z);
		var flat = new Vector2(wanted.x, wanted.z);
		// Never turns around to wait: slows down instead.
		float onward = Vector3.Dot(wanted, ahead);
		if (onward < 0.5f * pace) flat += (0.5f * pace - onward) * new Vector2(ahead.x, ahead.z);
		Speed = Mathf.Clamp(Mathf.Sqrt(flat.sqrMagnitude + wanted.y * wanted.y), slowest, fastest);

		if (apart < 0.5f * spacing) trim = Mathf.Clamp(trim + 0.01f * across * dt, -1f, 1f);
		float climb = velocity.y + Mathf.Sign(height) * Mathf.Min(0.25f * Mathf.Abs(height), Mathf.Sqrt(4f * Mathf.Abs(height)));
		climb = Mathf.Clamp(climb, -0.35f * speed, 0.35f * speed);
		float rise = Mathf.Clamp(acceleration.y + climb - s.ClimbRate, -Push, Pull);
		float side = speed * (0.6f * Laws.AngleError(s.Track, Mathf.Atan2(flat.x, flat.y)) + turn) + trim;
		// Steep turns cost speed it doesn't have when slow.
		maxBank = Mathf.Lerp(Mathf.Min(maxBank, 0.5f), maxBank, Mathf.InverseLerp(slowest, 1.2f * slowest, speed));
		// Close to the ground, climbing comes before turning.
		maxBank *= Mathf.Lerp(0.4f, 1f, Mathf.InverseLerp(-30f, 30f, me.y - floor));
		float bank = Mathf.Clamp(Mathf.Atan(side / Mathf.Max(Laws.G + rise, 4f)), -maxBank, maxBank);
		bankCommand = Mathf.MoveTowards(bankCommand, bank, 1f * dt);
		float rate = Mathf.Clamp(2f * Laws.AngleError(s.Bank, bankCommand), -1.2f, 1.2f);
		float roll = Mathf.Clamp((rate + (rate - s.RollRate)) / a.RollRate, -1f, 1f);
		return (lift.Step(s, a, rise, dt), roll, Laws.G * Mathf.Sin(s.Bank) / speed);
	}
}

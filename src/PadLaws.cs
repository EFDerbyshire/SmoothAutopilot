using UnityEngine;

namespace SmoothAutopilot;

internal enum PadPhase { Transit, Approach, Beside, Above, Down, Landed }

// Flies to a spot, stops above it and lands straight down. Works for spots that move, like a ship's deck.
// Vectors are (east, up, north). Positions are from the spot to the plane, heights are those of the wheels above it.
internal class PadLaw
{
	// How hard it slows down on the way in, how high it stops above the spot, and how much it comes down per metre before that.
	internal const float Braking = 1f, Stop = 12f, Slope = 0.07f;

	private readonly float flying, bank;
	private float steady, touched;

	internal PadPhase Phase { get; private set; }
	// The way it comes in.
	internal float Course { get; private set; }
	// For the nozzles: the velocity to fly. For the wings: direction, height and speed.
	internal Vector3 Wanted { get; private set; }
	internal float Track { get; private set; }
	internal float Height { get; private set; }
	internal float Speed { get; private set; }
	internal bool Gear { get; private set; }
	internal bool Cut => touched > 0f;
	// Goes down nearly level, so that the nose wheel touches soon after the others.
	internal const float Level = 2.5f * Mathf.Deg2Rad;

	// `flying` is the speed at which the wings carry the plane. `course` is the way to come in, or null when any way will do.
	internal PadLaw(float flying, float bank, Vector3 from, float? course)
	{
		this.flying = flying;
		this.bank = bank;
		fixedCourse = course.HasValue;
		Course = course ?? Mathf.Atan2(-from.x, -from.z);
	}

	private readonly bool fixedCourse;

	// On ships: how far to the right of the spot it first comes alongside, negative for left. 0 is straight in.
	internal float Beside;
	// Where it flies to now, seen from the spot.
	internal Vector3 Aim => Phase < PadPhase.Above ? Beside * Right(Course) : Vector3.zero;

	// Picks the side of the ship with less in the way and stays clear of the hull there. `ground` gives the height at so many metres to the right and ahead of the spot.
	internal static float Alongside(float now, float width, System.Func<float, float, float> ground)
	{
		(float high, float edge) Look(int side)
		{
			float high = -1000f, edge = 0f;
			for (float d = 0f; d <= 80f; d += 4f)
				for (float along = -20f; along <= 20f; along += 10f)
				{
					float height = ground(side * d, along);
					// The sea is far below the deck.
					if (height > -3f) edge = d;
					high = Mathf.Max(high, height);
				}
			return (high, edge);
		}
		var (right, left) = (Look(1), Look(-1));
		bool goRight = Mathf.Abs(right.high - left.high) < 3f ? now >= 0f : right.high < left.high;
		return (goRight ? 1f : -1f) * ((goRight ? right.edge : left.edge) + 0.5f * width + 10f);
	}

	// Ships turn, and the plane comes in from behind them.
	internal void Turn(float course) => Course = course;

	private static Vector3 Way(float course) => new(Mathf.Sin(course), 0f, Mathf.Cos(course));
	private static Vector3 Right(float course) => new(Mathf.Cos(course), 0f, -Mathf.Sin(course));

	// Far enough to slow down from flying speed, and to finish the turn first.
	internal float Gate => 1.21f * flying * flying / (2f * Braking) + 2.5f * 1.44f * flying * flying / (Laws.G * Mathf.Tan(bank));
	internal Vector3 GatePoint => Beside * Right(Course) - Gate * Way(Course);

	// The lowest safe height on the way in. `ground` gives the height of the ground and buildings at a point, seen from the spot.
	internal static float Floor(Vector3 from, Vector3 velocity, PadPhase phase, System.Func<Vector2, float> ground)
	{
		Vector2 here = new(from.x, from.z), over = new(velocity.x, velocity.z);
		float reach = here.magnitude, highest = -1000f;
		var along = reach > 1f ? -here / reach : Vector2.up;
		Vector2 aside = new(along.y, -along.x);
		// Everything the wings pass over close to the spot, and just behind the plane until the tail is past it.
		if (reach > 15f) for (float d = 0f; d <= Mathf.Min(reach + 25f, 300f); d += 8f)
			for (float w = -20f; w <= 20f; w += 10f) highest = Mathf.Max(highest, ground(-d * along + w * aside));
		highest += 12f;
		// Further out, the next 20 seconds.
		for (float t = 0f; t <= 20f && t * over.magnitude < reach - 200f; t += 0.5f)
			for (float w = -20f; w <= 20f; w += 20f) highest = Mathf.Max(highest, ground(here + t * over + w * aside) + (phase == PadPhase.Transit ? 100f : 30f));
		return highest;
	}

	// `velocity` is against the ground and `moving` is that of the spot. `floor` is the lowest safe height on the way,
	// `contact` whether a wheel touches, `blocked` whether something else stands there.
	internal void Step(Vector3 from, Vector3 velocity, Vector3 moving, float cruise, float floor, bool contact, bool blocked, float dt)
	{
		var flat = new Vector3(from.x, 0f, from.z);
		var over = velocity - moving;
		float speed = new Vector2(over.x, over.z).magnitude;
		// Any way will do: straight at it, until it is close.
		if (!fixedCourse && flat.magnitude > 200f) Course = Mathf.Atan2(-flat.x, -flat.z);
		var ahead = Way(Course);
		var right = Right(Course);
		var to = Aim - flat;
		float along = Vector3.Dot(to, ahead), across = Vector3.Dot(to, right);

		if (Phase == PadPhase.Transit)
		{
			// Straight in when there is room to slow down. Otherwise it first flies to the start of the approach.
			float needed = speed * speed / (2f * Braking) + 5f * speed;
			bool lined = along > needed && Mathf.Abs(across) < 0.25f * (along - needed) && Mathf.Abs(Laws.AngleError(Mathf.Atan2(over.x, over.z), Course)) < 1f;
			var gate = GatePoint - flat;
			gate.y = 0f;
			// Already slow enough to stop anywhere, or far enough out to turn around.
			if (lined || speed < 0.6f * flying && !fixedCourse || (fixedCourse ? gate.magnitude < 600f : flat.magnitude > Gate - 600f)) Phase = PadPhase.Approach;
			else
			{
				var way = gate.normalized;
				Track = Mathf.Atan2(way.x, way.z);
				Speed = Mathf.Max(cruise, 1.2f * flying);
				if (gate.magnitude < 6000f) Speed = Mathf.Min(Speed, Mathf.Sqrt(1.44f * flying * flying + 2f * Braking * Mathf.Max(gate.magnitude - 600f, 0f)));
				Height = Mathf.Max(150f, floor);
				Wanted = Speed * way + SlowLaw.Closing(Height - from.y, 0.3f, 1f) * Vector3.up;
				return;
			}
		}

		float reach = Mathf.Sqrt(across * across + along * along);
		// Crosses to its side of the ship behind it, not over it.
		if (Phase == PadPhase.Approach && Beside != 0f) along -= Mathf.Clamp(10f * (Mathf.Abs(across) - 5f), 0f, 200f);
		// Slower the closer it is, and never sideways faster than half as fast as ahead until it is near.
		float forward = SlowLaw.Closing(along, 0.12f, Braking), sideways = SlowLaw.Closing(across, 0.12f, 0.5f), most = Mathf.Max(0.5f * Mathf.Abs(forward), 15f);
		forward = Mathf.Clamp(forward, -8f, Mathf.Max(cruise, 1.2f * flying));
		if (Phase == PadPhase.Above) most = 5f;
		sideways = Mathf.Clamp(sideways, -most, most);
		to = forward * ahead + sideways * right;
		Speed = (moving + to).magnitude;
		Track = Mathf.Atan2((moving + to).x, (moving + to).z);
		Gear |= reach < 1000f && speed < 0.8f * flying;

		bool there = reach < 3f && speed < 1.5f;
		steady = there ? steady + dt : 0f;
		// `reach` counts to the place alongside until it goes over to the spot.
		if (Phase == PadPhase.Approach && reach < 15f) Phase = Beside != 0f ? PadPhase.Beside : PadPhase.Above;
		if (Phase == PadPhase.Beside && steady > 1.5f && !blocked && Gear)
		{
			Phase = PadPhase.Above;
			steady = 0f;
		}
		else if (Phase == PadPhase.Above && steady > 1.5f && !blocked && Gear) Phase = PadPhase.Down;
		// Drifted off: wait above the spot until it is back.
		if (Phase == PadPhase.Down && from.y > 4f && (reach > 7f || blocked)) Phase = PadPhase.Above;
		if (Phase == PadPhase.Down && contact) touched += dt;
		else if (Phase != PadPhase.Landed) touched = 0f;
		if (touched > 1.5f) Phase = PadPhase.Landed;

		Height = Mathf.Max(Stop + Slope * Mathf.Max(reach - 15f, 0f), floor);
		// Too fast: stay higher until it has slowed down.
		Height += 2f * Mathf.Max(speed - to.magnitude - 5f, 0f);
		float slope = Phase == PadPhase.Approach && from.y < Height + 20f && Height > floor ? -Slope * Vector3.Dot(over, ahead) : 0f;
		float climb = Phase is PadPhase.Down or PadPhase.Landed ? -Mathf.Clamp(0.35f * from.y, 0.8f, 2.5f) : Mathf.Clamp(slope + SlowLaw.Closing(Height - from.y, 0.3f, 0.8f), -8f, 8f);
		Wanted = moving + to + climb * Vector3.up;
	}
}

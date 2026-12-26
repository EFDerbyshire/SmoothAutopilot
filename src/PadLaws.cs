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
	// The way it comes in, and points once it is slow.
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
		Course = shipCourse = course ?? Mathf.Atan2(-from.x, -from.z);
	}

	private readonly bool fixedCourse;
	private float shipCourse;

	// On ships: how far to the right of the spot it first comes alongside, negative for left, and how far the bow and the stern are from the spot.
	internal float Beside, Bow, Stern;
	// Where it flies to now, seen from the spot.
	internal Vector3 Aim => Phase < PadPhase.Above ? Beside * Right(shipCourse) : Vector3.zero;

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

	// Ships turn while the plane comes in.
	internal void Turn(float course) => shipCourse = course;

	// The way to the place alongside the ship and how far that is. Straight there, unless the ship is in between: then around its nearer end.
	private (Vector3 way, float left) Around(Vector3 flat)
	{
		Vector3 ahead = Way(shipCourse), right = Right(shipCourse);
		// Seen from the spot, with the side it goes to on the right.
		float side = Beside < 0f ? -1f : 1f, wide = Mathf.Abs(Beside);
		Vector2 here = new(side * Vector3.Dot(flat, right), Vector3.Dot(flat, ahead)), aim = new(wide, 0f), next = aim;
		float left = 0f;
		if (here.x < wide - 12f)
		{
			float astern = -Stern - 30f, over = wide - here.x;
			Vector2 corner;
			// Changes sides early, a mile or more behind if it can: closer in is where planes land on the ship.
			if (here.y < -800f || here.y < astern && here.x > -wide)
				corner = new(wide + Mathf.Min(200f, -0.15f * here.y), Mathf.Min(here.y + over, here.x > -wide ? astern : Mathf.Max(here.y, -1850f)));
			else corner = new(wide, Bow + 30f);
			// Right above the ship: off to the side first.
			if (here.y > astern && here.y < Bow + 20f && here.x > 12f - wide) corner.y = here.y;
			next = corner;
			// Beside the ship on the other side: past the bow first.
			if (here.y < Bow + 20f && here.x <= 12f - wide && corner.y > here.y && corner.y > 0f) next.x = Mathf.Min(here.x, -wide);
			left = (corner - next).magnitude + (aim - corner).magnitude;
		}
		var to = next - here;
		return ((side * to.x * right + to.y * ahead).normalized, left + to.magnitude);
	}

	private static Vector3 Way(float course) => new(Mathf.Sin(course), 0f, Mathf.Cos(course));
	private static Vector3 Right(float course) => new(Mathf.Cos(course), 0f, -Mathf.Sin(course));

	// Far enough to slow down from flying speed, and to finish the turn first.
	internal float Gate => 1.21f * flying * flying / (2f * Braking) + 2.5f * 1.44f * flying * flying / (Laws.G * Mathf.Tan(bank));
	internal Vector3 GatePoint => fixedCourse ? Aim : -Gate * Way(Course);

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
		bool slotting = fixedCourse && Phase <= PadPhase.Approach;
		var (way, left) = slotting ? Around(flat) : default;
		if (fixedCourse) Course = left > 150f ? Mathf.Atan2(way.x, way.z) : shipCourse;
		var ahead = Way(Course);
		var right = Right(Course);
		var to = Aim - flat;
		float along = Vector3.Dot(to, ahead), across = Vector3.Dot(to, right), fastest = Mathf.Max(cruise, 1.2f * flying);
		if (slotting && Phase == PadPhase.Transit && SlowLaw.Closing(left, 0.12f, Braking) < fastest) Phase = PadPhase.Approach;

		if (!fixedCourse && Phase == PadPhase.Transit)
		{
			// Straight in when there is room to slow down. Otherwise it first flies to the start of the approach.
			float needed = speed * speed / (2f * Braking) + 5f * speed;
			bool lined = along > needed && Mathf.Abs(across) < 0.25f * (along - needed) && Mathf.Abs(Laws.AngleError(Mathf.Atan2(over.x, over.z), Course)) < 1f;
			var gate = GatePoint - flat;
			gate.y = 0f;
			// Already slow enough to stop anywhere, or far enough out to turn around.
			if (lined || speed < 0.6f * flying || flat.magnitude > Gate - 600f) Phase = PadPhase.Approach;
			else
			{
				way = gate.normalized;
				Track = Mathf.Atan2(way.x, way.z);
				Speed = fastest;
				if (gate.magnitude < 6000f) Speed = Mathf.Min(Speed, Mathf.Sqrt(1.44f * flying * flying + 2f * Braking * Mathf.Max(gate.magnitude - 600f, 0f)));
				Height = Mathf.Max(150f, floor);
				Wanted = Speed * way + SlowLaw.Closing(Height - from.y, 0.3f, 1f) * Vector3.up;
				return;
			}
		}

		float reach = slotting ? left : Mathf.Sqrt(across * across + along * along);
		// Slower the closer it is, and never sideways faster than half as fast as ahead until it is near.
		float forward = SlowLaw.Closing(along, 0.12f, Braking), sideways = SlowLaw.Closing(across, 0.12f, 0.5f), most = Mathf.Max(0.5f * Mathf.Abs(forward), 15f);
		forward = Mathf.Clamp(forward, -8f, fastest);
		if (Phase == PadPhase.Above) most = 5f;
		sideways = Mathf.Clamp(sideways, -most, most);
		to = slotting ? Mathf.Min(SlowLaw.Closing(left, 0.12f, Braking), fastest) * way : forward * ahead + sideways * right;
		// The selected speed is over the ground, not on top of the ship's.
		if (slotting)
		{
			float with = Vector3.Dot(moving, way), limit = Mathf.Max(fastest, moving.magnitude + 10f);
			to = Vector3.ClampMagnitude(to, Mathf.Sqrt(with * with + limit * limit - moving.sqrMagnitude) - with);
		}
		Speed = (moving + to).magnitude;
		Track = Mathf.Atan2((moving + to).x, (moving + to).z);
		Gear |= reach < 1000f && speed < 0.8f * flying;

		bool there = reach < 3f && speed < 1.5f;
		steady = there ? steady + dt : 0f;
		// `reach` counts to the place alongside until it goes over to the spot.
		if (Phase == PadPhase.Approach && reach < 15f) Phase = fixedCourse ? PadPhase.Beside : PadPhase.Above;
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

		Height = Mathf.Max(Mathf.Min(Stop + Slope * Mathf.Max(reach - 15f, 0f), fixedCourse ? 150f : float.MaxValue), floor);
		// Too fast: stay higher until it has slowed down.
		Height += 2f * Mathf.Max(speed - to.magnitude - 5f, 0f);
		float slope = Phase == PadPhase.Approach && from.y < Height + 20f && Height > floor && !(fixedCourse && Height > 149f) ? -Slope * Vector3.Dot(over, slotting ? way : ahead) : 0f;
		float climb = Phase is PadPhase.Down or PadPhase.Landed ? -Mathf.Clamp(0.35f * from.y, 0.8f, 2.5f) : Mathf.Clamp(slope + SlowLaw.Closing(Height - from.y, 0.3f, 0.8f), -8f, 8f);
		Wanted = moving + to + climb * Vector3.up;
	}
}

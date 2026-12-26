using UnityEngine;

namespace SmoothAutopilot;

// What the helicopter can do and how its rotor is doing now.
internal struct Rotors
{
	// Turn rates at full stick: nose up or down, rudder, roll.
	internal float PitchRate, YawRate, RollRate;
	// Rotor speed as a share of what it should be, and how fast it can sink in a hover before it falls into its own downwash.
	internal float Spin, Sink;
	internal bool Fans;
	// How hard the game's fly-by-wire turns the nose towards the way over the ground by itself: turn rate per radian.
	internal float Vane;
	// Only with rotors that tilt together with their wings: how far they lean forward (0 is up, a quarter turn is straight ahead), their thrust now in m/s2
	// and as a share of what they give at full collective, and what the wings lift at an angle to the air of 1, m/s2.
	internal bool Tilts;
	internal float Wing, Thrust, Share, Lift;
}

// Flies a helicopter by leaning it: height by the collective, everything else by where the rotor pulls.
// It works from what the helicopter does now and changes that, instead of knowing its weight, drag or lift. Vectors are (east, up, north).
internal class HeloLaw
{
	private const float Smooth = 0.2f, MaxLean = 30f * Mathf.Deg2Rad, MaxPitch = 18f * Mathf.Deg2Rad;
	// What the whole collective range adds, m/s2. Only sets how fast it reacts.
	private const float Lift = 30f;

	private Vector3 before, measured;
	private float pitch, bank, lever, pitchCommand, bankCommand, noseBefore, turning, trim, gaining, wing, thrust, full;
	private bool started;

	internal float Collective { get; private set; }
	// The Ibis's pushing fans: 1 forward, -1 back.
	internal float Fan { get; private set; }
	// Where the tilting wings should go.
	internal float Wing { get; private set; }

	internal const float WingBack = -20f * Mathf.Deg2Rad, WingAhead = 90f * Mathf.Deg2Rad;

	internal void Reset() => started = false;

	// `velocity` and `wanted` are against the ground, `push` is how the wanted velocity changes, `air` is the way it moves through the air.
	// Returns stick, nose up and right positive, and rudder.
	internal (float pitch, float roll, float yaw) Step(in FlightState s, in Rotors r, float throttle, Vector3 velocity, Vector3 wanted, Vector3 push, Vector3 air, float nose, float heading, float dt)
	{
		if (!started)
		{
			started = true;
			before = velocity;
			measured = Vector3.zero;
			pitch = pitchCommand = trim = s.Pitch;
			bank = bankCommand = s.Bank;
			lever = Collective = throttle;
			noseBefore = nose;
			turning = Fan = gaining = 0f;
			wing = Wing = r.Wing;
			thrust = r.Thrust;
			full = 15f;
		}
		// All smoothed the same way, so that they belong to the same moment.
		measured += (Vector3.ClampMagnitude((velocity - before) / dt, 40f) - measured) * dt / Smooth;
		before = velocity;
		pitch += (s.Pitch - pitch) * dt / Smooth;
		bank += (s.Bank - bank) * dt / Smooth;
		lever += (Collective - lever) * dt / Smooth;
		turning += (Laws.AngleError(noseBefore, nose) / dt - turning) * dt / 0.1f;
		noseBefore = nose;

		wanted = Round(wanted, velocity, (r.Tilts ? 15f : 20f) * Mathf.Deg2Rad);
		Vector3 ahead = new(Mathf.Sin(nose), 0f, Mathf.Cos(nose)), right = new(ahead.z, 0f, -ahead.x);
		float through = new Vector2(air.x, air.z).magnitude, over = new Vector2(velocity.x, velocity.z).magnitude, fast = Mathf.InverseLerp(12f, 30f, Mathf.Min(over, through));
		// Sinking into its own downwash takes the lift away.
		wanted.y = Mathf.Clamp(wanted.y, -0.7f * r.Sink - 0.25f * through, 12f);
		// On its wings, small nose movements change the lift a lot, so it corrects its height more slowly than the nose can follow.
		float up = Mathf.Clamp((r.Tilts ? Mathf.Lerp(1.2f, 0.6f, Mathf.InverseLerp(50f, 75f, through)) : 1.2f) * (wanted.y - velocity.y) + push.y, -2.5f, 2.5f);

		// A slowing rotor needs less collective, whatever the height.
		float most = Mathf.Clamp01(lever - 4f * (0.96f - r.Spin));
		float asked = lever + (up - measured.y) / Lift;
		if (r.Tilts) return Tilt(s, r, wanted, push, velocity, air, nose, heading, ahead, right, up, through, fast, dt);
		Collective = Mathf.MoveTowards(Collective, Mathf.Clamp(asked, 0f, most), 0.8f * dt);

		var change = Change(wanted, push, velocity, over);
		float forward = Mathf.Clamp(Vector3.Dot(change.forward, ahead), -2.5f, 3f), aside = Mathf.Clamp(Vector3.Dot(change.aside, right), -5f, 5f);
		// Close to its top speed, leaning further only takes lift away.
		gaining += (Vector3.Dot(measured, ahead) - gaining) * dt / 2f;
		forward = Mathf.Min(forward, Mathf.Lerp(3f, Mathf.Max(gaining, 0f) + 0.6f, Mathf.InverseLerp(40f, 60f, through)));
		// Leaning back lifts and leaning forward takes lift away, the more the faster it goes. So it only leans as far as the collective can still make up for,
		// and past either end of the collective, leaning holds the height.
		float bite = Lift * Laws.G / (Laws.G + 0.5f * through), now = Vector3.Dot(measured, ahead);
		forward = Mathf.Clamp(forward, now - bite * asked, now + bite * (most - asked));
		pitchCommand = Mathf.MoveTowards(pitchCommand, Mathf.Clamp(pitch - (forward - now) / Laws.G, -MaxPitch, MaxPitch), 0.3f * dt);
		bankCommand = Mathf.MoveTowards(bankCommand, Mathf.Clamp(bank + (aside - Vector3.Dot(measured, right)) / Laws.G, -MaxLean, MaxLean), 0.5f * dt);

		// The fans do what would otherwise take a lot of leaning.
		trim += (pitch - trim) * dt / 3f;
		float lean = -0.035f - trim, reach = Mathf.InverseLerp(15f, 30f, through);
		// They share their power with the rotor.
		float want = r.Spin < 0.98f ? Mathf.Clamp(-5f * Fan, -0.3f, 0.3f) : Mathf.Clamp(2f * (lean - Mathf.Clamp(lean, -0.03f, 0.03f)), -0.3f, 0.3f);
		Fan = r.Fans ? Mathf.Clamp(Fan + want * dt, -reach, reach) : 0f;

		return Stick(s, r, velocity, air, nose, heading, over, fast);
	}

	// Told to go the other way, it flies a turn with this bank and keeps its speed, instead of stopping and starting again.
	internal static Vector3 Round(Vector3 wanted, Vector3 velocity, float bank)
	{
		Vector2 to = new(wanted.x, wanted.z), over = new(velocity.x, velocity.z);
		if (to.magnitude < 15f || over.magnitude < 15f) return wanted;
		float now = Mathf.Atan2(over.x, over.y), most = Laws.G * Mathf.Tan(bank) / (0.5f * over.magnitude), off = Laws.AngleError(now, Mathf.Atan2(to.x, to.y));
		if (Mathf.Abs(off) <= most) return wanted;
		float way = now + Mathf.Sign(off) * most;
		return new Vector3(to.magnitude * Mathf.Sin(way), wanted.y, to.magnitude * Mathf.Cos(way));
	}

	// While it is still much slower than wanted, it only turns as hard as it needs to at its own speed. Otherwise it would swing from side to side.
	private static (Vector3 forward, Vector3 aside) Change(Vector3 wanted, Vector3 push, Vector3 velocity, float over)
	{
		float most = Mathf.Max(over + 10f, 20f), asked = new Vector2(wanted.x, wanted.z).magnitude;
		return (0.5f * (wanted - velocity) + push, 0.5f * (wanted * Mathf.Min(1f, most / Mathf.Max(asked, 1f)) - velocity) + push);
	}

	private (float pitch, float roll, float yaw) Stick(in FlightState s, in Rotors r, Vector3 velocity, Vector3 air, float nose, float heading, float over, float fast)
	{
		// When fast, the nose follows the turn and the wind. Otherwise it points where it is told.
		float turn = Laws.G * Mathf.Tan(s.Bank) / Mathf.Max(over, 15f) * fast;
		float point = Laws.AngleError(nose, Laws.AngleError(0f, heading + fast * Laws.AngleError(heading, Mathf.Atan2(air.x, air.z))));
		float yaw = Mathf.Clamp(turn + 0.8f * point, -0.5f, 0.5f);
		// On its wings, a tiltwing's flaps answer so late that a quick correction only starts it nodding, and it doesn't stop by itself.
		float gently = r.Tilts ? Mathf.InverseLerp(55f, 80f, over) : 0f;
		float nodding = Mathf.Clamp(Mathf.Lerp(1.5f, 0.5f, gently) * (pitchCommand - s.Pitch), -0.3f, 0.3f), rolling = Mathf.Clamp(1.5f * Laws.AngleError(s.Bank, bankCommand), -0.5f, 0.5f);
		// In a side wind, the game's own turning would hold the nose out of the wind and use up the rudder.
		float vane = r.Vane * Laws.AngleError(Mathf.Atan2(velocity.x, velocity.z), nose);
		// From how the angles should change to turning about the helicopter's own axes.
		float cos = Mathf.Cos(s.Bank), sin = Mathf.Sin(s.Bank);
		// The game's own fly-by-wire reacts too hard for that as well, and following the nose a little softens it.
		nodding += 0.2f * gently * (s.PitchRate - nodding);
		return (Mathf.Clamp((nodding * cos + yaw * sin) / r.PitchRate, -1f, 1f), Mathf.Clamp((rolling - yaw * Mathf.Sin(s.Pitch)) / r.RollRate, -1f, 1f), Mathf.Clamp((yaw * cos - nodding * sin + 0.5f * (yaw - turning) + vane) / r.YawRate, -1f, 1f));
	}

	// With the rotors ahead, the collective changes the speed and the nose the height, the other way round than in a hover. In between, both do both.
	// The wings slowly take over whatever keeps the nose away from its normal angle.
	private (float pitch, float roll, float yaw) Tilt(in FlightState s, in Rotors r, Vector3 wanted, Vector3 push, Vector3 velocity, Vector3 air, float nose, float heading, Vector3 ahead, Vector3 right, float up, float through, float fast, float dt)
	{
		wing += (r.Wing - wing) * dt / Smooth;
		thrust += (r.Thrust - thrust) * dt / Smooth;
		if (r.Share > 0.15f) full += (Mathf.Max(r.Thrust / r.Share, 5f) - full) * dt;
		var change = Change(wanted, push, velocity, new Vector2(velocity.x, velocity.z).magnitude);
		float forward = Mathf.Clamp(Vector3.Dot(change.forward, ahead), -2f, 2f), aside = Mathf.Clamp(Vector3.Dot(change.aside, right), -5f, 5f);
		float gained = Vector3.Dot(measured, ahead), rise = up - measured.y, gain = forward - gained;

		float lean = wing - pitch, sin = Mathf.Sin(lean), cos = Mathf.Cos(lean), pull = Mathf.Max(thrust, 1f);
		float climbing = Mathf.Asin(Mathf.Clamp(air.y / Mathf.Max(through, 5f), -0.5f, 0.5f)), attack = WingAhead - wing + pitch - climbing;
		// Wings close to the stall or past it don't lift more when the nose comes up.
		float lift = r.Lift * Mathf.Clamp01(Mathf.Cos(Mathf.Min(Mathf.Abs(attack) * Mathf.PI, Mathf.PI)));
		float share = pull + lift * sin, reach = pull * sin + lift;
		float more = (gain * reach + rise * pull * cos) / share, bound = Mathf.Clamp(more, -lever * full, (1f - lever) * full);
		// Without the thrust for both, height comes before speed.
		if (bound != more && reach > 1f) gain = Mathf.Clamp((bound * share - rise * pull * cos) / reach, -4f, 4f);
		Collective = Mathf.MoveTowards(Collective, Mathf.Clamp01(lever + bound / full), 0.8f * dt);

		float most = 12f * Mathf.Deg2Rad;
		pitchCommand = Mathf.MoveTowards(pitchCommand, Mathf.Clamp(pitch + (rise * sin - gain * cos) / share, -6f * Mathf.Deg2Rad, most), 0.2f * dt);
		bankCommand = Mathf.MoveTowards(bankCommand, Mathf.Clamp(bank + (aside - Vector3.Dot(measured, right)) / Laws.G, -MaxLean, MaxLean), 0.4f * dt);
		// Within what the nose may do, or the wings would never stop moving and take the speed with them.
		float normal = Mathf.Clamp(3f * Mathf.Deg2Rad + climbing * fast, -3f * Mathf.Deg2Rad, 9f * Mathf.Deg2Rad);
		// In a long turn too slow for the wings alone, it keeps the rotors pulling. Otherwise it would end up on its wings, which then stall.
		float idle = r.Lift * 0.28f < Laws.G && forward < 1f ? Mathf.Max(0.36f - lever, 0f) * Mathf.InverseLerp(0.1f, 0.25f, Mathf.Abs(bank)) : 0f;
		Wing = Mathf.Clamp(Wing - Mathf.Clamp(0.6f * (pitchCommand - normal) + idle, -0.12f, 0.12f) * dt, Mathf.Max(WingBack, wing - 0.15f), Mathf.Min(WingAhead, wing + 0.15f));
		return Stick(s, r, velocity, air, nose, heading, new Vector2(velocity.x, velocity.z).magnitude, fast);
	}
}
